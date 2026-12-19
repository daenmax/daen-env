namespace DaenEnv.Services;

/// <summary>
/// 数据目录服务：
/// - 默认数据目录：exe 同级目录下的 data；
/// - 用户可在设置里改成自定义目录（指针保存在 %LocalAppData%\DaenEnv\datadir.txt）；
/// - 默认目录不可写时回退到 %LocalAppData%\DaenEnv\data；
/// - 所有设置、缓存、临时下载、任务记录都在当前数据目录下。
/// </summary>
public static class DataPathService
{
    /// <summary>程序固定 ID（用于互斥体、LocalAppData 目录名）</summary>
    public const string AppId = "DaenEnv";

    private const string DataDirName = "data";
    private const string TempDirName = "temp";
    private const string ConfigDirName = "config";
    private const string DownloadDirName = "download";
    private const string LanguageDirName = "language";
    private const string CacheDirName = "cache";
    private const string UpdateDirName = "update";
    private const string LogsDirName = "logs";
    private const string HostsDirName = "hosts";

    /// <summary>当前数据根目录</summary>
    public static string DataRoot { get; private set; } = "";

    /// <summary>是否因为默认目录不可写而使用了回退目录</summary>
    public static bool IsFallback { get; private set; }

    public static string ConfigDir => Path.Combine(DataRoot, ConfigDirName);
    public static string TempDir => Path.Combine(DataRoot, TempDirName);
    public static string DownloadDir => Path.Combine(DataRoot, DownloadDirName);
    public static string LanguageDir => Path.Combine(DataRoot, LanguageDirName);
    public static string CacheDir => Path.Combine(DataRoot, CacheDirName);
    public static string UpdateDir => Path.Combine(DataRoot, UpdateDirName);
    /// <summary>日志目录（FTP / WebDAV 等进程内服务日志）</summary>
    public static string LogsDir => Path.Combine(DataRoot, LogsDirName);

    /// <summary>HOSTS 备份目录（hosts_备份名）</summary>
    public static string HostsDir => Path.Combine(DataRoot, HostsDirName);

    /// <summary>数据目录指针所在的固定目录（不随自定义数据目录变化）</summary>
    public static string PointerDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppId);

    /// <summary>数据目录指针文件</summary>
    public static string PointerFile => Path.Combine(PointerDir, "datadir.txt");

    /// <summary>提权重启前保存的界面恢复状态文件</summary>
    public static string RestoreStateFile => Path.Combine(PointerDir, "restore.json");

    /// <summary>exe 真实所在目录（单文件发布用 ProcessPath，不能用 AppContext.BaseDirectory）</summary>
    public static string ExeDir =>
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    /// <summary>默认数据目录：exe 同级\data</summary>
    public static string DefaultDataDir => Path.Combine(ExeDir, DataDirName);

    /// <summary>回退数据目录：%LocalAppData%\DaenEnv\data</summary>
    public static string FallbackDataDir => Path.Combine(PointerDir, DataDirName);

    /// <summary>启动时初始化（必须在任何服务读取路径之前调用）</summary>
    public static void Initialize()
    {
        Directory.CreateDirectory(PointerDir);

        var root = "";
        IsFallback = false;

        // 1. 自定义数据目录（指针文件里保存的路径）
        try
        {
            if (File.Exists(PointerFile))
            {
                var custom = File.ReadAllText(PointerFile).Trim();
                if (!string.IsNullOrWhiteSpace(custom) && TryEnsureDirectory(custom))
                {
                    root = Path.GetFullPath(custom);
                }
            }
        }
        catch
        {
            // 指针损坏则忽略，走默认逻辑
        }

        // 2. 默认目录 exe\data
        if (string.IsNullOrEmpty(root))
        {
            if (TryEnsureDirectory(DefaultDataDir))
            {
                root = DefaultDataDir;
            }
            else
            {
                // 3. 回退 %LocalAppData%\DaenEnv\data
                Directory.CreateDirectory(FallbackDataDir);
                root = FallbackDataDir;
                IsFallback = true;
            }
        }

        DataRoot = root;
        EnsureSubDirectories();
    }

    /// <summary>创建当前数据目录的所有子目录</summary>
    public static void EnsureSubDirectories()
    {
        foreach (var dir in new[]
                 {
                     ConfigDir, TempDir, DownloadDir, LanguageDir, CacheDir, UpdateDir, LogsDir, HostsDir
                 })
        {
            try { Directory.CreateDirectory(dir); } catch { /* 忽略 */ }
        }
    }

    /// <summary>尝试创建目录并验证可写</summary>
    public static bool TryEnsureDirectory(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 修改数据目录：把当前数据完整复制到新目录，更新指针。
    /// 目标目录必须为空或不存在；不允许是当前目录的子目录或父目录。
    /// 调用成功后需提示用户重启软件生效。
    /// </summary>
    public static bool TryChangeDataDirectory(string newPath, out string errorMessage)
    {
        errorMessage = "";
        try
        {
            if (string.IsNullOrWhiteSpace(newPath))
            {
                errorMessage = "Settings.Data.DirEmpty";
                return false;
            }

            var target = Path.GetFullPath(newPath.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var current = Path.GetFullPath(DataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (string.Equals(target, current, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Settings.Data.DirSame";
                return false;
            }

            // 防止把父目录/子目录选成目标导致无限复制
            var currentWithSep = current + Path.DirectorySeparatorChar;
            var targetWithSep = target + Path.DirectorySeparatorChar;
            if (targetWithSep.StartsWith(currentWithSep, StringComparison.OrdinalIgnoreCase) ||
                currentWithSep.StartsWith(targetWithSep, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Settings.Data.DirNested";
                return false;
            }

            // 目标目录存在且非空则中止
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            {
                errorMessage = "Settings.Data.DirNotEmpty";
                return false;
            }

            if (!TryEnsureDirectory(target))
            {
                errorMessage = "Settings.Data.DirNoPermission";
                return false;
            }

            CopyDirectory(current, target);

            Directory.CreateDirectory(PointerDir);
            File.WriteAllText(PointerFile, target);
            DataRoot = target;
            EnsureSubDirectories();
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    /// <summary>递归复制目录内容</summary>
    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(dir);
            CopyDirectory(dir, Path.Combine(target, name));
        }
        foreach (var file in Directory.GetFiles(source))
        {
            var name = Path.GetFileName(file);
            File.Copy(file, Path.Combine(target, name), overwrite: true);
        }
    }
}
