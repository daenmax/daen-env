using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 可复制日志的错误弹窗：
/// 主按钮“复制日志”点击后复制错误内容到剪贴板，并且不关闭弹窗（Cancel = true）；
/// 用户点击“关闭”才返回。
/// </summary>
public static class ErrorDialogHelper
{
    public static async Task ShowCopyableAsync(XamlRoot? xamlRoot, string title, string message)
    {
        if (xamlRoot == null) return;

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = new ScrollViewer
            {
                MaxHeight = 360,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                }
            },
            PrimaryButtonText = LocalizationService.Tr("Common.CopyLog"),
            CloseButtonText = LocalizationService.Tr("Common.Close"),
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += (sender, args) =>
        {
            // 点击“复制日志”后保持弹窗不消失
            args.Cancel = true;
            try
            {
                var package = new DataPackage();
                package.SetText(message);
                Clipboard.SetContent(package);
            }
            catch
            {
                // 复制失败忽略
            }
            sender.PrimaryButtonText = LocalizationService.Tr("Common.Copied");
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            // 弹窗显示失败忽略
        }
    }
}
