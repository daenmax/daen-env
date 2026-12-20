using DaenEnv.Models;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Services;

/// <summary>应用静态信息（集中管理，避免散落硬编码）</summary>
public static class AppInfoService
{
    public const string AppName = "DaenEnv";
    public const string Version = "1.0.2";
    public const string GitHubUrl = "https://github.com/daenmax/daen-env";
    public const string ReleasesApiUrl = "https://api.github.com/repos/daenmax/daen-env/releases";
    public const string ReleasesAtomUrl = "https://github.com/daenmax/daen-env/releases.atom";
    public const string ReleasesPageUrl = "https://github.com/daenmax/daen-env/releases";
    public const string UpdateAssetFileName = "DaenEnv.exe";

    /// <summary>获取当前显示标题（自定义标题留空则用默认名）</summary>
    public static string GetDisplayTitle()
    {
        var custom = SettingsService.Instance.Settings.CustomTitle;
        return string.IsNullOrWhiteSpace(custom) ? AppName : custom.Trim();
    }
}

/// <summary>窗口材质服务：亚克力 / 云母，切换立即生效</summary>
public static class BackdropService
{
    public static bool Apply(Window window, BackdropKind kind)
    {
        try
        {
            switch (kind)
            {
                case BackdropKind.Mica:
                    if (MicaController.IsSupported())
                    {
                        window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
                        ClearRootBackground(window);
                        return true;
                    }
                    goto case BackdropKind.Acrylic;

                case BackdropKind.Acrylic:
                    if (DesktopAcrylicController.IsSupported())
                    {
                        window.SystemBackdrop = new DesktopAcrylicBackdrop();
                        ClearRootBackground(window);
                        return true;
                    }
                    window.SystemBackdrop = null;
                    return false;
            }
        }
        catch
        {
            window.SystemBackdrop = null;
        }
        return false;
    }

    private static void ClearRootBackground(Window window)
    {
        if (window.Content is Microsoft.UI.Xaml.Controls.Panel root)
        {
            root.Background = null;
        }
    }
}

/// <summary>主题服务：跟随系统 / 浅色 / 深色</summary>
public static class ThemeService
{
    public static void Apply(FrameworkElement rootElement, ThemeMode mode)
    {
        rootElement.RequestedTheme = mode switch
        {
            ThemeMode.Light => ElementTheme.Light,
            ThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    /// <summary>系统标题栏按钮透明背景 + 按深浅色着色</summary>
    public static void ApplyCaptionButtonColors(Microsoft.UI.Windowing.AppWindow appWindow, FrameworkElement rootElement)
    {
        try
        {
            var isDark = rootElement.ActualTheme == ElementTheme.Dark;
            var titleBar = appWindow.TitleBar;
            titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            titleBar.ButtonForegroundColor = isDark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
            titleBar.ButtonHoverBackgroundColor = isDark
                ? Microsoft.UI.ColorHelper.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
                : Microsoft.UI.ColorHelper.FromArgb(0x10, 0x00, 0x00, 0x00);
            titleBar.ButtonHoverForegroundColor = isDark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
            titleBar.ButtonPressedBackgroundColor = isDark
                ? Microsoft.UI.ColorHelper.FromArgb(0x33, 0xFF, 0xFF, 0xFF)
                : Microsoft.UI.ColorHelper.FromArgb(0x20, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedForegroundColor = isDark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
            titleBar.ButtonInactiveForegroundColor = isDark
                ? Microsoft.UI.ColorHelper.FromArgb(0x80, 0xFF, 0xFF, 0xFF)
                : Microsoft.UI.ColorHelper.FromArgb(0x80, 0x00, 0x00, 0x00);
        }
        catch
        {
            // 配色失败不影响功能
        }
    }

    /// <summary>图标字体（Win11 用 Segoe Fluent Icons，Win10 回退 Segoe MDL2 Assets）</summary>
    public static string IconFontFamilyName => Environment.OSVersion.Version.Build >= 22000
        ? "Segoe Fluent Icons"
        : "Segoe MDL2 Assets";
}
