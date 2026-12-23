using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// 退出进度提示窗口：
/// 当用户在"退出软件时保留正在运行的服务"未勾选、退出需要依次停止各服务时显示，
/// 告知用户当前正在退出哪个服务，避免以为软件卡住。
/// - 无边框、置顶、不可调整大小/最大化/最小化；
/// - 拦截所有关闭请求（Alt+F4、任务栏关闭等），只能由 App 在退出流程结束时主动关闭。
/// </summary>
public sealed class ExitProgressWindow : Window
{
    private const double DesignWidth = 400;
    private const double DesignHeight = 150;
    private const double MessageFontSize = 15;
    private const double SpinnerSize = 32;
    private const int WindowPadding = 24;

    private readonly AppWindow _appWindow;
    private readonly WindowIconHelper.IconHandles? _windowIcon;
    private readonly Grid _rootGrid;
    private readonly TextBlock _messageText;
    private bool _allowClose;

    public ExitProgressWindow()
    {
        Title = LocalizationService.Tr("Exit.Progress.Title");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _windowIcon = WindowIconHelper.Apply(this);

        // 隐藏系统边框与标题栏，禁用缩放/最大化/最小化，并置顶显示
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        // 不可关闭：拦截关闭事件（Alt+F4、任务栏右键关闭等）
        _appWindow.Closing += (_, args) =>
        {
            if (!_allowClose) args.Cancel = true;
        };

        _rootGrid = new Grid
        {
            Padding = new Thickness(WindowPadding),
            // 默认透明避免加载瞬间露出系统默认背景
            Background = new SolidColorBrush(Colors.Transparent)
        };

        // 横向排列：等待动画 + 提示文字
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var spinner = new ProgressRing
        {
            Width = SpinnerSize,
            Height = SpinnerSize,
            IsActive = true,
            VerticalAlignment = VerticalAlignment.Center
        };

        _messageText = new TextBlock
        {
            FontSize = MessageFontSize,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            // 仅作默认值，实际文案由 SetServiceName 设置
            Text = LocalizationService.Tr("Exit.StoppingServiceFallback")
        };

        content.Children.Add(spinner);
        content.Children.Add(_messageText);
        _rootGrid.Children.Add(content);

        Content = _rootGrid;

        ApplyAppearance(hwnd);
        ApplyWindowSize(hwnd);
    }

    /// <summary>更新当前正在退出的服务文案（可在任意线程调用）</summary>
    public void SetServiceName(string serviceName)
    {
        var text = string.Format(LocalizationService.Tr("Exit.StoppingService"), serviceName);
        void Update()
        {
            _messageText.Text = text;
        }

        if (DispatcherQueue.HasThreadAccess)
            Update();
        else
            DispatcherQueue.TryEnqueue(Update);
    }

    /// <summary>退出流程结束，允许关闭并销毁提示窗口</summary>
    public void CloseForExit()
    {
        _allowClose = true;
        try { Close(); } catch { /* 忽略 */ }
    }

    private void ApplyAppearance(IntPtr hwnd)
    {
        try
        {
            var settings = SettingsService.Instance.Settings;
            ThemeService.Apply(_rootGrid, settings.Theme);

            // 无材质背景时使用纯色背景，跟随当前实际深浅色
            var isDark = settings.Theme switch
            {
                ThemeMode.Dark => true,
                ThemeMode.Light => false,
                _ => Application.Current.RequestedTheme == ApplicationTheme.Dark
            };
            _rootGrid.Background = isDark
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 32, 32, 32))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 243, 243, 243));
        }
        catch
        {
            // 外观失败不影响退出提示
        }
    }

    private void ApplyWindowSize(IntPtr hwnd)
    {
        try
        {
            var scale = GetDpiForWindow(hwnd) / 96.0;
            var width = (int)Math.Round(DesignWidth * scale);
            var height = (int)Math.Round(DesignHeight * scale);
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
