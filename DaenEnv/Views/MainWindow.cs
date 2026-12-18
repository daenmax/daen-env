using System.Runtime.InteropServices;
using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DaenEnv.Views;

/// <summary>
/// 主窗口：
/// - 自定义标题栏：左上角设置、下载、深浅色切换三个按钮；
/// - 左侧可展开菜单（支持多个分组同时展开，默认全部展开）；
/// - 右侧内容区：Java 页面或其余功能的“开发中”占位页；
/// - 关闭按钮询问：隐藏到托盘 / 完全退出。
/// </summary>
public sealed class MainWindow : Window
{
    private const int TitleBarHeight = 48;
    private const double NavigationPaneWidth = 224;

    private readonly AppWindow _appWindow;
    private readonly WindowIconHelper.IconHandles? _windowIcon;
    private readonly Grid _rootGrid;
    private Grid _titleBar = null!;
    private NavigationView _navigation = null!;
    private Grid _contentHost = null!;

    private TextBlock _titleText = null!;
    private Image _titleIcon = null!;
    private Button _settingsButton = null!;
    private Button _downloadButton = null!;
    private Button _themeButton = null!;
    private FontIcon _downloadIcon = null!;
    private Border _downloadBadge = null!;
    private TextBlock _downloadBadgeText = null!;

    private readonly Dictionary<string, NavigationViewItem> _leafNavigationItems = new();
    private readonly Dictionary<string, NavigationViewItem> _leafParentGroups = new();
    private readonly Dictionary<string, JavaPage> _javaPages = new();
    private MySqlPage? _mySqlPage;
    private PostgreSqlPage? _postgreSqlPage;
    private RedisPage? _redisPage;
    private FileServerPage? _ftpPage;
    private FileServerPage? _webDavPage;
    private DispatcherQueueTimer? _pulseTimer;
    private bool _pulseOn;
    private bool _closeDialogShowing;
    private bool _allowClose;

    /// <summary>主窗口根元素 XamlRoot（对话框用）</summary>
    public XamlRoot? RootXamlRoot => _rootGrid?.XamlRoot;

    /// <summary>当前页面标识（用于提权恢复）</summary>
    public string CurrentPageTag { get; private set; } = "java:OpenJDK JDK";

    public MainWindow()
    {
        Title = AppInfoService.GetDisplayTitle();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _windowIcon = WindowIconHelper.Apply(this);

        ExtendsContentIntoTitleBar = true;

        _rootGrid = new Grid();
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleBarHeight) });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        BuildTitleBar();
        BuildBody();

        Content = _rootGrid;
        SetTitleBar(_titleBar);
        _navigation.ItemInvoked += OnNavigationItemInvoked;

        ApplyWindowSize();

        _appWindow.Closing += OnWindowClosing;
        Activated += (_, _) =>
        {
            if (CurrentPageTag.StartsWith("java:", StringComparison.Ordinal))
                GetOrCreateJavaPage(CurrentPageTag["java:".Length..])?.RefreshInstalled();
            else if (CurrentPageTag == "mysql")
                _mySqlPage?.RefreshNow();
            else if (CurrentPageTag == "postgresql")
                _postgreSqlPage?.RefreshNow();
            else if (CurrentPageTag == "redis")
                _redisPage?.RefreshNow();
            else if (CurrentPageTag == "ftp")
                _ftpPage?.RefreshNow();
            else if (CurrentPageTag == "webdav")
                _webDavPage?.RefreshNow();
        };
        _rootGrid.SizeChanged += (_, args) =>
        {
            if (args.NewSize.Width <= 0 || args.NewSize.Height <= 0) return;
            // 防止记忆到最小化等异常尺寸
            if (args.NewSize.Width < AppSettings.MinWindowWidth ||
                args.NewSize.Height < AppSettings.MinWindowHeight) return;
            var settings = SettingsService.Instance.Settings;
            settings.WindowWidth = args.NewSize.Width;
            settings.WindowHeight = args.NewSize.Height;
            SettingsService.Instance.Save();
        };

        _pulseTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _pulseTimer.Interval = TimeSpan.FromMilliseconds(500);
        _pulseTimer.Tick += (_, _) =>
        {
            _pulseOn = !_pulseOn;
            _downloadIcon.Opacity = _pulseOn ? 0.35 : 1.0;
        };

        DownloadService.Instance.Changed += OnDownloadChanged;
        LocalizationService.LanguageChanged += OnLanguageChanged;

        SelectPage(CurrentPageTag);
        ApplyAppearance();
        UpdateDownloadIndicator();
        _ = LoadTitleIconAsync();
    }

    private void BuildTitleBar()
    {
        _titleBar = new Grid
        {
            Height = TitleBarHeight,
            Padding = new Thickness(12, 0, 0, 0),
            Background = new SolidColorBrush(Colors.Transparent)
        };
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        Grid.SetRow(_titleBar, 0);

        // Logo + 标题
        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        _titleIcon = new Image { Width = 20, Height = 20 };
        _titleText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
        brand.Children.Add(_titleIcon);
        brand.Children.Add(_titleText);
        _titleBar.Children.Add(brand);

        // 三个按钮：设置、下载、深浅色
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        Grid.SetColumn(buttons, 1);

        _settingsButton = MakeTitleBarButton(UiHelpers.GlyphSettings);
        _settingsButton.Click += (_, _) => App.Instance.ShowSettingsWindow();

        _downloadButton = MakeTitleBarButton(UiHelpers.GlyphDownload);
        _downloadIcon = (FontIcon)_downloadButton.Content;
        _downloadButton.Click += (_, _) => App.Instance.ShowDownloadWindow();

        _downloadBadge = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28)),
            CornerRadius = new CornerRadius(8),
            MinWidth = 16,
            Height = 16,
            Padding = new Thickness(4, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _downloadBadgeText = new TextBlock
        {
            Foreground = new SolidColorBrush(Colors.White),
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _downloadBadge.Child = _downloadBadgeText;

        var downloadHost = new Grid();
        downloadHost.Children.Add(_downloadButton);
        downloadHost.Children.Add(_downloadBadge);

        _themeButton = MakeTitleBarButton(UiHelpers.GlyphTheme);
        _themeButton.Click += (_, _) => ToggleTheme();

        buttons.Children.Add(_settingsButton);
        buttons.Children.Add(downloadHost);
        buttons.Children.Add(_themeButton);
        _titleBar.Children.Add(buttons);

        _rootGrid.Children.Add(_titleBar);
    }

    private Button MakeTitleBarButton(string glyph)
    {
        return new Button
        {
            Style = (Style)Application.Current.Resources["TitleBarButtonStyle"],
            Content = UiHelpers.Icon(glyph, 16),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    /// <summary>构建主体：NavigationView 左侧边栏（样式参考 my-env）+ 右侧内容区</summary>
    private void BuildBody()
    {
        _navigation = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            IsPaneToggleButtonVisible = false,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            AlwaysShowHeader = false,
            IsTitleBarAutoPaddingEnabled = false,
            OpenPaneLength = NavigationPaneWidth,
            Background = new SolidColorBrush(Colors.Transparent),
            SelectionFollowsFocus = NavigationViewSelectionFollowsFocus.Disabled
        };

        // 让菜单区域透明，直接透出 Mica / Acrylic 背景
        var transparent = new SolidColorBrush(Colors.Transparent);
        _navigation.Resources["NavigationViewExpandedPaneBackground"] = transparent;
        _navigation.Resources["NavigationViewDefaultPaneBackground"] = transparent;

        _contentHost = new Grid { Padding = new Thickness(16), Background = new SolidColorBrush(Colors.Transparent) };
        _navigation.Content = _contentHost;

        Grid.SetRow(_navigation, 1);
        _rootGrid.Children.Add(_navigation);

        BuildSidebar();
    }

    private sealed record MenuLeaf(string TitleKey, string PageTag, string? VendorName, string? IconResource);
    private sealed record MenuGroup(string TitleKey, bool ShowSeparator, string? IconResource, List<MenuLeaf> Children);

    private static List<MenuGroup> GetMenuDefinition()
    {
        return new List<MenuGroup>
        {
            new("Menu.Java", false, IconHelper.IconJavaResource, new List<MenuLeaf>
            {
                new("Vendor.OpenJDK", "java:OpenJDK JDK", "OpenJDK JDK", IconHelper.IconOpenJdkResource),
                new("Vendor.Oracle", "java:Oracle JDK", "Oracle JDK", IconHelper.IconOracleResource),
                new("Vendor.Azul", "java:Azul Zulu", "Azul Zulu", IconHelper.IconAzulResource)
            }),
            new("Menu.Database", false, IconHelper.IconDatabaseResource, new List<MenuLeaf>
            {
                new("Page.MySQL", "mysql", null, IconHelper.IconMySqlResource),
                new("Page.PostgreSQL", "postgresql", null, IconHelper.IconPostgreSqlResource),
                new("Page.Redis", "redis", null, IconHelper.IconRedisResource)
            }),
            new("Menu.FileServer", false, IconHelper.IconFileServerResource, new List<MenuLeaf>
            {
                new("Page.FTP", "ftp", null, IconHelper.IconFtpResource),
                new("Page.WebDav", "webdav", null, IconHelper.IconWebDavResource)
            }),
            new("Menu.Nginx", false, IconHelper.IconNginxResource, new List<MenuLeaf>
            {
                new("Page.Nginx", "placeholder:Page.Nginx", null, IconHelper.IconNginxSubResource)
            }),
            new("Menu.Utilities", true, IconHelper.IconUtilitiesResource, new List<MenuLeaf>
            {
                new("Page.Hosts", "placeholder:Page.Hosts", null, null),
                new("Page.GitIdentity", "placeholder:Page.GitIdentity", null, null),
                new("Page.Proxy", "placeholder:Page.Proxy", null, null),
                new("Page.PortForward", "placeholder:Page.PortForward", null, null),
                new("Page.PortScan", "placeholder:Page.PortScan", null, null),
                new("Page.PortCheck", "placeholder:Page.PortCheck", null, null),
                new("Page.NodeModules", "placeholder:Page.NodeModules", null, null)
            })
        };
    }

    /// <summary>给 NavigationViewItem 加载嵌入的 PNG 图标（先放占位字体图标，加载完成后替换）</summary>
    private static void ApplyImageIcon(NavigationViewItem item, string resourceName)
    {
        item.Icon = new FontIcon
        {
            Glyph = "\uE8B7",
            FontFamily = new FontFamily(ThemeService.IconFontFamilyName)
        };
        _ = ApplyImageIconAsync(item, resourceName);
    }

    private static async Task ApplyImageIconAsync(NavigationViewItem item, string resourceName)
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(resourceName);
        if (bitmap != null)
        {
            item.Icon = new ImageIcon
            {
                Source = bitmap,
                Width = 20,
                Height = 20
            };
        }
    }

    /// <summary>构建左侧 NavigationView 分层菜单（默认全部收缩）</summary>
    private void BuildSidebar()
    {
        _navigation.MenuItems.Clear();
        _leafNavigationItems.Clear();
        _leafParentGroups.Clear();

        foreach (var group in GetMenuDefinition())
        {
            if (group.ShowSeparator)
            {
                _navigation.MenuItems.Add(new NavigationViewItemSeparator());
            }

            var groupItem = new NavigationViewItem
            {
                Content = LocalizationService.Tr(group.TitleKey),
                SelectsOnInvoked = false,
                IsExpanded = false // 默认全部收缩
            };
            if (!string.IsNullOrEmpty(group.IconResource))
                ApplyImageIcon(groupItem, group.IconResource);

            foreach (var leaf in group.Children)
            {
                var leafItem = new NavigationViewItem
                {
                    Content = LocalizationService.Tr(leaf.TitleKey),
                    Tag = leaf.PageTag
                };
                if (!string.IsNullOrEmpty(leaf.IconResource))
                    ApplyImageIcon(leafItem, leaf.IconResource);
                groupItem.MenuItems.Add(leafItem);
                _leafNavigationItems[leaf.PageTag] = leafItem;
                _leafParentGroups[leaf.PageTag] = groupItem;
            }

            _navigation.MenuItems.Add(groupItem);
        }

        HighlightSelectedLeaf();
    }

    private void OnNavigationItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem item && item.Tag is string pageTag)
        {
            SelectPage(pageTag);
        }
    }

    private void HighlightSelectedLeaf()
    {
        if (_leafNavigationItems.TryGetValue(CurrentPageTag, out var item))
        {
            _navigation.SelectedItem = item;
        }
        else
        {
            _navigation.SelectedItem = null;
        }
    }

    private void SelectPage(string pageTag)
    {
        CurrentPageTag = pageTag;
        HighlightSelectedLeaf();

        _contentHost.Children.Clear();
        if (pageTag.StartsWith("java:", StringComparison.Ordinal))
        {
            var vendor = pageTag["java:".Length..];
            var page = GetOrCreateJavaPage(vendor);
            page.RefreshInstalled();
            _contentHost.Children.Add(page);
        }
        else if (pageTag == "mysql")
        {
            _mySqlPage ??= new MySqlPage();
            _mySqlPage.RefreshNow();
            _contentHost.Children.Add(_mySqlPage);
        }
        else if (pageTag == "postgresql")
        {
            _postgreSqlPage ??= new PostgreSqlPage();
            _postgreSqlPage.RefreshNow();
            _contentHost.Children.Add(_postgreSqlPage);
        }
        else if (pageTag == "redis")
        {
            _redisPage ??= new RedisPage();
            _redisPage.RefreshNow();
            _contentHost.Children.Add(_redisPage);
        }
        else if (pageTag == "ftp")
        {
            _ftpPage ??= new FileServerPage(FtpService.Instance,
                onChanged => new FtpCommonConfigWindow(onChanged));
            _ftpPage.RefreshNow();
            _contentHost.Children.Add(_ftpPage);
        }
        else if (pageTag == "webdav")
        {
            _webDavPage ??= new FileServerPage(WebDavService.Instance,
                onChanged => new WebDavCommonConfigWindow(onChanged));
            _webDavPage.RefreshNow();
            _contentHost.Children.Add(_webDavPage);
        }
        else
        {
            _contentHost.Children.Add(BuildPlaceholderPage(pageTag));
        }
    }

    private JavaPage GetOrCreateJavaPage(string vendorName)
    {
        if (!_javaPages.TryGetValue(vendorName, out var page))
        {
            page = new JavaPage(vendorName);
            _javaPages[vendorName] = page;
        }
        return page;
    }

    private UIElement BuildPlaceholderPage(string pageTag)
    {
        var titleKey = pageTag.StartsWith("placeholder:", StringComparison.Ordinal)
            ? pageTag["placeholder:".Length..]
            : pageTag;
        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 12
        };
        stack.Children.Add(new FontIcon
        {
            Glyph = UiHelpers.GlyphSync,
            FontFamily = new FontFamily(ThemeService.IconFontFamilyName),
            FontSize = 42,
            Opacity = 0.4
        });
        stack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(titleKey),
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        stack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Placeholder.Developing"),
            FontSize = 13,
            Opacity = 0.65,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        return stack;
    }

    /// <summary>恢复到指定页面（提权重启后）</summary>
    public void RestoreState(string pageTag)
    {
        if (!string.IsNullOrWhiteSpace(pageTag))
        {
            SelectPage(pageTag);
            // 恢复时展开当前页面所属分组，方便看到选中项
            if (_leafParentGroups.TryGetValue(pageTag, out var group))
            {
                group.IsExpanded = true;
            }
        }
    }

    /// <summary>刷新所有已创建的 Java 页面（提权完成安装/设默认后）</summary>
    public void RefreshJavaPages()
    {
        foreach (var page in _javaPages.Values)
        {
            page.RefreshAll();
        }
    }

    /// <summary>刷新 MySQL 页面（提权完成安装后）</summary>
    public void RefreshMySqlPage()
    {
        _mySqlPage?.RefreshNow();
    }

    /// <summary>刷新 PostgreSQL 页面（提权完成安装后）</summary>
    public void RefreshPostgreSqlPage()
    {
        _postgreSqlPage?.RefreshNow();
    }

    /// <summary>刷新 Redis 页面（提权完成安装后）</summary>
    public void RefreshRedisPage()
    {
        _redisPage?.RefreshNow();
    }

    private async Task LoadTitleIconAsync()
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(IconHelper.LogoPngResource);
        if (bitmap != null) _titleIcon.Source = bitmap;
    }

    #region 外观与语言

    public void ApplyAppearance()
    {
        var settings = SettingsService.Instance.Settings;
        var backdropApplied = BackdropService.Apply(this, settings.Backdrop);
        ThemeService.Apply(_rootGrid, settings.Theme);
        ThemeService.ApplyCaptionButtonColors(_appWindow, _rootGrid);

        // 材质没有成功应用时使用纯色背景
        if (!backdropApplied)
        {
            _rootGrid.Background = settings.Theme == ThemeMode.Dark
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 32, 32, 32))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 243, 243, 243));
        }
        else
        {
            _rootGrid.Background = null;
        }

        var title = AppInfoService.GetDisplayTitle();
        Title = title;
        _titleText.Text = title;

        // 深浅色按钮图标：显示当前主题的“切换到另一边”的图标含义，用固定图标并更新提示
        ToolTipService.SetToolTip(_settingsButton, LocalizationService.Tr("TitleBar.Settings"));
        ToolTipService.SetToolTip(_downloadButton, LocalizationService.Tr("TitleBar.Download"));
        ToolTipService.SetToolTip(_themeButton, LocalizationService.Tr("TitleBar.ToggleTheme"));
    }

    private void ToggleTheme()
    {
        var settings = SettingsService.Instance.Settings;
        var isDark = _rootGrid.ActualTheme == ElementTheme.Dark;
        settings.Theme = isDark ? ThemeMode.Light : ThemeMode.Dark;
        SettingsService.Instance.Save();
        App.Instance.ApplyAppearance();
    }

    private void OnLanguageChanged()
    {
        App.RunOnUi(RefreshLocalization);
    }

    public void RefreshLocalization()
    {
        BuildSidebar();
        foreach (var page in _javaPages.Values) page.RefreshLocalization();
        // 文件服务器页面缓存后也要刷新文案，避免切换语言后显示旧语言
        _ftpPage?.RefreshLocalization();
        _webDavPage?.RefreshLocalization();
        if (CurrentPageTag == "mysql")
        {
            _mySqlPage?.RefreshLocalization();
        }
        else if (CurrentPageTag == "postgresql")
        {
            _postgreSqlPage?.RefreshLocalization();
        }
        else if (CurrentPageTag == "redis")
        {
            _redisPage?.RefreshLocalization();
        }
        else if (CurrentPageTag is not ("ftp" or "webdav") &&
                 !CurrentPageTag.StartsWith("java:", StringComparison.Ordinal))
        {
            _contentHost.Children.Clear();
            _contentHost.Children.Add(BuildPlaceholderPage(CurrentPageTag));
        }
        ApplyAppearance();
    }

    #endregion

    #region 托盘显示/隐藏与关闭

    public void ShowFromTray()
    {
        _appWindow.Show();
        if (_appWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
            presenter.Restore();
        Activate();
    }

    public void ToggleVisibility()
    {
        if (_appWindow.IsVisible && (_appWindow.Presenter is not OverlappedPresenter p || p.State != OverlappedPresenterState.Minimized))
        {
            _appWindow.Hide();
        }
        else
        {
            ShowFromTray();
        }
    }

    private async void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (App.IsExiting || _allowClose) return;
        args.Cancel = true;
        if (_closeDialogShowing) return;
        _closeDialogShowing = true;

        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = _rootGrid.XamlRoot,
                Title = LocalizationService.Tr("Close.Title"),
                Content = new TextBlock
                {
                    Text = LocalizationService.Tr("Close.Ask"),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = LocalizationService.Tr("Close.HideToTray"),
                SecondaryButtonText = LocalizationService.Tr("Close.Exit"),
                CloseButtonText = LocalizationService.Tr("Common.Cancel"),
                DefaultButton = ContentDialogButton.Primary
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                _appWindow.Hide();
                return;
            }
            if (result == ContentDialogResult.Secondary)
            {
                // 有下载任务时再次提示
                if (DownloadService.Instance.ActiveCount > 0)
                {
                    var confirm = new ContentDialog
                    {
                        XamlRoot = _rootGrid.XamlRoot,
                        Title = LocalizationService.Tr("Close.Title"),
                        Content = new TextBlock
                        {
                            Text = LocalizationService.Tr("Close.DownloadingAsk"),
                            TextWrapping = TextWrapping.Wrap
                        },
                        PrimaryButtonText = LocalizationService.Tr("Close.Exit"),
                        CloseButtonText = LocalizationService.Tr("Common.Cancel"),
                        DefaultButton = ContentDialogButton.Close
                    };
                    if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                }
                _allowClose = true;
                App.Instance.ExitApplication();
            }
        }
        finally
        {
            _closeDialogShowing = false;
        }
    }

    #endregion

    #region 下载角标/动效

    private void OnDownloadChanged()
    {
        App.RunOnUi(UpdateDownloadIndicator);
    }

    private void UpdateDownloadIndicator()
    {
        var active = DownloadService.Instance.ActiveCount;
        if (active > 0)
        {
            _downloadBadge.Visibility = Visibility.Visible;
            _downloadBadgeText.Text = active > 99 ? "99+" : active.ToString();
            _pulseTimer?.Start();
        }
        else
        {
            _downloadBadge.Visibility = Visibility.Collapsed;
            _pulseTimer?.Stop();
            _downloadIcon.Opacity = 1.0;
            _pulseOn = false;
        }
    }

    #endregion

    #region 窗口尺寸

    private void ApplyWindowSize()
    {
        try
        {
            var settings = SettingsService.Instance.Settings;
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var scale = GetDpiForWindow(hwnd) / 96.0;
            var width = (int)Math.Round(settings.WindowWidth * scale);
            var height = (int)Math.Round(settings.WindowHeight * scale);
            _appWindow.Resize(new SizeInt32(width, height));

            var display = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
            var work = display.WorkArea;
            _appWindow.Move(new PointInt32(
                work.X + Math.Max(0, (work.Width - width) / 2),
                work.Y + Math.Max(0, (work.Height - height) / 2)));
        }
        catch
        {
            // 尺寸设置失败使用系统默认
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    #endregion
}
