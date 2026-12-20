using System.Text;
using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;

namespace DaenEnv.Views;

/// <summary>
/// 总览页面（菜单最上方）：
/// - 顶部汇总卡片：运行中的服务数量、其他运行项数量、已安装实例数量 + 总览插画占位；
/// - 开发环境：当前默认 Java（读取系统 JAVA_HOME 与 release 文件）；
/// - 服务运行状态：MySQL / PostgreSQL / Redis / FTP / WebDAV / Nginx，运行中的实例可在此直接停止；
/// - 其他运行情况：本地网络代理与端口转发，运行中的配置可在此直接停止；
/// - 定时轮询 + 服务事件刷新，状态不变时不重建界面，避免打断点击。
/// </summary>
public sealed class OverviewPage : UserControl
{
    private const int PollIntervalSeconds = 3;
    private const string VendorOpenJdk = "OpenJDK JDK";
    private const string VendorOracle = "Oracle JDK";
    private const string VendorAzul = "Azul Zulu";
    private const string StopAllServicesKey = "stopall|services";
    private const string StopAllOthersKey = "stopall|others";
    private static readonly string[] JavaVendors = { VendorOpenJdk, VendorOracle, VendorAzul };

    private static readonly Windows.UI.Color ColorRunning = Windows.UI.Color.FromArgb(255, 16, 124, 16);
    private static readonly Windows.UI.Color ColorStopped = Windows.UI.Color.FromArgb(255, 140, 140, 140);
    private static readonly Windows.UI.Color ColorBusy = Windows.UI.Color.FromArgb(255, 202, 120, 0);
    private static readonly Windows.UI.Color ColorDefault = Windows.UI.Color.FromArgb(255, 0, 120, 212);

    private readonly DispatcherQueueTimer _pollTimer;
    private readonly Dictionary<string, BitmapImage?> _bitmapCache = new();

    private Grid _root = null!;
    private StackPanel _contentPanel = null!;

    private string _lastSignature = "";
    private bool _pageLoaded;
    private bool _operationBusy;
    private string _busyKey = "";

    public OverviewPage()
    {
        _pollTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(PollIntervalSeconds);
        _pollTimer.Tick += (_, _) =>
        {
            if (!_pageLoaded || _operationBusy) return;
            RefreshAll(force: false);
        };

        Loaded += (_, _) =>
        {
            _pageLoaded = true;
            _pollTimer.Start();
            RefreshAll(force: false);
        };
        Unloaded += (_, _) =>
        {
            _pageLoaded = false;
            _pollTimer.Stop();
        };

        // 进程内服务/代理/转发的状态变化事件（可能来自后台线程）
        FtpService.Instance.StateChanged += OnExternalStateChanged;
        FtpService.Instance.ConfigChanged += OnExternalStateChanged;
        WebDavService.Instance.StateChanged += OnExternalStateChanged;
        WebDavService.Instance.ConfigChanged += OnExternalStateChanged;
        MinioService.Instance.StateChanged += OnExternalStateChanged;
        MinioService.Instance.ConfigChanged += OnExternalStateChanged;
        LocalProxyService.Instance.Changed += OnExternalStateChanged;
        PortForwardService.Instance.Changed += OnExternalStateChanged;
        // MySQL / PostgreSQL / Redis 共用 DbCatalogService 的 CatalogChanged 事件，订阅一次即可
        MySqlService.Instance.CatalogChanged += OnExternalStateChanged;
        NginxService.Instance.CatalogChanged += OnExternalStateChanged;
        JavaService.Instance.CatalogChanged += OnExternalStateChanged;

        BuildUi();
        EnsureCatalogsLoaded();
    }

    public void RefreshNow()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            App.RunOnUi(RefreshNow);
            return;
        }
        RefreshAll(force: false);
    }

    public void RefreshLocalization()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            App.RunOnUi(RefreshLocalization);
            return;
        }
        BuildUi();
        _lastSignature = "";
        RefreshAll(force: true);
        if (IsLoaded)
        {
            _pageLoaded = true;
            _pollTimer.Start();
        }
    }

    private void EnsureCatalogsLoaded()
    {
        if (!MySqlService.Instance.HasLoaded)
            _ = MySqlService.Instance.EnsureCatalogLoadedAsync();
        if (!NginxService.Instance.HasLoaded)
            _ = NginxService.Instance.EnsureCatalogLoadedAsync();
        if (!JavaService.Instance.HasLoaded)
            _ = JavaService.Instance.EnsureCatalogLoadedAsync();
    }

    private void OnExternalStateChanged()
    {
        App.RunOnUi(() =>
        {
            if (_pageLoaded && !_operationBusy)
                RefreshAll(force: false);
        });
    }

    #region 界面构建

    private void BuildUi()
    {
        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 顶部标题 + 刷新按钮 =====
        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Spacing = 2 };
        titleStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Menu.Overview"),
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Overview.Subtitle"),
            FontSize = 12,
            Opacity = 0.65
        });
        header.Children.Add(titleStack);

        var refreshButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphRefresh, 14),
                    new TextBlock { Text = LocalizationService.Tr("Common.Refresh") }
                }
            },
            VerticalAlignment = VerticalAlignment.Center
        };
        refreshButton.Click += (_, _) =>
        {
            EnsureCatalogsLoaded();
            RefreshAll(force: true);
        };
        Grid.SetColumn(refreshButton, 1);
        header.Children.Add(refreshButton);
        _root.Children.Add(header);

        // ===== 可滚动内容区 =====
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _contentPanel = new StackPanel
        {
            Spacing = 0,
            // 给纵向滚动条预留空间，避免覆盖右侧卡片
            Margin = new Thickness(0, 0, 16, 0)
        };
        scroller.Content = _contentPanel;
        Grid.SetRow(scroller, 1);
        _root.Children.Add(scroller);

        Content = _root;
    }

    private void RefreshAll(bool force)
    {
        if (_contentPanel == null) return;

        var snapshot = CaptureSnapshot();
        var signature = BuildSignature(snapshot) + "|busy:" + (_operationBusy ? _busyKey : "");
        if (!force && signature == _lastSignature) return;

        _lastSignature = signature;
        Render(snapshot);
    }

    private void Render(OverviewSnapshot snapshot)
    {
        _contentPanel.Children.Clear();

        // 汇总卡片（插画占位）
        _contentPanel.Children.Add(BuildHeroCard(snapshot));

        // 开发环境
        _contentPanel.Children.Add(BuildSectionTitle("Overview.Section.Environment"));
        _contentPanel.Children.Add(BuildJavaCard(snapshot.Java));

        // 服务运行状态（两列卡片）
        var serviceRows = snapshot.Services.SelectMany(s => s.Rows).ToList();
        _contentPanel.Children.Add(BuildSectionHeader("Overview.Section.Services", serviceRows, StopAllServicesKey));
        var servicesGrid = new Grid
        {
            ColumnSpacing = 12,
            RowSpacing = 12,
            Margin = new Thickness(0, 0, 0, 12)
        };
        servicesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        servicesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < snapshot.Services.Count; i++)
        {
            var rowIndex = i / 2;
            if (servicesGrid.RowDefinitions.Count <= rowIndex)
                servicesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var card = BuildServiceCard(snapshot.Services[i]);
            Grid.SetRow(card, rowIndex);
            Grid.SetColumn(card, i % 2);
            servicesGrid.Children.Add(card);
        }
        _contentPanel.Children.Add(servicesGrid);

        // 其他运行情况（两列卡片）
        var otherRows = snapshot.Others.SelectMany(o => o.Rows).ToList();
        _contentPanel.Children.Add(BuildSectionHeader("Overview.Section.Others", otherRows, StopAllOthersKey));
        var othersGrid = new Grid
        {
            ColumnSpacing = 12,
            RowSpacing = 12,
            Margin = new Thickness(0, 0, 0, 12)
        };
        othersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        othersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        othersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < snapshot.Others.Count; i++)
        {
            var card = BuildOtherCard(snapshot.Others[i]);
            Grid.SetRow(card, 0);
            Grid.SetColumn(card, i % 2);
            othersGrid.Children.Add(card);
        }
        _contentPanel.Children.Add(othersGrid);
    }

    private static TextBlock BuildSectionTitle(string titleKey)
    {
        return new TextBlock
        {
            Text = LocalizationService.Tr(titleKey),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 8)
        };
    }

    /// <summary>分组标题 + 紧随标题后的“一键停止”按钮（无运行项时禁用）</summary>
    private StackPanel BuildSectionHeader(string titleKey, List<RunningRow> rows, string scopeKey)
    {
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 8)
        };
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(titleKey),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        var busyThis = _operationBusy && _busyKey == scopeKey;
        var stopAllButton = new Button
        {
            Content = LocalizationService.Tr(busyThis ? "MySql.Status.Stopping" : "Overview.Action.StopAll"),
            FontSize = 12,
            Padding = new Thickness(10, 3, 10, 3),
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = !_operationBusy && rows.Count > 0
        };
        if (Application.Current.Resources.TryGetValue("StopActionButtonStyle", out var stopStyle))
            stopAllButton.Style = stopStyle as Style;
        stopAllButton.Click += async (_, _) => await StopAllAsync(rows, scopeKey);
        header.Children.Add(stopAllButton);
        return header;
    }

    /// <summary>顶部汇总卡片：统计数据</summary>
    private Border BuildHeroCard(OverviewSnapshot snapshot)
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0, 0, 0, 12)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center };

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var logo = new Image { Width = 26, Height = 26 };
        ApplyIcon(logo, IconHelper.LogoPngResource);
        titleRow.Children.Add(logo);
        titleRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Overview.Summary.Title"),
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        left.Children.Add(titleRow);

        left.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Overview.Summary.Subtitle"),
            FontSize = 12,
            Opacity = 0.68,
            TextWrapping = TextWrapping.Wrap
        });
        grid.Children.Add(left);

        // 统计项横排放在卡片右侧
        var stats = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 24,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(16, 0, 0, 0)
        };
        stats.Children.Add(BuildStatBlock(
            $"{snapshot.RunningServiceCategories} / {snapshot.ServiceCategoryCount}",
            LocalizationService.Tr("Overview.Stat.RunningServices")));
        stats.Children.Add(BuildStatBlock(
            snapshot.RunningOtherCount.ToString(),
            LocalizationService.Tr("Overview.Stat.OtherRunning")));
        stats.Children.Add(BuildStatBlock(
            snapshot.InstalledInstances.ToString(),
            LocalizationService.Tr("Overview.Stat.InstalledInstances")));
        Grid.SetColumn(stats, 1);
        grid.Children.Add(stats);

        card.Child = grid;
        return card;
    }

    private static StackPanel BuildStatBlock(string value, string label)
    {
        var stack = new StackPanel { Spacing = 0 };
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Opacity = 0.65
        });
        return stack;
    }

    /// <summary>当前默认 Java 卡片</summary>
    private Border BuildJavaCard(JavaData java)
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0, 0, 0, 12)
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new Image { Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Center };
        ApplyIcon(icon, java.IconResource);
        grid.Children.Add(icon);

        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Overview.Java.Title"),
            FontSize = 12,
            Opacity = 0.7
        });
        info.Children.Add(new TextBlock
        {
            Text = java.Title,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(java.Path))
        {
            info.Children.Add(new TextBlock
            {
                Text = string.Format(LocalizationService.Tr("Overview.Java.PathLine"), java.Path),
                FontSize = 12,
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            });
        }
        if (!java.HasDefault)
        {
            info.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("Overview.Java.NotSetHint"),
                FontSize = 12,
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap
            });
        }
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(BuildStatusBadge(java.BadgeText, java.HasDefault ? ColorDefault : ColorStopped));
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);

        card.Child = grid;
        return card;
    }

    /// <summary>某个服务（MySQL/PG/Redis/FTP/WebDAV/Nginx）的状态卡片</summary>
    private Border BuildServiceCard(ServiceCardData service)
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };

        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(BuildCardHeader(service.Name, service.IconResource, service: service));

        if (service.Rows.Count > 0)
        {
            foreach (var row in service.Rows)
                stack.Children.Add(BuildRunningRow(row));
            if (!string.IsNullOrWhiteSpace(service.FooterText))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = service.FooterText,
                    FontSize = 11,
                    Opacity = 0.55,
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }
        else
        {
            stack.Children.Add(new TextBlock
            {
                Text = service.FooterText,
                FontSize = 12,
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap
            });
        }

        card.Child = stack;
        return card;
    }

    /// <summary>其他运行情况卡片（本地代理 / 端口转发）</summary>
    private Border BuildOtherCard(OtherCardData data)
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };

        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(BuildCardHeader(data.Title, null, other: data));

        if (data.Rows.Count > 0)
        {
            foreach (var row in data.Rows)
                stack.Children.Add(BuildRunningRow(row));
        }
        else
        {
            stack.Children.Add(new TextBlock
            {
                Text = data.EmptyText,
                FontSize = 12,
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap
            });
        }

        card.Child = stack;
        return card;
    }

    /// <summary>卡片头部：图标 + 名称 + 状态徽章</summary>
    private Grid BuildCardHeader(
        string title,
        string? iconResource,
        ServiceCardData? service = null,
        OtherCardData? other = null)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (!string.IsNullOrEmpty(iconResource))
        {
            var icon = new Image { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
            ApplyIcon(icon, iconResource);
            header.Children.Add(icon);
        }
        else if (other != null)
        {
            var glyph = UiHelpers.Icon(other.Glyph, 18);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            glyph.Width = 24;
            header.Children.Add(glyph);
        }

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(titleText, 1);
        header.Children.Add(titleText);

        var running = service?.Running ?? (other != null && other.Rows.Count > 0);
        var rows = service?.Rows ?? other?.Rows ?? new List<RunningRow>();
        var hasInstallation = service?.HasInstallation ?? true;
        var cardBusy = _operationBusy && rows.Count > 0 &&
                       (rows.Any(r => r.Key == _busyKey) ||
                        (service != null && _busyKey == StopAllServicesKey) ||
                        (other != null && _busyKey == StopAllOthersKey));

        string badgeText;
        Windows.UI.Color dotColor;
        if (cardBusy)
        {
            badgeText = LocalizationService.Tr("MySql.Status.Stopping");
            dotColor = ColorBusy;
        }
        else if (running)
        {
            badgeText = LocalizationService.Tr("MySql.Status.Running");
            dotColor = ColorRunning;
        }
        else if (!hasInstallation)
        {
            badgeText = LocalizationService.Tr("Overview.Status.NotInstalled");
            dotColor = ColorStopped;
        }
        else
        {
            badgeText = LocalizationService.Tr("MySql.Status.Stopped");
            dotColor = ColorStopped;
        }

        var badge = BuildStatusBadge(badgeText, dotColor);
        Grid.SetColumn(badge, 2);
        header.Children.Add(badge);
        return header;
    }

    /// <summary>运行中项目的一行：名称/说明 + 停止按钮</summary>
    private UIElement BuildRunningRow(RunningRow row)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = row.Title,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(row.Detail))
        {
            info.Children.Add(new TextBlock
            {
                Text = row.Detail,
                FontSize = 11,
                Opacity = 0.65,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        grid.Children.Add(info);

        var busyThis = _operationBusy && row.Key == _busyKey;
        var stopButton = new Button
        {
            Content = LocalizationService.Tr(busyThis ? "MySql.Status.Stopping" : "MySql.Stop"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4),
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = !_operationBusy
        };
        if (Application.Current.Resources.TryGetValue("StopActionButtonStyle", out var stopStyle))
            stopButton.Style = stopStyle as Style;
        stopButton.Click += async (_, _) => await StopRowAsync(row);
        Grid.SetColumn(stopButton, 1);
        grid.Children.Add(stopButton);
        return grid;
    }

    private static Border BuildStatusBadge(string text, Windows.UI.Color dotColor)
    {
        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(dotColor)
        });
        stack.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        return new Border
        {
            Background = GetBrush("SubtleFillColorSecondaryBrush") ?? new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 4, 10, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = stack
        };
    }

    private static Brush? GetBrush(string key)
    {
        return Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;
    }

    #endregion

    #region 状态快照与停止操作

    /// <summary>采集所有展示数据并生成快照（状态未变时不重建界面）</summary>
    private OverviewSnapshot CaptureSnapshot()
    {
        var snapshot = new OverviewSnapshot
        {
            Java = CaptureJava()
        };

        var services = new List<ServiceCardData>();
        var installedInstances = 0;

        // ===== MySQL =====
        var mysql = new List<InstalledMySql>();
        try { mysql = MySqlService.Instance.ScanInstalled(); } catch { /* 忽略 */ }
        installedInstances += mysql.Count;
        var mysqlRows = mysql.Where(i => i.IsRunning).Select(i => new RunningRow
        {
            Key = "mysql|" + i.InstallPath,
            Title = $"v{i.Version}",
            Detail = string.Format(LocalizationService.Tr("Overview.Service.Port"), i.Port),
            Stop = () => MySqlService.Instance.StopAsync(i.InstallPath)
        }).ToList();
        services.Add(new ServiceCardData
        {
            Name = "MySQL",
            IconResource = IconHelper.IconMySqlResource,
            HasInstallation = mysql.Count > 0,
            Running = mysqlRows.Count > 0,
            Rows = mysqlRows,
            FooterText = mysql.Count > 0
                ? string.Format(LocalizationService.Tr("Overview.Service.InstalledCount"), mysql.Count)
                : LocalizationService.Tr("Overview.Service.NotInstalledHint")
        });

        // ===== PostgreSQL =====
        var postgres = new List<InstalledPostgreSql>();
        try { postgres = PostgreSqlService.Instance.ScanInstalled(); } catch { /* 忽略 */ }
        installedInstances += postgres.Count;
        var postgresRows = postgres.Where(i => i.IsRunning).Select(i => new RunningRow
        {
            Key = "postgresql|" + i.InstallPath,
            Title = $"v{i.Version}",
            Detail = string.Format(LocalizationService.Tr("Overview.Service.Port"), i.Port),
            Stop = () => PostgreSqlService.Instance.StopAsync(i.InstallPath)
        }).ToList();
        services.Add(new ServiceCardData
        {
            Name = "PostgreSQL",
            IconResource = IconHelper.IconPostgreSqlResource,
            HasInstallation = postgres.Count > 0,
            Running = postgresRows.Count > 0,
            Rows = postgresRows,
            FooterText = postgres.Count > 0
                ? string.Format(LocalizationService.Tr("Overview.Service.InstalledCount"), postgres.Count)
                : LocalizationService.Tr("Overview.Service.NotInstalledHint")
        });

        // ===== Redis =====
        var redis = new List<InstalledRedis>();
        try { redis = RedisService.Instance.ScanInstalled(); } catch { /* 忽略 */ }
        installedInstances += redis.Count;
        var redisRows = redis.Where(i => i.IsRunning).Select(i => new RunningRow
        {
            Key = "redis|" + i.InstallPath,
            Title = $"v{i.Version}",
            Detail = string.Format(LocalizationService.Tr("Overview.Service.Port"), i.Port),
            Stop = () => RedisService.Instance.StopAsync(i.InstallPath)
        }).ToList();
        services.Add(new ServiceCardData
        {
            Name = "Redis",
            IconResource = IconHelper.IconRedisResource,
            HasInstallation = redis.Count > 0,
            Running = redisRows.Count > 0,
            Rows = redisRows,
            FooterText = redis.Count > 0
                ? string.Format(LocalizationService.Tr("Overview.Service.InstalledCount"), redis.Count)
                : LocalizationService.Tr("Overview.Service.NotInstalledHint")
        });

        // ===== FTP（进程内服务） =====
        var ftp = FtpService.Instance;
        var ftpRunning = ftp.IsRunning;
        var ftpRows = new List<RunningRow>();
        if (ftpRunning)
        {
            ftpRows.Add(new RunningRow
            {
                Key = "ftp",
                Title = $"{ftp.BindAddress}:{ftp.Port}",
                Detail = ftp.GetConnectionUrl(),
                Stop = () => ftp.StopAsync()
            });
        }
        services.Add(new ServiceCardData
        {
            Name = "FTP",
            IconResource = IconHelper.IconFtpResource,
            HasInstallation = true,
            Running = ftpRunning,
            Rows = ftpRows,
            FooterText = ftpRunning
                ? LocalizationService.Tr("Overview.Service.BuiltIn")
                : LocalizationService.Tr("Overview.Service.NotRunningHint")
        });

        // ===== WebDAV（进程内服务） =====
        var webDav = WebDavService.Instance;
        var webDavRunning = webDav.IsRunning;
        var webDavRows = new List<RunningRow>();
        if (webDavRunning)
        {
            webDavRows.Add(new RunningRow
            {
                Key = "webdav",
                Title = $"{webDav.BindAddress}:{webDav.Port}",
                Detail = webDav.GetConnectionUrl(),
                Stop = () => webDav.StopAsync()
            });
        }
        services.Add(new ServiceCardData
        {
            Name = "WebDAV",
            IconResource = IconHelper.IconWebDavResource,
            HasInstallation = true,
            Running = webDavRunning,
            Rows = webDavRows,
            FooterText = webDavRunning
                ? LocalizationService.Tr("Overview.Service.BuiltIn")
                : LocalizationService.Tr("Overview.Service.NotRunningHint")
        });

        // ===== MinIO =====
        var minio = new List<InstalledMinio>();
        try { minio = MinioService.Instance.ScanInstalled(); } catch { /* 忽略 */ }
        installedInstances += minio.Count;
        var minioService = MinioService.Instance;
        var minioRows = new List<RunningRow>();
        if (minio.Count > 0 && minioService.IsRunning)
        {
            minioRows.Add(new RunningRow
            {
                Key = "minio",
                Title = $"{minioService.BindAddress}:{minioService.ApiPort}",
                Detail = $"{minioService.GetApiUrl()} · {minioService.GetConsoleUrl()}",
                Stop = () => minioService.StopAsync()
            });
        }
        services.Add(new ServiceCardData
        {
            Name = MinioDefaults.ProtocolName,
            IconResource = IconHelper.IconMinioResource,
            HasInstallation = minio.Count > 0,
            Running = minioRows.Count > 0,
            Rows = minioRows,
            FooterText = minio.Count > 0
                ? string.Format(LocalizationService.Tr("Overview.Service.InstalledCount"), minio.Count)
                : LocalizationService.Tr("Overview.Service.NotInstalledHint")
        });

        // ===== Nginx =====
        var nginx = new List<InstalledNginx>();
        try { nginx = NginxService.Instance.ScanInstalled(); } catch { /* 忽略 */ }
        installedInstances += nginx.Count;
        var nginxRows = nginx.Where(i => i.IsRunning).Select(i => new RunningRow
        {
            Key = "nginx|" + i.InstallPath,
            Title = $"v{i.Version}",
            Detail = !string.IsNullOrWhiteSpace(i.Ports) && i.Ports != "-"
                ? string.Format(LocalizationService.Tr("Overview.Service.Port"), i.Ports)
                : "",
            Stop = () => NginxService.Instance.StopAsync(i.InstallPath)
        }).ToList();
        services.Add(new ServiceCardData
        {
            Name = "Nginx",
            IconResource = IconHelper.IconNginxSubResource,
            HasInstallation = nginx.Count > 0,
            Running = nginxRows.Count > 0,
            Rows = nginxRows,
            FooterText = nginx.Count > 0
                ? string.Format(LocalizationService.Tr("Overview.Service.InstalledCount"), nginx.Count)
                : LocalizationService.Tr("Overview.Service.NotInstalledHint")
        });

        snapshot.Services = services;
        snapshot.RunningServiceCategories = services.Count(s => s.Running);
        snapshot.ServiceCategoryCount = services.Count;
        snapshot.InstalledInstances = installedInstances;

        // ===== 网络代理 =====
        var proxyCard = new OtherCardData
        {
            Title = LocalizationService.Tr("Overview.Proxy.Title"),
            Glyph = "\uE701",
            EmptyText = LocalizationService.Tr("Overview.Proxy.None")
        };
        try
        {
            foreach (var cfg in LocalProxyService.Instance.GetConfigs())
            {
                if (!LocalProxyService.Instance.IsRunning(cfg.Id)) continue;
                var name = string.IsNullOrWhiteSpace(cfg.Name)
                    ? LocalizationService.Tr(cfg.Protocol == LocalProxyProtocol.Http
                        ? "Proxy.DefaultName.Http"
                        : "Proxy.DefaultName.Socks5")
                    : cfg.Name;
                var protocol = LocalizationService.Tr(cfg.Protocol == LocalProxyProtocol.Http
                    ? "Proxy.Protocol.Http"
                    : "Proxy.Protocol.Socks5");
                proxyCard.Rows.Add(new RunningRow
                {
                    Key = "proxy|" + cfg.Id,
                    Title = name,
                    Detail = $"{protocol} · {cfg.ListenAddress}:{cfg.ListenPort}",
                    Stop = () => LocalProxyService.Instance.StopAsync(cfg.Id)
                });
            }
        }
        catch { /* 忽略 */ }

        // ===== 端口转发 =====
        var forwardCard = new OtherCardData
        {
            Title = LocalizationService.Tr("Overview.PortForward.Title"),
            Glyph = UiHelpers.GlyphSync,
            EmptyText = LocalizationService.Tr("Overview.PortForward.None")
        };
        try
        {
            foreach (var rule in PortForwardService.Instance.GetRules())
            {
                if (!PortForwardService.Instance.IsRunning(rule.Id)) continue;
                var route = $"{rule.ListenAddress}:{rule.ListenPort} → {rule.TargetAddress}:{rule.TargetPort}";
                var protocol = LocalizationService.Tr(rule.Protocol == PortForwardProtocol.Tcp
                    ? "PortForward.Protocol.Tcp"
                    : "PortForward.Protocol.Udp");
                forwardCard.Rows.Add(new RunningRow
                {
                    Key = "portforward|" + rule.Id,
                    Title = string.IsNullOrWhiteSpace(rule.Name) ? route : rule.Name,
                    Detail = string.IsNullOrWhiteSpace(rule.Name) ? protocol : $"{protocol} · {route}",
                    Stop = () => PortForwardService.Instance.StopAsync(rule.Id)
                });
            }
        }
        catch { /* 忽略 */ }

        snapshot.Others = new List<OtherCardData> { proxyCard, forwardCard };
        snapshot.RunningOtherCount = proxyCard.Rows.Count + forwardCard.Rows.Count;
        return snapshot;
    }

    /// <summary>采集当前默认 Java 信息（系统 JAVA_HOME + release 文件）</summary>
    private JavaData CaptureJava()
    {
        var javaHome = EnvService.GetJavaHome().Trim();
        var hasValidJava = !string.IsNullOrWhiteSpace(javaHome) &&
                           Directory.Exists(javaHome) &&
                           File.Exists(Path.Combine(javaHome, "bin", "java.exe"));

        if (!hasValidJava)
        {
            return new JavaData
            {
                HasDefault = false,
                Title = LocalizationService.Tr("Overview.Java.NotSet"),
                Path = javaHome,
                BadgeText = LocalizationService.Tr("Overview.Java.BadgeUnset"),
                IconResource = IconHelper.IconJavaResource
            };
        }

        var installDir = SettingsService.Instance.Settings.JavaInstallDir;
        if (string.IsNullOrWhiteSpace(installDir)) installDir = JavaService.DefaultInstallDir;
        installDir = installDir.Trim();

        var matchedVendor = "";
        var version = "";
        foreach (var vendor in JavaVendors)
        {
            try
            {
                var found = JavaService.Instance.ScanInstalled(vendor, installDir)
                    .FirstOrDefault(i => i.IsDefault || PathsEqual(i.InstallPath, javaHome));
                if (found == null) continue;
                matchedVendor = vendor;
                version = found.JavaVersion;
                break;
            }
            catch
            {
                // 忽略单个厂商扫描失败
            }
        }

        var release = JavaService.ReadReleaseInfo(javaHome);
        if (string.IsNullOrWhiteSpace(version)) version = release.JavaVersion;
        var implementor = release.Implementor;
        if (string.IsNullOrWhiteSpace(matchedVendor))
        {
            var hint = (implementor + " " + Path.GetFileName(javaHome)).ToLowerInvariant();
            if (hint.Contains("zulu") || hint.Contains("azul")) matchedVendor = VendorAzul;
            else if (hint.Contains("oracle")) matchedVendor = VendorOracle;
            else if (hint.Contains("openjdk")) matchedVendor = VendorOpenJdk;
        }

        var displayName = matchedVendor;
        if (string.IsNullOrWhiteSpace(displayName)) displayName = implementor;
        var title = string.Join(" ", new[] { displayName, version }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileName(javaHome.TrimEnd('\\', '/'));
        if (string.IsNullOrWhiteSpace(title)) title = "Java";

        return new JavaData
        {
            HasDefault = true,
            Title = title,
            Path = javaHome,
            BadgeText = LocalizationService.Tr("Java.CurrentDefault"),
            IconResource = matchedVendor switch
            {
                VendorOpenJdk => IconHelper.IconOpenJdkResource,
                VendorOracle => IconHelper.IconOracleResource,
                VendorAzul => IconHelper.IconAzulResource,
                _ => IconHelper.IconJavaResource
            }
        };
    }

    private static string BuildSignature(OverviewSnapshot snapshot)
    {
        var sb = new StringBuilder();
        sb.Append(snapshot.Java.HasDefault).Append('|')
            .Append(snapshot.Java.Title).Append('|')
            .Append(snapshot.Java.Path).Append('|')
            .Append(snapshot.Java.BadgeText).Append('|')
            .Append(snapshot.Java.IconResource);

        foreach (var service in snapshot.Services)
        {
            sb.Append("||").Append(service.Name).Append('|')
                .Append(service.HasInstallation).Append('|')
                .Append(service.Running).Append('|')
                .Append(service.FooterText);
            foreach (var row in service.Rows)
                sb.Append('|').Append(row.Key).Append('~').Append(row.Title).Append('~').Append(row.Detail);
        }

        foreach (var other in snapshot.Others)
        {
            sb.Append("||").Append(other.Title).Append('|')
                .Append(other.EmptyText);
            foreach (var row in other.Rows)
                sb.Append('|').Append(row.Key).Append('~').Append(row.Title).Append('~').Append(row.Detail);
        }

        sb.Append("||stats:")
            .Append(snapshot.RunningServiceCategories).Append('/')
            .Append(snapshot.ServiceCategoryCount).Append('/')
            .Append(snapshot.InstalledInstances).Append('/')
            .Append(snapshot.RunningOtherCount);
        return sb.ToString();
    }

    /// <summary>在总览页直接停止某个运行中的项目</summary>
    private async Task StopRowAsync(RunningRow row)
    {
        if (_operationBusy) return;

        _operationBusy = true;
        _busyKey = row.Key;
        RefreshAll(force: true);

        string? error = null;
        try
        {
            // 数据库/Nginx 停止时内部会同步等待进程退出，放到后台线程避免卡住界面
            await Task.Run(row.Stop);
        }
        catch (PortOccupiedException ex)
        {
            error = string.Format(LocalizationService.Tr("Db.PortOccupied"), ex.Port);
        }
        catch (Exception ex)
        {
            error = NginxUiHelpers.DescribeError(ex);
        }
        finally
        {
            _operationBusy = false;
            _busyKey = "";
            RefreshAll(force: true);
        }

        if (error != null)
        {
            await ErrorDialogHelper.ShowCopyableAsync(
                XamlRoot,
                LocalizationService.Tr("Overview.StopFailedTitle"),
                string.Format(LocalizationService.Tr("Overview.StopFailed"), row.Title, error));
        }
    }

    /// <summary>一键停止当前分组内所有运行中的项目（单个失败不影响其余项）</summary>
    private async Task StopAllAsync(List<RunningRow> rows, string scopeKey)
    {
        if (_operationBusy || rows.Count == 0) return;

        _operationBusy = true;
        _busyKey = scopeKey;
        RefreshAll(force: true);

        var errors = new List<string>();
        try
        {
            foreach (var row in rows)
            {
                try
                {
                    await Task.Run(row.Stop);
                }
                catch (PortOccupiedException ex)
                {
                    errors.Add($"{row.Title}: {string.Format(LocalizationService.Tr("Db.PortOccupied"), ex.Port)}");
                }
                catch (Exception ex)
                {
                    errors.Add($"{row.Title}: {NginxUiHelpers.DescribeError(ex)}");
                }
            }
        }
        finally
        {
            _operationBusy = false;
            _busyKey = "";
            RefreshAll(force: true);
        }

        if (errors.Count > 0)
        {
            await ErrorDialogHelper.ShowCopyableAsync(
                XamlRoot,
                LocalizationService.Tr("Overview.StopFailedTitle"),
                string.Format(LocalizationService.Tr("Overview.StopAllFailed"), string.Join("\n", errors)));
        }
    }

    #endregion

    #region 图标加载

    private void ApplyIcon(Image target, string? resourceName)
    {
        if (string.IsNullOrEmpty(resourceName)) return;
        _ = ApplyIconAsync(target, resourceName);
    }

    private async Task ApplyIconAsync(Image target, string resourceName)
    {
        var bitmap = await GetBitmapAsync(resourceName);
        if (bitmap != null) target.Source = bitmap;
    }

    private async Task<BitmapImage?> GetBitmapAsync(string resourceName)
    {
        if (_bitmapCache.TryGetValue(resourceName, out var cached)) return cached;
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(resourceName);
        _bitmapCache[resourceName] = bitmap;
        return bitmap;
    }

    private static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try
        {
            return Path.GetFullPath(a)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Equals(Path.GetFullPath(b)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return a.Equals(b, StringComparison.OrdinalIgnoreCase);
        }
    }

    #endregion

    #region 数据模型

    private sealed class RunningRow
    {
        public string Key { get; init; } = "";
        public string Title { get; init; } = "";
        public string Detail { get; init; } = "";
        public Func<Task> Stop { get; init; } = () => Task.CompletedTask;
    }

    private sealed class JavaData
    {
        public bool HasDefault { get; init; }
        public string Title { get; init; } = "";
        public string Path { get; init; } = "";
        public string BadgeText { get; init; } = "";
        public string IconResource { get; init; } = "";
    }

    private sealed class ServiceCardData
    {
        public string Name { get; init; } = "";
        public string IconResource { get; init; } = "";
        public bool HasInstallation { get; init; }
        public bool Running { get; init; }
        public List<RunningRow> Rows { get; init; } = new();
        public string FooterText { get; init; } = "";
    }

    private sealed class OtherCardData
    {
        public string Title { get; init; } = "";
        public string Glyph { get; init; } = "";
        public List<RunningRow> Rows { get; init; } = new();
        public string EmptyText { get; init; } = "";
    }

    private sealed class OverviewSnapshot
    {
        public JavaData Java { get; set; } = new();
        public List<ServiceCardData> Services { get; set; } = new();
        public List<OtherCardData> Others { get; set; } = new();
        public int RunningServiceCategories { get; set; }
        public int ServiceCategoryCount { get; set; }
        public int InstalledInstances { get; set; }
        public int RunningOtherCount { get; set; }
    }

    #endregion
}
