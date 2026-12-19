using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;

namespace DaenEnv.Services;

/// <summary>
/// 窗口文件拖放助手（用于解决以管理员身份运行时拖拽文件夹失效的问题）：
/// - Windows 的 UIPI 会拦截低权限资源管理器向高权限进程的拖放消息；
/// - 这里使用传统 Win32 WM_DROPFILES：DragAcceptFiles + ChangeWindowMessageFilterEx 放行消息，
///   并子类化窗口过程接收 WM_DROPFILES，解析出拖入的路径后回调；
/// - 仅在需要的页面（node包删除、Git 身份项目身份）启用。
/// </summary>
public sealed class WindowDropHelper : IDisposable
{
    private const uint WM_DROPFILES = 0x0233;
    private const uint WM_COPYDATA = 0x004A;
    private const uint WM_COPYGLOBALDATA = 0x0049;
    private const uint MSGFLT_ALLOW = 1;

    private readonly IntPtr _hwnd;
    private readonly Action<IReadOnlyList<string>> _onFilesDropped;
    private readonly SubclassProc _subclassProc;
    private readonly UIntPtr _subclassId = new(0xDAE1);
    private bool _subclassed;
    private bool _disposed;

    public WindowDropHelper(Window window, Action<IReadOnlyList<string>> onFilesDropped)
    {
        _onFilesDropped = onFilesDropped;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        _subclassProc = WndProc;
        try
        {
            _subclassed = SetWindowSubclass(_hwnd, _subclassProc, _subclassId, IntPtr.Zero);
        }
        catch
        {
            _subclassed = false;
        }
    }

    /// <summary>启用/禁用窗口接收文件拖放</summary>
    public void SetEnabled(bool enabled)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        if (enabled) AllowDropMessagesFromLowerIntegrity();
        try { DragAcceptFiles(_hwnd, enabled); } catch { /* 忽略 */ }
    }

    private void AllowDropMessagesFromLowerIntegrity()
    {
        try
        {
            // 允许普通权限的 explorer.exe 把拖放消息发送给管理员进程
            ChangeWindowMessageFilterEx(_hwnd, WM_DROPFILES, MSGFLT_ALLOW, IntPtr.Zero);
            ChangeWindowMessageFilterEx(_hwnd, WM_COPYDATA, MSGFLT_ALLOW, IntPtr.Zero);
            ChangeWindowMessageFilterEx(_hwnd, WM_COPYGLOBALDATA, MSGFLT_ALLOW, IntPtr.Zero);
        }
        catch
        {
            // 忽略
        }
    }

    private IntPtr WndProc(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        UIntPtr uIdSubclass, IntPtr dwRefData)
    {
        if (msg == WM_DROPFILES)
        {
            try
            {
                var paths = ExtractDroppedPaths(wParam);
                if (paths.Count > 0) _onFilesDropped(paths);
            }
            catch
            {
                // 忽略解析/回调异常，避免影响窗口消息循环
            }
            finally
            {
                try { DragFinish(wParam); } catch { /* 忽略 */ }
            }
            return IntPtr.Zero;
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private static List<string> ExtractDroppedPaths(IntPtr hDrop)
    {
        var result = new List<string>();
        var count = DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
        for (uint i = 0; i < count; i++)
        {
            var length = DragQueryFile(hDrop, i, null, 0);
            if (length == 0) continue;
            var buffer = new StringBuilder((int)length + 1);
            if (DragQueryFile(hDrop, i, buffer, (uint)buffer.Capacity) > 0)
                result.Add(buffer.ToString());
        }
        return result;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            DragAcceptFiles(_hwnd, false);
            if (_subclassed) RemoveWindowSubclass(_hwnd, _subclassProc, _subclassId);
        }
        catch
        {
            // 忽略
        }
    }

    private delegate IntPtr SubclassProc(
        IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam,
        UIntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(
        IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ChangeWindowMessageFilterEx(
        IntPtr hwnd, uint message, uint action, IntPtr pChangeFilterStruct);

    [DllImport("shell32.dll")]
    private static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, uint cch);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(IntPtr hDrop);
}
