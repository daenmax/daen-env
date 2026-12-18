using System.Diagnostics;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// PostgreSQL 模块服务：
/// - 共享 db.json 目录（DbCatalogService）；
/// - 解压 EnterpriseDB Windows binaries zip 到 &lt;安装根目录&gt;\&lt;版本&gt;；
/// - initdb 初始化 data 目录（UTF8、scram-sha-256、postgres 默认密码 postgres）；
/// - pg_ctl 启动/停止，读取 postgresql.conf 端口与常用配置；
/// - 修改端口、常用配置、原始配置文件、postgres 密码、查看日志、卸载；
/// - 退出时可选停止全部运行中实例。
/// </summary>
public sealed class PostgreSqlService
{
    private const int StartReadyTimeoutMs = 30000;
    private const int PollIntervalMs = 300;
    private const int ProcessStopTimeoutMs = 8000;

    public static PostgreSqlService Instance { get; } = new();

    private readonly object _metaLock = new();
    private Dictionary<string, PostgreSqlInstanceMeta>? _metaMap;

    public event Action? CatalogChanged
    {
        add => DbCatalogService.Instance.CatalogChanged += value;
        remove => DbCatalogService.Instance.CatalogChanged -= value;
    }

    public string LastError => DbCatalogService.Instance.LastError;
    public bool HasLoaded => DbCatalogService.Instance.HasLoaded;
    public DbCatalog? Catalog => DbCatalogService.Instance.Catalog;

    private string MetaFile => Path.Combine(DataPathService.ConfigDir, "postgresql.json");

    /// <summary>默认 PostgreSQL 安装根目录：exe 同级\Extensions\PostgreSQL</summary>
    public static string DefaultInstallDir =>
        Path.Combine(DataPathService.ExeDir, MySqlService.ExtensionsDirName, "PostgreSQL");

    /// <summary>当前生效的 PostgreSQL 安装根目录（为空或包含不可用特殊字符时返回空串）</summary>
    public string ResolveInstallRoot()
    {
        var custom = SettingsService.Instance.Settings.PostgreSqlInstallDir?.Trim() ?? "";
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

    public List<PostgreSqlDownload> GetDownloads()
    {
        var result = new List<PostgreSqlDownload>();
        var catalog = Catalog;
        if (catalog == null) return result;
        foreach (var (version, url) in catalog.PostgreSql)
        {
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url)) continue;
            result.Add(new PostgreSqlDownload { Version = version, Url = url });
        }
        return result;
    }

    public PostgreSqlDownload? FindDownload(string version) =>
        GetDownloads().FirstOrDefault(d =>
            d.Version.Equals(version, StringComparison.OrdinalIgnoreCase));

    #endregion

    #region 元数据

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
                var store = new JsonStore<Dictionary<string, PostgreSqlInstanceMeta>>(MetaFile);
                _metaMap = store.Load() ?? new Dictionary<string, PostgreSqlInstanceMeta>();
            }
            else _metaMap = new Dictionary<string, PostgreSqlInstanceMeta>();
        }
        catch
        {
            _metaMap = new Dictionary<string, PostgreSqlInstanceMeta>();
        }
    }

    private PostgreSqlInstanceMeta GetMeta(string installPath)
    {
        var key = NormalizeKey(installPath);
        lock (_metaLock)
        {
            EnsureMetaLoadedLocked();
            if (_metaMap!.TryGetValue(key, out var meta))
            {
                return new PostgreSqlInstanceMeta
                {
                    Password = string.IsNullOrEmpty(meta.Password)
                        ? PostgreSqlDefaults.DefaultPassword
                        : meta.Password,
                    InstalledAt = meta.InstalledAt,
                    UserPasswords = CopyUserPasswords(meta.UserPasswords)
                };
            }
            return new PostgreSqlInstanceMeta();
        }
    }

    private static Dictionary<string, string> CopyUserPasswords(Dictionary<string, string>? source)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source == null) return result;
        foreach (var (key, value) in source) result[key] = value;
        return result;
    }

    private static string UserMetaKey(string user) => user.ToLowerInvariant();

    private void SaveMeta(string installPath, PostgreSqlInstanceMeta meta)
    {
        var key = NormalizeKey(installPath);
        lock (_metaLock)
        {
            EnsureMetaLoadedLocked();
            _metaMap![key] = new PostgreSqlInstanceMeta
            {
                Password = meta.Password,
                InstalledAt = meta.InstalledAt,
                UserPasswords = CopyUserPasswords(meta.UserPasswords)
            };
            try
            {
                var store = new JsonStore<Dictionary<string, PostgreSqlInstanceMeta>>(MetaFile);
                store.Save(_metaMap);
            }
            catch { /* 忽略 */ }
        }
    }

    /// <summary>读取本软件保存的用户明文密码（外部用户返回 null）</summary>
    public string? GetStoredUserPassword(string installPath, string user)
    {
        var meta = GetMeta(installPath);
        return meta.UserPasswords.TryGetValue(UserMetaKey(user), out var password) ? password : null;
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
                var store = new JsonStore<Dictionary<string, PostgreSqlInstanceMeta>>(MetaFile);
                store.Save(_metaMap);
            }
            catch { /* 忽略 */ }
        }
    }

    #endregion

    #region 扫描、路径与状态

    public List<InstalledPostgreSql> ScanInstalled()
    {
        var result = new List<InstalledPostgreSql>();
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

    private static bool HasPostgreSqlBinaries(string dir) =>
        File.Exists(Path.Combine(dir, PostgreSqlDefaults.BinDirName, PostgreSqlDefaults.PgCtlExeName)) &&
        File.Exists(Path.Combine(dir, PostgreSqlDefaults.BinDirName, PostgreSqlDefaults.PostgresExeName));

    private static string FindInstalledPath(string root, string version, HashSet<string> usedPaths)
    {
        var direct = Path.Combine(root, version);
        if (HasPostgreSqlBinaries(direct) && !usedPaths.Contains(direct)) return direct;

        try
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                if (usedPaths.Contains(dir)) continue;
                if (!Path.GetFileName(dir).Contains(version, StringComparison.OrdinalIgnoreCase)) continue;
                if (HasPostgreSqlBinaries(dir)) return dir;
            }
        }
        catch { /* 忽略 */ }
        return "";
    }

    public bool IsInstalled(string version) =>
        ScanInstalled().Any(i => i.Version.Equals(version, StringComparison.OrdinalIgnoreCase));

    public string GetDataDir(string installPath) =>
        Path.Combine(installPath, PostgreSqlDefaults.DataDirName);

    public string GetConfigPath(string installPath) =>
        Path.Combine(GetDataDir(installPath), PostgreSqlDefaults.ConfigFileName);

    public string GetLogPath(string installPath) =>
        Path.Combine(installPath, PostgreSqlDefaults.LogFileName);

    public string GetPidFile(string installPath) =>
        Path.Combine(GetDataDir(installPath), PostgreSqlDefaults.PidFileName);

    private static bool IsDataInitialized(string dataDir)
    {
        try
        {
            return Directory.Exists(dataDir) &&
                   (File.Exists(Path.Combine(dataDir, PostgreSqlDefaults.PgVersionFileName)) ||
                    File.Exists(Path.Combine(dataDir, PostgreSqlDefaults.ConfigFileName)));
        }
        catch { return false; }
    }

    private InstalledPostgreSql BuildInstalledInfo(string version, string installPath)
    {
        var dataDir = GetDataDir(installPath);
        var meta = GetMeta(installPath);
        var bind = GetConfigValue(installPath, "listen_addresses", "localhost");
        if (string.IsNullOrWhiteSpace(bind)) bind = "localhost";
        var installedAt = meta.InstalledAt;
        if (string.IsNullOrWhiteSpace(installedAt))
        {
            try { installedAt = Directory.GetCreationTime(installPath).ToString("yyyy-MM-dd HH:mm"); }
            catch { installedAt = ""; }
        }

        return new InstalledPostgreSql
        {
            Version = version,
            InstallPath = installPath,
            Port = GetPort(installPath),
            IsRunning = IsRunning(installPath),
            IsInitialized = IsDataInitialized(dataDir),
            InstalledAt = installedAt,
            Password = meta.Password,
            Charset = PostgreSqlDefaults.DefaultCharset,
            Bind = bind,
            DataDir = dataDir,
            ConfigPath = GetConfigPath(installPath),
            LogPath = GetLogPath(installPath),
            Source = "PostgreSql.Detail.SourceValue"
        };
    }

    private int TryGetRunningPid(string installPath)
    {
        var pidFile = GetPidFile(installPath);
        if (File.Exists(pidFile))
        {
            try
            {
                var firstLine = File.ReadLines(pidFile).FirstOrDefault()?.Trim() ?? "";
                if (int.TryParse(firstLine, out var pid) && IsPostgresAlive(pid))
                    return pid;
            }
            catch { /* 忽略 */ }
        }

        try
        {
            foreach (var process in Process.GetProcessesByName("postgres"))
            {
                try
                {
                    var file = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(file) && IsPathUnder(file, installPath))
                        return process.Id;
                }
                catch { /* 忽略 */ }
                finally { process.Dispose(); }
            }
        }
        catch { /* 忽略 */ }
        return 0;
    }

    private static bool IsPostgresAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited &&
                   process.ProcessName.Equals("postgres", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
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

    public bool IsRunning(string installPath) => TryGetRunningPid(installPath) > 0;

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

    public string GetConfigText(string installPath)
    {
        var file = GetConfigPath(installPath);
        if (!File.Exists(file)) return "";
        try
        {
            var raw = File.ReadAllText(file);
            var normalized = NormalizeLineEndings(raw);
            if (normalized != raw)
                File.WriteAllText(file, normalized, new UTF8Encoding(false));
            return normalized;
        }
        catch { return ""; }
    }

    public void SaveConfigText(string installPath, string content)
    {
        var file = GetConfigPath(installPath);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, NormalizeLineEndings(content), new UTF8Encoding(false));
    }

    public int GetPort(string installPath)
    {
        var value = GetConfigValue(installPath, "port", PostgreSqlDefaults.DefaultPort.ToString());
        return int.TryParse(value, out var port) &&
               port >= PostgreSqlDefaults.MinPort && port <= PostgreSqlDefaults.MaxPort
            ? port
            : PostgreSqlDefaults.DefaultPort;
    }

    public string GetConfigValue(string installPath, string key, string defaultValue = "")
    {
        return GetConfigValueFromText(GetConfigText(installPath), key, defaultValue);
    }

    private static string GetConfigValueFromText(string content, string key, string defaultValue)
    {
        var result = defaultValue;
        foreach (var line in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            var eq = trimmed.IndexOf('=');
            if (eq <= 0) continue;
            if (!trimmed[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            result = Unquote(trimmed[(eq + 1)..].Trim());
        }
        return result;
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '\'' && value[^1] == '\'') || (value[0] == '"' && value[^1] == '"')))
        {
            return value[1..^1];
        }
        return value;
    }

    private static string SetConfigValueInText(string content, string key, string value)
    {
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        var replaced = false;
        var result = new List<string>();

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0 && !trimmed.StartsWith('#'))
            {
                var eq = trimmed.IndexOf('=');
                if (eq > 0 && trimmed[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    if (!replaced)
                    {
                        result.Add($"{key} = {value}");
                        replaced = true;
                    }
                    continue;
                }
            }
            result.Add(line);
        }

        if (!replaced) result.Add($"{key} = {value}");
        return string.Join("\r\n", result);
    }

    public void UpdatePort(string installPath, int port)
    {
        if (port < PostgreSqlDefaults.MinPort || port > PostgreSqlDefaults.MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port));
        var content = GetConfigText(installPath);
        content = SetConfigValueInText(content, "port", port.ToString());
        SaveConfigText(installPath, content);
    }

    public void UpdateCommonConfig(string installPath, IReadOnlyDictionary<string, string> values)
    {
        var content = GetConfigText(installPath);
        foreach (var (key, value) in values)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            content = SetConfigValueInText(content, key, value.Trim());
        }
        SaveConfigText(installPath, content);
    }

    #endregion

    #region 安装、初始化、启动、停止、卸载

    public async Task<string> InstallAsync(
        string version, string zipPath, string installRoot, Action<string>? onStatus = null)
    {
        if (string.IsNullOrWhiteSpace(version))
            throw new ArgumentException("Version is empty.", nameof(version));
        if (string.IsNullOrWhiteSpace(installRoot) || !InstallPathValidator.IsValid(installRoot, out _))
            throw new InvalidOperationException("Invalid PostgreSQL install directory.");
        if (!File.Exists(zipPath))
            throw new FileNotFoundException("Downloaded zip not found.", zipPath);

        var targetDir = Path.Combine(installRoot, version);
        try
        {
            Directory.CreateDirectory(installRoot);

            onStatus?.Invoke("PostgreSql.Status.Extracting");
            await Task.Run(() => ExtractZipFlattened(zipPath, targetDir));

            if (!File.Exists(Path.Combine(targetDir, PostgreSqlDefaults.BinDirName, PostgreSqlDefaults.PgCtlExeName)) ||
                !File.Exists(Path.Combine(targetDir, PostgreSqlDefaults.BinDirName, PostgreSqlDefaults.InitDbExeName)) ||
                !File.Exists(Path.Combine(targetDir, PostgreSqlDefaults.BinDirName, PostgreSqlDefaults.PostgresExeName)))
            {
                throw new InvalidOperationException("Extracted PostgreSQL directory is invalid (bin\\pg_ctl.exe / initdb.exe / postgres.exe missing).");
            }

            onStatus?.Invoke("PostgreSql.Status.Initializing");
            await InitializeDatabaseAsync(targetDir, PostgreSqlDefaults.DefaultPassword, PostgreSqlDefaults.DefaultPort);

            SaveMeta(targetDir, new PostgreSqlInstanceMeta
            {
                Password = PostgreSqlDefaults.DefaultPassword,
                InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
            });

            onStatus?.Invoke("PostgreSql.Status.Done");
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

    private static async Task InitializeDatabaseAsync(string installPath, string password, int port)
    {
        var dataDir = Path.Combine(installPath, PostgreSqlDefaults.DataDirName);
        if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);

        var binDir = Path.Combine(installPath, PostgreSqlDefaults.BinDirName);
        var initdb = Path.Combine(binDir, PostgreSqlDefaults.InitDbExeName);
        var pwdFile = Path.Combine(installPath, ".pg_init_pwd.tmp");
        try
        {
            File.WriteAllText(pwdFile, password, new UTF8Encoding(false));
            var args = new List<string>
            {
                "-D", dataDir,
                "-U", PostgreSqlDefaults.SuperUser,
                "--pwfile", pwdFile,
                "-A", "scram-sha-256",
                "-E", "UTF8",
                "--locale=C"
            };
            var (exitCode, stdout, stderr) = await RunProcessAsync(initdb, args, installPath, 300000);
            if (exitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                throw new InvalidOperationException(
                    $"initdb failed (exit code {exitCode}): {detail.Trim()}");
            }
        }
        finally
        {
            try { if (File.Exists(pwdFile)) File.Delete(pwdFile); } catch { /* 忽略 */ }
        }

        // 初始化后写入端口与监听配置
        var configPath = Path.Combine(dataDir, PostgreSqlDefaults.ConfigFileName);
        var config = File.Exists(configPath) ? File.ReadAllText(configPath) : "";
        config = SetConfigValueInText(config, "port", port.ToString());
        config = SetConfigValueInText(config, "listen_addresses", "'localhost'");
        config = SetConfigValueInText(config, "password_encryption", "'scram-sha-256'");
        File.WriteAllText(configPath, config, new UTF8Encoding(false));
    }

    public async Task StartAsync(string installPath)
    {
        if (IsRunning(installPath)) return;

        var meta = GetMeta(installPath);
        var port = GetPort(installPath);
        if (!IsDataInitialized(GetDataDir(installPath)))
        {
            await InitializeDatabaseAsync(installPath, meta.Password, port);
            if (string.IsNullOrWhiteSpace(meta.InstalledAt))
            {
                meta.InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                SaveMeta(installPath, meta);
            }
        }

        if (IsPortOpen(port))
            throw new PortOccupiedException(port);

        var binDir = Path.Combine(installPath, PostgreSqlDefaults.BinDirName);
        var pgCtl = Path.Combine(binDir, PostgreSqlDefaults.PgCtlExeName);
        var dataDir = GetDataDir(installPath);
        var logPath = GetLogPath(installPath);

        var args = new List<string>
        {
            "start",
            "-D", dataDir,
            "-l", logPath,
            "-w", "-t", "60"
        };
        // 注意：这里不能重定向 pg_ctl 的 stdout/stderr 并等待读到 EOF。
        // pg_ctl 启动的 postgres 后台进程会继承管道写端，导致 ReadToEndAsync 永远等不到结束。
        var exitCode = await RunProcessNoCaptureAsync(pgCtl, args, binDir, 70000);
        if (exitCode != 0)
        {
            var logTail = ReadLogTail(installPath, 1500);
            throw new InvalidOperationException(
                $"pg_ctl start failed (exit code {exitCode}). {logTail}".Trim());
        }

        // 等待端口可连接（pg_ctl -w 已等待就绪，这里再确认）
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < StartReadyTimeoutMs)
        {
            if (IsPortOpen(port)) return;
            await Task.Delay(PollIntervalMs);
        }
        throw new TimeoutException("PostgreSQL did not start listening on port " + port + ".");
    }

    public async Task StopAsync(string installPath)
    {
        if (!IsRunning(installPath)) return;

        var binDir = Path.Combine(installPath, PostgreSqlDefaults.BinDirName);
        try
        {
            var pgCtl = Path.Combine(binDir, PostgreSqlDefaults.PgCtlExeName);
            var dataDir = GetDataDir(installPath);
            var args = new List<string>
            {
                "stop",
                "-D", dataDir,
                "-m", "fast",
                "-w", "-t", "60"
            };
            await RunProcessNoCaptureAsync(pgCtl, args, binDir, 70000);
        }
        catch { /* 失败则强制结束 */ }

        if (await WaitStoppedAsync(installPath, ProcessStopTimeoutMs)) return;

        TryKillProcessesForPath(installPath);
        if (!await WaitStoppedAsync(installPath, ProcessStopTimeoutMs))
            throw new InvalidOperationException("Failed to stop PostgreSQL process.");
    }

    /// <summary>
    /// 仅保存 postgres 密码到本软件元数据（不执行 ALTER ROLE）。
    /// 用于用户在外部工具/命令行修改密码后告知本软件最新密码。
    /// </summary>
    public void SavePasswordWithoutChange(string installPath, string password)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Password is empty.", nameof(password));
        var meta = GetMeta(installPath);
        meta.Password = password;
        SaveMeta(installPath, meta);
    }

    public async Task ChangePasswordAsync(string installPath, string oldPassword, string newPassword)
    {
        if (string.IsNullOrEmpty(newPassword))
            throw new ArgumentException("New password is empty.", nameof(newPassword));
        if (!IsRunning(installPath))
            throw new InvalidOperationException("PostgreSQL is not running.");

        var binDir = Path.Combine(installPath, PostgreSqlDefaults.BinDirName);
        var psql = Path.Combine(binDir, PostgreSqlDefaults.PsqlExeName);
        var port = GetPort(installPath);
        var sql = $"ALTER USER postgres WITH PASSWORD '{newPassword.Replace("'", "''")}';";
        var args = new List<string>
        {
            "-h", "127.0.0.1",
            "-p", port.ToString(),
            "-U", PostgreSqlDefaults.SuperUser,
            "-d", "postgres",
            "-w",
            "-v", "ON_ERROR_STOP=1",
            "-c", sql
        };
        var env = new Dictionary<string, string> { ["PGPASSWORD"] = oldPassword };
        var (exitCode, stdout, stderr) = await RunProcessAsync(psql, args, binDir, 20000, env);
        if (exitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            throw new InvalidOperationException($"ALTER USER failed: {detail.Trim()}");
        }

        var meta = GetMeta(installPath);
        meta.Password = newPassword;
        SaveMeta(installPath, meta);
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
                catch
                {
                    await Task.Delay(400);
                }
            }
        }
        RemoveMeta(installPath);
    }

    public async Task StopAllRunningServicesAsync()
    {
        List<InstalledPostgreSql> installed;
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
        var pid = TryGetRunningPid(installPath);
        if (pid > 0) pids.Add(pid);
        try
        {
            foreach (var process in Process.GetProcessesByName("postgres"))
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

    #region 数据库与用户管理（psql 操作）

    public static bool IsSystemDatabase(string name)
    {
        return name.Equals("postgres", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("template0", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("template1", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsReservedRole(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower == "postgres" || lower.StartsWith("pg_");
    }

    private static string EscapePgIdentifier(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";
    private static string EscapePgLiteral(string value) => "'" + value.Replace("'", "''") + "'";

    private async Task<(int ExitCode, string StdOut, string StdErr)> RunPsqlAsync(
        string installPath, string sql, string database = PostgreSqlDefaults.DefaultDatabase,
        int timeoutMs = 15000)
    {
        var binDir = Path.Combine(installPath, PostgreSqlDefaults.BinDirName);
        var psql = Path.Combine(binDir, PostgreSqlDefaults.PsqlExeName);
        var port = GetPort(installPath);
        var password = GetMeta(installPath).Password;
        var args = new List<string>
        {
            "-h", "127.0.0.1",
            "-p", port.ToString(),
            "-U", PostgreSqlDefaults.SuperUser,
            "-d", database,
            "-w", "-X",
            "-v", "ON_ERROR_STOP=1",
            "-A", "-t",
            "-F", "|",
            "-c", sql
        };
        var env = new Dictionary<string, string> { ["PGPASSWORD"] = password };
        return await RunProcessAsync(psql, args, binDir, timeoutMs, env);
    }

    public async Task<(bool Ok, string Error)> ExecuteSqlAsync(
        string installPath, string sql, string database = PostgreSqlDefaults.DefaultDatabase)
    {
        if (!IsRunning(installPath)) return (false, "PostgreSQL is not running.");
        try
        {
            var (exitCode, stdout, stderr) = await RunPsqlAsync(installPath, sql, database);
            if (exitCode == 0) return (true, "");
            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            if (string.IsNullOrWhiteSpace(detail)) detail = $"exit code {exitCode}";
            return (false, detail.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private async Task<(bool Ok, List<string> Lines, string Error)> QueryLinesAsync(
        string installPath, string sql, string database = PostgreSqlDefaults.DefaultDatabase)
    {
        if (!IsRunning(installPath)) return (false, new List<string>(), "PostgreSQL is not running.");
        try
        {
            var (exitCode, stdout, stderr) = await RunPsqlAsync(installPath, sql, database);
            if (exitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                if (string.IsNullOrWhiteSpace(detail)) detail = $"exit code {exitCode}";
                return (false, new List<string>(), detail.Trim());
            }
            var lines = stdout.Replace("\r\n", "\n").Split('\n')
                .Select(l => l.TrimEnd('\r'))
                .Where(l => l.Length > 0)
                .ToList();
            return (true, lines, "");
        }
        catch (Exception ex)
        {
            return (false, new List<string>(), ex.Message);
        }
    }

    public async Task<(bool Ok, List<PostgreSqlDatabaseInfo> Databases, string Error)> GetDatabasesAsync(
        string installPath)
    {
        var result = await QueryLinesAsync(installPath,
            "SELECT datname, pg_encoding_to_char(encoding), pg_get_userbyid(datdba) " +
            "FROM pg_database WHERE datistemplate = false AND datname <> 'postgres' ORDER BY datname;");
        if (!result.Ok) return (false, new List<PostgreSqlDatabaseInfo>(), result.Error);
        var list = new List<PostgreSqlDatabaseInfo>();
        foreach (var line in result.Lines)
        {
            var parts = line.Split('|');
            if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0])) continue;
            list.Add(new PostgreSqlDatabaseInfo
            {
                Name = parts[0],
                Encoding = parts.Length > 1 ? parts[1] : "",
                Owner = parts.Length > 2 ? parts[2] : ""
            });
        }
        return (true, list, "");
    }

    public async Task<(bool Ok, string Error)> CreateDatabaseAsync(
        string installPath, string name, string encoding = "UTF8")
    {
        if (string.IsNullOrWhiteSpace(name)) return (false, "Database name is empty.");
        if (IsSystemDatabase(name)) return (false, "Reserved database name.");
        if (string.IsNullOrWhiteSpace(encoding)) encoding = "UTF8";
        if (!encoding.All(c => char.IsLetterOrDigit(c) || c == '_'))
            return (false, "Invalid encoding.");

        var create = await ExecuteSqlAsync(installPath,
            $"CREATE DATABASE {EscapePgIdentifier(name)} WITH ENCODING {EscapePgLiteral(encoding)} TEMPLATE template0;");
        if (!create.Ok) return create;

        // 回收 PUBLIC 默认连接权限，使“分配用户”后的访问控制生效
        var revoke = await ExecuteSqlAsync(installPath,
            $"REVOKE ALL ON DATABASE {EscapePgIdentifier(name)} FROM PUBLIC;");
        return revoke;
    }

    public async Task<(bool Ok, string Error)> DropDatabaseAsync(string installPath, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return (false, "Database name is empty.");
        if (IsSystemDatabase(name)) return (false, "System database cannot be dropped.");
        return await ExecuteSqlAsync(installPath,
            $"DROP DATABASE {EscapePgIdentifier(name)} WITH (FORCE);");
    }

    public async Task<(bool Ok, List<PostgreSqlUserInfo> Users, string Error)> GetUsersAsync(string installPath)
    {
        var result = await QueryLinesAsync(installPath,
            "SELECT rolname, rolsuper, rolcreatedb, rolcanlogin FROM pg_roles " +
            "WHERE rolname NOT LIKE 'pg_%' AND rolname <> 'postgres' ORDER BY rolname;");
        if (!result.Ok) return (false, new List<PostgreSqlUserInfo>(), result.Error);
        var users = new List<PostgreSqlUserInfo>();
        foreach (var line in result.Lines)
        {
            var parts = line.Split('|');
            if (parts.Length < 4) continue;
            static bool ParseBool(string text) =>
                text.Trim().Equals("t", StringComparison.OrdinalIgnoreCase) ||
                text.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
            users.Add(new PostgreSqlUserInfo
            {
                User = parts[0],
                IsSuperuser = ParseBool(parts[1]),
                CanCreateDb = ParseBool(parts[2]),
                CanLogin = ParseBool(parts[3])
            });
        }
        return (true, users, "");
    }

    public async Task<(bool Ok, string Error)> CreateUserAsync(
        string installPath, string user, string password, bool canLogin, PostgreSqlRolePrivilege privilege)
    {
        if (string.IsNullOrWhiteSpace(user)) return (false, "Username is empty.");
        if (IsReservedRole(user)) return (false, "Reserved role name.");
        if (string.IsNullOrEmpty(password)) return (false, "Password is empty.");

        var privilegeSql = privilege switch
        {
            PostgreSqlRolePrivilege.Superuser => " SUPERUSER CREATEDB",
            PostgreSqlRolePrivilege.CreateDb => " CREATEDB",
            _ => " NOSUPERUSER NOCREATEDB"
        };
        var sql = $"CREATE ROLE {EscapePgIdentifier(user)} WITH " +
                  (canLogin ? "LOGIN" : "NOLOGIN") +
                  $" PASSWORD {EscapePgLiteral(password)}{privilegeSql};";
        var result = await ExecuteSqlAsync(installPath, sql);
        if (result.Ok)
        {
            var meta = GetMeta(installPath);
            meta.UserPasswords[UserMetaKey(user)] = password;
            SaveMeta(installPath, meta);
        }
        return result;
    }

    public async Task<(bool Ok, string Error)> DropUserAsync(string installPath, string user)
    {
        if (IsReservedRole(user)) return (false, "Reserved role cannot be dropped.");

        // 先在各数据库中把该用户拥有的对象转交给 postgres，避免 DROP ROLE 因对象依赖失败
        var dbsResult = await GetDatabasesAsync(installPath);
        var targets = new List<string> { PostgreSqlDefaults.DefaultDatabase };
        if (dbsResult.Ok)
        {
            foreach (var db in dbsResult.Databases)
            {
                if (targets.Any(t => t.Equals(db.Name, StringComparison.OrdinalIgnoreCase))) continue;
                targets.Add(db.Name);
            }
        }
        foreach (var db in targets)
        {
            // 数据库可能已被删除等失败场景忽略，最终仍以 DROP ROLE 结果为准
            await ExecuteSqlAsync(installPath,
                $"REASSIGN OWNED BY {EscapePgIdentifier(user)} TO {EscapePgIdentifier(PostgreSqlDefaults.SuperUser)};",
                db);
        }

        var result = await ExecuteSqlAsync(installPath,
            $"DROP ROLE {EscapePgIdentifier(user)};");
        if (result.Ok)
        {
            var meta = GetMeta(installPath);
            if (meta.UserPasswords.Remove(UserMetaKey(user))) SaveMeta(installPath, meta);
        }
        return result;
    }

    public async Task<(bool Ok, string Error)> ChangeUserPasswordAsync(
        string installPath, string user, string newPassword)
    {
        if (IsReservedRole(user)) return (false, "Reserved role cannot be changed.");
        if (string.IsNullOrEmpty(newPassword)) return (false, "New password is empty.");
        var result = await ExecuteSqlAsync(installPath,
            $"ALTER ROLE {EscapePgIdentifier(user)} WITH PASSWORD {EscapePgLiteral(newPassword)};");
        if (result.Ok)
        {
            var meta = GetMeta(installPath);
            meta.UserPasswords[UserMetaKey(user)] = newPassword;
            SaveMeta(installPath, meta);
        }
        return result;
    }

    public async Task<(bool Ok, string Error)> SetUserCanLoginAsync(
        string installPath, string user, bool canLogin)
    {
        if (IsReservedRole(user)) return (false, "Reserved role cannot be changed.");
        return await ExecuteSqlAsync(installPath,
            $"ALTER ROLE {EscapePgIdentifier(user)} WITH {(canLogin ? "LOGIN" : "NOLOGIN")};");
    }

    public async Task<(bool Ok, string Error)> ChangeUserPrivilegeAsync(
        string installPath, string user, PostgreSqlRolePrivilege privilege)
    {
        if (IsReservedRole(user)) return (false, "Reserved role cannot be changed.");
        var privilegeSql = privilege switch
        {
            PostgreSqlRolePrivilege.Superuser => "SUPERUSER CREATEDB",
            PostgreSqlRolePrivilege.CreateDb => "NOSUPERUSER CREATEDB",
            _ => "NOSUPERUSER NOCREATEDB"
        };
        return await ExecuteSqlAsync(installPath,
            $"ALTER ROLE {EscapePgIdentifier(user)} WITH {privilegeSql};");
    }

    /// <summary>返回 用户名 -> 可访问的自定义数据库集合（含所有者与显式 CONNECT 授权）</summary>
    public async Task<(bool Ok, Dictionary<string, HashSet<string>> Map, string Error)> GetUserDatabaseAccessMapAsync(
        string installPath)
    {
        var sql =
            "SELECT r.rolname, d.datname " +
            "FROM pg_roles r JOIN pg_database d ON d.datistemplate = false AND d.datname <> 'postgres' " +
            "WHERE r.rolname <> 'postgres' AND r.rolname NOT LIKE 'pg_%' " +
            "AND (pg_get_userbyid(d.datdba) = r.rolname " +
            "OR (d.datacl IS NOT NULL AND EXISTS (" +
            "SELECT 1 FROM aclexplode(d.datacl) a WHERE a.grantee = r.oid AND a.privilege_type = 'CONNECT'))) " +
            "ORDER BY r.rolname, d.datname;";
        var result = await QueryLinesAsync(installPath, sql);
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (!result.Ok) return (false, map, result.Error);
        foreach (var line in result.Lines)
        {
            var parts = line.Split('|');
            if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0])) continue;
            if (!map.TryGetValue(parts[0], out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                map[parts[0]] = set;
            }
            set.Add(parts[1]);
        }
        return (true, map, "");
    }

    /// <summary>按勾选的数据库调整用户可访问权限（GRANT/REVOKE CONNECT + public schema 权限）</summary>
    public async Task<(bool Ok, string Error)> UpdateUserDatabaseAccessAsync(
        string installPath, string user, IReadOnlyCollection<string> selectedDatabases)
    {
        if (IsReservedRole(user)) return (false, "Reserved role cannot be configured.");

        var superResult = await QueryLinesAsync(installPath,
            $"SELECT rolsuper FROM pg_roles WHERE rolname = {EscapePgLiteral(user)};");
        if (superResult.Ok && superResult.Lines.Count > 0 &&
            superResult.Lines[0].Trim().Equals("t", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Superuser can access all databases.");
        }

        var mapResult = await GetUserDatabaseAccessMapAsync(installPath);
        if (!mapResult.Ok) return (false, mapResult.Error);
        var current = mapResult.Map.TryGetValue(user, out var set)
            ? new HashSet<string>(set, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selected = new HashSet<string>(
            selectedDatabases.Where(d => !string.IsNullOrWhiteSpace(d) && !IsSystemDatabase(d)),
            StringComparer.OrdinalIgnoreCase);

        var errors = new List<string>();
        foreach (var db in selected.Where(db => !current.Contains(db)))
        {
            var grant = await ExecuteSqlAsync(installPath,
                $"GRANT CONNECT, TEMPORARY ON DATABASE {EscapePgIdentifier(db)} TO {EscapePgIdentifier(user)};");
            if (!grant.Ok) { errors.Add($"{db}: {grant.Error}"); continue; }
            var schemaGrant = await ExecuteSqlAsync(installPath,
                $"GRANT USAGE, CREATE ON SCHEMA public TO {EscapePgIdentifier(user)};", db);
            if (!schemaGrant.Ok) errors.Add($"{db}: {schemaGrant.Error}");
        }

        foreach (var db in current.Where(db => !selected.Contains(db) && !IsSystemDatabase(db)))
        {
            var revoke = await ExecuteSqlAsync(installPath,
                $"REVOKE CONNECT, TEMPORARY ON DATABASE {EscapePgIdentifier(db)} FROM {EscapePgIdentifier(user)};");
            if (!revoke.Ok) { errors.Add($"{db}: {revoke.Error}"); continue; }
            var schemaRevoke = await ExecuteSqlAsync(installPath,
                $"REVOKE ALL ON SCHEMA public FROM {EscapePgIdentifier(user)};", db);
            if (!schemaRevoke.Ok) errors.Add($"{db}: {schemaRevoke.Error}");
        }

        return errors.Count == 0 ? (true, "") : (false, string.Join("\n", errors));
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

    /// <summary>运行会派生子进程的命令（如 pg_ctl）：不重定向输出，避免子进程继承管道导致永远等待</summary>
    private static async Task<int> RunProcessNoCaptureAsync(
        string fileName, IEnumerable<string> args, string workingDir, int timeoutMs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            throw new InvalidOperationException($"Failed to start {Path.GetFileName(fileName)}.");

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
        return process.ExitCode;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        string fileName, IEnumerable<string> args, string workingDir, int timeoutMs,
        IReadOnlyDictionary<string, string>? environment = null)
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
        if (environment != null)
        {
            foreach (var (key, value) in environment)
                psi.Environment[key] = value;
        }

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
