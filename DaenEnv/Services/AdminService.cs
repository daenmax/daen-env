using System.Diagnostics;
using System.Security.Principal;
using DaenEnv.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DaenEnv.Services;

/// <summary>
/// 管理员权限服务：
/// - 检测当前进程是否以管理员运行；
/// - 敏感操作前调用 RequireAdminAsync：无权限时弹窗询问，同意后保存界面状态、
///   以 runas 重新启动自身并退出当前进程；
/// - 提供目录可写性探测。
/// </summary>
public static class AdminService
{
    /// <summary>当前进程是否管理员</summary>
    public static bool IsAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 确认管理员权限。已有权限直接返回 true；
    /// 否则弹窗询问，同意后重启并退出（返回 false，因为当前进程即将结束）。
    /// </summary>
    /// <param name="xamlRoot">用于显示对话框的 XamlRoot</param>
    /// <param name="pendingAction">提权后要自动执行的待办操作</param>
    /// <param name="pendingArgs">待办操作参数</param>
    public static async Task<bool> RequireAdminAsync(
        XamlRoot? xamlRoot, string pendingAction = "", params string[] pendingArgs)
    {
        if (IsAdmin()) return true;

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = LocalizationService.Tr("Admin.Title"),
            Content = new TextBlock
            {
                Text = LocalizationService.Tr("Admin.Confirm"),
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = LocalizationService.Tr("Common.Yes"),
            CloseButtonText = LocalizationService.Tr("Common.No"),
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return false;

        // 保存恢复状态（当前页面/设置窗口/待执行操作）
        App.Instance.SaveRestoreStateForElevation(pendingAction, pendingArgs);

        // 先释放单实例互斥体，避免提权后的新进程被单实例逻辑挡掉
        App.Instance.PrepareForElevation();

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? "",
                UseShellExecute = true,
                Verb = "runas",
                Arguments = App.ElevatedArgument,
                WorkingDirectory = DataPathService.ExeDir
            };
            Process.Start(psi);
            App.Instance.ExitApplication();
            return false;
        }
        catch (Exception ex)
        {
            // 用户取消 UAC 或启动失败：恢复单实例状态并提示
            App.Instance.CancelElevation();
            try { if (File.Exists(DataPathService.RestoreStateFile)) File.Delete(DataPathService.RestoreStateFile); } catch { /* 忽略 */ }
            await ShowMessageAsync(xamlRoot,
                LocalizationService.Tr("Admin.FailedTitle"),
                string.Format(LocalizationService.Tr("Admin.Failed"), ex.Message));
            return false;
        }
    }

    /// <summary>检测目录是否可创建/可写（不要求管理员）</summary>
    public static bool IsDirectoryWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>弹出简单消息对话框</summary>
    public static async Task ShowMessageAsync(XamlRoot? xamlRoot, string title, string message)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = LocalizationService.Tr("Common.OK")
            };
            await dialog.ShowAsync();
        }
        catch
        {
            // 对话框显示失败忽略
        }
    }

    /// <summary>弹出确认对话框，返回用户是否点击主按钮</summary>
    public static async Task<bool> ConfirmAsync(
        XamlRoot? xamlRoot, string title, string message,
        string? primaryText = null, string? closeText = null)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = primaryText ?? LocalizationService.Tr("Common.OK"),
                CloseButtonText = closeText ?? LocalizationService.Tr("Common.Cancel"),
                DefaultButton = ContentDialogButton.Primary
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch
        {
            return false;
        }
    }
}
