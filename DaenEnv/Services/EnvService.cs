using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DaenEnv.Services;

/// <summary>
/// 系统环境变量服务：读写系统级（Machine）的 JAVA_HOME 和 Path。
/// 直接操作注册表以保留 Path 的 REG_EXPAND_SZ 类型，避免破坏其他 %变量%。
/// </summary>
public static class EnvService
{
    private const string EnvironmentKeyPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string JavaHomeName = "JAVA_HOME";
    private const string PathName = "Path";
    private const string JavaBinSuffix = @"\bin";
    private const string JavaHomeBinEntry = @"%JAVA_HOME%\bin";

    /// <summary>获取系统级 JAVA_HOME（未设置返回空串）</summary>
    public static string GetJavaHome()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(EnvironmentKeyPath, writable: false);
            var value = key?.GetValue(JavaHomeName, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            return value?.Trim() ?? "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// 设置默认 JDK：更新系统环境变量 JAVA_HOME，并确保 Path 中包含 %JAVA_HOME%\bin。
    /// 调用前必须已确认有管理员权限。
    /// </summary>
    public static void SetDefaultJavaHome(string jdkDirectory)
    {
        if (string.IsNullOrWhiteSpace(jdkDirectory))
            throw new ArgumentException("JDK directory is empty", nameof(jdkDirectory));

        var normalizedJdk = Path.GetFullPath(jdkDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        using var key = Registry.LocalMachine.OpenSubKey(EnvironmentKeyPath, writable: true)
            ?? throw new InvalidOperationException("Cannot open system environment registry key.");

        key.SetValue(JavaHomeName, normalizedJdk, RegistryValueKind.String);

        var pathValue = key.GetValue(PathName, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        var pathKind = RegistryValueKind.ExpandString;
        try
        {
            var kind = key.GetValueKind(PathName);
            if (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString)
                pathKind = kind;
        }
        catch
        {
            // 值不存在时按 ExpandString 写入
        }

        var entries = pathValue.Split(';', StringSplitOptions.TrimEntries)
            .Where(e => e.Length > 0)
            .ToList();

        var hasJavaBin = entries.Any(e =>
            e.TrimEnd('\\', '/').Equals(JavaHomeBinEntry, StringComparison.OrdinalIgnoreCase));

        if (!hasJavaBin)
        {
            entries.Add(JavaHomeBinEntry);
            var newPath = string.Join(';', entries);
            key.SetValue(PathName, newPath, pathKind);
        }

        BroadcastEnvironmentChange();
    }

    /// <summary>判断目录是否为当前默认（JAVA_HOME 指向它）</summary>
    public static bool IsDefaultJavaHome(string jdkDirectory)
    {
        var current = GetJavaHome();
        if (string.IsNullOrWhiteSpace(current)) return false;
        try
        {
            var a = Path.GetFullPath(current).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var b = Path.GetFullPath(jdkDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>广播 WM_SETTINGCHANGE，让资源管理器等感知环境变量变化</summary>
    private static void BroadcastEnvironmentChange()
    {
        const int HWND_BROADCAST = 0xFFFF;
        const int WM_SETTINGCHANGE = 0x001A;
        const int SMTO_ABORTIFHUNG = 0x0002;
        try
        {
            SendMessageTimeout(new IntPtr(HWND_BROADCAST), WM_SETTINGCHANGE,
                IntPtr.Zero, "Environment", SMTO_ABORTIFHUNG, 3000, out _);
        }
        catch
        {
            // 广播失败不影响已写入的注册表
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint Msg, IntPtr wParam, string lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
}
