using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;

namespace DaenEnv.Views;

/// <summary>
/// 工具子窗口基类（用于 MySQL 的常用配置 / 配置文件 / 端口 / 日志 / root 密码等子窗口）：
/// - 与设置窗口一致的自定义标题栏（图标 + 标题 + 可拖拽，右侧留出系统按钮区域）；
/// - BodyRoot 为内容区域（Grid，已内边距 16）；
/// - 自动应用当前主题与材质，并登记到 OpenWindows，主题切换时由 App 统一刷新；
/// - 内置“加载中”遮罩：子类在执行耗时的异步操作（如查询数据库列表）时调用
///   ShowLoading() / HideLoading()，内容区域会被半透明遮罩 + 旋转圈覆盖并阻挡点击。
/// </summary>
public abstract class ToolWindowBase : Window
{
    private const int TitleBarHeight = 48;

    /// <summary>加载遮罩的延迟显示时间（毫秒）：操作在此之前完成就不会显示，避免快速操作时闪烁</summary>
    private const int LoadingOverlayDelayMs = 150;

    /// <summary>加载遮罩淡入动画时长（毫秒）</summary>
    private const int LoadingFadeInMs = 150;

    /// <summary>遮罩的不透明度：让底下的内容变暗但仍然隐约可见</summary>
    private const double LoadingMaskOpacity = 0.55;

    /// <summary>当前打开的工具窗口集合（仅 UI 线程访问）</summary>
    public static readonly List<ToolWindowBase> OpenWindows = new();

    private readonly AppWindow _appWindow;
    private readonly WindowIconHelper.IconHandles? _windowIcon;
    private readonly Grid _rootGrid;
    private readonly TextBlock _titleText;
    private readonly Image _titleIcon;

    private readonly Grid _loadingOverlay;
    private readonly Border _loadingMask;
    private readonly Border _loadingCard;
    private readonly ProgressRing _loadingRing;
    private readonly TextBlock _loadingText;
    private readonly Storyboard _loadingFadeIn;
    private readonly DispatcherQueueTimer _loadingDelayTimer;

    /// <summary>正在进行的加载次数（支持嵌套：ShowLoading / HideLoading 成对调用，减到 0 才隐藏遮罩）</summary>
    private int _loadingDepth;

    /// <summary>窗口内容区域（子类把界面加到这里）</summary>
    protected Grid BodyRoot { get; }

    protected ToolWindowBase(string title, string? iconResource, double width, double height)
    {
        Title = title;

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _windowIcon = WindowIconHelper.Apply(this);

        _rootGrid = new Grid();
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleBarHeight) });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 自定义标题栏 =====
        var titleBar = new Grid
        {
            Height = TitleBarHeight,
            Padding = new Thickness(12, 0, 140, 0),
            Background = new SolidColorBrush(Colors.Transparent)
        };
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
            Text = title,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
        titleStack.Children.Add(_titleIcon);
        titleStack.Children.Add(_titleText);
        titleBar.Children.Add(titleStack);
        _rootGrid.Children.Add(titleBar);

        // ===== 内容区域 =====
        BodyRoot = new Grid { Padding = new Thickness(16) };
        Grid.SetRow(BodyRoot, 1);
        _rootGrid.Children.Add(BodyRoot);

        // ===== 加载遮罩（覆盖整个内容区域，默认隐藏）=====
        // 结构：遮罩层（负责阻挡点击）
        //        ├─ 半透明蒙版（铺满，让底下的内容变暗）
        //        └─ 居中卡片（旋转圈 + “加载中...”文字）
        _loadingMask = new Border { Opacity = LoadingMaskOpacity };

        _loadingText = new TextBlock
        {
            Text = LocalizationService.Tr("Common.Loading"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        // 旋转圈只在遮罩真正显示时才激活（IsActive），隐藏时关掉动画，避免白白占用 CPU
        _loadingRing = new ProgressRing
        {
            Width = 22,
            Height = 22,
            VerticalAlignment = VerticalAlignment.Center
        };
        _loadingCard = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(22, 14, 22, 14),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Children = { _loadingRing, _loadingText }
            }
        };

        // 背景设为 Transparent：虽然看不见，但能让遮罩层接收指针事件，从而挡住底下的按钮
        _loadingOverlay = new Grid
        {
            Background = new SolidColorBrush(Colors.Transparent),
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            Children = { _loadingMask, _loadingCard }
        };
        Grid.SetRow(_loadingOverlay, 1);
        _rootGrid.Children.Add(_loadingOverlay);

        // 遮罩显示时淡入（而不是突然出现），即使只闪一下也不刺眼
        var fadeInAnimation = new DoubleAnimation
        {
            To = 1.0,
            Duration = new Duration(TimeSpan.FromMilliseconds(LoadingFadeInMs))
        };
        Storyboard.SetTarget(fadeInAnimation, _loadingOverlay);
        Storyboard.SetTargetProperty(fadeInAnimation, nameof(UIElement.Opacity));
        _loadingFadeIn = new Storyboard();
        _loadingFadeIn.Children.Add(fadeInAnimation);

        // 延迟定时器：ShowLoading 后先等一小会儿，操作还没结束才真正显示遮罩
        _loadingDelayTimer = DispatcherQueue.CreateTimer();
        _loadingDelayTimer.Interval = TimeSpan.FromMilliseconds(LoadingOverlayDelayMs);
        _loadingDelayTimer.IsRepeating = false;
        _loadingDelayTimer.Tick += OnLoadingDelayTimerTick;

        Content = _rootGrid;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(titleBar);

        ApplyAppearance();
        ApplyWindowSize(hwnd, width, height);

        if (!string.IsNullOrEmpty(iconResource))
            _ = LoadTitleIconAsync(iconResource);

        OpenWindows.Add(this);
        Closed += (_, _) =>
        {
            _loadingDelayTimer.Stop();
            OpenWindows.Remove(this);
        };
    }

    /// <summary>修改窗口标题（同时更新标题栏显示文字）</summary>
    protected void SetTitle(string title)
    {
        Title = title;
        _titleText.Text = title;
    }

    #region 加载遮罩

    /// <summary>
    /// 开始加载：显示“加载中”遮罩（半透明蒙版 + 旋转圈），覆盖整个内容区域并阻挡点击。
    /// 操作在 150 毫秒内完成时遮罩不会出现（避免闪烁）；可传自定义提示文字。
    /// 每次调用都要与 HideLoading 成对出现（建议写在 try / finally 中）。
    /// </summary>
    protected void ShowLoading(string? text = null)
    {
        if (!string.IsNullOrEmpty(text)) _loadingText.Text = text;
        _loadingDepth++;
        if (_loadingDepth > 1) return; // 已经在加载中，保持现状
        _loadingDelayTimer.Start();
    }

    /// <summary>结束加载：与 ShowLoading 成对调用，所有加载都结束后隐藏遮罩</summary>
    protected void HideLoading()
    {
        if (_loadingDepth == 0) return;
        _loadingDepth--;
        if (_loadingDepth > 0) return; // 还有别的加载没结束，继续显示
        _loadingDelayTimer.Stop();
        _loadingOverlay.Visibility = Visibility.Collapsed;
        _loadingRing.IsActive = false;
    }

    /// <summary>延迟时间到、操作仍未结束：真正显示遮罩</summary>
    private void OnLoadingDelayTimerTick(object? sender, object e)
    {
        _loadingDelayTimer.Stop();
        if (_loadingDepth == 0) return;

        // 每次显示时再取主题资源画刷：这样能跟随窗口当前是深色还是浅色
        _loadingMask.Background = ResolveThemeBrush("SolidBackgroundFillColorBaseBrush",
            _rootGrid.ActualTheme == ElementTheme.Dark
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 32, 32, 32))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 243, 243, 243)));
        _loadingCard.Background = ResolveThemeBrush("CardBackgroundFillColorDefaultBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Transparent));
        _loadingCard.BorderBrush = ResolveThemeBrush("CardStrokeColorDefaultBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Transparent));

        _loadingOverlay.Opacity = 0;
        _loadingOverlay.Visibility = Visibility.Visible;
        _loadingRing.IsActive = true;
        _loadingFadeIn.Begin();
    }

    /// <summary>从应用资源里取主题画刷，取不到时使用给定的备用画刷</summary>
    private static Brush ResolveThemeBrush(string key, Brush fallback)
    {
        return Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : fallback;
    }

    #endregion

    /// <summary>应用当前主题/材质/标题栏按钮配色</summary>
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
    }

    /// <summary>显示并激活窗口（最小化时恢复）</summary>
    public void ActivateAndBringToFront()
    {
        _appWindow.Show();
        if (_appWindow.Presenter is OverlappedPresenter presenter &&
            presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }
        Activate();
    }

    private async Task LoadTitleIconAsync(string resourceName)
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(resourceName);
        if (bitmap != null) _titleIcon.Source = bitmap;
    }

    private void ApplyWindowSize(IntPtr hwnd, double width, double height)
    {
        try
        {
            var scale = GetDpiForWindow(hwnd) / 96.0;
            var pixelWidth = (int)Math.Round(width * scale);
            var pixelHeight = (int)Math.Round(height * scale);
            _appWindow.Resize(new SizeInt32(pixelWidth, pixelHeight));

            var display = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
            var work = display.WorkArea;
            _appWindow.Move(new PointInt32(
                work.X + Math.Max(0, (work.Width - pixelWidth) / 2),
                work.Y + Math.Max(0, (work.Height - pixelHeight) / 2)));
        }
        catch
        {
            // 尺寸设置失败时使用系统默认
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
