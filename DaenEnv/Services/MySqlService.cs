using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>MySQL 端口已被其他进程占用时抛出的异常（界面据此显示友好提示）</summary>
public sealed class MySqlPortOccupiedException : Exception
{
    public int Port { get; }

    public MySqlPortOccupiedException(int port)
        : base($"Port {port} is already in use.")
    {
        Port = port;
    }
}

/// <summary>
/// MySQL 模块服务：
/// - 拉取远端 db.json（经代理 / GitHub 加速）并缓存；
/// - 扫描 MySQL 安装根目录识别已安装版本；
/// - 解压 zip 到 &lt;安装根目录&gt;\&lt;版本&gt;，生成 my.ini 并执行初始化（--initialize-insecure）与设置 root 密码；
/// - 启动/停止实例、读取状态/端口/字符集/日志；
/// - 修改端口、常用配置、原始配置文件、root 密码；
/// - 卸载（停止并删除安装目录）。
/// 初始化流程参考“素材/mysql相关文件”里的初始化、启动、停止脚本。
/// </summary>
public sealed class MySqlService
{
    /// <summary>db.json 原始地址（统一由 DbCatalogService 加载缓存）</summary>
    public const string CatalogRawUrl = DbCatalogService.CatalogRawUrl;

    public const string ExtensionsDirName = "Extensions";
    public const string MySqlDirName = "MySQL";

    /// <summary>本软件连接 MySQL 使用的账号（root@localhost）</summary>
    public const string RootConnectionAccount = "root@localhost";

    /// <summary>启动等待端口就绪的最长时间（毫秒）</summary>
    private const int StartReadyTimeoutMs = 30000;
    private const int PollIntervalMs = 250;
    private const int PasswordRetryCount = 3;
    private const int PasswordRetryDelayMs = 3000;
    private const int ProcessStopTimeoutMs = 6000;

    /// <summary>mysql 客户端（执行 SQL / 查询）的连接超时（秒）</summary>
    private const int ClientConnectTimeoutSeconds = 10;

    /// <summary>mysqladmin（关闭服务）的连接超时（秒）</summary>
    private const int AdminConnectTimeoutSeconds = 5;

    /// <summary>mysql 客户端“连不上服务器”的错误标记（ERROR 2003: Can't connect to MySQL server）</summary>
    private const string ConnectErrorMarker = "ERROR 2003";

    /// <summary>批量读取用户授权时每一行的类型标记：按库授权</summary>
    private const string GrantRowDatabase = "DB";

    /// <summary>批量读取用户授权时每一行的类型标记：全局权限</summary>
    private const string GrantRowGlobal = "GLOBAL";

    /// <summary>批量读取用户授权时每一行的类型标记：没有任何全局权限的账号（占位，保证每个账号都有条目）</summary>
    private const string GrantRowAccount = "ACCOUNT";

    /// <summary>information_schema 中 GRANTEE 列的格式：'用户名'@'主机'（名字里的单引号写成两个单引号）</summary>
    private static readonly Regex GranteeRegex = new(
        @"^\s*'(?<user>(?:[^']|'')*)'@'(?<host>(?:[^']|'')*)'\s*$", RegexOptions.Compiled);

    public static MySqlService Instance { get; } = new();

    private readonly object _metaLock = new();
    private Dictionary<string, MySqlInstanceMeta>? _metaMap;

    /// <summary>数据加载成功或失败后触发（转发自共享的 DbCatalogService）</summary>
    public event Action? CatalogChanged
    {
        add => DbCatalogService.Instance.CatalogChanged += value;
        remove => DbCatalogService.Instance.CatalogChanged -= value;
    }

    /// <summary>最近一次数据库版本目录加载错误（成功时为空）</summary>
    public string LastError => DbCatalogService.Instance.LastError;

    /// <summary>是否已完成过一次加载尝试（无论成功失败）</summary>
    public bool HasLoaded => DbCatalogService.Instance.HasLoaded;

    /// <summary>当前 db.json 数据（未加载成功时为 null）</summary>
    public DbCatalog? Catalog => DbCatalogService.Instance.Catalog;

    private string MetaFile => Path.Combine(DataPathService.ConfigDir, "mysql.json");

    /// <summary>默认 MySQL 安装根目录：exe 同级目录\Extensions\MySQL</summary>
    public static string DefaultInstallDir =>
        Path.Combine(DataPathService.ExeDir, ExtensionsDirName, MySqlDirName);

    /// <summary>当前生效的 MySQL 安装根目录（设置里留空则使用默认目录；目录为空或含不可用特殊字符时返回空串）</summary>
    public string ResolveInstallRoot()
    {
        var custom = SettingsService.Instance.Settings.MySqlInstallDir?.Trim() ?? "";
        if (custom.Length > 0)
        {
            if (!InstallPathValidator.IsValid(custom, out _)) return "";
            try
            {
                return Path.GetFullPath(custom).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return "";
            }
        }

        var defaultDir = DefaultInstallDir;
        if (!InstallPathValidator.IsValid(defaultDir, out _)) return "";
        try
        {
            return Path.GetFullPath(defaultDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return "";
        }
    }

    #region 远端目录加载

    /// <summary>后台加载 db.json（统一由 DbCatalogService 加载与缓存）</summary>
    public Task EnsureCatalogLoadedAsync(bool force = false)
    {
        return DbCatalogService.Instance.EnsureCatalogLoadedAsync(force);
    }

    /// <summary>当前可下载的 MySQL 版本列表（保持 db.json 中的顺序）</summary>
    public List<MySqlDownload> GetDownloads()
    {
        var result = new List<MySqlDownload>();
        var catalog = Catalog;
        if (catalog == null) return result;

        foreach (var (version, url) in catalog.MySql)
        {
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url)) continue;
            result.Add(new MySqlDownload { Version = version, Url = url });
        }
        return result;
    }

    /// <summary>按版本号查找下载信息</summary>
    public MySqlDownload? FindDownload(string version)
    {
        return GetDownloads().FirstOrDefault(d =>
            d.Version.Equals(version, StringComparison.OrdinalIgnoreCase));
    }

    #endregion

    #region 元数据（root 密码 / 安装时间）

    private MySqlInstanceMeta GetMeta(string installPath)
    {
        var key = NormalizeKey(installPath);
        lock (_metaLock)
        {
            EnsureMetaLoadedLocked();
            if (_metaMap!.TryGetValue(key, out var meta))
            {
                return new MySqlInstanceMeta
                {
                    RootPassword = string.IsNullOrEmpty(meta.RootPassword)
                        ? MySqlDefaults.DefaultRootPassword
                        : meta.RootPassword,
                    InstalledAt = meta.InstalledAt,
                    UserPasswords = CopyPasswords(meta.UserPasswords)
                };
            }
            return new MySqlInstanceMeta();
        }
    }

    private void SaveMeta(string installPath, MySqlInstanceMeta meta)
    {
        var key = NormalizeKey(installPath);
        lock (_metaLock)
        {
            EnsureMetaLoadedLocked();
            _metaMap![key] = new MySqlInstanceMeta
            {
                RootPassword = meta.RootPassword,
                InstalledAt = meta.InstalledAt,
                UserPasswords = CopyPasswords(meta.UserPasswords)
            };
            try
            {
                var store = new JsonStore<Dictionary<string, MySqlInstanceMeta>>(MetaFile);
                store.Save(_metaMap);
            }
            catch
            {
                // 元数据保存失败不阻塞主流程
            }
        }
    }

    private static Dictionary<string, string> CopyPasswords(Dictionary<string, string>? source)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source == null) return result;
        foreach (var (key, value) in source)
            result[key] = value;
        return result;
    }

    /// <summary>
    /// 元数据 / 授权映射中标识一个账号的键：user@host（全部小写）。
    /// 服务层与界面层都必须用这个方法算键，保证两边能对上。
    /// </summary>
    public static string UserMetaKey(string user, string host) =>
        $"{user}@{host}".ToLowerInvariant();

    /// <summary>读取本软件保存的用户明文密码（外部用户或未记录返回 null）</summary>
    public string? GetStoredUserPassword(string installPath, string user, string host)
    {
        var meta = GetMeta(installPath);
        return meta.UserPasswords.TryGetValue(UserMetaKey(user, host), out var password)
            ? password
            : null;
    }

    /// <summary>是否属于需要隐藏的 MySQL 默认账号</summary>
    public static bool IsHiddenDefaultUser(MySqlUserInfo user)
    {
        var name = user.User.ToLowerInvariant();
        return name is "root" or "mysql.sys" or "mysql.session" or "mysql.infoschema";
    }

    private void RemoveMeta(string installPath)
    {
        var key = NormalizeKey(installPath);
        lock (_metaLock)
        {
            EnsureMetaLoadedLocked();
            if (!_metaMap!.Remove(key)) return;
            try
            {
                var store = new JsonStore<Dictionary<string, MySqlInstanceMeta>>(MetaFile);
                store.Save(_metaMap);
            }
            catch
            {
                // 忽略
            }
        }
    }

    private void EnsureMetaLoadedLocked()
    {
        if (_metaMap != null) return;
        try
        {
            if (File.Exists(MetaFile))
            {
                var store = new JsonStore<Dictionary<string, MySqlInstanceMeta>>(MetaFile);
                _metaMap = store.Load() ?? new Dictionary<string, MySqlInstanceMeta>();
            }
            else
            {
                _metaMap = new Dictionary<string, MySqlInstanceMeta>();
            }
        }
        catch
        {
            _metaMap = new Dictionary<string, MySqlInstanceMeta>();
        }
    }

    private static string NormalizeKey(string path)
    {
        try
        {
            return Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .ToLowerInvariant();
        }
        catch
        {
            return path.Trim().TrimEnd('\\', '/').ToLowerInvariant();
        }
    }

    #endregion

    #region 扫描与状态读取

    /// <summary>
    /// 扫描 MySQL 安装根目录，返回已安装的实例列表（按 db.json 版本顺序）。
    /// 判定：目录下存在 bin\mysqld.exe，优先匹配 &lt;根目录&gt;\&lt;版本号&gt;，
    /// 也兼容目录名包含版本号的一级子目录（例如手动解压的 mysql-8.4.13.1-winx64）。
    /// </summary>
    public List<InstalledMySql> ScanInstalled()
    {
        var result = new List<InstalledMySql>();
        var downloads = GetDownloads();
        if (downloads.Count == 0) return result;

        var root = ResolveInstallRoot();
        if (!Directory.Exists(root)) return result;

        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var download in downloads)
        {
            var path = FindInstalledPath(root, download.Version, usedPaths);
            if (string.IsNullOrEmpty(path)) continue;
            usedPaths.Add(path);
            result.Add(BuildInstalledInfo(download.Version, path));
        }
        return result;
    }

    private static string FindInstalledPath(string root, string version, HashSet<string> usedPaths)
    {
        var direct = Path.Combine(root, version);
        if (File.Exists(Path.Combine(direct, MySqlDefaults.BinDirName, MySqlDefaults.MysqldExeName)))
        {
            if (!usedPaths.Contains(direct)) return direct;
        }

        try
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                if (usedPaths.Contains(dir)) continue;
                if (!Path.GetFileName(dir).Contains(version, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(Path.Combine(dir, MySqlDefaults.BinDirName, MySqlDefaults.MysqldExeName)))
                    return dir;
            }
        }
        catch
        {
            // 忽略扫描异常
        }
        return "";
    }

    private InstalledMySql BuildInstalledInfo(string version, string installPath)
    {
        var configContent = TryReadConfig(installPath);
        var port = ParsePort(configContent);
        var recommendedCharset = GetRecommendedCharset(version);
        var charset = IniDocument.GetValue(configContent, "mysqld", "character-set-server", recommendedCharset);
        if (string.IsNullOrWhiteSpace(charset)) charset = recommendedCharset;
        var bind = IniDocument.GetValue(configContent, "mysqld", "bind-address", "*");
        if (string.IsNullOrWhiteSpace(bind)) bind = "*";

        var dataDir = GetDataDir(installPath);
        var logPath = GetLogPath(installPath);
        var meta = GetMeta(installPath);
        var installedAt = meta.InstalledAt;
        if (string.IsNullOrWhiteSpace(installedAt))
        {
            try { installedAt = Directory.GetCreationTime(installPath).ToString("yyyy-MM-dd HH:mm"); }
            catch { installedAt = ""; }
        }

        return new InstalledMySql
        {
            Version = version,
            InstallPath = installPath,
            Port = port,
            IsRunning = IsRunning(installPath),
            IsInitialized = IsDataInitialized(installPath, dataDir),
            InstalledAt = installedAt,
            RootPassword = meta.RootPassword,
            Charset = charset,
            Bind = bind,
            DataDir = dataDir,
            ConfigPath = GetConfigPath(installPath),
            LogPath = logPath,
            Source = "MySql.Detail.SourceValue"
        };
    }

    /// <summary>某个版本是否已安装（存在 bin\mysqld.exe）</summary>
    public bool IsInstalled(string version)
    {
        return ScanInstalled().Any(i => i.Version.Equals(version, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>判断实例是否正在运行（pid 文件优先，其次按 mysqld 进程路径匹配）</summary>
    public bool IsRunning(string installPath)
    {
        return TryGetRunningPid(installPath) > 0;
    }

    private int TryGetRunningPid(string installPath)
    {
        var pidFile = GetPidFile(installPath);
        if (File.Exists(pidFile))
        {
            try
            {
                var text = File.ReadAllText(pidFile).Trim();
                if (int.TryParse(text, out var pid) && IsMysqldAlive(pid))
                    return pid;
            }
            catch
            {
                // pid 文件读取失败，走进程扫描
            }
        }

        try
        {
            foreach (var process in Process.GetProcessesByName("mysqld"))
            {
                try
                {
                    var file = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(file) && IsPathUnder(file, installPath))
                        return process.Id;
                }
                catch
                {
                    // 进程权限不足无法读取路径时跳过
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch
        {
            // 忽略进程枚举失败
        }
        return 0;
    }

    private static bool IsMysqldAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited &&
                   process.ProcessName.Equals("mysqld", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPathUnder(string filePath, string directory)
    {
        try
        {
            var file = Path.GetFullPath(filePath);
            var dir = Path.GetFullPath(directory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return file.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>读取实例端口（my.ini 无配置时返回默认 3306）</summary>
    public int GetPort(string installPath)
    {
        return ParsePort(TryReadConfig(installPath));
    }

    private static int ParsePort(string configContent)
    {
        var text = IniDocument.GetValue(configContent, "mysqld", "port", "");
        if (int.TryParse(text, out var port) &&
            port >= MySqlDefaults.MinPort && port <= MySqlDefaults.MaxPort)
        {
            return port;
        }
        return MySqlDefaults.DefaultPort;
    }

    /// <summary>配置文件路径 my.ini</summary>
    public string GetConfigPath(string installPath) =>
        Path.Combine(installPath, MySqlDefaults.IniFileName);

    /// <summary>数据目录（优先读 my.ini 的 datadir）</summary>
    public string GetDataDir(string installPath)
    {
        var content = TryReadConfig(installPath);
        var configured = IniDocument.GetValue(content, "mysqld", "datadir", "");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var resolved = ResolveIniPath(installPath, configured);
            if (!string.IsNullOrEmpty(resolved)) return resolved;
        }
        return Path.Combine(installPath, MySqlDefaults.DataDirName);
    }

    /// <summary>错误日志路径（优先读 my.ini 的 log-error）</summary>
    public string GetLogPath(string installPath)
    {
        var content = TryReadConfig(installPath);
        var configured = IniDocument.GetValue(content, "mysqld", "log-error", "");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var resolved = ResolveIniPath(installPath, configured);
            if (!string.IsNullOrEmpty(resolved)) return resolved;
        }
        return Path.Combine(installPath, MySqlDefaults.ErrorLogFileName);
    }

    /// <summary>pid 文件路径（优先读 my.ini 的 pid-file）</summary>
    private string GetPidFile(string installPath)
    {
        var content = TryReadConfig(installPath);
        var configured = IniDocument.GetValue(content, "mysqld", "pid-file", "");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var resolved = ResolveIniPath(installPath, configured);
            if (!string.IsNullOrEmpty(resolved)) return resolved;
        }
        return Path.Combine(installPath, MySqlDefaults.PidFileName);
    }

    /// <summary>读取配置项（[mysqld] 节）</summary>
    public string GetConfigValue(string installPath, string key, string defaultValue = "")
    {
        return IniDocument.GetValue(TryReadConfig(installPath), "mysqld", key, defaultValue);
    }

    private static string TryReadConfig(string installPath)
    {
        try
        {
            var file = Path.Combine(installPath, MySqlDefaults.IniFileName);
            return File.Exists(file) ? File.ReadAllText(file) : "";
        }
        catch
        {
            return "";
        }
    }

    private static bool IsDataInitialized(string installPath, string dataDir)
    {
        try
        {
            if (!Directory.Exists(dataDir)) return false;
            return File.Exists(Path.Combine(dataDir, "auto.cnf")) ||
                   Directory.Exists(Path.Combine(dataDir, "mysql"));
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveIniPath(string baseDir, string value)
    {
        try
        {
            var normalized = value.Trim().Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized)) return Path.GetFullPath(normalized);
            return Path.GetFullPath(Path.Combine(baseDir, normalized));
        }
        catch
        {
            return "";
        }
    }

    #endregion

    #region 配置文件生成与读写

    /// <summary>确保 my.ini 存在（不存在则按默认模板生成；存在则修正路径引号）</summary>
    public string EnsureConfigFile(string installPath, string? version = null)
    {
        Directory.CreateDirectory(installPath);
        var file = GetConfigPath(installPath);
        if (!File.Exists(file))
        {
            version ??= Path.GetFileName(installPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            File.WriteAllText(file, BuildDefaultConfig(installPath, version, MySqlDefaults.DefaultPort),
                new UTF8Encoding(false));
        }
        else
        {
            NormalizeConfigPaths(file);
        }
        return file;
    }

    /// <summary>
    /// 给旧版本生成的 my.ini 补上路径引号：
    /// MySQL 配置里未加引号的 # / ; 会被当成注释，导致 basedir/datadir 被截断
    /// （例如路径 D:/code/c#/... 会被解析成 D:/code/c）。
    /// </summary>
    private static void NormalizeConfigPaths(string file)
    {
        try
        {
            var content = File.ReadAllText(file);
            // 修复 WinUI TextBox 可能产生的单独 \r 换行
            var normalizedLines = content.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
            var original = content;
            if (normalizedLines != content) content = normalizedLines;
            foreach (var key in new[] { "basedir", "datadir", "log-error", "pid-file" })
            {
                var value = IniDocument.GetValue(content, "mysqld", key, "");
                if (string.IsNullOrWhiteSpace(value)) continue;
                // 只有值里含空白/注释符号时才需要重新加引号
                if (value.Any(c => c is ' ' or '\t' or '#' or ';'))
                {
                    content = IniDocument.SetValue(content, "mysqld", key, value);
                }
            }
            if (content != original)
                File.WriteAllText(file, content, new UTF8Encoding(false));
        }
        catch
        {
            // 修正失败不影响后续流程
        }
    }

    /// <summary>按素材初始化脚本生成默认 my.ini 内容</summary>
    private static string BuildDefaultConfig(string installPath, string version, int port)
    {
        var forward = Path.GetFullPath(installPath).Replace('\\', '/').TrimEnd('/');
        var dataForward = forward + "/" + MySqlDefaults.DataDirName;
        var includeInnoDbLogFileSize = !IsVersionAtLeast95(version);
        // 按 MySQL 版本使用推荐的字符集/排序规则：
        // 8.0+ 官方默认 utf8mb4 / utf8mb4_0900_ai_ci；5.7 使用 utf8mb4 / utf8mb4_unicode_ci
        var recommendedCharset = GetRecommendedCharset(version);
        var recommendedCollation = GetRecommendedCollation(version);
        var sb = new StringBuilder();

        sb.AppendLine("[mysql]");
        sb.AppendLine($"default-character-set={recommendedCharset}");
        sb.AppendLine();
        sb.AppendLine("[mysqld]");
        sb.AppendLine($"port={port}");
        // 监听地址：8.0.13+ 支持写多个地址，默认同时监听 IPv4 / IPv6 回环（原因见 GetDefaultBindAddress）
        sb.AppendLine($"bind-address={GetDefaultBindAddress(version)}");
        // basedir / datadir 必须加引号：路径里可能包含 #、; 或空格，MySQL 配置会把这些字符当注释/分隔
        sb.AppendLine($"basedir=\"{forward}/\"");
        sb.AppendLine($"datadir=\"{dataForward}/\"");
        sb.AppendLine($"character-set-server={recommendedCharset}");
        sb.AppendLine("default-storage-engine=InnoDB");
        sb.AppendLine("max_connections=1000");
        sb.AppendLine($"collation-server={recommendedCollation}");
        sb.AppendLine($"init_connect='SET NAMES {recommendedCharset}'");
        sb.AppendLine("innodb_buffer_pool_size=64M");
        sb.AppendLine("innodb_flush_log_at_trx_commit=1");
        sb.AppendLine("innodb_lock_wait_timeout=120");
        sb.AppendLine("innodb_log_buffer_size=4M");
        if (includeInnoDbLogFileSize)
            sb.AppendLine("innodb_log_file_size=256M"); // 9.5.0 及之后已移除该参数，不写入
        sb.AppendLine("interactive_timeout=120");
        sb.AppendLine("join_buffer_size=2M");
        sb.AppendLine("key_buffer_size=32M");
        // 注意：log-error / pid-file 必须放在 data 目录之外！
        // MySQL 9.7 在 --initialize 时会先创建错误日志文件，如果日志写在 data 目录里，
        // 随后校验“data 目录必须为空”时会因该日志文件而直接中止初始化（MY-010457 / MY-013236）。
        sb.AppendLine($"log-error=\"{forward}/{MySqlDefaults.ErrorLogFileName}\"");
        sb.AppendLine("log_error_verbosity=1");
        sb.AppendLine("max_allowed_packet=16M");
        sb.AppendLine("max_heap_table_size=64M");
        sb.AppendLine("myisam_max_sort_file_size=64G");
        sb.AppendLine("myisam_sort_buffer_size=32M");
        sb.AppendLine("read_buffer_size=512kb");
        sb.AppendLine("read_rnd_buffer_size=4M");
        sb.AppendLine("server_id=1");
        sb.AppendLine("skip-external-locking=on");
        sb.AppendLine("sort_buffer_size=256kb");
        sb.AppendLine("table_open_cache=256");
        sb.AppendLine("thread_cache_size=16");
        sb.AppendLine("tmp_table_size=64M");
        sb.AppendLine("wait_timeout=120");
        // 额外写入 pid-file，便于本软件可靠判断/停止对应版本的实例
        sb.AppendLine($"pid-file=\"{forward}/{MySqlDefaults.PidFileName}\"");
        sb.AppendLine();
        sb.AppendLine("[client]");
        sb.AppendLine($"port={port}");
        sb.AppendLine($"default-character-set={recommendedCharset}");

        return sb.ToString();
    }

    /// <summary>是否支持逗号分隔的多个 bind-address（MySQL 8.0.13+ 才支持）</summary>
    public static bool SupportsMultipleBindAddresses(string? version)
    {
        var parts = (version ?? "").Split('.', StringSplitOptions.RemoveEmptyEntries);
        var major = parts.Length > 0 && int.TryParse(parts[0], out var m) ? m : 0;
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;
        var patch = parts.Length > 2 && int.TryParse(parts[2], out var p) ? p : 0;
        return major > 8 || (major == 8 && (minor > 0 || patch >= 13));
    }

    /// <summary>
    /// 新装实例的默认监听地址：
    /// - 8.0.13+：127.0.0.1 和 ::1 两个回环地址都监听；
    /// - 旧版本（如 5.7）只支持一个地址，只能监听 127.0.0.1。
    ///
    /// 为什么要同时监听 ::1：Windows 上客户端（mysql.exe、Navicat 等）用 localhost 连接时，
    /// 会优先尝试 IPv6 的 ::1；服务端若只监听 IPv4，客户端要等 ::1 连接失败后才回退到 127.0.0.1。
    /// 这个失败在部分机器上（安全软件拦截回环连接）要 2 秒左右才返回，每次连接都会白白慢 2 秒。
    /// </summary>
    public static string GetDefaultBindAddress(string? version)
    {
        return SupportsMultipleBindAddresses(version) && IsIpv6LoopbackBindable()
            ? MySqlDefaults.LoopbackIPv4 + MySqlDefaults.BindAddressSeparator + MySqlDefaults.LoopbackIPv6
            : MySqlDefaults.LoopbackIPv4;
    }

    /// <summary>
    /// 本机的 IPv6 回环地址 ::1 是否可用（尝试绑定一个临时 socket）。
    /// 极少数机器通过注册表整体禁用了 IPv6（连 ::1 都没有），这时 my.ini 若写了 ::1 会导致 mysqld 绑定失败起不来。
    /// </summary>
    private static bool IsIpv6LoopbackBindable()
    {
        try
        {
            using var probe = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
            probe.Bind(new IPEndPoint(IPAddress.IPv6Loopback, 0));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 根据 my.ini 的 bind-address 推断本软件连接该实例时应使用的主机地址（配合 --host 参数使用）。
    /// 不指定 host 时 mysql 客户端连接 localhost，会先走 ::1 再回退（原因见 GetDefaultBindAddress）；
    /// 这里直接选中服务端真正在监听的地址，让每条 SQL 的连接都能瞬间完成。
    /// </summary>
    public static string ResolveClientHost(string installPath)
    {
        var bind = IniDocument.GetValue(TryReadConfig(installPath), "mysqld", "bind-address", "");
        var tokens = bind.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        // 没写 bind-address：MySQL 默认监听 *（所有地址），走 IPv4 回环即可
        if (tokens.Length == 0) return MySqlDefaults.LoopbackIPv4;

        // 含 IPv4 回环 / 全部地址（*、0.0.0.0）/ 双栈 :: / 主机名 localhost：都优先走 IPv4 回环
        // （:: 在 Windows 上是 IPv4+IPv6 双栈监听，127.0.0.1 也能连上）
        var preferIPv4 = tokens.Any(t =>
            t is "*" or "0.0.0.0" or "::" ||
            t.Equals(MySqlDefaults.LoopbackIPv4, StringComparison.OrdinalIgnoreCase) ||
            t.Equals("localhost", StringComparison.OrdinalIgnoreCase));
        if (preferIPv4) return MySqlDefaults.LoopbackIPv4;

        // 只监听 IPv6 回环
        if (tokens.Any(t => t.Equals(MySqlDefaults.LoopbackIPv6, StringComparison.OrdinalIgnoreCase)))
            return MySqlDefaults.LoopbackIPv6;

        // 只监听某个具体的网卡地址（如局域网 IP）：直接连该地址
        return tokens[0];
    }

    /// <summary>
    /// ResolveClientHost 选的地址连不上时可以换用的另一个回环地址。
    /// 用于兜底 bind-address 写成主机名（如 localhost）时服务端实际只监听 IPv6 的情况；
    /// 具体的网卡地址没有备选，返回 null。
    /// </summary>
    private static string? GetAlternateClientHost(string primaryHost)
    {
        if (primaryHost.Equals(MySqlDefaults.LoopbackIPv6, StringComparison.OrdinalIgnoreCase))
            return MySqlDefaults.LoopbackIPv4;
        if (primaryHost.Equals(MySqlDefaults.LoopbackIPv4, StringComparison.OrdinalIgnoreCase))
            return MySqlDefaults.LoopbackIPv6;
        return null;
    }

    /// <summary>
    /// 判断版本是否 >= 8.0（用于数据库默认排序规则推荐：
    /// MySQL 8.0+ 推荐 utf8mb4_0900_ai_ci，5.7 推荐 utf8mb4_unicode_ci）。
    /// </summary>
    public static bool IsVersionAtLeast80(string? version)
    {
        var parts = (version ?? "").Split('.', StringSplitOptions.RemoveEmptyEntries);
        var major = parts.Length > 0 && int.TryParse(parts[0], out var m) ? m : 0;
        return major >= 8;
    }

    /// <summary>按 MySQL 版本推荐的字符集（5.7 及以上均推荐 utf8mb4，支持中文与 emoji）</summary>
    public static string GetRecommendedCharset(string? version)
    {
        return "utf8mb4";
    }

    /// <summary>按 MySQL 版本推荐的新数据库/服务端排序规则</summary>
    public static string GetRecommendedCollation(string? version)
    {
        return IsVersionAtLeast80(version) ? "utf8mb4_0900_ai_ci" : "utf8mb4_unicode_ci";
    }

    /// <summary>按 MySQL 版本返回可选的排序规则列表（第一个为推荐项）</summary>
    public static string[] GetCollationOptions(string? version)
    {
        return IsVersionAtLeast80(version)
            ? new[]
            {
                "utf8mb4_0900_ai_ci", "utf8mb4_0900_as_cs",
                "utf8mb4_unicode_ci", "utf8mb4_general_ci", "utf8mb4_bin"
            }
            : new[]
            {
                "utf8mb4_unicode_ci", "utf8mb4_unicode_520_ci",
                "utf8mb4_general_ci", "utf8mb4_bin"
            };
    }

    /// <summary>
    /// 判断版本是否 >= 9.5.0（9.5.0 及之后不再支持 innodb_log_file_size）。
    /// 版本号形如 26.10.0.1 / 9.7.4.1 / 8.4.13.1 / 5.7.44。
    /// </summary>
    private static bool IsVersionAtLeast95(string version)
    {
        var parts = version.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var major = parts.Length > 0 && int.TryParse(parts[0], out var m) ? m : 0;
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;
        return major > 9 || (major == 9 && minor >= 5);
    }

    /// <summary>读取 my.ini 原始文本（不存在时先生成默认配置）</summary>
    public string GetConfigText(string installPath)
    {
        var file = EnsureConfigFile(installPath);
        return File.ReadAllText(file);
    }

    /// <summary>保存 my.ini 原始文本（统一换行为 \r\n）</summary>
    public void SaveConfigText(string installPath, string content)
    {
        var file = EnsureConfigFile(installPath);
        var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        File.WriteAllText(file, normalized, new UTF8Encoding(false));
    }

    /// <summary>批量保存常用配置项到 [mysqld] 节</summary>
    public void UpdateCommonConfig(string installPath, IReadOnlyDictionary<string, string> values)
    {
        var file = EnsureConfigFile(installPath);
        var content = File.ReadAllText(file);
        foreach (var (key, value) in values)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            content = IniDocument.SetValue(content, "mysqld", key, value.Trim());
        }
        File.WriteAllText(file, content, new UTF8Encoding(false));
    }

    /// <summary>修改 my.ini 中的监听端口（[mysqld] / [client] / [mysql]）</summary>
    public void UpdatePort(string installPath, int port)
    {
        if (port < MySqlDefaults.MinPort || port > MySqlDefaults.MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port));

        var file = EnsureConfigFile(installPath);
        var content = File.ReadAllText(file);
        content = IniDocument.SetValue(content, "mysqld", "port", port.ToString());
        content = IniDocument.SetValue(content, "client", "port", port.ToString());
        content = IniDocument.SetValue(content, "mysql", "port", port.ToString());
        File.WriteAllText(file, content, new UTF8Encoding(false));
    }

    #endregion

    #region 安装、初始化、启动、停止

    /// <summary>
    /// 安装指定版本：解压 zip 到 &lt;installRoot&gt;\&lt;version&gt;，生成 my.ini，
    /// 初始化数据库并设置 root 密码为 root（随后停止临时启动的 mysqld）。
    /// </summary>
    public async Task<string> InstallAsync(
        string version, string zipPath, string installRoot, Action<string>? onStatus = null)
    {
        if (string.IsNullOrWhiteSpace(version))
            throw new ArgumentException("Version is empty.", nameof(version));
        if (string.IsNullOrWhiteSpace(installRoot) || !InstallPathValidator.IsValid(installRoot, out _))
            throw new InvalidOperationException("Invalid MySQL install directory.");
        if (!File.Exists(zipPath))
            throw new FileNotFoundException("Downloaded zip not found.", zipPath);

        var targetDir = Path.Combine(installRoot, version);
        try
        {
            Directory.CreateDirectory(installRoot);

            onStatus?.Invoke("MySql.Status.Extracting");
            await Task.Run(() => ExtractZipFlattened(zipPath, targetDir));

            var mysqld = Path.Combine(targetDir, MySqlDefaults.BinDirName, MySqlDefaults.MysqldExeName);
            if (!File.Exists(mysqld))
                throw new InvalidOperationException("Extracted MySQL directory is invalid (bin\\mysqld.exe missing).");

            onStatus?.Invoke("MySql.Status.GeneratingConfig");
            var dataDir = Path.Combine(targetDir, MySqlDefaults.DataDirName);
            if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(GetConfigPath(targetDir),
                BuildDefaultConfig(targetDir, version, MySqlDefaults.DefaultPort), new UTF8Encoding(false));

            onStatus?.Invoke("MySql.Status.Initializing");
            await InitializeDatabaseAsync(targetDir);

            onStatus?.Invoke("MySql.Status.Starting");
            using var serverProcess = await StartServerProcessAsync(targetDir);
            try
            {
                onStatus?.Invoke("MySql.Status.SettingPassword");
                await SetRootPasswordWithRetryAsync(
                    targetDir, "", MySqlDefaults.DefaultRootPassword);

                onStatus?.Invoke("MySql.Status.Stopping");
                await ShutdownProcessAsync(
                    targetDir, MySqlDefaults.DefaultRootPassword, serverProcess);
            }
            finally
            {
                try
                {
                    if (!serverProcess.HasExited) serverProcess.Kill(entireProcessTree: true);
                }
                catch
                {
                    // 忽略
                }
            }

            SaveMeta(targetDir, new MySqlInstanceMeta
            {
                RootPassword = MySqlDefaults.DefaultRootPassword,
                InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
            });

            onStatus?.Invoke("MySql.Status.Done");
            return targetDir;
        }
        catch
        {
            TryKillProcessesForPath(targetDir);
            // 等 mysqld 释放文件后再删除半成品目录（最多重试几次）
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (!Directory.Exists(targetDir)) break;
                    Directory.Delete(targetDir, true);
                    break;
                }
                catch
                {
                    await Task.Delay(400);
                }
            }
            throw;
        }
    }

    /// <summary>把 zip 解压到目标目录，并去掉 zip 最外层目录（如 mysql-8.4.13.1-winx64）</summary>
    private static void ExtractZipFlattened(string zipPath, string targetDir)
    {
        if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
        Directory.CreateDirectory(targetDir);

        using var archive = ZipFile.OpenRead(zipPath);

        // 找到 zip 的顶层目录前缀（取第一个含 '/' 的条目）
        string? rootPrefix = null;
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            var slash = normalized.IndexOf('/');
            if (slash > 0)
            {
                rootPrefix = normalized[..(slash + 1)];
                break;
            }
        }

        var targetFull = Path.GetFullPath(targetDir);
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (rootPrefix != null &&
                normalized.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized[rootPrefix.Length..];
            }
            normalized = normalized.TrimStart('/');
            if (normalized.Length == 0) continue;

            var destPath = Path.GetFullPath(
                Path.Combine(targetFull, normalized.Replace('/', Path.DirectorySeparatorChar)));
            // 防止 zip 路径穿越
            if (!destPath.StartsWith(targetFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            var destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            entry.ExtractToFile(destPath, overwrite: true);
        }
    }

    /// <summary>执行 mysqld --initialize-insecure 初始化数据目录</summary>
    private static async Task InitializeDatabaseAsync(string installPath)
    {
        var dataDir = Path.Combine(installPath, MySqlDefaults.DataDirName);
        if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
        Directory.CreateDirectory(dataDir);

        var mysqld = Path.Combine(installPath, MySqlDefaults.BinDirName, MySqlDefaults.MysqldExeName);
        var binDir = Path.Combine(installPath, MySqlDefaults.BinDirName);
        var ini = Path.Combine(installPath, MySqlDefaults.IniFileName);

        var (exitCode, stdout, stderr) = await RunProcessAsync(
            mysqld,
            new[] { $"--defaults-file={ini}", "--initialize-insecure", "--console" },
            binDir,
            timeoutMs: 300000);

        if (exitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            var logTail = ReadLogTail(installPath, 1500);
            var message = $"Database initialization failed (exit code {exitCode}). {detail} {logTail}".Trim();
            throw new InvalidOperationException(message);
        }
    }

    /// <summary>
    /// 启动一个 mysqld 后台进程并等待端口就绪（返回该进程对象供调用方在完成后停止）。
    /// 若端口已被占用则抛出 MySqlPortOccupiedException。
    /// </summary>
    private static async Task<Process> StartServerProcessAsync(string installPath)
    {
        var ini = Path.Combine(installPath, MySqlDefaults.IniFileName);
        var port = ParsePort(TryReadConfig(installPath));

        if (IsPortOpen(port))
            throw new MySqlPortOccupiedException(port);

        var mysqld = Path.Combine(installPath, MySqlDefaults.BinDirName, MySqlDefaults.MysqldExeName);
        var binDir = Path.Combine(installPath, MySqlDefaults.BinDirName);
        if (!File.Exists(mysqld))
            throw new FileNotFoundException("mysqld.exe not found.", mysqld);

        var psi = new ProcessStartInfo
        {
            FileName = mysqld,
            WorkingDirectory = binDir,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add($"--defaults-file={ini}");

        var process = new Process { StartInfo = psi };
        if (!process.Start())
            throw new InvalidOperationException("Failed to start mysqld.exe.");

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < StartReadyTimeoutMs)
        {
            if (process.HasExited)
            {
                var exitCode = process.ExitCode;
                process.Dispose();
                var logTail = ReadLogTail(installPath, 2000);
                throw new InvalidOperationException(
                    $"MySQL exited unexpectedly (exit code {exitCode}). {logTail}".Trim());
            }

            if (IsPortOpen(port))
            {
                // 端口已打开后再确认进程仍然存活，避免误判
                await Task.Delay(200);
                if (!process.HasExited) return process;
            }

            await Task.Delay(PollIntervalMs);
        }

        try { process.Kill(entireProcessTree: true); } catch { /* 忽略 */ }
        process.Dispose();
        var timeoutLog = ReadLogTail(installPath, 2000);
        throw new TimeoutException($"MySQL failed to start within {StartReadyTimeoutMs / 1000} seconds. {timeoutLog}".Trim());
    }

    /// <summary>启动实例（若数据目录尚未初始化会先自动初始化并设置 root 密码）</summary>
    public async Task StartAsync(string installPath)
    {
        var version = Path.GetFileName(installPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        EnsureConfigFile(installPath, version);

        if (IsRunning(installPath)) return;

        if (!IsDataInitialized(installPath, GetDataDir(installPath)))
        {
            await InitializeDatabaseAsync(installPath);
            using var tempProcess = await StartServerProcessAsync(installPath);
            try
            {
                await SetRootPasswordWithRetryAsync(installPath, "", MySqlDefaults.DefaultRootPassword);
                var meta = GetMeta(installPath);
                meta.RootPassword = MySqlDefaults.DefaultRootPassword;
                if (string.IsNullOrWhiteSpace(meta.InstalledAt))
                    meta.InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                SaveMeta(installPath, meta);
                await ShutdownProcessAsync(installPath, MySqlDefaults.DefaultRootPassword, tempProcess);
            }
            finally
            {
                try
                {
                    if (!tempProcess.HasExited) tempProcess.Kill(entireProcessTree: true);
                }
                catch
                {
                    // 忽略
                }
            }
        }

        using var started = await StartServerProcessAsync(installPath);
        // 进程对象释放不影响后台 mysqld 继续运行
    }

    /// <summary>停止实例（优先 mysqladmin shutdown，失败则强制结束 mysqld 进程）</summary>
    public async Task StopAsync(string installPath)
    {
        if (!IsRunning(installPath)) return;

        var meta = GetMeta(installPath);
        try
        {
            await RunMySqlAdminAsync(installPath, meta.RootPassword, new[] { "shutdown" }, 10000);
        }
        catch
        {
            // mysqladmin 失败时走强制结束
        }

        if (await WaitStoppedAsync(installPath, ProcessStopTimeoutMs)) return;

        TryKillProcessesForPath(installPath);
        if (!await WaitStoppedAsync(installPath, ProcessStopTimeoutMs))
            throw new InvalidOperationException("Failed to stop MySQL process.");
    }

    private async Task ShutdownProcessAsync(string installPath, string password, Process process)
    {
        try
        {
            await RunMySqlAdminAsync(installPath, password, new[] { "shutdown" }, 8000);
        }
        catch
        {
            // 忽略，下面强制结束
        }

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ProcessStopTimeoutMs)
        {
            try
            {
                if (process.HasExited) return;
            }
            catch
            {
                return;
            }
            await Task.Delay(PollIntervalMs);
        }

        try { process.Kill(entireProcessTree: true); } catch { /* 忽略 */ }
    }

    /// <summary>停止所有已安装且正在运行的 MySQL 实例（应用退出时按设置调用）</summary>
    public async Task StopAllRunningServicesAsync()
    {
        List<InstalledMySql> installed;
        try { installed = ScanInstalled(); }
        catch { return; }

        foreach (var item in installed)
        {
            try
            {
                if (!IsRunning(item.InstallPath)) continue;
                await StopAsync(item.InstallPath);
            }
            catch
            {
                // 某个实例停止失败不影响其他实例/app 退出
            }
        }
    }

    /// <summary>卸载实例：正在运行先停止，然后删除安装目录与元数据</summary>
    public async Task UninstallAsync(string installPath)
    {
        if (IsRunning(installPath))
            await StopAsync(installPath);

        if (Directory.Exists(installPath))
            Directory.Delete(installPath, true);

        RemoveMeta(installPath);
    }

    private async Task<bool> WaitStoppedAsync(string installPath, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (!IsRunning(installPath)) return true;
            await Task.Delay(PollIntervalMs);
        }
        return !IsRunning(installPath);
    }

    private void TryKillProcessesForPath(string installPath)
    {
        var pids = new HashSet<int>();
        var pid = TryGetRunningPid(installPath);
        if (pid > 0) pids.Add(pid);

        try
        {
            foreach (var process in Process.GetProcessesByName("mysqld"))
            {
                try
                {
                    var file = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(file) && IsPathUnder(file, installPath))
                        pids.Add(process.Id);
                }
                catch
                {
                    // 忽略
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch
        {
            // 忽略
        }

        foreach (var id in pids)
        {
            try
            {
                using var p = Process.GetProcessById(id);
                if (!p.HasExited) p.Kill(entireProcessTree: true);
            }
            catch
            {
                // 忽略
            }
        }
    }

    #endregion

    #region root 密码与命令行

    /// <summary>
    /// 仅保存 root 密码到本软件元数据（不执行 ALTER USER）。
    /// 用于用户在外部工具/命令行修改了 root 密码后，告知本软件最新密码。
    /// </summary>
    public void SaveRootPasswordWithoutChange(string installPath, string password)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Password is empty.", nameof(password));
        var meta = GetMeta(installPath);
        meta.RootPassword = password;
        SaveMeta(installPath, meta);
    }

    /// <summary>修改 root 密码（需实例正在运行），成功后更新本地保存的密码</summary>
    public async Task ChangeRootPasswordAsync(string installPath, string oldPassword, string newPassword)
    {
        if (string.IsNullOrEmpty(newPassword))
            throw new ArgumentException("New password is empty.", nameof(newPassword));
        if (!IsRunning(installPath))
            throw new InvalidOperationException("MySQL is not running.");

        await SetRootPasswordWithRetryAsync(installPath, oldPassword, newPassword);

        var meta = GetMeta(installPath);
        meta.RootPassword = newPassword;
        SaveMeta(installPath, meta);
    }

    /// <summary>尝试设置 root 密码（参考脚本：最多重试 3 次，每次间隔 3 秒）</summary>
    private static async Task SetRootPasswordWithRetryAsync(
        string installPath, string oldPassword, string newPassword)
    {
        var escaped = EscapeSqlString(newPassword);
        var sql = $"ALTER USER 'root'@'localhost' IDENTIFIED BY '{escaped}'; FLUSH PRIVILEGES;";

        Exception? lastError = null;
        for (var attempt = 1; attempt <= PasswordRetryCount; attempt++)
        {
            try
            {
                var (exitCode, stdout, stderr) = await RunMySqlCommandAsync(
                    installPath, oldPassword, sql, 15000);
                if (exitCode == 0) return;

                var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                lastError = new InvalidOperationException(
                    $"Set root password failed (exit code {exitCode}): {detail}".Trim());
            }
            catch (Exception ex)
            {
                lastError = ex;
            }

            if (attempt < PasswordRetryCount)
                await Task.Delay(PasswordRetryDelayMs);
        }

        throw lastError ?? new InvalidOperationException("Set root password failed.");
    }

    /// <summary>
    /// 启动 mysql.exe / mysqladmin.exe 连接指定实例（执行 SQL、关闭服务等命令行操作的统一入口）。
    /// - 显式传 --host 和 --protocol=TCP，不再让客户端自己连 localhost（原因见 ResolveClientHost）；
    /// - 首选地址连不上（ERROR 2003）时自动换另一个回环地址重试一次。
    /// </summary>
    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunMySqlClientAsync(
        string exeName, string installPath, string password, int connectTimeoutSeconds,
        IEnumerable<string> extraArgs, int timeoutMs)
    {
        var exe = Path.Combine(installPath, MySqlDefaults.BinDirName, exeName);
        var binDir = Path.Combine(installPath, MySqlDefaults.BinDirName);
        var ini = Path.Combine(installPath, MySqlDefaults.IniFileName);
        var primaryHost = ResolveClientHost(installPath);

        List<string> BuildArgs(string host)
        {
            var args = new List<string>
            {
                $"--defaults-file={ini}",          // 只读这个实例自己的 my.ini（[client] 里的 port 等仍会生效）
                "--protocol=TCP",
                $"--host={host}",
                "--user=root",
                $"--connect-timeout={connectTimeoutSeconds}"
            };
            if (!string.IsNullOrEmpty(password))
                args.Add($"--password={password}");
            args.AddRange(extraArgs);
            return args;
        }

        var result = await RunProcessAsync(exe, BuildArgs(primaryHost), binDir, timeoutMs);
        var alternateHost = GetAlternateClientHost(primaryHost);
        if (alternateHost == null || result.ExitCode == 0 ||
            !result.StdErr.Contains(ConnectErrorMarker, StringComparison.OrdinalIgnoreCase))
        {
            return result;
        }

        // 首选地址连不上：换另一个回环地址再试一次
        return await RunProcessAsync(exe, BuildArgs(alternateHost), binDir, timeoutMs);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunMySqlCommandAsync(
        string installPath, string password, string sql, int timeoutMs)
    {
        return await RunMySqlClientAsync(MySqlDefaults.MySqlExeName, installPath, password,
            ClientConnectTimeoutSeconds, new[] { $"--execute={sql}" }, timeoutMs);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunMySqlAdminAsync(
        string installPath, string password, IEnumerable<string> extraArgs, int timeoutMs)
    {
        return await RunMySqlClientAsync(MySqlDefaults.MySqlAdminExeName, installPath, password,
            AdminConnectTimeoutSeconds, extraArgs, timeoutMs);
    }

    /// <summary>运行外部命令行程序并捕获输出（带超时与进程树清理）</summary>
    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        string fileName, IEnumerable<string> args, string workingDir, int timeoutMs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            throw new InvalidOperationException($"Failed to start {Path.GetFileName(fileName)}.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* 忽略 */ }
            throw new TimeoutException($"{Path.GetFileName(fileName)} timed out after {timeoutMs / 1000}s.");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return (process.ExitCode, stdout, stderr);
    }

    private static string EscapeSqlString(string value)
    {
        return value.Replace("\\", "\\\\").Replace("'", "\\'");
    }

    #endregion

    #region 数据库与用户管理（SQL 操作）

    /// <summary>判断是否为不可删除/系统数据库</summary>
    public static bool IsProtectedDatabase(string name)
    {
        return name.Equals("mysql", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("information_schema", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("performance_schema", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("sys", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>判断是否为虚拟系统库（用户授权界面不展示）</summary>
    public static bool IsVirtualSystemDatabase(string name)
    {
        return name.Equals("information_schema", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("performance_schema", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("sys", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>列出所有数据库</summary>
    public async Task<(bool Ok, List<string> Databases, string Error)> GetDatabasesAsync(string installPath)
    {
        var result = await QueryLinesAsync(installPath, "SHOW DATABASES;");
        return result.Ok
            ? (true, result.Lines, "")
            : (false, new List<string>(), result.Error);
    }

    /// <summary>列出数据库及其默认字符集/排序规则（用于数据库管理列表展示）</summary>
    public async Task<(bool Ok, List<MySqlDatabaseInfo> Databases, string Error)> GetDatabaseDetailsAsync(string installPath)
    {
        var result = await QueryLinesAsync(installPath,
            "SELECT SCHEMA_NAME, DEFAULT_CHARACTER_SET_NAME, DEFAULT_COLLATION_NAME " +
            "FROM information_schema.SCHEMATA ORDER BY SCHEMA_NAME;");
        if (!result.Ok) return (false, new List<MySqlDatabaseInfo>(), result.Error);

        var list = new List<MySqlDatabaseInfo>();
        foreach (var line in result.Lines)
        {
            var parts = line.Split('\t');
            if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0])) continue;
            list.Add(new MySqlDatabaseInfo
            {
                Name = parts[0],
                Charset = parts.Length > 1 ? parts[1] : "",
                Collation = parts.Length > 2 ? parts[2] : ""
            });
        }
        return (true, list, "");
    }

    /// <summary>创建数据库（默认字符集 utf8mb4 / utf8mb4_unicode_ci）</summary>
    public async Task<(bool Ok, string Error)> CreateDatabaseAsync(
        string installPath, string name, string? charset = null, string? collation = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            return (false, "Database name is empty.");

        var version = Path.GetFileName(installPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var cs = string.IsNullOrWhiteSpace(charset) ? GetRecommendedCharset(version) : charset.Trim();
        var co = string.IsNullOrWhiteSpace(collation)
            ? GetRecommendedCollation(version)
            : collation.Trim();
        if (!IsSafeIdentifierPart(cs) || !IsSafeIdentifierPart(co))
            return (false, "Invalid charset or collation.");

        var sql = $"CREATE DATABASE {QuoteIdentifier(name.Trim())} CHARACTER SET {cs} COLLATE {co};";
        return await ExecuteSqlAsync(installPath, sql);
    }

    /// <summary>删除数据库（系统数据库受保护）</summary>
    public async Task<(bool Ok, string Error)> DropDatabaseAsync(string installPath, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return (false, "Database name is empty.");
        if (IsProtectedDatabase(name)) return (false, "System database cannot be dropped.");
        return await ExecuteSqlAsync(installPath, $"DROP DATABASE {QuoteIdentifier(name)};");
    }

    /// <summary>列出所有用户账号（user@host），包含锁定状态</summary>
    public async Task<(bool Ok, List<MySqlUserInfo> Users, string Error)> GetUsersAsync(string installPath)
    {
        var result = await QueryLinesAsync(installPath,
            "SELECT user, host, account_locked FROM mysql.user ORDER BY user, host;");
        if (!result.Ok)
        {
            // 兼容早期没有 account_locked 字段的环境
            result = await QueryLinesAsync(installPath,
                "SELECT user, host FROM mysql.user ORDER BY user, host;");
            if (!result.Ok) return (false, new List<MySqlUserInfo>(), result.Error);
        }

        var users = new List<MySqlUserInfo>();
        foreach (var line in result.Lines)
        {
            var parts = line.Split('\t');
            if (parts.Length < 2) continue;
            users.Add(new MySqlUserInfo
            {
                User = parts[0],
                Host = parts[1],
                IsLocked = parts.Length > 2 &&
                           parts[2].Trim().Equals("Y", StringComparison.OrdinalIgnoreCase)
            });
        }
        return (true, users, "");
    }

    /// <summary>创建用户</summary>
    public async Task<(bool Ok, string Error)> CreateUserAsync(
        string installPath, string user, string host, string password)
    {
        if (string.IsNullOrWhiteSpace(user)) return (false, "User name is empty.");
        if (string.IsNullOrWhiteSpace(host)) host = "%";
        var sql = $"CREATE USER '{EscapeSqlString(user)}'@'{EscapeSqlString(host)}' " +
                  $"IDENTIFIED BY '{EscapeSqlString(password)}';";
        var result = await ExecuteSqlAsync(installPath, sql);
        if (result.Ok)
        {
            var meta = GetMeta(installPath);
            meta.UserPasswords[UserMetaKey(user, host)] = password;
            SaveMeta(installPath, meta);
        }
        return result;
    }

    /// <summary>删除用户</summary>
    public async Task<(bool Ok, string Error)> DropUserAsync(
        string installPath, string user, string host)
    {
        var sql = $"DROP USER '{EscapeSqlString(user)}'@'{EscapeSqlString(host)}';";
        var result = await ExecuteSqlAsync(installPath, sql);
        if (result.Ok)
        {
            var meta = GetMeta(installPath);
            if (meta.UserPasswords.Remove(UserMetaKey(user, host)))
                SaveMeta(installPath, meta);
        }
        return result;
    }

    /// <summary>修改用户密码（修改 root@localhost 时同步更新本地保存的连接密码）</summary>
    public async Task<(bool Ok, string Error)> ChangeUserPasswordAsync(
        string installPath, string user, string host, string newPassword)
    {
        if (string.IsNullOrEmpty(newPassword)) return (false, "New password is empty.");

        var sql = $"ALTER USER '{EscapeSqlString(user)}'@'{EscapeSqlString(host)}' " +
                  $"IDENTIFIED BY '{EscapeSqlString(newPassword)}';";
        var result = await ExecuteSqlAsync(installPath, sql);
        if (!result.Ok) return result;

        var isRootLocalhost = user.Equals("root", StringComparison.OrdinalIgnoreCase) &&
                              host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        var meta = GetMeta(installPath);
        meta.UserPasswords[UserMetaKey(user, host)] = newPassword;
        if (isRootLocalhost) meta.RootPassword = newPassword;
        SaveMeta(installPath, meta);

        if (isRootLocalhost)
        {
            // 如果开启了 root@% 远程连接，也同步修改它的密码
            var usersResult = await GetUsersAsync(installPath);
            if (usersResult.Ok &&
                usersResult.Users.Any(u =>
                    u.User.Equals("root", StringComparison.OrdinalIgnoreCase) &&
                    u.Host == "%"))
            {
                var sync = await ExecuteSqlAsync(installPath,
                    $"ALTER USER 'root'@'%' IDENTIFIED BY '{EscapeSqlString(newPassword)}';");
                if (!sync.Ok) return (false, "root@localhost changed, but root@% sync failed: " + sync.Error);
            }
        }

        return await ExecuteSqlAsync(installPath, "FLUSH PRIVILEGES;");
    }

    /// <summary>修改用户连接权限（主机 % / localhost / 自定义主机），使用 RENAME USER 迁移账号</summary>
    public async Task<(bool Ok, string Error)> ChangeUserHostAsync(
        string installPath, string user, string oldHost, string newHost)
    {
        if (string.IsNullOrWhiteSpace(newHost)) return (false, "New host is empty.");
        if (oldHost.Equals(newHost, StringComparison.OrdinalIgnoreCase)) return (true, "");

        var sql = $"RENAME USER '{EscapeSqlString(user)}'@'{EscapeSqlString(oldHost)}' " +
                  $"TO '{EscapeSqlString(user)}'@'{EscapeSqlString(newHost)}';";
        var result = await ExecuteSqlAsync(installPath, sql);
        if (result.Ok)
        {
            var meta = GetMeta(installPath);
            if (meta.UserPasswords.Remove(UserMetaKey(user, oldHost), out var password))
            {
                meta.UserPasswords[UserMetaKey(user, newHost)] = password;
                SaveMeta(installPath, meta);
            }
        }
        return result;
    }

    /// <summary>修改用户锁定状态（ACCOUNT LOCK / ACCOUNT UNLOCK）</summary>
    public async Task<(bool Ok, string Error)> SetUserLockedAsync(
        string installPath, string user, string host, bool locked)
    {
        var sql = $"ALTER USER '{EscapeSqlString(user)}'@'{EscapeSqlString(host)}' " +
                  (locked ? "ACCOUNT LOCK;" : "ACCOUNT UNLOCK;");
        return await ExecuteSqlAsync(installPath, sql);
    }

    /// <summary>读取用户授权（是否全局权限 + 按库授权列表）</summary>
    public async Task<(bool Ok, MySqlUserGrants Grants, string Error)> GetUserGrantsAsync(
        string installPath, string user, string host)
    {
        var result = await QueryLinesAsync(installPath,
            $"SHOW GRANTS FOR '{EscapeSqlString(user)}'@'{EscapeSqlString(host)}';");
        if (!result.Ok)
            return (false, new MySqlUserGrants(), result.Error);

        var grants = new MySqlUserGrants();
        var dbRegex = new Regex(@"\bON\s+`((?:[^`]|``)+)`\.\*", RegexOptions.IgnoreCase);
        var plainDbRegex = new Regex(@"\bON\s+([A-Za-z0-9_$]+)\.\*", RegexOptions.IgnoreCase);

        foreach (var line in result.Lines)
        {
            // 注意：每个用户都会有一条 "GRANT USAGE ON *.*"（表示无任何全局权限），不能算全局权限
            var globalMatch = Regex.Match(line,
                @"^\s*GRANT\s+(?<privs>.+?)\s+ON\s+\*\.\*", RegexOptions.IgnoreCase);
            if (globalMatch.Success)
            {
                var privs = globalMatch.Groups["privs"].Value.Trim();
                if (!privs.Equals("USAGE", StringComparison.OrdinalIgnoreCase))
                    grants.HasGlobal = true;
            }

            foreach (Match match in dbRegex.Matches(line))
            {
                var db = match.Groups[1].Value.Replace("``", "`");
                if (!string.IsNullOrEmpty(db)) grants.Databases.Add(db);
            }
            foreach (Match match in plainDbRegex.Matches(line))
            {
                var db = match.Groups[1].Value;
                if (!string.IsNullOrEmpty(db)) grants.Databases.Add(db);
            }
        }

        return (true, grants, "");
    }

    /// <summary>
    /// 一次性读取所有账号的授权摘要（键为 UserMetaKey(user, host)，与 GetUserGrantsAsync 的判定口径一致）。
    /// 用于用户管理 / 数据库管理列表：原先要对每个用户各执行一次 SHOW GRANTS，
    /// 每次都要启动一个 mysql.exe 并连接一遍（N+1 查询），用户越多列表越慢；
    /// 这里改为一条 SQL 直接从 information_schema 取全部账号的授权，只需启动一次 mysql.exe。
    /// </summary>
    public async Task<(bool Ok, Dictionary<string, MySqlUserGrants> Grants, string Error)> GetAllUserGrantsAsync(
        string installPath)
    {
        // USER_PRIVILEGES：全局权限（每个账号至少有一行：有权限列权限名，没有任何全局权限则只有一行 USAGE）
        // SCHEMA_PRIVILEGES：按库授权（每个库级权限一行）
        // 第二段用来给“没有任何权限”的账号也占一条记录，保证结果里每个账号都能查到
        var sql =
            $"SELECT '{GrantRowGlobal}', GRANTEE, PRIVILEGE_TYPE FROM information_schema.USER_PRIVILEGES " +
            "WHERE PRIVILEGE_TYPE <> 'USAGE' " +
            "UNION ALL " +
            $"SELECT '{GrantRowAccount}', GRANTEE, '' FROM information_schema.USER_PRIVILEGES " +
            "WHERE PRIVILEGE_TYPE = 'USAGE' " +
            "UNION ALL " +
            $"SELECT '{GrantRowDatabase}', GRANTEE, TABLE_SCHEMA FROM information_schema.SCHEMA_PRIVILEGES;";

        var result = await QueryLinesAsync(installPath, sql);
        if (!result.Ok)
            return (false, new Dictionary<string, MySqlUserGrants>(StringComparer.OrdinalIgnoreCase), result.Error);

        var map = new Dictionary<string, MySqlUserGrants>(StringComparer.OrdinalIgnoreCase);
        MySqlUserGrants GetOrCreateGrants(string user, string host)
        {
            var key = UserMetaKey(user, host);
            if (!map.TryGetValue(key, out var grants))
            {
                grants = new MySqlUserGrants();
                map[key] = grants;
            }
            return grants;
        }

        foreach (var line in result.Lines)
        {
            // 每行格式：类型 \t 'user'@'host' \t 库名或权限名
            var parts = line.Split('\t');
            if (parts.Length < 3) continue;

            var match = GranteeRegex.Match(parts[1]);
            if (!match.Success) continue;
            var user = match.Groups["user"].Value.Replace("''", "'");
            var host = match.Groups["host"].Value.Replace("''", "'");

            var grants = GetOrCreateGrants(user, host);
            if (parts[0] == GrantRowGlobal)
            {
                grants.HasGlobal = true;
            }
            else if (parts[0] == GrantRowDatabase && !string.IsNullOrWhiteSpace(parts[2]))
            {
                grants.Databases.Add(parts[2]);
            }
        }

        return (true, map, "");
    }

    /// <summary>
    /// 按勾选的数据库列表调整用户的数据库访问权限：
    /// 新增勾选 -> GRANT ALL PRIVILEGES ON db.*；取消勾选 -> REVOKE ALL PRIVILEGES, GRANT OPTION ON db.*。
    /// </summary>
    public async Task<(bool Ok, string Error)> UpdateUserDatabaseAccessAsync(
        string installPath, string user, string host, IReadOnlyCollection<string> selectedDatabases)
    {
        var grantsResult = await GetUserGrantsAsync(installPath, user, host);
        if (!grantsResult.Ok) return (false, grantsResult.Error);
        if (grantsResult.Grants.HasGlobal)
            return (false, "User has global privileges (ON *.*).");

        var selected = new HashSet<string>(
            selectedDatabases.Where(d => !string.IsNullOrWhiteSpace(d) && !IsProtectedDatabase(d)),
            StringComparer.OrdinalIgnoreCase);
        var escapedUser = EscapeSqlString(user);
        var escapedHost = EscapeSqlString(host);
        var errors = new List<string>();

        foreach (var db in selected.Where(db => !grantsResult.Grants.Databases.Contains(db)))
        {
            var sql = $"GRANT ALL PRIVILEGES ON {QuoteIdentifier(db)}.* TO '{escapedUser}'@'{escapedHost}';";
            var result = await ExecuteSqlAsync(installPath, sql);
            if (!result.Ok) errors.Add($"{db}: {result.Error}");
        }

        // 系统库（mysql / information_schema / performance_schema / sys）的授权界面不展示，也不在这里回收
        foreach (var db in grantsResult.Grants.Databases.Where(db =>
                     !selected.Contains(db) && !IsProtectedDatabase(db)))
        {
            var sql = $"REVOKE ALL PRIVILEGES, GRANT OPTION ON {QuoteIdentifier(db)}.* " +
                      $"FROM '{escapedUser}'@'{escapedHost}';";
            var result = await ExecuteSqlAsync(installPath, sql);
            if (!result.Ok) errors.Add($"{db}: {result.Error}");
        }

        if (errors.Count > 0) return (false, string.Join("\n", errors));

        return await ExecuteSqlAsync(installPath, "FLUSH PRIVILEGES;");
    }

    /// <summary>
    /// 配置 root 远程连接权限：
    /// 开启 -> 创建/更新 root@% 并授予 ALL PRIVILEGES ON *.* WITH GRANT OPTION；
    /// 关闭 -> 删除 root@%（保留 root@localhost 供本软件连接）。
    /// </summary>
    public async Task<(bool Ok, string Error)> SetRootRemoteAccessAsync(
        string installPath, bool enabled)
    {
        if (!enabled)
        {
            var drop = await ExecuteSqlAsync(installPath, "DROP USER IF EXISTS 'root'@'%';");
            if (!drop.Ok) return drop;
            return await ExecuteSqlAsync(installPath, "FLUSH PRIVILEGES;");
        }

        var meta = GetMeta(installPath);
        var escapedPwd = EscapeSqlString(meta.RootPassword);

        var create = await ExecuteSqlAsync(installPath,
            $"CREATE USER IF NOT EXISTS 'root'@'%' IDENTIFIED BY '{escapedPwd}';");
        if (!create.Ok) return create;

        var alter = await ExecuteSqlAsync(installPath,
            $"ALTER USER 'root'@'%' IDENTIFIED BY '{escapedPwd}';");
        if (!alter.Ok) return alter;

        var grant = await ExecuteSqlAsync(installPath,
            "GRANT ALL PRIVILEGES ON *.* TO 'root'@'%' WITH GRANT OPTION;");
        if (!grant.Ok) return grant;

        return await ExecuteSqlAsync(installPath, "FLUSH PRIVILEGES;");
    }

    /// <summary>执行任意 SQL 语句（供管理界面使用，使用已保存的 root 密码连接）</summary>
    public async Task<(bool Ok, string Error)> ExecuteSqlAsync(string installPath, string sql)
    {
        var meta = GetMeta(installPath);
        try
        {
            var (exitCode, stdout, stderr) = await RunMySqlCommandAsync(
                installPath, meta.RootPassword, sql, 15000);
            if (exitCode == 0) return (true, "");
            return (false, CleanMysqlError(exitCode, stdout, stderr));
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private async Task<(bool Ok, List<string> Lines, string Error)> QueryLinesAsync(
        string installPath, string sql)
    {
        var meta = GetMeta(installPath);
        try
        {
            var (exitCode, stdout, stderr) = await RunMySqlQueryAsync(
                installPath, meta.RootPassword, sql, 15000);
            if (exitCode != 0)
                return (false, new List<string>(), CleanMysqlError(exitCode, stdout, stderr));

            var lines = stdout.Replace("\r\n", "\n")
                .Split('\n')
                .Select(line => line.TrimEnd('\r'))
                .Where(line => line.Length > 0)
                .ToList();
            return (true, lines, "");
        }
        catch (Exception ex)
        {
            return (false, new List<string>(), ex.Message);
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunMySqlQueryAsync(
        string installPath, string password, string sql, int timeoutMs)
    {
        // --batch：按行输出、列之间用 Tab 分隔；--skip-column-names：不输出表头；--raw：不做转义，便于直接解析
        var queryArgs = new[] { "--batch", "--skip-column-names", "--raw", $"--execute={sql}" };
        return await RunMySqlClientAsync(MySqlDefaults.MySqlExeName, installPath, password,
            ClientConnectTimeoutSeconds, queryArgs, timeoutMs);
    }

    private static string CleanMysqlError(int exitCode, string stdout, string stderr)
    {
        var lines = (stderr ?? "").Replace("\r\n", "\n")
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .Where(line => !line.Contains("Using a password on the command line", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var message = string.Join("\n", lines);
        if (string.IsNullOrWhiteSpace(message)) message = (stdout ?? "").Trim();
        if (string.IsNullOrWhiteSpace(message)) message = $"exit code {exitCode}";
        return message;
    }

    private static string QuoteIdentifier(string name) => "`" + name.Replace("`", "``") + "`";

    private static bool IsSafeIdentifierPart(string value)
    {
        return value.Length > 0 && value.All(c => char.IsLetterOrDigit(c) || c == '_');
    }

    #endregion

    #region 日志与工具

    /// <summary>读取错误日志尾部文本（供界面“查看日志”显示）</summary>
    public static string ReadLogTail(string installPath, int maxChars)
    {
        try
        {
            var logPath = Instance.GetLogPath(installPath);
            if (!File.Exists(logPath)) return "";
            using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = stream.Length;
            var start = Math.Max(0, length - maxChars);
            stream.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd();
            return start > 0 ? "..." + Environment.NewLine + text : text;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>检测本机 TCP 端口是否可连接（用于判断 MySQL 是否已开始监听）</summary>
    private static bool IsPortOpen(int port)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync("127.0.0.1", port);
            if (!task.Wait(300)) return false;
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    #endregion
}
