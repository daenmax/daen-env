using System.Drawing;
using System.Runtime.InteropServices;
using DaenEnv.Services;
using Microsoft.UI.Xaml;

namespace DaenEnv.Views;

/// <summary>
/// 窗口/任务栏图标设置：
/// 按尺寸分别创建 16x16（ICON_SMALL）与 32x32（ICON_BIG）图标句柄，
/// 通过 WM_SETICON 与窗口类图标（GCLP_HICON/SM）设置，确保任务栏和 Alt+Tab/预览窗口显示正确图标。
/// 返回的 IconHandles 必须由窗口长期持有，避免句柄被 GC 回收。
/// </summary>
public static class WindowIconHelper
{
    private const uint WM_SETICON = 0x0080;
    private static readonly IntPtr ICON_SMALL = IntPtr.Zero;
    private static readonly IntPtr ICON_BIG = (IntPtr)1;
    private const int GCLP_HICON = -14;
    private const int GCLP_HICONSM = -34;

    public sealed class IconHandles : IDisposable
    {
        public Icon? Small { get; init; }
        public Icon? Big { get; init; }

        public void Dispose()
        {
            try { Small?.Dispose(); } catch { /* 忽略 */ }
            try { Big?.Dispose(); } catch { /* 忽略 */ }
        }
    }

    public static IconHandles? Apply(Window window)
    {
        try
        {
            var iconPath = IconHelper.EnsureAppIconExtracted();
            if (string.IsNullOrEmpty(iconPath)) return null;

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            using var fs = File.OpenRead(iconPath);
            var small = new Icon(fs, 16, 16);
            fs.Position = 0;
            var big = new Icon(fs, 32, 32);

            SendMessage(hwnd, WM_SETICON, ICON_SMALL, small.Handle);
            SendMessage(hwnd, WM_SETICON, ICON_BIG, big.Handle);
            SetClassLongPtr(hwnd, GCLP_HICON, big.Handle);
            SetClassLongPtr(hwnd, GCLP_HICONSM, small.Handle);
            return new IconHandles { Small = small, Big = big };
        }
        catch
        {
            return null;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
    private static extern IntPtr SetClassLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
}
