using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 常用功能 - 代理页面：
/// - 横向 Tab：HTTP / Socks5，分别管理本地代理配置；
/// - 支持用户认证（HTTP Basic / SOCKS5 用户名密码）；
/// - 支持上级代理（监听 7777 等，将请求转发给 7890 等上游代理）；
/// - 右键菜单提供启停、编辑、复制配置/连接地址/账号密码、删除等操作。
/// </summary>
public sealed class LocalProxyPage : UserControl
{
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly Dictionary<string, ToolWindowBase> _toolWindows = new();

    private StackPanel _listPanel = null!;
    private TextBlock _emptyText = null!;
    private Button _httpTab = null!;
    private Button _socksTab = null!;
    private Button _addButton = null!;
    private TextBlock _status = null!;

    private LocalProxyProtocol _activeProtocol = LocalProxyProtocol.Http;
    private string _lastSignature = "";
    private bool _pageLoaded;
    private bool _busy;

    public LocalProxyPage()
    {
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
        LocalProxyService.Instance.Changed += OnServiceChanged;
        BuildUi();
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

    private void OnServiceChanged()
    {
        App.RunOnUi(() =>
        {
            if (_pageLoaded && !_busy && _listPanel != null) RefreshIfChanged();
        });
    }

    private void BuildUi()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12),
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Page.Proxy"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Proxy.Subtitle"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        // ===== 横向 Tab + 工具栏 =====
        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _httpTab = new Button { Content = "HTTP" };
        _httpTab.Click += (_, _) => SwitchProtocol(LocalProxyProtocol.Http);
        _socksTab = new Button { Content = "Socks5" };
        _socksTab.Click += (_, _) => SwitchProtocol(LocalProxyProtocol.Socks5);
        tabRow.Children.Add(_httpTab);
        tabRow.Children.Add(_socksTab);
        toolbar.Children.Add(tabRow);

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _addButton = new Button();
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            _addButton.Style = accent as Style;
        _addButton.Click += async (_, _) => await ShowEditDialogAsync(null);
        var refreshButton = new Button { Content = LocalizationService.Tr("Common.Refresh") };
        refreshButton.Click += (_, _) => RefreshAll();
        actionRow.Children.Add(_addButton);
        actionRow.Children.Add(refreshButton);
        Grid.SetColumn(actionRow, 1);
        toolbar.Children.Add(actionRow);
        Grid.SetRow(toolbar, 1);
        root.Children.Add(toolbar);

        // ===== 列表卡片 =====
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleRow = new Grid();
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Proxy.List.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        _status = NginxUiHelpers.Hint("");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Visibility = Visibility.Collapsed;
        Grid.SetColumn(_status, 1);
        titleRow.Children.Add(_status);
        cardGrid.Children.Add(titleRow);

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
        Grid.SetRow(card, 2);
        root.Children.Add(card);

        Content = root;
        RefreshTabButtons();
    }

    private string ComputeSignature()
    {
        var service = LocalProxyService.Instance;
        return string.Join("|", service.GetConfigs().Select(c =>
            $"{c.Id}:{c.Name}:{c.Protocol}:{c.ListenAddress}:{c.ListenPort}:{c.RequireAuth}:{c.Username}:" +
            $"{c.UpstreamEnabled}:{c.UpstreamProtocol}:{c.UpstreamHost}:{c.UpstreamPort}:{c.UpstreamUsername}:{service.IsRunning(c.Id)}"))
               + $"||{_activeProtocol}";
    }

    private void RefreshIfChanged()
    {
        if (ComputeSignature() == _lastSignature) return;
        RefreshAll();
    }

    private void SwitchProtocol(LocalProxyProtocol protocol)
    {
        if (_activeProtocol == protocol) return;
        _activeProtocol = protocol;
        RefreshAll();
    }

    private void RefreshAll()
    {
        if (_listPanel == null) return;
        _lastSignature = ComputeSignature();
        RefreshTabButtons();

        var configs = LocalProxyService.Instance.GetConfigs()
            .Where(c => c.Protocol == _activeProtocol)
            .ToList();
        _listPanel.Children.Clear();
        if (configs.Count == 0)
        {
            _emptyText.Text = LocalizationService.Tr(_activeProtocol == LocalProxyProtocol.Http
                ? "Proxy.Empty.Http"
                : "Proxy.Empty.Socks5");
            _emptyText.Visibility = Visibility.Visible;
            return;
        }
        _emptyText.Visibility = Visibility.Collapsed;
        foreach (var cfg in configs)
            _listPanel.Children.Add(BuildRow(cfg));
    }

    private void RefreshTabButtons()
    {
        if (_httpTab == null) return;
        var configs = LocalProxyService.Instance.GetConfigs();
        var httpCount = configs.Count(c => c.Protocol == LocalProxyProtocol.Http);
        var socksCount = configs.Count(c => c.Protocol == LocalProxyProtocol.Socks5);
        _httpTab.Content = string.Format(LocalizationService.Tr("Proxy.Tab.HttpWithCount"), httpCount);
        _socksTab.Content = string.Format(LocalizationService.Tr("Proxy.Tab.Socks5WithCount"), socksCount);
        _addButton.Content = LocalizationService.Tr(_activeProtocol == LocalProxyProtocol.Http
            ? "Proxy.Action.AddHttp"
            : "Proxy.Action.AddSocks5");

        if (_activeProtocol == LocalProxyProtocol.Http && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            _httpTab.Style = accent as Style;
        else
            _httpTab.Style = null;
        if (_activeProtocol == LocalProxyProtocol.Socks5 && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent2))
            _socksTab.Style = accent2 as Style;
        else
            _socksTab.Style = null;
    }

    private UIElement BuildRow(LocalProxyConfig cfg)
    {
        var running = LocalProxyService.Instance.IsRunning(cfg.Id);
        var row = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 6, 8)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var displayName = string.IsNullOrWhiteSpace(cfg.Name)
            ? LocalizationService.Tr(cfg.Protocol == LocalProxyProtocol.Http
                ? "Proxy.DefaultName.Http"
                : "Proxy.DefaultName.Socks5")
            : cfg.Name;
        titleRow.Children.Add(new TextBlock
        {
            Text = displayName,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(running ? "MySql.Status.Running" : "MySql.Status.Stopped"),
            FontSize = 12,
            Foreground = new SolidColorBrush(running
                ? Windows.UI.Color.FromArgb(255, 16, 124, 16)
                : Windows.UI.Color.FromArgb(255, 140, 140, 140)),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = $"{cfg.ListenAddress}:{cfg.ListenPort}",
            FontSize = 12,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center
        });
        info.Children.Add(titleRow);

        var detail = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap
        };
        var authText = cfg.RequireAuth
            ? string.Format(LocalizationService.Tr("Proxy.Row.AuthOn"), cfg.Username)
            : LocalizationService.Tr("Proxy.Row.AuthOff");
        if (cfg.UpstreamEnabled)
        {
            var upstreamProto = cfg.UpstreamProtocol == LocalProxyProtocol.Socks5 ? "Socks5" : "HTTP";
            var upstreamAuth = string.IsNullOrEmpty(cfg.UpstreamUsername)
                ? ""
                : " " + string.Format(LocalizationService.Tr("Proxy.Row.UpstreamAuth"), cfg.UpstreamUsername);
            detail.Text = string.Format(LocalizationService.Tr("Proxy.Row.SummaryUpstream"),
                authText, upstreamProto, cfg.UpstreamHost, cfg.UpstreamPort, upstreamAuth);
        }
        else
        {
            detail.Text = string.Format(LocalizationService.Tr("Proxy.Row.SummaryDirect"), authText);
        }
        info.Children.Add(detail);
        grid.Children.Add(info);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        var toggleButton = new Button
        {
            Content = LocalizationService.Tr(running ? "MySql.Stop" : "MySql.Start"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        if (running && Application.Current.Resources.TryGetValue("StopActionButtonStyle", out var stopStyle))
            toggleButton.Style = stopStyle as Style;
        else if (!running && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            toggleButton.Style = accent as Style;
        toggleButton.Click += async (_, _) => await ToggleAsync(cfg);
        var editButton = new Button
        {
            Content = LocalizationService.Tr("Site.Menu.Edit"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        editButton.Click += async (_, _) => await ShowEditDialogAsync(cfg);
        actions.Children.Add(toggleButton);
        actions.Children.Add(editButton);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);
        row.Child = grid;

        NginxUiHelpers.StyleListRow(row);
        var menu = BuildMenu(cfg, running);
        row.ContextFlyout = menu;
        row.DoubleTapped += async (_, _) => await ShowEditDialogAsync(cfg);
        return row;
    }

    private MenuFlyout BuildMenu(LocalProxyConfig cfg, bool running)
    {
        var menu = new MenuFlyout();
        var toggle = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr(running ? "Proxy.Menu.Stop" : "Proxy.Menu.Start")
        };
        toggle.Click += async (_, _) => await ToggleAsync(cfg);
        menu.Items.Add(toggle);

        if (running)
        {
            var restart = new MenuFlyoutItem { Text = LocalizationService.Tr("Proxy.Menu.Restart") };
            restart.Click += async (_, _) => await RestartAsync(cfg);
            menu.Items.Add(restart);
        }

        var edit = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Edit") };
        edit.Click += async (_, _) => await ShowEditDialogAsync(cfg);
        menu.Items.Add(edit);

        var duplicate = new MenuFlyoutItem { Text = LocalizationService.Tr("Proxy.Menu.Duplicate") };
        duplicate.Click += async (_, _) => await DuplicateAsync(cfg);
        menu.Items.Add(duplicate);

        var viewLog = new MenuFlyoutItem { Text = LocalizationService.Tr("Proxy.Menu.ViewLog") };
        viewLog.Click += (_, _) => ShowToolWindow($"proxylog:{cfg.Id}",
            () => new LocalProxyLogWindow(cfg.Clone()));
        menu.Items.Add(viewLog);

        menu.Items.Add(new MenuFlyoutSeparator());

        var copyUrl = new MenuFlyoutItem { Text = LocalizationService.Tr("Proxy.Menu.CopyUrl") };
        copyUrl.Click += (_, _) => CopyText(LocalProxyService.GetConnectionUrl(cfg, includeCredentials: false));
        menu.Items.Add(copyUrl);

        if (cfg.RequireAuth)
        {
            var copyAuthUrl = new MenuFlyoutItem { Text = LocalizationService.Tr("Proxy.Menu.CopyAuthUrl") };
            copyAuthUrl.Click += (_, _) => CopyText(LocalProxyService.GetConnectionUrl(cfg, includeCredentials: true));
            menu.Items.Add(copyAuthUrl);
        }

        var copyListen = new MenuFlyoutItem { Text = LocalizationService.Tr("Proxy.Menu.CopyListen") };
        copyListen.Click += (_, _) => CopyText($"{cfg.ListenAddress}:{cfg.ListenPort}");
        menu.Items.Add(copyListen);

        if (cfg.RequireAuth)
        {
            var copyUser = new MenuFlyoutItem { Text = LocalizationService.Tr("Proxy.Menu.CopyUsername") };
            copyUser.Click += (_, _) => CopyText(cfg.Username);
            var copyPass = new MenuFlyoutItem { Text = LocalizationService.Tr("Proxy.Menu.CopyPassword") };
            copyPass.Click += (_, _) => CopyText(cfg.Password);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(copyUser);
            menu.Items.Add(copyPass);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        var delete = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Delete") };
        delete.Click += async (_, _) => await DeleteAsync(cfg);
        menu.Items.Add(delete);
        return menu;
    }

    private void SetStatus(string text, bool success)
    {
        if (_status == null) return;
        _status.Text = text;
        _status.Foreground = new SolidColorBrush(success ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.OrangeRed);
        _status.Visibility = Visibility.Visible;
    }

    private async Task ToggleAsync(LocalProxyConfig cfg)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (LocalProxyService.Instance.IsRunning(cfg.Id))
                await LocalProxyService.Instance.StopAsync(cfg.Id);
            else
                await LocalProxyService.Instance.StartAsync(cfg.Id);
        }
        catch (PortOccupiedException ex)
        {
            await ShowErrorAsync(LocalizationService.Tr("FileServer.StartFailedTitle"),
                string.Format(LocalizationService.Tr("Db.PortOccupied"), ex.Port));
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
            RefreshAll();
        }
    }

    private async Task RestartAsync(LocalProxyConfig cfg)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            await LocalProxyService.Instance.StopAsync(cfg.Id);
            await LocalProxyService.Instance.StartAsync(cfg.Id);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
            RefreshAll();
        }
    }

    private async Task DuplicateAsync(LocalProxyConfig cfg)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var copy = cfg.Clone();
            copy.Id = "";
            copy.Name = string.IsNullOrWhiteSpace(cfg.Name)
                ? LocalizationService.Tr("Proxy.CopyNameSuffix")
                : cfg.Name + LocalizationService.Tr("Proxy.CopyNameSuffix");
            copy.ListenPort = Math.Min(LocalProxyDefaults.MaxPort, cfg.ListenPort + 1);
            LocalProxyService.Instance.AddConfig(copy);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
            RefreshAll();
        }
    }

    private async Task DeleteAsync(LocalProxyConfig cfg)
    {
        if (_busy) return;
        var displayName = string.IsNullOrWhiteSpace(cfg.Name)
            ? LocalizationService.Tr(cfg.Protocol == LocalProxyProtocol.Http
                ? "Proxy.DefaultName.Http"
                : "Proxy.DefaultName.Socks5")
            : cfg.Name;
        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("Proxy.DeleteTitle"),
            string.Format(LocalizationService.Tr("Proxy.DeleteConfirm"), displayName, cfg.ListenPort),
            LocalizationService.Tr("Site.Menu.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;
        _busy = true;
        try
        {
            await LocalProxyService.Instance.DeleteConfigAsync(cfg.Id);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
            RefreshAll();
        }
    }

    private async Task ShowEditDialogAsync(LocalProxyConfig? existing)
    {
        if (_busy) return;
        var protocol = existing?.Protocol ?? _activeProtocol;
        var nameBox = new TextBox
        {
            Text = existing?.Name ?? "",
            PlaceholderText = LocalizationService.Tr("Proxy.Placeholder.Name")
        };
        var ipCombo = NginxUiHelpers.CreateIpv4Combo(existing?.ListenAddress ?? LocalProxyDefaults.DefaultListenAddress);
        var portBox = new TextBox
        {
            Text = (existing?.ListenPort ??
                    (protocol == LocalProxyProtocol.Http
                        ? LocalProxyDefaults.DefaultHttpPort
                        : LocalProxyDefaults.DefaultSocks5Port)).ToString(),
            PlaceholderText = LocalizationService.Tr("Proxy.Placeholder.Port")
        };

        var authCheck = new CheckBox
        {
            Content = LocalizationService.Tr("Proxy.Field.RequireAuth"),
            IsChecked = existing?.RequireAuth ?? false
        };
        var userBox = new TextBox
        {
            Text = existing?.Username ?? "",
            PlaceholderText = LocalizationService.Tr("Proxy.Placeholder.Username")
        };
        var passBox = new TextBox
        {
            Text = existing?.Password ?? "",
            PlaceholderText = LocalizationService.Tr("Proxy.Placeholder.Password")
        };
        var authPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        authPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Proxy.Field.Username"), userBox));
        authPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Proxy.Field.Password"), passBox));
        authCheck.Checked += (_, _) => authPanel.Visibility = Visibility.Visible;
        authCheck.Unchecked += (_, _) => authPanel.Visibility = Visibility.Collapsed;
        authPanel.Visibility = authCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        var upstreamCheck = new CheckBox
        {
            Content = LocalizationService.Tr("Proxy.Field.UpstreamEnabled"),
            IsChecked = existing?.UpstreamEnabled ?? false
        };
        var upstreamProtocolCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        upstreamProtocolCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Proxy.Protocol.Http"),
            Tag = LocalProxyProtocol.Http
        });
        upstreamProtocolCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Proxy.Protocol.Socks5"),
            Tag = LocalProxyProtocol.Socks5
        });
        var upstreamProto = existing?.UpstreamProtocol ?? LocalProxyProtocol.Http;
        upstreamProtocolCombo.SelectedItem = upstreamProtocolCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => Equals(i.Tag, upstreamProto)) ?? upstreamProtocolCombo.Items.FirstOrDefault();
        var upstreamHostBox = new TextBox
        {
            Text = existing?.UpstreamHost ?? "",
            PlaceholderText = LocalizationService.Tr("Proxy.Placeholder.UpstreamHost")
        };
        var upstreamPortBox = new TextBox
        {
            Text = existing is { UpstreamEnabled: true, UpstreamPort: > 0 }
                ? existing.UpstreamPort.ToString()
                : "7890",
            PlaceholderText = LocalizationService.Tr("Proxy.Placeholder.UpstreamPort")
        };
        var upstreamUserBox = new TextBox
        {
            Text = existing?.UpstreamUsername ?? "",
            PlaceholderText = LocalizationService.Tr("Proxy.Placeholder.Optional")
        };
        var upstreamPassBox = new TextBox
        {
            Text = existing?.UpstreamPassword ?? "",
            PlaceholderText = LocalizationService.Tr("Proxy.Placeholder.Optional")
        };
        var upstreamPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        upstreamPanel.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Proxy.Hint.Upstream")));
        upstreamPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Proxy.Field.UpstreamProtocol"), upstreamProtocolCombo));
        upstreamPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Proxy.Field.UpstreamHost"), upstreamHostBox));
        upstreamPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Proxy.Field.UpstreamPort"), upstreamPortBox));
        upstreamPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Proxy.Field.UpstreamUsername"), upstreamUserBox));
        upstreamPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Proxy.Field.UpstreamPassword"), upstreamPassBox));
        upstreamCheck.Checked += (_, _) => upstreamPanel.Visibility = Visibility.Visible;
        upstreamCheck.Unchecked += (_, _) => upstreamPanel.Visibility = Visibility.Collapsed;
        upstreamPanel.Visibility = upstreamCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        var errorText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var form = new StackPanel { Spacing = 10, MinWidth = 460 };
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Proxy.Field.Name"), nameBox));
        form.Children.Add(NginxUiHelpers.Hint(string.Format(
            LocalizationService.Tr("Proxy.Field.ProtocolFixed"),
            protocol == LocalProxyProtocol.Http ? "HTTP" : "Socks5")));
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Proxy.Field.ListenAddress"), ipCombo));
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Proxy.Field.ListenPort"), portBox));
        form.Children.Add(authCheck);
        form.Children.Add(authPanel);
        form.Children.Add(upstreamCheck);
        form.Children.Add(upstreamPanel);
        form.Children.Add(errorText);

        var saved = false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = LocalizationService.Tr(existing == null ? "Proxy.Dialog.AddTitle" : "Proxy.Dialog.EditTitle"),
            Content = new ScrollViewer
            {
                Content = form,
                MaxHeight = 580,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            },
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                errorText.Visibility = Visibility.Collapsed;
                if (!int.TryParse(portBox.Text.Trim(), out var port))
                    throw new InvalidOperationException("LocalProxy.Validate.ListenPort");
                var upstreamEnabled = upstreamCheck.IsChecked == true;
                var upstreamPort = 0;
                if (upstreamEnabled && !int.TryParse(upstreamPortBox.Text.Trim(), out upstreamPort))
                    throw new InvalidOperationException("LocalProxy.Validate.UpstreamPort");

                var cfg = new LocalProxyConfig
                {
                    Id = existing?.Id ?? "",
                    Name = nameBox.Text,
                    Protocol = protocol,
                    ListenAddress = NginxUiHelpers.GetComboValue(ipCombo),
                    ListenPort = port,
                    RequireAuth = authCheck.IsChecked == true,
                    Username = userBox.Text,
                    Password = passBox.Text,
                    UpstreamEnabled = upstreamEnabled,
                    UpstreamProtocol = (upstreamProtocolCombo.SelectedItem as ComboBoxItem)?.Tag as LocalProxyProtocol?
                                       ?? LocalProxyProtocol.Http,
                    UpstreamHost = upstreamHostBox.Text,
                    UpstreamPort = upstreamPort,
                    UpstreamUsername = upstreamUserBox.Text,
                    UpstreamPassword = upstreamPassBox.Text
                };
                if (existing == null)
                    LocalProxyService.Instance.AddConfig(cfg);
                else
                    await LocalProxyService.Instance.UpdateConfigAsync(cfg);
                saved = true;
            }
            catch (PortOccupiedException ex)
            {
                args.Cancel = true;
                errorText.Text = string.Format(LocalizationService.Tr("Db.PortOccupied"), ex.Port);
                errorText.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                errorText.Text = NginxUiHelpers.DescribeError(ex);
                errorText.Visibility = Visibility.Visible;
            }
            finally
            {
                deferral.Complete();
            }
        };

        try { await dialog.ShowAsync(); } catch { return; }
        if (saved)
        {
            _activeProtocol = protocol;
            RefreshAll();
            SetStatus(LocalizationService.Tr("Proxy.Saved"), true);
        }
    }

    private static void CopyText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text ?? "");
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

    private Task ShowErrorAsync(string title, string message) =>
        ErrorDialogHelper.ShowCopyableAsync(XamlRoot, title, message);
}
