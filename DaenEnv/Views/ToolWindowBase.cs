using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DaenEnv.Views;

/// <summary>
/// 工具子窗口基类（用于 MySQL 的常用配置 / 配置文件 / 端口 / 日志 / root 密码等子窗口）：
/// - 与设置窗口一致的自定义标题栏（图标 + 标题 + 可拖拽，右侧留出系统按钮区域）；
/// - BodyRoot 为内容区域（Grid，已内边距 16）；
/// - 自动应用当前主题与材质，并登记到 OpenWindows，主题切换时由 App 统一刷新。
/// </summary>
public abstract class ToolWindowBase : Window
{
    private const int TitleBarHeight = 48;

    /// <summary>当前打开的工具窗口集合（仅 UI 线程访问）</summary>
    public static readonly List<ToolWindowBase> OpenWindows = new();

    private readonly AppWindow _appWindow;
    private readonly WindowIconHelper.IconHandles? _windowIcon;
    private readonly Grid _rootGrid;
    private readonly TextBlock _titleText;
    private readonly Image _titleIcon;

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

        Content = _rootGrid;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(titleBar);

        ApplyAppearance();
        ApplyWindowSize(hwnd, width, height);

        if (!string.IsNullOrEmpty(iconResource))
            _ = LoadTitleIconAsync(iconResource);

        OpenWindows.Add(this);
        Closed += (_, _) => OpenWindows.Remove(this);
    }

    /// <summary>修改窗口标题（同时更新标题栏显示文字）</summary>
    protected void SetTitle(string title)
    {
        Title = title;
        _titleText.Text = title;
    }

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
