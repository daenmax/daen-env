using System.Text;
using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 文件服务器页面（FTP / WebDAV 共用）：
/// - 顶部：协议图标、名称、说明、复制结果提示；
/// - 主体：状态徽章 + 启动/停止按钮、服务器信息卡片、管理操作按钮组；
/// - 操作：常用配置、修改配置文件、用户管理、根目录管理、查看日志、复制连接信息、打开根目录。
/// </summary>
public sealed class FileServerPage : UserControl
{
    private readonly IFileServerService _service;
    private readonly Func<Action?, ToolWindowBase> _commonConfigFactory;
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly DispatcherQueueTimer _copyTimer;
    private readonly Dictionary<string, ToolWindowBase> _toolWindows = new();

    private Grid _root = null!;
    private StackPanel _detailPanel = null!;
    private TextBlock _copyStatus = null!;

    private string _lastStateSignature = "";
    private bool _pageLoaded;
    private bool _operationBusy;
    private string _busyStatusKey = "";

    public FileServerPage(IFileServerService service, Func<Action?, ToolWindowBase> commonConfigFactory)
    {
        _service = service;
        _commonConfigFactory = commonConfigFactory;

        _pollTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(2);
        _pollTimer.Tick += (_, _) =>
        {
            if (!_pageLoaded || _operationBusy) return;
            if (ComputeStateSignature() != _lastStateSignature) RefreshDetail();
        };

        _copyTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _copyTimer.Interval = TimeSpan.FromSeconds(2.5);
        _copyTimer.Tick += (_, _) =>
        {
            _copyTimer.Stop();
            if (_copyStatus != null) _copyStatus.Visibility = Visibility.Collapsed;
        };

        Loaded += (_, _) =>
        {
            _pageLoaded = true;
            _pollTimer.Start();
            RefreshDetail();
        };
        Unloaded += (_, _) =>
        {
            _pageLoaded = false;
            _pollTimer.Stop();
        };

        _service.StateChanged += OnServiceChanged;
        _service.ConfigChanged += OnServiceChanged;
        BuildUi();
    }

    private void OnServiceChanged()
    {
        App.RunOnUi(() =>
        {
            if (_pageLoaded && !_operationBusy) RefreshDetail();
        });
    }

    private void BuildUi()
    {
        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 顶部标题 =====
        var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconImage = new Image { Width = 22, Height = 22 };
        _ = LoadIconAsync(iconImage, _service.IconResource);
        header.Children.Add(iconImage);
        header.Children.Add(new TextBlock
        {
            Text = _service.ProtocolName,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(_service is FtpService
                ? "FileServer.Ftp.Subtitle"
                : "FileServer.WebDav.Subtitle"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });
        headerGrid.Children.Add(header);

        _copyStatus = new TextBlock
        {
            Text = LocalizationService.Tr("FileServer.Copied"),
            FontSize = 12,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Green),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        Grid.SetColumn(_copyStatus, 2);
        headerGrid.Children.Add(_copyStatus);

        _root.Children.Add(headerGrid);

        // ===== 主体（可滚动，避免窗口较矮时按钮被截断） =====
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _detailPanel = new StackPanel
        {
            Spacing = 12,
            // 给纵向滚动条预留空间，避免滚动条覆盖右侧的启动按钮
            Margin = new Thickness(0, 0, 16, 0)
        };
        scroller.Content = _detailPanel;
        Grid.SetRow(scroller, 1);
        _root.Children.Add(scroller);

        Content = _root;
    }

    private async Task LoadIconAsync(Image target, string resourceName)
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(resourceName);
        if (bitmap != null) target.Source = bitmap;
    }

    public void RefreshNow()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            App.RunOnUi(RefreshNow);
            return;
        }
        if (_detailPanel == null) return;
        RefreshDetail();
    }

    public void RefreshLocalization()
    {
        BuildUi();
        RefreshDetail();
        if (IsLoaded)
        {
            _pageLoaded = true;
            _pollTimer.Start();
        }
    }

    private string ComputeStateSignature()
    {
        var extra = _service is FtpService ftp
            ? $"{ftp.MaxConnections}|{ftp.IdleTimeoutSeconds}|{ftp.PasvMinPort}-{ftp.PasvMaxPort}"
            : $"{_service.AllowAnonymousReadOnly}|{( _service as WebDavService)?.PathPrefix}";
        return $"{_service.IsRunning}|{_service.Port}|{_service.BindAddress}|{_service.BindIpv6}|" +
               $"{_service.RootDirectory}|{_service.UserCount}|{_service.ActiveConnections}|{extra}";
    }

    private void RefreshDetail()
    {
        if (_detailPanel == null) return;
        _lastStateSignature = ComputeStateSignature();

        var running = _service.IsRunning;
        var statusText = _operationBusy
            ? LocalizationService.Tr(_busyStatusKey)
            : LocalizationService.Tr(running ? "MySql.Status.Running" : "MySql.Status.Stopped");
        var url = _service.GetConnectionUrl();

        _detailPanel.Children.Clear();

        // ===== 状态与启停 =====
        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var statusRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        statusRow.Children.Add(BuildStatusBadge(statusText, running, _operationBusy));
        statusRow.Children.Add(new TextBlock
        {
            Text = url,
            FontSize = 13,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            IsTextSelectionEnabled = true
        });
        topRow.Children.Add(statusRow);

        var toggleButton = new Button { MinWidth = 92, VerticalAlignment = VerticalAlignment.Center };
        if (_operationBusy)
        {
            toggleButton.Content = LocalizationService.Tr(_busyStatusKey);
            toggleButton.IsEnabled = false;
        }
        else if (running)
        {
            toggleButton.Content = LocalizationService.Tr("MySql.Stop");
            if (Application.Current.Resources.TryGetValue("StopActionButtonStyle", out var stopStyle))
                toggleButton.Style = stopStyle as Style;
        }
        else
        {
            toggleButton.Content = LocalizationService.Tr("MySql.Start");
            if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
                toggleButton.Style = accent as Style;
        }
        toggleButton.Click += async (_, _) => await ToggleRunningAsync();
        Grid.SetColumn(toggleButton, 1);
        topRow.Children.Add(toggleButton);
        _detailPanel.Children.Add(topRow);

        // ===== 服务器信息卡片 =====
        var infoCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var fieldsGrid = new Grid();
        fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 每行 1~2 个字段；单字段行横跨两列
        var bindDisplay = _service.BindIpv6
            ? string.Format(LocalizationService.Tr("FileServer.Detail.BindIpv6"), _service.BindAddress)
            : _service.BindAddress;
        var gridRows = new List<List<(string Label, string Value, bool Selectable)>>
        {
            new()
            {
                (LocalizationService.Tr("MySql.Detail.RunStatus"), statusText, false),
                (LocalizationService.Tr("Db.Detail.Bind"), bindDisplay, false)
            },
            new()
            {
                (LocalizationService.Tr("MySql.Detail.Port"), _service.Port.ToString(), false),
                (LocalizationService.Tr("FileServer.Detail.Address"), url, true)
            },
            new()
            {
                (LocalizationService.Tr("FileServer.Detail.Users"), _service.UserCount.ToString(), false),
                _service is FtpService
                    ? (LocalizationService.Tr("FileServer.Detail.ActiveConnections"),
                        _service.ActiveConnections.ToString(), false)
                    : (LocalizationService.Tr("FileServer.Detail.Anonymous"),
                        LocalizationService.Tr(_service.AllowAnonymousReadOnly ? "Common.Yes" : "Common.No"), false)
            }
        };

        if (_service is WebDavService dav)
        {
            gridRows.Add(new List<(string Label, string Value, bool Selectable)>
            {
                (LocalizationService.Tr("FileServer.Detail.PathPrefix"), dav.PathPrefix, false)
            });
        }

        gridRows.Add(new List<(string Label, string Value, bool Selectable)>
        {
            (LocalizationService.Tr("FileServer.Detail.RootDir"), _service.RootDirectory, true)
        });

        if (_service is FtpService ftp)
        {
            gridRows.Add(new List<(string Label, string Value, bool Selectable)>
            {
                (LocalizationService.Tr("Ftp.Detail.MaxConnections"), ftp.MaxConnections.ToString(), false),
                (LocalizationService.Tr("Ftp.Detail.IdleTimeout"),
                    ftp.IdleTimeoutSeconds <= 0
                        ? LocalizationService.Tr("Ftp.Detail.IdleTimeout.Unlimited")
                        : string.Format(LocalizationService.Tr("Ftp.Detail.IdleTimeout.Seconds"), ftp.IdleTimeoutSeconds),
                    false)
            });
            gridRows.Add(new List<(string Label, string Value, bool Selectable)>
            {
                (LocalizationService.Tr("Ftp.Detail.PasvRange"), $"{ftp.PasvMinPort} - {ftp.PasvMaxPort}", false)
            });
        }

        gridRows.Add(new List<(string Label, string Value, bool Selectable)>
        {
            (LocalizationService.Tr("MySql.Detail.ConfigFile"), _service.ConfigPath, true),
            (LocalizationService.Tr("Redis.Detail.LogFile"), _service.LogPath, true)
        });

        for (var r = 0; r < gridRows.Count; r++)
        {
            fieldsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var items = gridRows[r];
            for (var c = 0; c < items.Count; c++)
            {
                AddField(fieldsGrid, r, c, items[c].Label, items[c].Value, items[c].Selectable,
                    items.Count == 1 ? 2 : 1);
            }
        }
        infoCard.Child = fieldsGrid;
        _detailPanel.Children.Add(infoCard);

        // ===== 管理操作卡片 =====
        var actionsCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var actionsStack = new StackPanel { Spacing = 10 };
        actionsStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("MySql.Actions"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        var buttonGrid = new Grid();
        for (var i = 0; i < 2; i++)
            buttonGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 4; i++)
            buttonGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Button MakeActionButton(string labelKey, int row, int col, Action click, int columnSpan = 1)
        {
            var button = new Button
            {
                Content = LocalizationService.Tr(labelKey),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                FontSize = 12,
                Padding = new Thickness(6, 8, 6, 8),
                Margin = new Thickness(0, 0, 8, 8)
            };
            button.Click += (_, _) => click();
            Grid.SetRow(button, row);
            Grid.SetColumn(button, col);
            if (columnSpan > 1) Grid.SetColumnSpan(button, columnSpan);
            buttonGrid.Children.Add(button);
            return button;
        }

        MakeActionButton("MySql.Action.CommonConfig", 0, 0, () =>
            ShowToolWindow("common", () => _commonConfigFactory(RefreshNow)));
        MakeActionButton("MySql.Action.ConfigFile", 0, 1, () =>
            ShowToolWindow("config", () => new FileServerRawConfigWindow(_service, RefreshNow)));
        MakeActionButton("MySql.Action.Users", 1, 0, () =>
            ShowToolWindow("users", () => new FileServerUsersWindow(_service)));
        MakeActionButton("FileServer.Action.RootDir", 1, 1, () =>
            ShowToolWindow("root", () => new FileServerRootDirWindow(_service, RefreshNow)));
        MakeActionButton("MySql.Action.Log", 2, 0, () =>
            ShowToolWindow("log", () => new FileServerLogWindow(_service)));
        MakeActionButton("FileServer.CopyInfo", 2, 1, CopyConnectionInfo);
        MakeActionButton("FileServer.Action.OpenRoot", 3, 0, () => UiHelpers.OpenFolder(_service.RootDirectory), 2);

        actionsStack.Children.Add(buttonGrid);
        actionsCard.Child = actionsStack;
        _detailPanel.Children.Add(actionsCard);
    }

    private UIElement BuildStatusBadge(string text, bool running, bool busy)
    {
        var dotColor = busy ? ColorBusy : running ? ColorRunning : ColorStopped;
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

    private static void AddField(
        Grid grid, int row, int col, string label, string value,
        bool selectable = false, int columnSpan = 1)
    {
        var stack = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 12, 12) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.7 });
        stack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(value) ? "-" : value,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = selectable
        });
        Grid.SetRow(stack, row);
        Grid.SetColumn(stack, col);
        if (columnSpan > 1) Grid.SetColumnSpan(stack, columnSpan);
        grid.Children.Add(stack);
    }

    private static Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    private async Task ToggleRunningAsync()
    {
        if (_operationBusy) return;

        var wasRunning = _service.IsRunning;
        _operationBusy = true;
        _busyStatusKey = wasRunning ? "MySql.Status.Stopping" : "MySql.Status.Starting";
        RefreshDetail();

        string? error = null;
        try
        {
            if (wasRunning) await Task.Run(() => _service.StopAsync());
            else await Task.Run(() => _service.StartAsync());
        }
        catch (PortOccupiedException ex)
        {
            error = string.Format(LocalizationService.Tr("Db.PortOccupied"), ex.Port);
        }
        catch (Exception ex)
        {
            error = string.Format(
                LocalizationService.Tr(wasRunning ? "FileServer.StopFailed" : "FileServer.StartFailed"),
                _service.ProtocolName, ex.Message);
        }
        finally
        {
            _operationBusy = false;
            _busyStatusKey = "";
            RefreshDetail();
        }

        if (error != null)
        {
            var titleKey = wasRunning ? "FileServer.StopFailedTitle" : "FileServer.StartFailedTitle";
            await ErrorDialogHelper.ShowCopyableAsync(XamlRoot, LocalizationService.Tr(titleKey), error);
        }
    }

    private void CopyConnectionInfo()
    {
        var rawHost = _service.GetConnectionHost();
        var urlHost = rawHost.Contains(':') && !rawHost.StartsWith('[') ? $"[{rawHost}]" : rawHost;
        // 示例统一使用占位文案，不输出真实账号密码
        var exampleAuth = LocalizationService.Tr("FileServer.Copy.ExampleAuth");

        string plainExample;
        string authExample;
        if (_service is WebDavService davService)
        {
            var examplePath = $"{davService.PathWithTrailingSlash}{LocalizationService.Tr("FileServer.Copy.ExampleFileName")}";
            plainExample = $"http://{urlHost}:{_service.Port}{examplePath}";
            authExample = $"http://{exampleAuth}@{urlHost}:{_service.Port}{examplePath}";
        }
        else
        {
            plainExample = $"ftp://{urlHost}:{_service.Port}/";
            authExample = $"ftp://{exampleAuth}@{urlHost}:{_service.Port}/";
        }

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(LocalizationService.Tr("FileServer.Copy.Protocol"), _service.ProtocolName));
        sb.AppendLine(string.Format(LocalizationService.Tr("FileServer.Copy.Url"), _service.GetConnectionUrl()));
        sb.AppendLine(string.Format(LocalizationService.Tr("FileServer.Copy.Host"), rawHost));
        sb.AppendLine(string.Format(LocalizationService.Tr("FileServer.Copy.Port"), _service.Port));
        sb.Append(string.Format(LocalizationService.Tr("FileServer.Copy.Example"), $"{plainExample}、{authExample}"));

        try
        {
            var package = new DataPackage();
            package.SetText(sb.ToString());
            Clipboard.SetContent(package);
        }
        catch
        {
            // 复制失败忽略
        }

        _copyStatus.Visibility = Visibility.Visible;
        _copyTimer.Stop();
        _copyTimer.Start();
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
        catch
        {
            // 忽略
        }
    }

    private static readonly Windows.UI.Color ColorRunning = Windows.UI.Color.FromArgb(255, 16, 124, 16);
    private static readonly Windows.UI.Color ColorStopped = Windows.UI.Color.FromArgb(255, 140, 140, 140);
    private static readonly Windows.UI.Color ColorBusy = Windows.UI.Color.FromArgb(255, 202, 120, 0);
}
