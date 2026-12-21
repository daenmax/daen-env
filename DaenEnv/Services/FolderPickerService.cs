using System.Runtime.InteropServices;

namespace DaenEnv.Services;

/// <summary>
/// 原生文件夹选择对话框（Win32 IFileOpenDialog）。
/// 不使用 WinRT FolderPicker：后者在以管理员身份运行时可能无法弹出或直接返回 null；
/// IFileOpenDialog 是系统通用对话框，普通权限与管理员权限下都可用。
/// </summary>
public static class FolderPickerService
{
    private const uint FOS_PICKFOLDERS = 0x00000020;
    private const uint FOS_FORCEFILESYSTEM = 0x00000040;
    private const uint FOS_PATHMUSTEXIST = 0x00000800;
    private const uint FOS_FILEMUSTEXIST = 0x00001000;
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    private static readonly Guid ClsidFileOpenDialog = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
    private static readonly Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    /// <summary>弹出文件夹选择对话框；取消或失败返回 null</summary>
    public static string? PickFolder(IntPtr ownerHwnd, string? initialPath)
    {
        IFileOpenDialog? dialog = null;
        try
        {
            var comType = Type.GetTypeFromCLSID(ClsidFileOpenDialog);
            if (comType == null) return null;
            dialog = (IFileOpenDialog)Activator.CreateInstance(comType)!;

            dialog.GetOptions(out var options);
            dialog.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);

            var title = LocalizationService.Tr("Common.ChooseFolder");
            if (!string.IsNullOrWhiteSpace(title) && title != "Common.ChooseFolder")
                dialog.SetTitle(title);

            var initialFolder = ResolveInitialFolder(initialPath);
            if (initialFolder != null)
            {
                try { dialog.SetFolder(initialFolder); }
                catch { /* 初始目录不可用时使用系统默认位置 */ }
                finally { ReleaseComObject(initialFolder); }
            }

            // 取消时返回 HRESULT_FROM_WIN32(ERROR_CANCELLED)，不抛异常
            if (dialog.Show(ownerHwnd) != 0) return null;

            dialog.GetResult(out var result);
            if (result == null) return null;
            try
            {
                result.GetDisplayName(SIGDN_FILESYSPATH, out var pathPtr);
                if (pathPtr == IntPtr.Zero) return null;
                try
                {
                    return Marshal.PtrToStringUni(pathPtr);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pathPtr);
                }
            }
            finally
            {
                ReleaseComObject(result);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (dialog != null) ReleaseComObject(dialog);
        }
    }

    /// <summary>弹出文件选择对话框；取消或失败返回 null</summary>
    public static string? PickFile(IntPtr ownerHwnd, string? initialPath, string? title = null)
    {
        IFileOpenDialog? dialog = null;
        try
        {
            var comType = Type.GetTypeFromCLSID(ClsidFileOpenDialog);
            if (comType == null) return null;
            dialog = (IFileOpenDialog)Activator.CreateInstance(comType)!;

            dialog.GetOptions(out var options);
            dialog.SetOptions(options | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_FILEMUSTEXIST);

            if (!string.IsNullOrWhiteSpace(title))
                dialog.SetTitle(title);

            var initialFolder = ResolveInitialFolder(initialPath);
            if (initialFolder != null)
            {
                try { dialog.SetFolder(initialFolder); }
                catch { /* 初始目录不可用时使用系统默认位置 */ }
                finally { ReleaseComObject(initialFolder); }
            }

            if (dialog.Show(ownerHwnd) != 0) return null;

            dialog.GetResult(out var result);
            if (result == null) return null;
            try
            {
                result.GetDisplayName(SIGDN_FILESYSPATH, out var pathPtr);
                if (pathPtr == IntPtr.Zero) return null;
                try
                {
                    return Marshal.PtrToStringUni(pathPtr);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pathPtr);
                }
            }
            finally
            {
                ReleaseComObject(result);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (dialog != null) ReleaseComObject(dialog);
        }
    }

    private static IShellItem? ResolveInitialFolder(string? initialPath)
    {
        if (string.IsNullOrWhiteSpace(initialPath)) return null;
        try
        {
            var raw = initialPath.Trim().Trim('"');
            var dir = Directory.Exists(raw) ? raw : Path.GetDirectoryName(raw);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
            var iid = IidShellItem;
            SHCreateItemFromParsingName(dir, IntPtr.Zero, ref iid, out var item);
            return item;
        }
        catch
        {
            return null;
        }
    }

    private static void ReleaseComObject(object? value)
    {
        if (value == null) return;
        try { Marshal.FinalReleaseComObject(value); } catch { /* 忽略 */ }
    }

    #region COM 接口与 Win32 导入

    // 方法顺序必须与 shobjidl_core.h 中的 vtable 完全一致
    [ComImport]
    [Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig]
        int Show(IntPtr parent);

        void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(IntPtr pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder([MarshalAs(UnmanagedType.Interface)] IShellItem psi);
        void SetFolder([MarshalAs(UnmanagedType.Interface)] IShellItem psi);
        void GetFolder([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
        void GetCurrentSelection([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName(out IntPtr pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
        void AddPlace([MarshalAs(UnmanagedType.Interface)] IShellItem psi, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr pFilter);
    }

    [ComImport]
    [Guid("d57c7288-d4ad-4768-be02-9d969532d960")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig]
        int Show(IntPtr parent);

        void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(IntPtr pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder([MarshalAs(UnmanagedType.Interface)] IShellItem psi);
        void SetFolder([MarshalAs(UnmanagedType.Interface)] IShellItem psi);
        void GetFolder([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
        void GetCurrentSelection([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName(out IntPtr pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
        void AddPlace([MarshalAs(UnmanagedType.Interface)] IShellItem psi, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr pFilter);
        void GetResults(out IntPtr ppenum);
        void GetSelectedItems(out IntPtr ppsai);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare([MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint hint, out int piOrder);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

    #endregion
}
