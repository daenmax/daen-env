using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// 设置窗口（单例）：自定义标题栏 + NavigationView 左侧导航（常规/外观/数据/关于，照搬 daen-launcher 设置窗口样式）
/// + 右侧卡片内容。所有设置修改即时保存；关闭窗口只隐藏不销毁。
/// </summary>
public sealed class SettingsWindow : Window
{
    private const int TitleBarHeight = 48;
    private const double NavPaneWidth = 200;

    private readonly AppWindow _appWindow;
    private readonly WindowIconHelper.IconHandles? _windowIcon;
    private readonly Grid _rootGrid;
    private readonly Grid _titleBar;
    private readonly TextBlock _titleText;
    private readonly Image _titleIcon;
    private readonly NavigationView _navigation;
    private readonly ScrollViewer _contentScroller;
    private readonly StackPanel _contentPanel;

    private readonly Dictionary<string, NavigationViewItem> _navItems = new();
    private bool _suppressSelectionChange;

    /// <summary>当前页面标识</summary>
    public string CurrentPageTag { get; private set; } = "General";

    public XamlRoot? RootXamlRoot => _rootGrid?.XamlRoot;

    public SettingsWindow()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _windowIcon = WindowIconHelper.Apply(this);

        _rootGrid = new Grid();
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleBarHeight) });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 自定义标题栏（不用系统标题栏，样式参考 daen-launcher） =====
        _titleBar = new Grid
        {
            Height = TitleBarHeight,
            Padding = new Thickness(12, 0, 140, 0),
            Background = new SolidColorBrush(Colors.Transparent)
        };
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var titleStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        _titleIcon = new Image { Width = 20, Height = 20 };
        _titleText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
        titleStack.Children.Add(_titleIcon);
        titleStack.Children.Add(_titleText);
        _titleBar.Children.Add(titleStack);
        _rootGrid.Children.Add(_titleBar);

        // ===== 左侧导航（与 daen-launcher 设置窗口一致的 NavigationView 结构） =====
        _navigation = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            IsPaneOpen = true,
            OpenPaneLength = NavPaneWidth,
            CompactPaneLength = 48,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            Background = new SolidColorBrush(Colors.Transparent)
        };
        _navigation.SelectionChanged += OnNavSelectionChanged;

        // 右侧内容
        _contentScroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _contentPanel = new StackPanel
        {
            Padding = new Thickness(16),
            Spacing = 0
        };
        _contentScroller.Content = _contentPanel;
        _navigation.Content = _contentScroller;

        Grid.SetRow(_navigation, 1);
        _rootGrid.Children.Add(_navigation);

        Content = _rootGrid;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(_titleBar);
        _appWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;

        _appWindow.Closing += (_, e) =>
        {
            if (!App.IsExiting)
            {
                e.Cancel = true;
                _appWindow.Hide();
            }
        };

        BuildNavMenu();
        BuildCurrentPage();
        ApplyWindowSize();
        ApplyAppearance();
        _ = LoadTitleIconAsync();
    }

    private async Task LoadTitleIconAsync()
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(IconHelper.LogoPngResource);
        if (bitmap != null) _titleIcon.Source = bitmap;
    }

    private static string GetNavGlyph(string tag) => tag switch
    {
        "General" => "\uE713",
        "Appearance" => "\uE790",
        "Data" => "\uE8B7",
        "About" => "\uE946",
        _ => "\uE713"
    };

    /// <summary>构建左侧 NavigationView 菜单（结构照搬 daen-launcher 设置窗口，图标先用字体图标）</summary>
    private void BuildNavMenu()
    {
        _suppressSelectionChange = true;
        _navigation.MenuItems.Clear();
        _navItems.Clear();

        foreach (var (tag, key) in new[]
                 {
                     ("General", "Settings.General"),
                     ("Appearance", "Settings.Appearance"),
                     ("Data", "Settings.Data"),
                     ("About", "Settings.About")
                 })
        {
            var item = new NavigationViewItem
            {
                Tag = tag,
                Content = LocalizationService.Tr(key),
                Icon = new FontIcon
                {
                    Glyph = GetNavGlyph(tag),
                    FontFamily = new FontFamily(ThemeService.IconFontFamilyName)
                }
            };
            _navItems[tag] = item;
            _navigation.MenuItems.Add(item);
        }

        if (_navItems.TryGetValue(CurrentPageTag, out var selected))
        {
            _navigation.SelectedItem = selected;
        }
        _suppressSelectionChange = false;
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressSelectionChange) return;
        if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
        {
            CurrentPageTag = tag;
            BuildCurrentPage();
        }
    }

    private void BuildCurrentPage()
    {
        _contentPanel.Children.Clear();
        switch (CurrentPageTag)
        {
            case "Appearance":
                SettingsPages.BuildAppearance(this, _contentPanel);
                break;
            case "Data":
                SettingsPages.BuildData(this, _contentPanel);
                break;
            case "About":
                SettingsPages.BuildAbout(this, _contentPanel);
                break;
            case "General":
            default:
                SettingsPages.BuildGeneral(this, _contentPanel);
                break;
        }
    }

    /// <summary>导航到指定页面</summary>
    public void NavigateToPage(string tag)
    {
        if (tag is not ("General" or "Appearance" or "Data" or "About")) tag = "General";
        CurrentPageTag = tag;

        _suppressSelectionChange = true;
        if (_navItems.TryGetValue(tag, out var item))
        {
            _navigation.SelectedItem = item;
        }
        _suppressSelectionChange = false;

        BuildCurrentPage();
    }

    public void ActivateAndBringToFront()
    {
        _appWindow.Show();
        if (_appWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
            presenter.Restore();
        Activate();
    }

    public void RefreshLocalization()
    {
        UpdateTitleText();
        BuildNavMenu();
        BuildCurrentPage();
    }

    public void ApplyAppearance()
    {
        var settings = SettingsService.Instance.Settings;
        var backdropApplied = BackdropService.Apply(this, settings.Backdrop);
        ThemeService.Apply(_rootGrid, settings.Theme);
        ThemeService.ApplyCaptionButtonColors(_appWindow, _rootGrid);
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
        UpdateTitleText();
    }

    private void UpdateTitleText()
    {
        var text = AppInfoService.GetDisplayTitle() + " " + LocalizationService.Tr("Settings.Title");
        Title = text;
        if (_titleText != null) _titleText.Text = text;
    }

    private void ApplyWindowSize()
    {
        try
        {
            var settings = SettingsService.Instance.Settings;
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var scale = GetDpiForWindow(hwnd) / 96.0;
            var width = (int)Math.Round(settings.SettingsWindowWidth * scale);
            var height = (int)Math.Round(settings.SettingsWindowHeight * scale);
            _appWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
            var display = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
            var work = display.WorkArea;
            _appWindow.Move(new Windows.Graphics.PointInt32(
                work.X + Math.Max(0, (work.Width - width) / 2),
                work.Y + Math.Max(0, (work.Height - height) / 2)));
        }
        catch
        {
            // 忽略
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
