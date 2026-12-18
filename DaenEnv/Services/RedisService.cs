using System.Diagnostics;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// Redis 模块服务：
/// - 共享 db.json 目录（DbCatalogService）；
/// - 解压 zip 到 &lt;安装根目录&gt;\&lt;版本&gt;，生成 redis.conf（含端口、绑定地址、数据/日志路径等）；
/// - 启动/停止（优先 redis-cli shutdown，失败回退结束进程）；
/// - 读取状态、端口、绑定地址、密码、数据/日志/配置路径；
/// - 修改端口、常用配置、原始配置文件、连接密码、查看日志、卸载；
/// - 兼容 msys2 构建（使用相对配置文件名启动）与旧版原生 Windows 构建。
/// </summary>
public sealed class RedisService
{
    private const int StartReadyTimeoutMs = 30000;
    private const int PollIntervalMs = 250;
    private const int ProcessStopTimeoutMs = 8000;

    public static RedisService Instance { get; } = new();

    private readonly object _metaLock = new();
    private Dictionary<string, RedisInstanceMeta>? _metaMap;

    private string MetaFile => Path.Combine(DataPathService.ConfigDir, "redis.json");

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

    private void EnsureMetaLoadedLocked()
    {
        if (_metaMap != null) return;
        try
        {
            if (File.Exists(MetaFile))
            {
                var store = new JsonStore<Dictionary<string, RedisInstanceMeta>>(MetaFile);
                _metaMap = store.Load() ?? new Dictionary<string, RedisInstanceMeta>();
            }
            else _metaMap = new Dictionary<string, RedisInstanceMeta>();
        }
        catch
        {
            _metaMap = new Dictionary<string, RedisInstanceMeta>();
        }
    }

    private void SyncPasswordMeta(string installPath, string configPassword)
    {
        var key = NormalizeKey(installPath);
        lock (_metaLock)
        {
            EnsureMetaLoadedLocked();
            if (_metaMap!.TryGetValue(key, out var meta) &&
                string.Equals(meta.Password, configPassword, StringComparison.Ordinal))
            {
                return;
            }
            _metaMap[key] = new RedisInstanceMeta { Password = configPassword };
            try
            {
                var store = new JsonStore<Dictionary<string, RedisInstanceMeta>>(MetaFile);
                store.Save(_metaMap);
            }
            catch { /* 忽略 */ }
        }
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
                var store = new JsonStore<Dictionary<string, RedisInstanceMeta>>(MetaFile);
                store.Save(_metaMap);
            }
            catch { /* 忽略 */ }
        }
    }

    /// <summary>读取本软件记录（与配置文件同步）的连接密码</summary>
    public string GetStoredPassword(string installPath)
    {
        lock (_metaLock)
        {
            EnsureMetaLoadedLocked();
            return _metaMap!.TryGetValue(NormalizeKey(installPath), out var meta)
                ? meta.Password
                : "";
        }
    }

    /// <summary>
    /// 启动时检查所有已安装 Redis 的 redis.conf 中 requirepass，
    /// 与本地保存的密码元数据保持一致（以配置文件为准）。
    /// </summary>
    public void SyncPasswordsFromConfig()
    {
        var root = ResolveInstallRoot();
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
        try
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                var configPath = Path.Combine(dir, RedisDefaults.ConfigFileName);
                if (!File.Exists(configPath)) continue;
                try
                {
                    var content = File.ReadAllText(configPath);
                    SyncPasswordMeta(dir, GetDirective(content, "requirepass", ""));
                }
                catch { /* 单个实例失败不影响其他 */ }
            }
        }
        catch { /* 忽略 */ }
    }

    public event Action? CatalogChanged
    {
        add => DbCatalogService.Instance.CatalogChanged += value;
        remove => DbCatalogService.Instance.CatalogChanged -= value;
    }

    public string LastError => DbCatalogService.Instance.LastError;
    public bool HasLoaded => DbCatalogService.Instance.HasLoaded;
    public DbCatalog? Catalog => DbCatalogService.Instance.Catalog;

    /// <summary>默认 Redis 安装根目录：exe 同级\Extensions\Redis</summary>
    public static string DefaultInstallDir =>
        Path.Combine(DataPathService.ExeDir, MySqlService.ExtensionsDirName, "Redis");

    public string ResolveInstallRoot()
    {
        var custom = SettingsService.Instance.Settings.RedisInstallDir?.Trim() ?? "";
        if (custom.Length > 0)
        {
            if (!InstallPathValidator.IsValid(custom, out _)) return "";
            try { return Path.GetFullPath(custom).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch { return ""; }
        }

        var defaultDir = DefaultInstallDir;
        if (!InstallPathValidator.IsValid(defaultDir, out _)) return "";
        try { return Path.GetFullPath(defaultDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return ""; }
    }

    #region 目录数据

    public Task EnsureCatalogLoadedAsync(bool force = false) =>
        DbCatalogService.Instance.EnsureCatalogLoadedAsync(force);

    public List<RedisDownload> GetDownloads()
    {
        var result = new List<RedisDownload>();
        var catalog = Catalog;
        if (catalog == null) return result;
        foreach (var (version, url) in catalog.Redis)
        {
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url)) continue;
            result.Add(new RedisDownload { Version = version, Url = url });
        }
        return result;
    }

    public RedisDownload? FindDownload(string version) =>
        GetDownloads().FirstOrDefault(d =>
            d.Version.Equals(version, StringComparison.OrdinalIgnoreCase));

    #endregion

    #region 扫描、路径与状态

    public string GetConfigPath(string installPath) =>
        Path.Combine(installPath, RedisDefaults.ConfigFileName);

    public string GetDefaultDataDir(string installPath) =>
        Path.Combine(installPath, RedisDefaults.DataDirName);

    public string GetDefaultLogPath(string installPath) =>
        Path.Combine(installPath, RedisDefaults.LogFileName);

    private static bool HasRedisBinaries(string dir) =>
        File.Exists(Path.Combine(dir, RedisDefaults.ServerExeName)) &&
        File.Exists(Path.Combine(dir, RedisDefaults.CliExeName));

    public List<InstalledRedis> ScanInstalled()
    {
        var result = new List<InstalledRedis>();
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
        if (HasRedisBinaries(direct) && !usedPaths.Contains(direct)) return direct;

        try
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                if (usedPaths.Contains(dir)) continue;
                if (!Path.GetFileName(dir).Contains(version, StringComparison.OrdinalIgnoreCase)) continue;
                if (HasRedisBinaries(dir)) return dir;
            }
        }
        catch { /* 忽略 */ }
        return "";
    }

    private InstalledRedis BuildInstalledInfo(string version, string installPath)
    {
        var config = TryReadConfig(installPath);
        var port = ParsePort(config);
        var bind = GetDirective(config, "bind", RedisDefaults.DefaultBind);
        if (string.IsNullOrWhiteSpace(bind)) bind = RedisDefaults.DefaultBind;

        var dataDir = ResolveConfigPath(installPath, GetDirective(config, "dir", ""));
        if (string.IsNullOrEmpty(dataDir)) dataDir = GetDefaultDataDir(installPath);
        var logPath = ResolveConfigPath(installPath, GetDirective(config, "logfile", ""));
        if (string.IsNullOrEmpty(logPath)) logPath = GetDefaultLogPath(installPath);

        var installedAt = "";
        try { installedAt = Directory.GetCreationTime(installPath).ToString("yyyy-MM-dd HH:mm"); }
        catch { /* 忽略 */ }

        var password = GetDirective(config, "requirepass", "");
        SyncPasswordMeta(installPath, password);

        return new InstalledRedis
        {
            Version = version,
            InstallPath = installPath,
            Port = port,
            Bind = bind,
            IsRunning = IsRunning(installPath),
            InstalledAt = installedAt,
            Password = password,
            DataDir = dataDir,
            ConfigPath = GetConfigPath(installPath),
            LogPath = logPath,
            Source = "Redis.Detail.SourceValue"
        };
    }

    public bool IsRunning(string installPath)
    {
        try
        {
            foreach (var process in Process.GetProcessesByName("redis-server"))
            {
                try
                {
                    var file = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(file) && IsPathUnder(file, installPath))
                        return true;
                }
                catch { /* 忽略 */ }
                finally { process.Dispose(); }
            }
        }
        catch { /* 忽略 */ }
        return false;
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
        catch { return false; }
    }

    private static string ResolveConfigPath(string installPath, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        try
        {
            var normalized = value.Trim().Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized)) return Path.GetFullPath(normalized);
            return Path.GetFullPath(Path.Combine(installPath, normalized));
        }
        catch { return ""; }
    }

    private static string TryReadConfig(string installPath)
    {
        try
        {
            var file = Path.Combine(installPath, RedisDefaults.ConfigFileName);
            return File.Exists(file) ? File.ReadAllText(file) : "";
        }
        catch { return ""; }
    }

    public int GetPort(string installPath) => ParsePort(TryReadConfig(installPath));

    private static int ParsePort(string config)
    {
        var text = GetDirective(config, "port", RedisDefaults.DefaultPort.ToString());
        return int.TryParse(text, out var port) &&
               port >= RedisDefaults.MinPort && port <= RedisDefaults.MaxPort
            ? port
            : RedisDefaults.DefaultPort;
    }

    public string GetBind(string installPath)
    {
        var bind = GetDirective(TryReadConfig(installPath), "bind", RedisDefaults.DefaultBind);
        return string.IsNullOrWhiteSpace(bind) ? RedisDefaults.DefaultBind : bind;
    }

    public string GetPassword(string installPath) =>
        GetDirective(TryReadConfig(installPath), "requirepass", "");

    public string GetDataDir(string installPath)
    {
        var resolved = ResolveConfigPath(installPath, GetDirective(TryReadConfig(installPath), "dir", ""));
        return string.IsNullOrEmpty(resolved) ? GetDefaultDataDir(installPath) : resolved;
    }

    public string GetLogPath(string installPath)
    {
        var resolved = ResolveConfigPath(installPath, GetDirective(TryReadConfig(installPath), "logfile", ""));
        return string.IsNullOrEmpty(resolved) ? GetDefaultLogPath(installPath) : resolved;
    }

    #endregion

    #region redis.conf 读写

    private static string GetDirective(string content, string key, string defaultValue)
    {
        var result = defaultValue;
        // 同时兼容 \r\n、\n 与单独 \r（WinUI TextBox 可能保存为 \r）
        foreach (var line in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            var splitIndex = 0;
            while (splitIndex < trimmed.Length && !char.IsWhiteSpace(trimmed[splitIndex])) splitIndex++;
            if (!trimmed[..splitIndex].Equals(key, StringComparison.OrdinalIgnoreCase)) continue;

            var rest = splitIndex < trimmed.Length ? trimmed[splitIndex..].Trim() : "";
            result = UnquoteRedis(rest);
        }
        return result;
    }

    private static string UnquoteRedis(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            var sb = new StringBuilder();
            for (var i = 1; i < value.Length - 1; i++)
            {
                if (value[i] == '\\' && i + 1 < value.Length - 1)
                {
                    i++;
                    sb.Append(value[i] switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        _ => value[i]
                    });
                }
                else sb.Append(value[i]);
            }
            return sb.ToString();
        }
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
            return value[1..^1];
        return value;
    }

    private static string FormatRedisValue(string value, bool rawMultiValue = false)
    {
        if (value.Length == 0) return "\"\"";
        // bind 等指令允许多个空格分隔的值，不能整体加引号
        if (rawMultiValue) return value.Trim();
        var needsQuote = value.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'' or '#' or ';');
        if (!needsQuote) return value;
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>设置/删除配置项（value 为空则删除该配置行）</summary>
    private static string SetDirective(string content, string key, string value, bool rawMultiValue = false)
    {
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        var result = new List<string>();
        var inserted = false;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0 && !trimmed.StartsWith('#'))
            {
                var splitIndex = 0;
                while (splitIndex < trimmed.Length && !char.IsWhiteSpace(trimmed[splitIndex])) splitIndex++;
                if (trimmed[..splitIndex].Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    if (!inserted && value.Length > 0)
                    {
                        result.Add($"{key} {FormatRedisValue(value, rawMultiValue)}");
                        inserted = true;
                    }
                    continue;
                }
            }
            result.Add(line);
        }

        if (!inserted && value.Length > 0)
            result.Add($"{key} {FormatRedisValue(value, rawMultiValue)}");

        return string.Join("\r\n", result) + "\r\n";
    }

    public string GetConfigText(string installPath)
    {
        EnsureConfigFile(installPath);
        try { return File.ReadAllText(GetConfigPath(installPath)); }
        catch { return ""; }
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

    public void SaveConfigText(string installPath, string content)
    {
        Directory.CreateDirectory(installPath);
        // WinUI TextBox 返回的换行可能是单独的 \r，必须规范为 \r\n 再写盘
        content = NormalizeLineEndings(content);
        File.WriteAllText(GetConfigPath(installPath), content, new UTF8Encoding(false));
        // 配置文件可能被手动修改 requirepass，立即同步本地元数据
        SyncPasswordMeta(installPath, GetDirective(content, "requirepass", ""));
    }

    public string GetConfigValue(string installPath, string key, string defaultValue = "")
    {
        return GetDirective(TryReadConfig(installPath), key, defaultValue);
    }

    public string EnsureConfigFile(string installPath)
    {
        Directory.CreateDirectory(installPath);
        var file = GetConfigPath(installPath);
        if (!File.Exists(file))
        {
            File.WriteAllText(file, BuildDefaultConfig(installPath, RedisDefaults.DefaultPort, RedisDefaults.DefaultBind),
                new UTF8Encoding(false));
        }
        else
        {
            // 修复历史版本/编辑器写出的仅 \r 换行配置
            try
            {
                var raw = File.ReadAllText(file);
                var normalized = NormalizeLineEndings(raw);
                if (normalized != raw)
                    File.WriteAllText(file, normalized, new UTF8Encoding(false));
            }
            catch { /* 忽略 */ }
        }
        return file;
    }

    private static string BuildDefaultConfig(string installPath, int port, string bind)
    {
        var forward = Path.GetFullPath(installPath).Replace('\\', '/').TrimEnd('/');
        var dataForward = forward + "/" + RedisDefaults.DataDirName;
        var logForward = forward + "/" + RedisDefaults.LogFileName;
        var sb = new StringBuilder();
        sb.AppendLine("# Redis configuration generated by DaenEnv");
        sb.AppendLine($"bind {bind}");
        sb.AppendLine("protected-mode yes");
        sb.AppendLine($"port {port}");
        sb.AppendLine("daemonize no");
        sb.AppendLine("databases 16");
        sb.AppendLine($"dir {FormatRedisValue(dataForward)}");
        sb.AppendLine($"logfile {FormatRedisValue(logForward)}");
        sb.AppendLine("dbfilename dump.rdb");
        sb.AppendLine("appendonly no");
        sb.AppendLine("appendfsync everysec");
        sb.AppendLine("maxmemory 0");
        sb.AppendLine("maxmemory-policy noeviction");
        sb.AppendLine("timeout 0");
        sb.AppendLine("tcp-keepalive 300");
        sb.AppendLine("maxclients 10000");
        sb.AppendLine("loglevel notice");
        sb.AppendLine("save 3600 1");
        sb.AppendLine("save 300 100");
        sb.AppendLine("save 60 10000");
        return sb.ToString();
    }

    public void UpdatePort(string installPath, int port)
    {
        if (port < RedisDefaults.MinPort || port > RedisDefaults.MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port));
        EnsureConfigFile(installPath);
        var content = File.ReadAllText(GetConfigPath(installPath));
        content = SetDirective(content, "port", port.ToString());
        File.WriteAllText(GetConfigPath(installPath), content, new UTF8Encoding(false));
    }

    public void UpdateCommonConfig(string installPath, IReadOnlyDictionary<string, string> values)
    {
        EnsureConfigFile(installPath);
        var content = File.ReadAllText(GetConfigPath(installPath));
        foreach (var (key, value) in values)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            var trimmed = value.Trim();
            if (key.Equals("dir", StringComparison.OrdinalIgnoreCase))
            {
                // Redis 配置中的 Windows 路径使用正斜杠
                trimmed = trimmed.Replace('\\', '/');
                try
                {
                    var dir = ResolveConfigPath(installPath, trimmed);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                }
                catch { /* 目录创建失败不影响保存配置，启动时还会再尝试 */ }
            }
            if (key.Equals("bind", StringComparison.OrdinalIgnoreCase))
                content = SetDirective(content, key, trimmed, rawMultiValue: true);
            else
                content = SetDirective(content, key, trimmed);
        }
        File.WriteAllText(GetConfigPath(installPath), content, new UTF8Encoding(false));
    }

    #endregion

    #region 安装、启动、停止、卸载

    public async Task<string> InstallAsync(
        string version, string zipPath, string installRoot, Action<string>? onStatus = null)
    {
        if (string.IsNullOrWhiteSpace(version))
            throw new ArgumentException("Version is empty.", nameof(version));
        if (string.IsNullOrWhiteSpace(installRoot) || !InstallPathValidator.IsValid(installRoot, out _))
            throw new InvalidOperationException("Invalid Redis install directory.");
        if (!File.Exists(zipPath))
            throw new FileNotFoundException("Downloaded zip not found.", zipPath);

        var targetDir = Path.Combine(installRoot, version);
        try
        {
            Directory.CreateDirectory(installRoot);

            onStatus?.Invoke("Redis.Status.Extracting");
            await Task.Run(() => ExtractZipFlattened(zipPath, targetDir));

            if (!File.Exists(Path.Combine(targetDir, RedisDefaults.ServerExeName)) ||
                !File.Exists(Path.Combine(targetDir, RedisDefaults.CliExeName)))
            {
                throw new InvalidOperationException("Extracted Redis directory is invalid (redis-server.exe / redis-cli.exe missing).");
            }

            onStatus?.Invoke("Redis.Status.GeneratingConfig");
            Directory.CreateDirectory(Path.Combine(targetDir, RedisDefaults.DataDirName));
            File.WriteAllText(GetConfigPath(targetDir),
                BuildDefaultConfig(targetDir, RedisDefaults.DefaultPort, RedisDefaults.DefaultBind),
                new UTF8Encoding(false));

            onStatus?.Invoke("Redis.Status.Done");
            return targetDir;
        }
        catch
        {
            TryKillProcessesForPath(targetDir);
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (!Directory.Exists(targetDir)) break;
                    Directory.Delete(targetDir, true);
                    break;
                }
                catch { await Task.Delay(400); }
            }
            throw;
        }
    }

    private static void ExtractZipFlattened(string zipPath, string targetDir)
    {
        if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
        Directory.CreateDirectory(targetDir);

        using var archive = ZipFile.OpenRead(zipPath);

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

    public async Task StartAsync(string installPath)
    {
        if (IsRunning(installPath)) return;

        EnsureConfigFile(installPath);
        var port = GetPort(installPath);
        if (IsPortOpen(port))
            throw new PortOccupiedException(port);

        // 确保数据目录与日志目录存在
        try { Directory.CreateDirectory(GetDataDir(installPath)); } catch { /* 忽略 */ }
        try
        {
            var logDir = Path.GetDirectoryName(GetLogPath(installPath));
            if (!string.IsNullOrEmpty(logDir)) Directory.CreateDirectory(logDir);
        }
        catch { /* 忽略 */ }

        var server = Path.Combine(installPath, RedisDefaults.ServerExeName);
        if (!File.Exists(server))
            throw new FileNotFoundException("redis-server.exe not found.", server);

        var psi = new ProcessStartInfo
        {
            FileName = server,
            WorkingDirectory = installPath,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // 使用相对配置文件名：msys2 构建与旧版原生 Windows 构建都支持
        psi.ArgumentList.Add(RedisDefaults.ConfigFileName);

        var process = new Process { StartInfo = psi };
        if (!process.Start())
            throw new InvalidOperationException("Failed to start redis-server.exe.");

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < StartReadyTimeoutMs)
        {
            if (process.HasExited)
            {
                var exitCode = process.ExitCode;
                process.Dispose();
                var logTail = ReadLogTail(installPath, 2000);
                throw new InvalidOperationException(
                    $"Redis exited unexpectedly (exit code {exitCode}). {logTail}".Trim());
            }

            if (IsPortOpen(port))
            {
                await Task.Delay(150);
                if (!process.HasExited)
                {
                    process.Dispose();
                    return;
                }
            }
            await Task.Delay(PollIntervalMs);
        }

        try { process.Kill(entireProcessTree: true); } catch { /* 忽略 */ }
        process.Dispose();
        throw new TimeoutException(
            $"Redis failed to start within {StartReadyTimeoutMs / 1000} seconds. {ReadLogTail(installPath, 2000)}".Trim());
    }

    public async Task StopAsync(string installPath)
    {
        if (!IsRunning(installPath)) return;

        try
        {
            var cli = Path.Combine(installPath, RedisDefaults.CliExeName);
            var port = GetPort(installPath);
            var password = GetPassword(installPath);
            var args = new List<string>
            {
                "-h", "127.0.0.1",
                "-p", port.ToString()
            };
            if (!string.IsNullOrEmpty(password))
            {
                args.Add("-a");
                args.Add(password);
            }
            args.Add("shutdown");
            await RunProcessAsync(cli, args, installPath, 15000);
        }
        catch { /* 失败则强制结束 */ }

        if (await WaitStoppedAsync(installPath, ProcessStopTimeoutMs)) return;

        TryKillProcessesForPath(installPath);
        if (!await WaitStoppedAsync(installPath, ProcessStopTimeoutMs))
            throw new InvalidOperationException("Failed to stop Redis process.");
    }

    public async Task ChangePasswordAsync(string installPath, string oldPassword, string newPassword)
    {
        if (!IsRunning(installPath))
            throw new InvalidOperationException("Redis is not running.");

        var cli = Path.Combine(installPath, RedisDefaults.CliExeName);
        var port = GetPort(installPath);
        var args = new List<string>
        {
            "-h", "127.0.0.1",
            "-p", port.ToString()
        };
        if (!string.IsNullOrEmpty(oldPassword))
        {
            args.Add("-a");
            args.Add(oldPassword);
        }
        args.Add("CONFIG");
        args.Add("SET");
        args.Add("requirepass");
        // 允许传入空字符串以清空连接密码
        args.Add(newPassword);

        var (exitCode, stdout, stderr) = await RunProcessAsync(cli, args, installPath, 15000);
        if (exitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            throw new InvalidOperationException(detail.Trim());
        }

        EnsureConfigFile(installPath);
        var content = File.ReadAllText(GetConfigPath(installPath));
        content = SetDirective(content, "requirepass", newPassword);
        File.WriteAllText(GetConfigPath(installPath), content, new UTF8Encoding(false));
        SyncPasswordMeta(installPath, newPassword);
    }

    public async Task UninstallAsync(string installPath)
    {
        if (IsRunning(installPath)) await StopAsync(installPath);
        if (Directory.Exists(installPath))
        {
            for (var attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    if (!Directory.Exists(installPath)) break;
                    Directory.Delete(installPath, true);
                    break;
                }
                catch { await Task.Delay(400); }
            }
        }
        RemoveMeta(installPath);
    }

    public async Task StopAllRunningServicesAsync()
    {
        List<InstalledRedis> installed;
        try { installed = ScanInstalled(); }
        catch { return; }
        foreach (var item in installed)
        {
            try
            {
                if (!IsRunning(item.InstallPath)) continue;
                await StopAsync(item.InstallPath);
            }
            catch { /* 忽略 */ }
        }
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
        try
        {
            foreach (var process in Process.GetProcessesByName("redis-server"))
            {
                try
                {
                    var file = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(file) && IsPathUnder(file, installPath))
                        pids.Add(process.Id);
                }
                catch { /* 忽略 */ }
                finally { process.Dispose(); }
            }
        }
        catch { /* 忽略 */ }

        foreach (var id in pids)
        {
            try
            {
                using var p = Process.GetProcessById(id);
                if (!p.HasExited) p.Kill(entireProcessTree: true);
            }
            catch { /* 忽略 */ }
        }
    }

    #endregion

    #region 工具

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
        catch { return ""; }
    }

    private static bool IsPortOpen(int port)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync("127.0.0.1", port);
            if (!task.Wait(300)) return false;
            return client.Connected;
        }
        catch { return false; }
    }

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

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    #endregion
}
