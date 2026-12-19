using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DaenEnv.Views;

/// <summary>Nginx / 建站页面通用 UI 辅助</summary>
internal static class NginxUiHelpers
{
    /// <summary>把服务层异常（语言键或 “键: 详情”）转换为本地化文本</summary>
    public static string DescribeError(Exception ex) => DescribeMessage(ex.Message);

    /// <summary>把服务层消息（语言键或 “键: 详情”）转换为本地化文本</summary>
    public static string DescribeMessage(string message)
    {
        if (string.IsNullOrEmpty(message)) return message;
        var separator = message.IndexOf(": ", StringComparison.Ordinal);
        var key = separator > 0 ? message[..separator] : message;
        var detail = separator > 0 ? message[(separator + 2)..] : "";
        if (key.Contains('.') && !key.Contains(' ') && !key.Contains('\\') && !key.Contains('/'))
        {
            var translated = LocalizationService.Tr(key);
            if (translated != key)
                return detail.Length > 0 ? $"{translated}\n{detail}" : translated;
        }
        return message;
    }

    public static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Opacity = 0.78
    };

    public static TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Opacity = 0.72,
        TextWrapping = TextWrapping.Wrap
    };

    private static Microsoft.UI.Xaml.Media.Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value)
            ? value as Microsoft.UI.Xaml.Media.Brush
            : null;

    /// <summary>统一下拉列表/功能页列表行样式：带背景、边框与悬停高亮，让列表项更明显</summary>
    public static void StyleListRow(Border row)
    {
        var normal = GetBrush("SubtleFillColorSecondaryBrush")
                     ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var hover = GetBrush("SubtleFillColorTertiaryBrush") ?? normal;
        row.Background = normal;
        row.BorderBrush = GetBrush("CardStrokeColorDefaultBrush");
        row.BorderThickness = new Thickness(1);
        row.CornerRadius = new CornerRadius(6);
        row.HorizontalAlignment = HorizontalAlignment.Stretch;
        row.PointerEntered += (_, _) => row.Background = hover;
        row.PointerExited += (_, _) => row.Background = normal;
    }

    public static void SetStatus(TextBlock status, string text, bool? success)
    {
        status.Text = text;
        status.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
            success == null
                ? Microsoft.UI.Colors.Gray
                : success.Value ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.OrangeRed);
        status.Visibility = Visibility.Visible;
    }

    /// <summary>表单字段容器：标签 + 控件</summary>
    public static StackPanel Field(string label, FrameworkElement input)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Label(label));
        panel.Children.Add(input);
        return panel;
    }

    /// <summary>
    /// 创建 IP 下拉框：
    /// 默认提供 127.0.0.1、0.0.0.0 以及本机局域网 IPv4（通常为 192.168.x.x），
    /// 并允许手动输入其他 IP。
    /// </summary>
    public static ComboBox CreateIpv4Combo(string? current)
    {
        var options = new List<(string Value, string Label)>();
        void Add(string value, string label)
        {
            if (options.Any(o => o.Value.Equals(value, StringComparison.OrdinalIgnoreCase))) return;
            options.Add((value, label));
        }

        Add(NginxDefaults.DefaultBindIp, LocalizationService.Tr("Nginx.Bind.Localhost"));
        Add(NginxDefaults.DefaultBindAll, LocalizationService.Tr("Nginx.Bind.All"));

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(ua.Address)) continue;
                    var ip = ua.Address.ToString();
                    Add(ip, string.Format(LocalizationService.Tr("Bind.Option.Lan"), ip));
                }
            }
        }
        catch
        {
            // 枚举网卡失败只保留基础选项
        }

        var currentValue = (current ?? "").Trim();
        if (currentValue.Length == 0) currentValue = NginxDefaults.DefaultBindIp;
        if (!options.Any(o => o.Value.Equals(currentValue, StringComparison.OrdinalIgnoreCase)))
            Add(currentValue, string.Format(LocalizationService.Tr("Bind.Option.Current"), currentValue));

        var combo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEditable = true
        };
        ComboBoxItem? selected = null;
        foreach (var (value, _) in options)
        {
            // 可编辑 ComboBox 的 Text 会直接取选中项 Content，因此这里显示纯 IP 文本，
            // 避免把带说明的文案当作地址提交。
            var item = new ComboBoxItem { Content = value, Tag = value };
            combo.Items.Add(item);
            if (selected == null && value.Equals(currentValue, StringComparison.OrdinalIgnoreCase))
                selected = item;
        }
        combo.SelectedItem = selected ?? combo.Items.FirstOrDefault();
        return combo;
    }

    /// <summary>读取 IP 下拉框当前值（支持手动输入）</summary>
    public static string GetComboValue(ComboBox combo)
    {
        var text = combo.Text?.Trim() ?? "";
        if (IPAddress.TryParse(text, out _)) return text;
        if (combo.SelectedItem is ComboBoxItem item && item.Tag is string tag) return tag;
        return text.Length > 0 ? text : NginxDefaults.DefaultBindIp;
    }

    /// <summary>设置 IP 下拉框值（编辑时回填）</summary>
    public static void SelectComboValue(ComboBox combo, string value)
    {
        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item && item.Tag is string tag &&
                tag.Equals(value, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        combo.Text = value;
    }

    /// <summary>显示错误对话框</summary>
    public static Task ShowErrorAsync(XamlRoot? xamlRoot, string title, string message) =>
        ErrorDialogHelper.ShowCopyableAsync(xamlRoot, title, message);

    /// <summary>构建一个只读配置文件查看窗口</summary>
    public static ToolWindowBase CreateConfigViewer(
        string title, string iconResource, string configPath, string content)
    {
        return new NginxConfigViewerWindow(title, iconResource, configPath, content);
    }
}

/// <summary>通用配置文件查看窗口（站点 conf / 片段查看）</summary>
public sealed class NginxConfigViewerWindow : ToolWindowBase
{
    public NginxConfigViewerWindow(
        string title, string iconResource, string configPath, string content)
        : base(title, iconResource, 860, 620)
    {
        var pathText = new TextBlock
        {
            Text = configPath,
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(0, 0, 0, 8)
        };

        var editor = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            FontSize = 13,
            Text = content
        };
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Auto);

        var copyButton = new Button { Content = LocalizationService.Tr("Nginx.ConfigView.Copy") };
        copyButton.Click += (_, _) =>
        {
            try
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(editor.Text);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            }
            catch { /* 忽略 */ }
        };
        var openFolderButton = new Button { Content = LocalizationService.Tr("MySql.ConfigFile.OpenDir") };
        openFolderButton.Click += (_, _) => UiHelpers.OpenFolder(configPath);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttons.Children.Add(copyButton);
        buttons.Children.Add(openFolderButton);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.Children.Add(pathText);
        Grid.SetRow(editor, 1);
        BodyRoot.Children.Add(editor);
        Grid.SetRow(buttons, 2);
        BodyRoot.Children.Add(buttons);
    }
}
