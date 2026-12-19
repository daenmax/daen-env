using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 建站页面（Web 服务器分类下）：
/// - 顶部：选择某个已安装的 Nginx 实例（各实例站点数据彼此隔离）；
/// - 所有写操作 / 查看配置 / Location 操作前都会检查该 Nginx 是否已启动；
/// - 横向 Tab：反向代理 / 静态网站；
/// - 每个站点使用独立的 conf 文件，修改后自动 nginx -t 校验并重载，失败回滚；
/// - 列表支持双击编辑与右键菜单（编辑、启停、查看配置文件、复制、删除；
///   静态网站额外提供 Location 管理）。
/// </summary>
public sealed class SitePage : UserControl
{
    private readonly Action _openNginxPage;
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly Dictionary<string, ToolWindowBase> _toolWindows = new();

    private Grid _root = null!;
    private ComboBox _instanceCombo = null!;
    private StackPanel _bannerHost = null!;
    private Button _tabProxyButton = null!;
    private Button _tabStaticButton = null!;
    private Button _addButton = null!;
    private Button _reloadButton = null!;
    private TextBlock _listTitle = null!;
    private StackPanel _listPanel = null!;
    private TextBlock _emptyText = null!;

    private readonly List<string> _instancePaths = new();
    private string? _selectedPath;
    private NginxSiteKind _activeKind = NginxSiteKind.ReverseProxy;
    private string _lastSignature = "";
    private bool _updatingInstanceCombo;
    private bool _pageLoaded;
    private bool _busy;

    public SitePage(Action openNginxPage)
    {
        _openNginxPage = openNginxPage;
        _pollTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(2);
        _pollTimer.Tick += (_, _) =>
        {
            if (!_pageLoaded || _busy) return;
            RefreshIfChanged();
        };

        Loaded += (_, _) =>
        {
            _pageLoaded = true;
            _pollTimer.Start();
            RefreshAll();
        };
        Unloaded += (_, _) =>
        {
            _pageLoaded = false;
            _pollTimer.Stop();
        };

        NginxService.Instance.CatalogChanged += OnServiceChanged;
        NginxService.Instance.StateChanged += OnServiceChanged;
        BuildUi();

        if (!NginxService.Instance.HasLoaded)
            _ = NginxService.Instance.EnsureCatalogLoadedAsync();
    }

    private void BuildUi()
    {
        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 顶部标题 + Nginx 实例选择 =====
        var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconImage = new Image { Width = 22, Height = 22 };
        _ = LoadIconAsync(iconImage, IconHelper.IconSiteResource);
        header.Children.Add(iconImage);
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Page.Site"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Site.Subtitle"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });
        headerGrid.Children.Add(header);

        var instanceRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        instanceRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Site.InstanceLabel"),
            FontSize = 12,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center
        });
        _instanceCombo = new ComboBox
        {
            MinWidth = 240,
            VerticalAlignment = VerticalAlignment.Center
        };
        _instanceCombo.SelectionChanged += OnInstanceSelectionChanged;
        instanceRow.Children.Add(_instanceCombo);
        Grid.SetColumn(instanceRow, 1);
        headerGrid.Children.Add(instanceRow);
        _root.Children.Add(headerGrid);

        // ===== 状态 / 启动提示区 =====
        _bannerHost = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        Grid.SetRow(_bannerHost, 1);
        _root.Children.Add(_bannerHost);

        // ===== 横向 Tab + 工具栏 =====
        var toolbarGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tabRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        _tabProxyButton = new Button { Content = LocalizationService.Tr("Site.Tab.ReverseProxy") };
        _tabProxyButton.Click += (_, _) => SwitchTab(NginxSiteKind.ReverseProxy);
        _tabStaticButton = new Button { Content = LocalizationService.Tr("Site.Tab.StaticWebsite") };
        _tabStaticButton.Click += (_, _) => SwitchTab(NginxSiteKind.StaticWebsite);
        tabRow.Children.Add(_tabProxyButton);
        tabRow.Children.Add(_tabStaticButton);
        toolbarGrid.Children.Add(tabRow);

        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        _addButton = new Button();
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            _addButton.Style = accent as Style;
        _addButton.Click += async (_, _) => await AddSiteAsync();
        actionRow.Children.Add(_addButton);

        _reloadButton = new Button { Content = LocalizationService.Tr("Nginx.Action.Reload") };
        _reloadButton.Click += async (_, _) => await ReloadNginxAsync();
        actionRow.Children.Add(_reloadButton);

        var refreshButton = new Button { Content = LocalizationService.Tr("Common.Refresh") };
        refreshButton.Click += (_, _) => RefreshAll();
        actionRow.Children.Add(refreshButton);

        Grid.SetColumn(actionRow, 1);
        toolbarGrid.Children.Add(actionRow);
        Grid.SetRow(toolbarGrid, 2);
        _root.Children.Add(toolbarGrid);

        // ===== 站点列表卡片 =====
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _listTitle = new TextBlock
        {
            Text = LocalizationService.Tr("Site.List.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
        cardGrid.Children.Add(_listTitle);

        _emptyText = new TextBlock
        {
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 36, 0, 36),
            Visibility = Visibility.Collapsed
        };
        _listPanel = new StackPanel { Spacing = 4 };
        var listContent = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        listContent.Children.Add(_emptyText);
        listContent.Children.Add(_listPanel);
        var scroller = new ScrollViewer
        {
            Content = listContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 8, 0, 0)
        };
        Grid.SetRow(scroller, 1);
        cardGrid.Children.Add(scroller);
        card.Child = cardGrid;
        Grid.SetRow(card, 3);
        _root.Children.Add(card);

        Content = _root;
        RefreshTabButtons();
    }

    private async Task LoadIconAsync(Image target, string resourceName)
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(resourceName);
        if (bitmap != null) target.Source = bitmap;
    }

    private void OnServiceChanged()
    {
        App.RunOnUi(() =>
        {
            if (_pageLoaded && !_busy && _listPanel != null) RefreshIfChanged();
        });
    }

    public void RefreshNow()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            App.RunOnUi(RefreshNow);
            return;
        }
        RefreshAll();
    }

    public void RefreshLocalization()
    {
        BuildUi();
        RefreshAll();
        if (IsLoaded)
        {
            _pageLoaded = true;
            _pollTimer.Start();
        }
    }

    private string ComputeSignature(List<InstalledNginx> installed)
    {
        return string.Join("|", installed.Select(i =>
                   $"{i.Version}:{i.InstallPath}:{i.IsRunning}:{i.SiteCount}:{i.EnabledSiteCount}:" +
                   $"{i.ConfigPath}:{i.LogPath}"))
               + $"||{_selectedPath}|{_activeKind}";
    }

    private void RefreshIfChanged()
    {
        var installed = NginxService.Instance.ScanInstalled();
        var signature = ComputeSignature(installed);
        if (signature == _lastSignature) return;
        _lastSignature = signature;
        RefreshAll();
    }

    private void RefreshAll()
    {
        if (_listPanel == null) return;

        var installed = NginxService.Instance.ScanInstalled();
        _lastSignature = ComputeSignature(installed);

        // 选择默认实例：优先运行中的实例
        if (_selectedPath != null && !installed.Any(i => PathsEqual(i.InstallPath, _selectedPath)))
            _selectedPath = null;
        if (_selectedPath == null && installed.Count > 0)
        {
            var running = installed.FirstOrDefault(i => i.IsRunning);
            _selectedPath = (running ?? installed[0]).InstallPath;
        }

        UpdateInstanceCombo(installed);
        RefreshBanner(installed);
        RefreshTabButtons();
        RefreshSites(installed);
    }

    private void UpdateInstanceCombo(List<InstalledNginx> installed)
    {
        _updatingInstanceCombo = true;
        try
        {
            _instanceCombo.Items.Clear();
            _instancePaths.Clear();
            _instanceCombo.IsEnabled = installed.Count > 0;

            if (installed.Count == 0)
            {
                _instanceCombo.Items.Add(new ComboBoxItem
                {
                    Content = LocalizationService.Tr("Nginx.NotInstalled"),
                    IsEnabled = false
                });
                _instanceCombo.SelectedIndex = 0;
                return;
            }

            ComboBoxItem? selected = null;
            foreach (var inst in installed)
            {
                var status = LocalizationService.Tr(inst.IsRunning
                    ? "MySql.Status.Running"
                    : "MySql.Status.Stopped");
                var item = new ComboBoxItem
                {
                    Content = string.Format(LocalizationService.Tr("Site.InstanceItem"), inst.Version, status),
                    Tag = inst.InstallPath
                };
                _instanceCombo.Items.Add(item);
                _instancePaths.Add(inst.InstallPath);
                if (selected == null && PathsEqual(inst.InstallPath, _selectedPath))
                    selected = item;
            }
            _instanceCombo.SelectedItem = selected ?? _instanceCombo.Items.FirstOrDefault();
        }
        finally
        {
            _updatingInstanceCombo = false;
        }
    }

    private void OnInstanceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingInstanceCombo) return;
        if (_instanceCombo.SelectedItem is ComboBoxItem item && item.Tag is string path)
        {
            _selectedPath = path;
            _lastSignature = "";
            RefreshAll();
        }
    }

    private void RefreshBanner(List<InstalledNginx> installed)
    {
        _bannerHost.Children.Clear();
        if (installed.Count == 0)
        {
            _bannerHost.Children.Add(BuildBannerCard(
                LocalizationService.Tr("Site.NoNginx"),
                false,
                ("Site.GoNginx", () => _openNginxPage())));
            return;
        }

        var selected = installed.FirstOrDefault(i => PathsEqual(i.InstallPath, _selectedPath));
        if (selected == null) return;

        if (!selected.IsRunning)
        {
            _bannerHost.Children.Add(BuildBannerCard(
                string.Format(LocalizationService.Tr("Site.NginxNotRunning"), selected.Version),
                true,
                ("Site.StartNginx", () => _ = StartSelectedNginxAsync()),
                ("Site.GoNginx", () => _openNginxPage())));
            return;
        }

        _bannerHost.Children.Add(BuildBannerCard(
            string.Format(LocalizationService.Tr("Site.NginxRunning"), selected.Version, selected.InstallPath),
            false));
    }

    private UIElement BuildBannerCard(
        string message, bool warning, params (string LabelKey, Action Click)[] actions)
    {
        var card = new Border
        {
            Background = new SolidColorBrush(warning
                ? Windows.UI.Color.FromArgb(40, 202, 120, 0)
                : Windows.UI.Color.FromArgb(30, 16, 124, 16)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 12, 8)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new TextBlock
        {
            Text = message,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        grid.Children.Add(text);

        if (actions.Length > 0)
        {
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            foreach (var (labelKey, click) in actions)
            {
                var button = new Button
                {
                    Content = LocalizationService.Tr(labelKey),
                    FontSize = 12,
                    Padding = new Thickness(10, 4, 10, 4)
                };
                button.Click += (_, _) => click();
                buttons.Children.Add(button);
            }
            Grid.SetColumn(buttons, 1);
            grid.Children.Add(buttons);
        }

        card.Child = grid;
        return card;
    }

    private void SwitchTab(NginxSiteKind kind)
    {
        if (_activeKind == kind) return;
        _activeKind = kind;
        RefreshTabButtons();
        RefreshSites(NginxService.Instance.ScanInstalled());
    }

    private void RefreshTabButtons()
    {
        if (_tabProxyButton == null) return;

        var sites = GetSelectedSites();
        var proxyCount = sites.Count(s => s.Kind == NginxSiteKind.ReverseProxy);
        var staticCount = sites.Count(s => s.Kind == NginxSiteKind.StaticWebsite);

        _tabProxyButton.Content = string.Format(
            LocalizationService.Tr("Site.Tab.ReverseProxyWithCount"), proxyCount);
        _tabStaticButton.Content = string.Format(
            LocalizationService.Tr("Site.Tab.StaticWebsiteWithCount"), staticCount);
        _addButton.Content = LocalizationService.Tr(_activeKind == NginxSiteKind.ReverseProxy
            ? "Site.Action.AddProxy"
            : "Site.Action.AddStatic");

        StyleButtonActive(_tabProxyButton, _activeKind == NginxSiteKind.ReverseProxy);
        StyleButtonActive(_tabStaticButton, _activeKind == NginxSiteKind.StaticWebsite);
    }

    private static void StyleButtonActive(Button button, bool active)
    {
        if (active && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            button.Style = accent as Style;
        else
            button.Style = null;
    }

    private List<NginxSite> GetSelectedSites()
    {
        if (string.IsNullOrEmpty(_selectedPath)) return new List<NginxSite>();
        return NginxService.Instance.GetSites(_selectedPath);
    }

    private void RefreshSites(List<InstalledNginx> installed)
    {
        if (_listPanel == null) return;

        _listPanel.Children.Clear();
        var selected = installed.FirstOrDefault(i => PathsEqual(i.InstallPath, _selectedPath));
        var sites = GetSelectedSites().Where(s => s.Kind == _activeKind).ToList();

        _listTitle.Text = LocalizationService.Tr(_activeKind == NginxSiteKind.ReverseProxy
            ? "Site.List.ProxyTitle"
            : "Site.List.StaticTitle");

        if (installed.Count == 0)
        {
            _emptyText.Text = LocalizationService.Tr("Site.NoNginx");
            _emptyText.Visibility = Visibility.Visible;
            return;
        }
        if (sites.Count == 0)
        {
            _emptyText.Text = LocalizationService.Tr(_activeKind == NginxSiteKind.ReverseProxy
                ? "Site.Empty.Proxy"
                : "Site.Empty.Static");
            _emptyText.Visibility = Visibility.Visible;
            return;
        }

        _emptyText.Visibility = Visibility.Collapsed;
        foreach (var site in sites)
            _listPanel.Children.Add(BuildSiteRow(site, selected));
    }

    private UIElement BuildSiteRow(NginxSite site, InstalledNginx? instance)
    {
        var enabled = site.State == NginxSiteState.Enabled;
        var transparent = new SolidColorBrush(Colors.Transparent);
        var row = new Border
        {
            Background = transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8)
        };

        var stack = new StackPanel { Spacing = 4 };

        // 第一行：入口 + 状态 + 类型/端口 + 备注
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(new TextBlock
        {
            Text = site.DisplayHost,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = enabled ? 1.0 : 0.55
        });
        top.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(enabled ? "Site.State.Enabled" : "Site.State.Disabled"),
            FontSize = 12,
            Foreground = new SolidColorBrush(enabled
                ? Windows.UI.Color.FromArgb(255, 16, 124, 16)
                : Windows.UI.Color.FromArgb(255, 140, 140, 140)),
            VerticalAlignment = VerticalAlignment.Center
        });
        top.Children.Add(new TextBlock
        {
            Text = string.Format(LocalizationService.Tr("Site.PortBadge"), site.Port),
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (site.Ipv6)
        {
            top.Children.Add(new TextBlock
            {
                Text = "IPv6",
                FontSize = 12,
                Opacity = 0.7,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        if (!string.IsNullOrWhiteSpace(site.Remarks))
        {
            top.Children.Add(new TextBlock
            {
                Text = site.Remarks,
                FontSize = 12,
                Opacity = 0.6,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        stack.Children.Add(top);

        // 第二行：关键配置摘要
        if (site.Kind == NginxSiteKind.ReverseProxy)
        {
            var typeText = LocalizationService.Tr(site.ProxyType == NginxProxyType.WebSocket
                ? "Site.ProxyType.WebSocket"
                : "Site.ProxyType.Http");
            stack.Children.Add(new TextBlock
            {
                Text = string.Format(LocalizationService.Tr("Site.Row.ProxySummary"),
                    site.MatchPath, site.ForwardUrl, typeText, site.TimeoutSeconds),
                FontSize = 12,
                Opacity = enabled ? 0.78 : 0.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = false
            });
        }
        else
        {
            stack.Children.Add(new TextBlock
            {
                Text = string.Format(LocalizationService.Tr("Site.Row.StaticSummary"),
                    site.MatchPath, site.RootDirectory, site.IndexFiles,
                    site.Locations.Count, site.TimeoutSeconds),
                FontSize = 12,
                Opacity = enabled ? 0.78 : 0.5,
                TextWrapping = TextWrapping.Wrap
            });
        }

        row.Child = stack;

        // 左键选择
        row.Tapped += (_, _) => HighlightRow(row);
        // 双击编辑（同样需要检查 Nginx 运行）
        row.DoubleTapped += async (_, _) => await EditSiteAsync(site);

        var menu = BuildSiteMenu(site);
        menu.Opening += (_, _) => HighlightRow(row);
        row.ContextFlyout = menu;
        return row;
    }

    private void HighlightRow(Border row)
    {
        // 简单选中反馈：刷新列表时保持无选中状态即可；这里仅切换背景
        foreach (var child in _listPanel.Children)
        {
            if (child is Border border)
                border.Background = new SolidColorBrush(Colors.Transparent);
        }
        if (GetBrush("SubtleFillColorSecondaryBrush") is { } brush)
            row.Background = brush;
    }

    private MenuFlyout BuildSiteMenu(NginxSite site)
    {
        var menu = new MenuFlyout();

        var edit = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Edit") };
        edit.Click += async (_, _) => await EditSiteAsync(site);
        menu.Items.Add(edit);

        if (site.Kind == NginxSiteKind.StaticWebsite)
        {
            var locations = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Locations") };
            locations.Click += async (_, _) => await OpenLocationsAsync(site);
            menu.Items.Add(locations);
        }

        var viewConfig = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.ViewConfig") };
        viewConfig.Click += async (_, _) => await ViewSiteConfigAsync(site);
        menu.Items.Add(viewConfig);

        menu.Items.Add(new MenuFlyoutSeparator());

        var toggle = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr(site.State == NginxSiteState.Enabled
                ? "Site.Menu.Disable"
                : "Site.Menu.Enable")
        };
        toggle.Click += async (_, _) => await ToggleSiteAsync(site);
        menu.Items.Add(toggle);

        var duplicate = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Duplicate") };
        duplicate.Click += async (_, _) => await DuplicateSiteAsync(site);
        menu.Items.Add(duplicate);

        var copyUrl = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.CopyAccessUrl") };
        copyUrl.Click += (_, _) => CopyText(BuildAccessUrl(site));
        menu.Items.Add(copyUrl);

        var openConfigDir = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.OpenConfigDir") };
        openConfigDir.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(_selectedPath)) return;
            UiHelpers.OpenFolder(NginxService.Instance.GetSiteConfigPath(_selectedPath, site.Id));
        };
        menu.Items.Add(openConfigDir);

        if (site.Kind == NginxSiteKind.ReverseProxy)
        {
            var copyForward = new MenuFlyoutItem
            {
                Text = LocalizationService.Tr("Site.Menu.CopyForwardUrl"),
                IsEnabled = !string.IsNullOrWhiteSpace(site.ForwardUrl)
            };
            copyForward.Click += (_, _) => CopyText(site.ForwardUrl);
            menu.Items.Add(copyForward);
        }
        else
        {
            var copyRoot = new MenuFlyoutItem
            {
                Text = LocalizationService.Tr("Site.Menu.CopyRootDir"),
                IsEnabled = !string.IsNullOrWhiteSpace(site.RootDirectory)
            };
            copyRoot.Click += (_, _) => CopyText(site.RootDirectory);
            menu.Items.Add(copyRoot);
        }

        menu.Items.Add(new MenuFlyoutSeparator());

        var reload = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.ReloadNginx") };
        reload.Click += async (_, _) => await ReloadNginxAsync();
        menu.Items.Add(reload);

        var delete = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Delete") };
        delete.Click += async (_, _) => await DeleteSiteAsync(site);
        menu.Items.Add(delete);

        return menu;
    }

    /// <summary>根据站点入口与端口构造可访问 URL（用于右键复制）</summary>
    private static string BuildAccessUrl(NginxSite site)
    {
        var host = site.BindMode == NginxSiteBindMode.Domain
            ? NginxModelHelpers.SplitDomains(site.Domains).FirstOrDefault() ?? "localhost"
            : (site.BindIp == NginxDefaults.DefaultBindAll ? NginxDefaults.DefaultBindIp : site.BindIp);
        if (host.Contains(':') && !host.StartsWith('[')) host = $"[{host}]";
        var path = site.MatchPath.StartsWith('/') ? site.MatchPath : "/" + site.MatchPath;
        return $"http://{host}:{site.Port}{path}";
    }

    /// <summary>
    /// 检查当前 Nginx 是否运行；未运行时弹窗询问是否启动。
    /// 返回 true 表示已运行（或用户同意并成功启动），可以继续后续操作。
    /// </summary>
    private async Task<bool> EnsureRunningAsync()
    {
        if (string.IsNullOrEmpty(_selectedPath))
        {
            await AdminService.ShowMessageAsync(XamlRoot,
                LocalizationService.Tr("Nginx.NotRunning.Title"),
                LocalizationService.Tr("Site.NoNginx"));
            return false;
        }

        if (NginxService.Instance.IsRunning(_selectedPath)) return true;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = LocalizationService.Tr("Nginx.NotRunning.Title"),
            Content = new TextBlock
            {
                Text = LocalizationService.Tr("Site.NginxNotRunning.Tip"),
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = LocalizationService.Tr("Site.StartNginx"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return false;

        return await StartSelectedNginxAsync();
    }

    private async Task<bool> StartSelectedNginxAsync()
    {
        if (string.IsNullOrEmpty(_selectedPath)) return false;
        try
        {
            _busy = true;
            await Task.Run(() => NginxService.Instance.StartAsync(_selectedPath));
            return NginxService.Instance.IsRunning(_selectedPath);
        }
        catch (Exception ex)
        {
            await NginxUiHelpers.ShowErrorAsync(XamlRoot,
                LocalizationService.Tr("FileServer.StartFailedTitle"), NginxUiHelpers.DescribeError(ex));
            return false;
        }
        finally
        {
            _busy = false;
            _lastSignature = "";
            RefreshAll();
        }
    }

    private async Task AddSiteAsync()
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;
        if (string.IsNullOrEmpty(_selectedPath)) return;

        var owner = App.Instance.MainWindow;
        var dialog = new SiteEditDialog(owner, XamlRoot, _selectedPath, _activeKind, null);
        await dialog.ShowAsync();
        if (!dialog.Saved) return;

        await AfterSiteSavedAsync(dialog.HostsWarning, null);
    }

    private async Task EditSiteAsync(NginxSite site)
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;
        if (string.IsNullOrEmpty(_selectedPath)) return;

        var fresh = NginxService.Instance.GetSite(_selectedPath, site.Id) ?? site.Clone();
        var owner = App.Instance.MainWindow;
        var dialog = new SiteEditDialog(owner, XamlRoot, _selectedPath, fresh.Kind, fresh);
        await dialog.ShowAsync();
        if (!dialog.Saved) return;

        await AfterSiteSavedAsync(dialog.HostsWarning, null);
    }

    private async Task AfterSiteSavedAsync(string? hostsWarning, string? successKey)
    {
        _lastSignature = "";
        RefreshAll();
        if (!string.IsNullOrWhiteSpace(hostsWarning))
        {
            await AdminService.ShowMessageAsync(XamlRoot,
                LocalizationService.Tr("Nginx.Hosts.WarningTitle"),
                string.Format(LocalizationService.Tr("Nginx.Hosts.WarningMessage"), hostsWarning));
        }
        else if (!string.IsNullOrWhiteSpace(successKey))
        {
            await AdminService.ShowMessageAsync(XamlRoot,
                LocalizationService.Tr("Common.OK"), LocalizationService.Tr(successKey));
        }
    }

    private async Task ToggleSiteAsync(NginxSite site)
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;
        if (string.IsNullOrEmpty(_selectedPath)) return;

        var targetState = site.State == NginxSiteState.Enabled
            ? NginxSiteState.Disabled
            : NginxSiteState.Enabled;
        try
        {
            _busy = true;
            var warning = await NginxService.Instance.SetSiteStateAsync(_selectedPath, site.Id, targetState);
            await AfterSiteSavedAsync(warning, null);
        }
        catch (Exception ex)
        {
            await NginxUiHelpers.ShowErrorAsync(XamlRoot,
                LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task DuplicateSiteAsync(NginxSite site)
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;
        if (string.IsNullOrEmpty(_selectedPath)) return;

        try
        {
            _busy = true;
            var (_, warning) = await NginxService.Instance.DuplicateSiteAsync(_selectedPath, site.Id);
            await AfterSiteSavedAsync(warning, null);
        }
        catch (Exception ex)
        {
            await NginxUiHelpers.ShowErrorAsync(XamlRoot,
                LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task DeleteSiteAsync(NginxSite site)
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;
        if (string.IsNullOrEmpty(_selectedPath)) return;

        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("Site.Delete.Title"),
            string.Format(LocalizationService.Tr("Site.Delete.Confirm"), site.DisplayHost),
            LocalizationService.Tr("Site.Menu.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        try
        {
            _busy = true;
            var warning = await NginxService.Instance.DeleteSiteAsync(_selectedPath, site.Id);
            await AfterSiteSavedAsync(warning, null);
        }
        catch (Exception ex)
        {
            await NginxUiHelpers.ShowErrorAsync(XamlRoot,
                LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ViewSiteConfigAsync(NginxSite site)
    {
        if (!await EnsureRunningAsync()) return;
        if (string.IsNullOrEmpty(_selectedPath)) return;

        try
        {
            var text = NginxService.Instance.GetSiteConfigText(_selectedPath, site.Id);
            var path = NginxService.Instance.GetSiteConfigPath(_selectedPath, site.Id);
            var title = string.Format(LocalizationService.Tr("Site.ConfigView.Title"), site.DisplayHost);
            ShowToolWindow($"siteconf:{_selectedPath}:{site.Id}",
                () => new NginxConfigViewerWindow(title, IconHelper.IconSiteResource, path, text));
        }
        catch (Exception ex)
        {
            await NginxUiHelpers.ShowErrorAsync(XamlRoot,
                LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
    }

    private async Task OpenLocationsAsync(NginxSite site)
    {
        if (!await EnsureRunningAsync()) return;
        if (string.IsNullOrEmpty(_selectedPath)) return;

        var installPath = _selectedPath;
        ShowToolWindow($"siteloc:{installPath}:{site.Id}",
            () => new SiteLocationWindow(installPath, site.Id, () =>
            {
                _lastSignature = "";
                App.RunOnUi(RefreshAll);
            }));
    }

    private async Task ReloadNginxAsync()
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;
        if (string.IsNullOrEmpty(_selectedPath)) return;

        try
        {
            _busy = true;
            await NginxService.Instance.ReloadAsync(_selectedPath);
            await AdminService.ShowMessageAsync(XamlRoot,
                LocalizationService.Tr("Nginx.Reload.SuccessTitle"),
                LocalizationService.Tr("Nginx.Reload.SuccessMessage"));
        }
        catch (Exception ex)
        {
            await NginxUiHelpers.ShowErrorAsync(XamlRoot,
                LocalizationService.Tr("Nginx.Reload.FailedTitle"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
            _lastSignature = "";
            RefreshAll();
        }
    }

    private static void CopyText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch { /* 忽略 */ }
    }

    private void ShowToolWindow(string key, Func<ToolWindowBase> factory)
    {
        if (_toolWindows.TryGetValue(key, out var existing))
        {
            try { existing.ActivateAndBringToFront(); return; }
            catch { _toolWindows.Remove(key); }
        }
        try
        {
            var window = factory();
            _toolWindows[key] = window;
            window.Closed += (_, _) =>
            {
                if (_toolWindows.TryGetValue(key, out var current) && ReferenceEquals(current, window))
                    _toolWindows.Remove(key);
            };
            window.ActivateAndBringToFront();
        }
        catch { /* 忽略 */ }
    }

    private static Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    private static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try
        {
            return System.IO.Path.GetFullPath(a)
                .TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
                .Equals(System.IO.Path.GetFullPath(b)
                    .TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return a.Equals(b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
