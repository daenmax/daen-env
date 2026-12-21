using System.Diagnostics;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>界面通用构建工具：卡片、图标、按钮、文件夹选择等</summary>
public static class UiHelpers
{
    public const string GlyphSettings = "\uE713";
    public const string GlyphDownload = "\uE896";
    public const string GlyphTheme = "\uE793";
    public const string GlyphFolder = "\uE8B7";
    public const string GlyphGlobe = "\uE774";
    public const string GlyphSync = "\uE895";
    public const string GlyphColor = "\uE790";
    public const string GlyphBackdrop = "\uE8A1";
    public const string GlyphEdit = "\uE70F";
    public const string GlyphData = "\uE8B7";
    public const string GlyphInfo = "\uE946";
    public const string GlyphRefresh = "\uE72C";
    public const string GlyphAdd = "\uE710";
    public const string GlyphDelete = "\uE74D";
    public const string GlyphPlay = "\uE768";
    public const string GlyphPause = "\uE769";
    public const string GlyphOpen = "\uE8A7";
    public const string GlyphJava = "\uE943";

    /// <summary>创建图标</summary>
    public static FontIcon Icon(string glyph, double size = 16)
    {
        return new FontIcon
        {
            Glyph = glyph,
            FontFamily = new FontFamily(ThemeService.IconFontFamilyName),
            FontSize = size
        };
    }

    /// <summary>创建设置窗口里的卡片（图标 + 标题 + 说明 + 内容）</summary>
    public static Border MakeCard(string glyph, string titleKey, string subtitleKey, UIElement? content = null)
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"]
        };

        var stack = new StackPanel { Spacing = 8 };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };

        if (!string.IsNullOrEmpty(glyph))
        {
            var icon = Icon(glyph, 18);
            icon.Width = 28;
            icon.Height = 28;
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(icon);
        }

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(titleKey),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(subtitleKey),
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap
        });
        header.Children.Add(titleStack);
        stack.Children.Add(header);

        if (content != null) stack.Children.Add(content);
        card.Child = stack;
        return card;
    }

    /// <summary>简单文本标签（小字灰色）</summary>
    public static TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Opacity = 0.75,
        TextWrapping = TextWrapping.Wrap
    };

    /// <summary>打开文件夹（若传入文件存在则选中它）</summary>
    public static void OpenFolder(string directoryOrFile)
    {
        try
        {
            if (File.Exists(directoryOrFile))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{directoryOrFile}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                var dir = Directory.Exists(directoryOrFile)
                    ? directoryOrFile
                    : Path.GetDirectoryName(directoryOrFile) ?? directoryOrFile;
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{dir}\"",
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            // 打开资源管理器失败忽略
        }
    }

    /// <summary>
    /// 选择文件夹（带初始路径）。
    /// 使用 Win32 通用文件夹对话框，管理员权限下也能正常弹出。
    /// </summary>
    public static Task<string?> PickFolderAsync(Window window, string? initialPath)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            return Task.FromResult(FolderPickerService.PickFolder(hwnd, initialPath));
        }
        catch
        {
            return Task.FromResult<string?>(null);
        }
    }

    /// <summary>
    /// 选择文件（Win32 通用对话框，管理员权限下也可弹出）。
    /// </summary>
    public static Task<string?> PickFileAsync(Window window, string? initialPath, string? title = null)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            var dialogTitle = title ?? LocalizationService.Tr("UrlProtocol.BrowseDialog.Title");
            return Task.FromResult(FolderPickerService.PickFile(hwnd, initialPath, dialogTitle));
        }
        catch
        {
            return Task.FromResult<string?>(null);
        }
    }

    /// <summary>创建横排带间距的小容器</summary>
    public static StackPanel Row(double spacing = 8) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = spacing,
        VerticalAlignment = VerticalAlignment.Center
    };
}
