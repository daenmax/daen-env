using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// Nginx 模块服务：
/// - 共享 web.json 目录（WebCatalogService）；
/// - 解压 nginx zip 到 &lt;安装根目录&gt;\&lt;版本&gt;，写入托管主配置 nginx.conf；
/// - 同一时间只允许一个已安装的 Nginx 实例运行（启动新实例前自动停止其他实例）；
/// - 每个 Nginx 实例的建站数据相互隔离：conf\daen-env\sites.json + sites\&lt;id&gt;.conf + sites.inc；
/// - 建站的所有变更都要求 Nginx 处于运行状态，写入后先 nginx -t 校验再 -s reload，失败自动回滚；
/// - 支持站点域名同步写入系统 hosts 文件（带标记，可回滚/清理）。
/// </summary>
public sealed class NginxService
{
    private const int StartWaitMs = 900;
    private const int TestTimeoutMs = 15000;
    private const int SignalTimeoutMs = 8000;
    private const int StopWaitMs = 6000;
    private const int PollIntervalMs = 200;
    private const int LogTailChars = 1600;

    public static NginxService Instance { get; } = new();

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _siteLock = new(1, 1);

    /// <summary>服务启停、站点/配置变化事件（可能来自后台线程）</summary>
    public event Action? StateChanged;

    public event Action? CatalogChanged
    {
        add => WebCatalogService.Instance.CatalogChanged += value;
        remove => WebCatalogService.Instance.CatalogChanged -= value;
    }

    public string LastError => WebCatalogService.Instance.LastError;
    public bool HasLoaded => WebCatalogService.Instance.HasLoaded;
    public WebCatalog? Catalog => WebCatalogService.Instance.Catalog;

    /// <summary>默认 Nginx 安装根目录：exe 同级\Extensions\Nginx</summary>
    public static string DefaultInstallDir =>
        Path.Combine(DataPathService.ExeDir, MySqlService.ExtensionsDirName, NginxDefaults.InstallDirName);

    /// <summary>当前生效的 Nginx 安装根目录</summary>
    public string ResolveInstallRoot()
    {
        var custom = SettingsService.Instance.Settings.NginxInstallDir?.Trim() ?? "";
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

    #region 目录数据与路径

    public Task EnsureCatalogLoadedAsync(bool force = false) =>
        WebCatalogService.Instance.EnsureCatalogLoadedAsync(force);

    public List<NginxDownload> GetDownloads()
    {
        var result = new List<NginxDownload>();
        var catalog = Catalog;
        if (catalog == null) return result;
        foreach (var (version, url) in catalog.Nginx)
        {
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url)) continue;
            result.Add(new NginxDownload { Version = version, Url = url });
        }
        return result;
    }

    public NginxDownload? FindDownload(string version) =>
        GetDownloads().FirstOrDefault(d =>
            d.Version.Equals(version, StringComparison.OrdinalIgnoreCase));

    public string GetExePath(string installPath) =>
        Path.Combine(installPath, NginxDefaults.ExeName);

    public string GetConfigPath(string installPath) =>
        Path.Combine(installPath, "conf", NginxDefaults.ConfigFileName);

    public string GetLogPath(string installPath) =>
        Path.Combine(installPath, NginxDefaults.LogDirName, NginxDefaults.LogFileName);

    public string GetManagedDir(string installPath) =>
        Path.Combine(installPath, "conf", NginxDefaults.ManagedDirName);

    public string GetSitesMetadataFile(string installPath) =>
        Path.Combine(GetManagedDir(installPath), NginxDefaults.SitesFileName);

    public string GetSiteConfigDir(string installPath) =>
        Path.Combine(GetManagedDir(installPath), NginxDefaults.SiteConfDirName);

    public string GetSiteConfigPath(string installPath, string siteId) =>
        Path.Combine(GetSiteConfigDir(installPath), $"{siteId}.conf");

    public string GetIncludeFile(string installPath) =>
        Path.Combine(GetManagedDir(installPath), NginxDefaults.IncludeFileName);

    public string GetDefaultHtmlDir(string installPath) =>
        Path.Combine(installPath, NginxDefaults.HtmlDirName);

    #endregion

    #region 扫描与状态

    private static bool HasNginxBinaries(string dir) =>
        File.Exists(Path.Combine(dir, NginxDefaults.ExeName)) &&
        File.Exists(Path.Combine(dir, "conf", NginxDefaults.ConfigFileName));

    public List<InstalledNginx> ScanInstalled()
    {
        var result = new List<InstalledNginx>();
        var root = ResolveInstallRoot();
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return result;

        var downloads = GetDownloads();
        var versions = downloads.Select(d => d.Version).ToList();
        if (versions.Count == 0)
        {
            // 离线且缓存缺失时仍显示已有安装目录
            try
            {
                foreach (var dir in Directory.GetDirectories(root))
                {
                    if (HasNginxBinaries(dir)) versions.Add(Path.GetFileName(dir));
                }
            }
            catch { /* 忽略 */ }
        }

        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var version in versions)
        {
            var path = FindInstalledPath(root, version, usedPaths);
            if (string.IsNullOrEmpty(path)) continue;
            usedPaths.Add(path);
            result.Add(BuildInstalledInfo(version, path));
        }
        return result;
    }

    private static string FindInstalledPath(string root, string version, HashSet<string> usedPaths)
    {
        var direct = Path.Combine(root, version);
        if (HasNginxBinaries(direct) && !usedPaths.Contains(direct)) return direct;

        try
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                if (usedPaths.Contains(dir)) continue;
                if (!Path.GetFileName(dir).Contains(version, StringComparison.OrdinalIgnoreCase)) continue;
                if (HasNginxBinaries(dir)) return dir;
            }
        }
        catch { /* 忽略 */ }
        return "";
    }

    private InstalledNginx BuildInstalledInfo(string version, string installPath)
    {
        var store = TryLoadStore(installPath);
        var ports = store.Sites
            .Where(s => NginxConfigBuilder.IsValidPort(s.Port))
            .Select(s => s.Port)
            .Distinct()
            .OrderBy(p => p)
            .ToList();

        var installedAt = "";
        try { installedAt = Directory.GetCreationTime(installPath).ToString("yyyy-MM-dd HH:mm"); }
        catch { /* 忽略 */ }

        return new InstalledNginx
        {
            Version = version,
            InstallPath = installPath,
            IsRunning = IsRunning(installPath),
            ConfigPath = GetConfigPath(installPath),
            LogPath = GetLogPath(installPath),
            SiteCount = store.Sites.Count,
            EnabledSiteCount = store.Sites.Count(s => s.State == NginxSiteState.Enabled),
            Ports = ports.Count > 0 ? string.Join(", ", ports) : "-",
            InstalledAt = installedAt,
            Source = "Nginx.Detail.SourceValue"
        };
    }

    /// <summary>某个安装实例的 Nginx 进程是否正在运行（通过进程可执行文件路径判断）</summary>
    public bool IsRunning(string installPath)
    {
        try
        {
            foreach (var process in Process.GetProcessesByName("nginx"))
            {
                try
                {
                    var file = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(file) && IsPathUnder(file, installPath))
                        return true;
                }
                catch { /* 其他权限进程无法读取路径，忽略 */ }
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

    #endregion

    #region 安装与卸载

    /// <summary>安装 Nginx：解压 zip 到 &lt;安装根目录&gt;\&lt;版本&gt; 并初始化托管配置</summary>
    public async Task<string> InstallAsync(
        string version, string zipPath, string installRoot, Action<string>? onStatus = null)
    {
        if (string.IsNullOrWhiteSpace(version))
            throw new ArgumentException("Version is empty.", nameof(version));
        if (string.IsNullOrWhiteSpace(installRoot) || !InstallPathValidator.IsValid(installRoot, out _))
            throw new InvalidOperationException("Invalid Nginx install directory.");
        if (!File.Exists(zipPath))
            throw new FileNotFoundException("Downloaded zip not found.", zipPath);

        var targetDir = Path.Combine(installRoot, version);
        try
        {
            Directory.CreateDirectory(installRoot);

            onStatus?.Invoke("Nginx.Status.Extracting");
            await Task.Run(() => ExtractZipFlattened(zipPath, targetDir));

            if (!HasNginxBinaries(targetDir))
                throw new InvalidOperationException("Extracted Nginx directory is invalid (nginx.exe / conf\\nginx.conf missing).");

            onStatus?.Invoke("Nginx.Status.Configuring");
            await Task.Run(() => InitializeInstalledDirectory(targetDir));

            onStatus?.Invoke("Nginx.Status.Done");
            StateChanged?.Invoke();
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

        // 查找 zip 的第一层目录（如 nginx-1.31.11/），解压时去掉这一层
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

    /// <summary>安装完成后写入托管主配置、备份原始配置并初始化站点数据目录</summary>
    private void InitializeInstalledDirectory(string installPath)
    {
        var confDir = Path.Combine(installPath, "conf");
        var configPath = GetConfigPath(installPath);

        try
        {
            var backupPath = Path.Combine(confDir, NginxDefaults.OriginalConfigBackupName);
            if (File.Exists(configPath) && !File.Exists(backupPath))
                File.Copy(configPath, backupPath, overwrite: false);

            File.WriteAllText(configPath, NginxConfigBuilder.BuildBaseMainConfig(), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to write nginx.conf: {ex.Message}", ex);
        }

        Directory.CreateDirectory(GetManagedDir(installPath));
        Directory.CreateDirectory(GetSiteConfigDir(installPath));
        Directory.CreateDirectory(Path.GetDirectoryName(GetLogPath(installPath))!);
        Directory.CreateDirectory(GetDefaultHtmlDir(installPath));

        if (!File.Exists(GetSitesMetadataFile(installPath)))
            SaveStore(installPath, new NginxSiteStore());
        if (!File.Exists(GetIncludeFile(installPath)))
            File.WriteAllText(GetIncludeFile(installPath),
                NginxConfigBuilder.RenderSitesInclude(Array.Empty<NginxSite>()), new UTF8Encoding(false));
    }

    /// <summary>确保已有 Nginx 安装也包含托管配置 include（只注入一次，不改其他配置）</summary>
    private void EnsureManagedConfig(string installPath)
    {
        var configPath = GetConfigPath(installPath);
        if (!File.Exists(configPath))
            throw new InvalidOperationException("Nginx.Config.Missing");

        Directory.CreateDirectory(GetManagedDir(installPath));
        Directory.CreateDirectory(GetSiteConfigDir(installPath));
        Directory.CreateDirectory(Path.GetDirectoryName(GetLogPath(installPath))!);

        if (!File.Exists(GetSitesMetadataFile(installPath)))
            SaveStore(installPath, new NginxSiteStore());

        var store = LoadStore(installPath);
        if (!File.Exists(GetIncludeFile(installPath)))
            File.WriteAllText(GetIncludeFile(installPath),
                NginxConfigBuilder.RenderSitesInclude(store.Sites), new UTF8Encoding(false));

        var text = File.ReadAllText(configPath);
        if (text.Contains("daen-env/sites.inc", StringComparison.OrdinalIgnoreCase)) return;

        if (string.IsNullOrWhiteSpace(text))
        {
            File.WriteAllText(configPath, NginxConfigBuilder.BuildBaseMainConfig(), new UTF8Encoding(false));
            return;
        }

        var backupPath = Path.Combine(Path.GetDirectoryName(configPath)!, NginxDefaults.OriginalConfigBackupName);
        try
        {
            if (!File.Exists(backupPath)) File.Copy(configPath, backupPath, overwrite: false);
        }
        catch { /* 备份失败不阻塞 */ }

        var insertIndex = text.LastIndexOf('}');
        if (insertIndex < 0) throw new InvalidOperationException("Nginx.Config.Invalid");
        var newText = text.Insert(insertIndex, "    include daen-env/sites.inc;\n");
        File.WriteAllText(configPath, newText, new UTF8Encoding(false));
    }

    public async Task UninstallAsync(string installPath)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (IsRunning(installPath)) await StopCoreAsync(installPath);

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
        finally
        {
            _lifecycleLock.Release();
        }

        // 清理该实例的 hosts 同步项
        SyncHostsFile();
        StateChanged?.Invoke();
    }

    #endregion

    #region 启动 / 停止 / 重载

    /// <summary>启动指定 Nginx 实例（会先停止其他正在运行的已安装 Nginx，保证同时只有一个运行）</summary>
    public async Task StartAsync(string installPath)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (IsRunning(installPath)) return;

            await StopOtherInstancesCoreAsync(installPath);
            EnsureManagedConfig(installPath);

            var (testOk, testOutput) = await TestConfigCoreAsync(installPath);
            if (!testOk)
                throw new InvalidOperationException(
                    LocalizationService.Tr("Nginx.Start.ConfigInvalid") + " " + testOutput);

            var exe = GetExePath(installPath);
            if (!File.Exists(exe))
                throw new InvalidOperationException("nginx.exe not found: " + exe);

            var psi = BuildProcessStartInfo(installPath, redirect: false);
            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start nginx.exe.");

            await Task.Delay(StartWaitMs);
            try { process.Refresh(); } catch { /* 忽略 */ }

            if (process.HasExited)
            {
                var log = ReadErrorLogTail(installPath);
                var message = string.IsNullOrWhiteSpace(log)
                    ? $"nginx exited with code {process.ExitCode}."
                    : $"nginx exited with code {process.ExitCode}: {log}";
                throw new InvalidOperationException(message);
            }

            if (!IsRunning(installPath))
                throw new InvalidOperationException("Nginx process did not stay running.");

            StateChanged?.Invoke();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(string installPath)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            await StopCoreAsync(installPath);
            StateChanged?.Invoke();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <summary>停止某个实例（调用方需持有 _lifecycleLock 或确保不并发）</summary>
    private async Task StopCoreAsync(string installPath)
    {
        if (!IsRunning(installPath)) return;

        await TrySendSignalAsync(installPath, "quit", SignalTimeoutMs);
        if (await WaitStoppedAsync(installPath, StopWaitMs)) return;

        await TrySendSignalAsync(installPath, "stop", SignalTimeoutMs);
        if (await WaitStoppedAsync(installPath, StopWaitMs / 2)) return;

        TryKillProcessesForPath(installPath);
        await WaitStoppedAsync(installPath, StopWaitMs / 2);
    }

    private async Task StopOtherInstancesCoreAsync(string keepInstallPath)
    {
        var root = ResolveInstallRoot();
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;

        List<string> dirs;
        try { dirs = Directory.GetDirectories(root).ToList(); }
        catch { return; }

        foreach (var dir in dirs)
        {
            if (PathsEqual(dir, keepInstallPath)) continue;
            if (!HasNginxBinaries(dir)) continue;
            if (!IsRunning(dir)) continue;
            await StopCoreAsync(dir);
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

    /// <summary>重载 Nginx 配置（要求实例正在运行）</summary>
    public async Task ReloadAsync(string installPath)
    {
        await _siteLock.WaitAsync();
        try
        {
            if (!IsRunning(installPath))
                throw new InvalidOperationException("Nginx.NotRunning");

            var (testOk, testOutput) = await TestConfigCoreAsync(installPath);
            if (!testOk) throw new InvalidOperationException(testOutput);

            var (code, output) = await TrySendSignalAsync(installPath, "reload", SignalTimeoutMs);
            if (code != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(output)
                    ? $"nginx -s reload failed (exit code {code})."
                    : output);

            StateChanged?.Invoke();
        }
        finally
        {
            _siteLock.Release();
        }
    }

    /// <summary>对外校验配置语法（不要求正在运行）</summary>
    public async Task<(bool Ok, string Output)> ValidateConfigAsync(string installPath)
    {
        return await TestConfigCoreAsync(installPath);
    }

    private async Task<(bool Ok, string Output)> TestConfigCoreAsync(string installPath)
    {
        var (code, output) = await RunNginxCommandAsync(installPath, new[] { "-t" }, TestTimeoutMs);
        return (code == 0, output);
    }

    private async Task<(int Code, string Output)> TrySendSignalAsync(
        string installPath, string signal, int timeoutMs)
    {
        try
        {
            return await RunNginxCommandAsync(installPath, new[] { "-s", signal }, timeoutMs);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private ProcessStartInfo BuildProcessStartInfo(string installPath, bool redirect, params string[] extraArgs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = GetExePath(installPath),
            WorkingDirectory = installPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect
        };
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add(BuildPrefixArg(installPath));
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("conf/nginx.conf");
        foreach (var arg in extraArgs) psi.ArgumentList.Add(arg);
        return psi;
    }

    private static string BuildPrefixArg(string installPath)
    {
        var full = Path.GetFullPath(installPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Replace('\\', '/');
        return full + "/";
    }

    private async Task<(int Code, string Output)> RunNginxCommandAsync(
        string installPath, IReadOnlyList<string> extraArgs, int timeoutMs)
    {
        var exe = GetExePath(installPath);
        if (!File.Exists(exe))
            throw new InvalidOperationException("nginx.exe not found: " + exe);

        var psi = BuildProcessStartInfo(installPath, redirect: true, extraArgs.ToArray());
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start nginx.exe.");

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
            throw new TimeoutException("nginx command timed out.");
        }

        var output = ((await stdoutTask) + "\n" + (await stderrTask)).Trim();
        return (process.ExitCode, output);
    }

    private void TryKillProcessesForPath(string installPath)
    {
        try
        {
            foreach (var process in Process.GetProcessesByName("nginx"))
            {
                try
                {
                    var file = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(file) && IsPathUnder(file, installPath))
                        process.Kill(entireProcessTree: true);
                }
                catch { /* 忽略 */ }
                finally { process.Dispose(); }
            }
        }
        catch { /* 忽略 */ }
    }

    private string ReadErrorLogTail(string installPath)
    {
        try
        {
            var path = GetLogPath(installPath);
            if (!File.Exists(path)) return "";
            var text = FileServerLog.ReadTail(path, LogTailChars);
            return text.Length > LogTailChars ? text[^LogTailChars..] : text;
        }
        catch { return ""; }
    }

    public async Task StopAllRunningServicesAsync()
    {
        var root = ResolveInstallRoot();
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;

        List<string> dirs;
        try { dirs = Directory.GetDirectories(root).ToList(); }
        catch { return; }

        foreach (var dir in dirs)
        {
            try
            {
                if (!HasNginxBinaries(dir) || !IsRunning(dir)) continue;
                await StopAsync(dir);
            }
            catch { /* 忽略 */ }
        }
    }

    #endregion

    #region 主配置读写

    public string GetMainConfigText(string installPath)
    {
        var path = GetConfigPath(installPath);
        if (!File.Exists(path)) return "";
        try { return File.ReadAllText(path); }
        catch { return ""; }
    }

    /// <summary>保存主配置 nginx.conf（自动校验；运行中则自动重载，失败回滚）</summary>
    public async Task SaveMainConfigTextAsync(string installPath, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("Nginx.Config.Empty");

        await _siteLock.WaitAsync();
        try
        {
            var configPath = GetConfigPath(installPath);
            var oldText = File.Exists(configPath) ? File.ReadAllText(configPath) : null;
            var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
            try
            {
                File.WriteAllText(configPath, normalized, new UTF8Encoding(false));

                var (testOk, testOutput) = await TestConfigCoreAsync(installPath);
                if (!testOk) throw new InvalidOperationException(testOutput);

                if (IsRunning(installPath))
                {
                    var (code, output) = await TrySendSignalAsync(installPath, "reload", SignalTimeoutMs);
                    if (code != 0)
                        throw new InvalidOperationException(string.IsNullOrWhiteSpace(output)
                            ? $"nginx -s reload failed (exit code {code})."
                            : output);
                }

                StateChanged?.Invoke();
            }
            catch
            {
                try
                {
                    if (oldText != null) File.WriteAllText(configPath, oldText, new UTF8Encoding(false));
                }
                catch { /* 忽略回滚失败 */ }
                if (IsRunning(installPath))
                {
                    try { await TrySendSignalAsync(installPath, "reload", SignalTimeoutMs); } catch { /* 忽略 */ }
                }
                throw;
            }
        }
        finally
        {
            _siteLock.Release();
        }
    }

    #endregion

    #region 站点数据（按安装目录隔离）读写

    private NginxSiteStore LoadStore(string installPath)
    {
        try
        {
            var file = GetSitesMetadataFile(installPath);
            if (!File.Exists(file)) return new NginxSiteStore();
            var store = new JsonStore<NginxSiteStore>(file).Load() ?? new NginxSiteStore();
            store.Sites ??= new List<NginxSite>();
            foreach (var site in store.Sites)
            {
                site.Locations ??= new List<NginxLocation>();
                if (string.IsNullOrWhiteSpace(site.Id)) site.Id = NewId();
            }
            return store;
        }
        catch
        {
            return new NginxSiteStore();
        }
    }

    private NginxSiteStore TryLoadStore(string installPath)
    {
        try { return LoadStore(installPath); }
        catch { return new NginxSiteStore(); }
    }

    private void SaveStore(string installPath, NginxSiteStore store)
    {
        Directory.CreateDirectory(GetManagedDir(installPath));
        new JsonStore<NginxSiteStore>(GetSitesMetadataFile(installPath)).Save(store);
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try
        {
            return Path.GetFullPath(a)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Equals(Path.GetFullPath(b)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return a.Equals(b, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>读取某个 Nginx 实例的全部站点副本列表</summary>
    public List<NginxSite> GetSites(string installPath)
    {
        return LoadStore(installPath).Sites.Select(s => s.Clone()).ToList();
    }

    public NginxSite? GetSite(string installPath, string siteId) =>
        LoadStore(installPath).Sites.FirstOrDefault(s =>
            s.Id.Equals(siteId, StringComparison.OrdinalIgnoreCase))?.Clone();

    /// <summary>读取站点 conf 文件内容（文件不存在则按内存数据渲染）</summary>
    public string GetSiteConfigText(string installPath, string siteId)
    {
        try
        {
            var path = GetSiteConfigPath(installPath, siteId);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        catch { /* 忽略 */ }
        var site = GetSite(installPath, siteId);
        return site == null ? "" : NginxConfigBuilder.RenderSiteConfig(site);
    }

    #endregion

    #region 站点校验

    /// <summary>规范化并校验站点数据（失败抛出带语言键的异常）</summary>
    private static NginxSite NormalizeAndValidateSite(NginxSite input)
    {
        var site = input.Clone();
        if (!Enum.IsDefined(site.Kind))
            throw new InvalidOperationException("Nginx.Validate.SiteKind");
        if (!Enum.IsDefined(site.BindMode))
            throw new InvalidOperationException("Nginx.Validate.BindMode");
        if (!Enum.IsDefined(site.State))
            throw new InvalidOperationException("Nginx.Validate.State");

        if (site.BindMode == NginxSiteBindMode.Domain)
        {
            if (!NginxConfigBuilder.TryNormalizeDomains(site.Domains, out var domains))
                throw new InvalidOperationException("Nginx.Validate.Domains");
            site.Domains = string.Join("\n", domains);
            site.BindIp = NginxDefaults.DefaultBindIp;
        }
        else
        {
            if (!NginxConfigBuilder.TryNormalizeIpv4(site.BindIp, out var ip))
                throw new InvalidOperationException("Nginx.Validate.BindIp");
            site.BindIp = ip;
            site.Domains = "";
            site.SyncHost = false;
        }

        if (!NginxConfigBuilder.IsValidPort(site.Port))
            throw new InvalidOperationException("Nginx.Validate.Port");
        if (!NginxConfigBuilder.TryNormalizePath(site.MatchPath, out var matchPath))
            throw new InvalidOperationException("Nginx.Validate.MatchPath");
        site.MatchPath = matchPath;
        if (site.TimeoutSeconds < NginxDefaults.MinTimeoutSeconds ||
            site.TimeoutSeconds > NginxDefaults.MaxTimeoutSeconds)
            throw new InvalidOperationException("Nginx.Validate.Timeout");

        if (site.Kind == NginxSiteKind.ReverseProxy)
        {
            if (!Enum.IsDefined(site.ProxyType))
                throw new InvalidOperationException("Nginx.Validate.ProxyType");
            if (!NginxConfigBuilder.TryNormalizeForwardUrl(site.ForwardUrl, out var forward))
                throw new InvalidOperationException("Nginx.Validate.ForwardUrl");
            site.ForwardUrl = forward;
            site.RootDirectory = "";
            site.IndexFiles = NginxDefaults.DefaultIndexFiles;
            site.Locations = new List<NginxLocation>();
        }
        else
        {
            if (!NginxConfigBuilder.TryNormalizeDirectory(site.RootDirectory, out var root))
                throw new InvalidOperationException("Nginx.Validate.RootDir");
            site.RootDirectory = root;
            if (!NginxConfigBuilder.TryNormalizeIndexFiles(site.IndexFiles, out var indexFiles))
                throw new InvalidOperationException("Nginx.Validate.IndexFiles");
            site.IndexFiles = indexFiles;
            site.ForwardUrl = "";
            site.ProxyType = NginxProxyType.Http;

            var locations = new List<NginxLocation>();
            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var loc in site.Locations)
            {
                var normalized = NormalizeAndValidateLocation(loc);
                if (!usedIds.Add(normalized.Id)) normalized.Id = NewId();
                locations.Add(normalized);
            }
            site.Locations = locations;
        }

        site.Remarks = site.Remarks?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(site.Id) || !IsSafeId(site.Id)) site.Id = NewId();
        return site;
    }

    private static NginxLocation NormalizeAndValidateLocation(NginxLocation input)
    {
        var loc = input.Clone();
        if (string.IsNullOrWhiteSpace(loc.Id) || !IsSafeId(loc.Id)) loc.Id = NewId();
        loc.Remarks = loc.Remarks?.Trim() ?? "";

        if (loc.IsCustom)
        {
            if (!NginxConfigBuilder.IsValidCustomLocation(loc.CustomConfig))
                throw new InvalidOperationException("Nginx.Validate.CustomLocation");
            return loc;
        }

        if (!NginxConfigBuilder.TryNormalizePath(loc.MatchPath, out var path))
            throw new InvalidOperationException("Nginx.Validate.LocationPath");
        loc.MatchPath = path;

        if (!Enum.IsDefined(loc.Type))
            throw new InvalidOperationException("Nginx.Validate.LocationType");

        switch (loc.Type)
        {
            case NginxLocationType.StaticFiles:
            {
                if (!Enum.IsDefined(loc.RootMode))
                    throw new InvalidOperationException("Nginx.Validate.RootMode");
                if (loc.RootMode == NginxRootMode.None)
                {
                    loc.RootPath = "";
                }
                else
                {
                    if (!NginxConfigBuilder.TryNormalizeDirectory(loc.RootPath, out var rootPath))
                        throw new InvalidOperationException("Nginx.Validate.LocationRootDir");
                    loc.RootPath = rootPath;
                }
                if (!NginxConfigBuilder.TryNormalizeTryFiles(loc.TryFiles, out var tryFiles))
                    throw new InvalidOperationException("Nginx.Validate.TryFiles");
                loc.TryFiles = tryFiles;
                loc.ForwardUrl = "";
                loc.RedirectUrl = "";
                loc.CustomConfig = "";
                break;
            }
            case NginxLocationType.ReverseProxy:
            {
                if (!NginxConfigBuilder.TryNormalizeForwardUrl(loc.ForwardUrl, out var forward))
                    throw new InvalidOperationException("Nginx.Validate.LocationForwardUrl");
                loc.ForwardUrl = forward;
                loc.RootMode = NginxRootMode.None;
                loc.RootPath = "";
                loc.TryFiles = "";
                loc.RedirectUrl = "";
                loc.CustomConfig = "";
                break;
            }
            case NginxLocationType.Redirect:
            {
                if (!NginxConfigBuilder.TryNormalizeRedirectUrl(loc.RedirectUrl, out var redirect))
                    throw new InvalidOperationException("Nginx.Validate.LocationRedirectUrl");
                loc.RedirectUrl = redirect;
                if (loc.RedirectCode is not (NginxDefaults.RedirectCodeMovedPermanently or NginxDefaults.RedirectCodeFound))
                    loc.RedirectCode = NginxDefaults.DefaultRedirectCode;
                loc.RootMode = NginxRootMode.None;
                loc.RootPath = "";
                loc.TryFiles = "";
                loc.ForwardUrl = "";
                loc.CustomConfig = "";
                break;
            }
        }
        return loc;
    }

    private static bool IsSafeId(string id) =>
        id.Length is > 0 and <= 64 &&
        id.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-');

    #endregion

    #region 站点增删改（要求 Nginx 运行，自动校验并重载，失败回滚）

    /// <summary>新增站点。返回保存后的站点（含 ID）；hostsWarning 非空表示同步 hosts 失败但不影响配置保存。</summary>
    public async Task<(NginxSite Site, string? HostsWarning)> AddSiteAsync(string installPath, NginxSite site)
    {
        var normalized = NormalizeAndValidateSite(site);

        var warning = await ApplySiteMutationAsync(installPath, store =>
        {
            if (store.Sites.Any(s => s.Id.Equals(normalized.Id, StringComparison.OrdinalIgnoreCase)))
                normalized.Id = NewId();
            store.Sites.Add(normalized.Clone());
        });
        return (normalized.Clone(), warning);
    }

    /// <summary>更新站点</summary>
    public async Task<string?> UpdateSiteAsync(string installPath, NginxSite site)
    {
        var normalized = NormalizeAndValidateSite(site);
        return await ApplySiteMutationAsync(installPath, store =>
        {
            var index = store.Sites.FindIndex(s =>
                s.Id.Equals(normalized.Id, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new InvalidOperationException("Nginx.Site.NotFound");
            store.Sites[index] = normalized.Clone();
        });
    }

    /// <summary>删除站点（同时删除其独立 conf 文件）</summary>
    public async Task<string?> DeleteSiteAsync(string installPath, string siteId)
    {
        return await ApplySiteMutationAsync(installPath, store =>
        {
            var removed = store.Sites.RemoveAll(s =>
                s.Id.Equals(siteId, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) throw new InvalidOperationException("Nginx.Site.NotFound");
        });
    }

    /// <summary>启用 / 停用站点</summary>
    public async Task<string?> SetSiteStateAsync(string installPath, string siteId, NginxSiteState state)
    {
        return await ApplySiteMutationAsync(installPath, store =>
        {
            var target = store.Sites.FirstOrDefault(s =>
                s.Id.Equals(siteId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Nginx.Site.NotFound");
            target.State = state;
        });
    }

    /// <summary>复制站点（新站点默认停用，避免端口/域名冲突）</summary>
    public async Task<(NginxSite? Site, string? HostsWarning)> DuplicateSiteAsync(string installPath, string siteId)
    {
        NginxSite? copy = null;
        var warning = await ApplySiteMutationAsync(installPath, store =>
        {
            var source = store.Sites.FirstOrDefault(s =>
                s.Id.Equals(siteId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Nginx.Site.NotFound");
            copy = source.Clone();
            copy.Id = NewId();
            copy.State = NginxSiteState.Disabled;
            foreach (var loc in copy.Locations)
                loc.Id = NewId();
            store.Sites.Add(copy);
        });
        return (copy?.Clone(), warning);
    }

    /// <summary>保存某个静态网站的 Location 列表（自动 rollout，失败回滚）</summary>
    public async Task<string?> SaveSiteLocationsAsync(
        string installPath, string siteId, List<NginxLocation> locations)
    {
        var normalized = locations.Select(NormalizeAndValidateLocation).ToList();
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var loc in normalized)
        {
            if (!usedIds.Add(loc.Id)) loc.Id = NewId();
        }

        return await ApplySiteMutationAsync(installPath, store =>
        {
            var target = store.Sites.FirstOrDefault(s =>
                s.Id.Equals(siteId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Nginx.Site.NotFound");
            if (target.Kind != NginxSiteKind.StaticWebsite)
                throw new InvalidOperationException("Nginx.Location.OnlyStatic");
            target.Locations = normalized.Select(l => l.Clone()).ToList();
        });
    }

    /// <summary>
    /// 统一执行站点变更：
    /// 1. 检查 Nginx 是否运行；2. 快照所有托管文件与 hosts；3. 写入新配置；
    /// 4. nginx -t 校验 + -s reload；5. 失败时回滚文件与 hosts 并尝试恢复旧配置。
    /// 返回 hosts 同步失败提示（null 表示无）。
    /// </summary>
    private async Task<string?> ApplySiteMutationAsync(
        string installPath, Action<NginxSiteStore> mutate)
    {
        string? hostsWarning = null;
        await _siteLock.WaitAsync();
        try
        {
            if (!IsRunning(installPath))
                throw new InvalidOperationException("Nginx.NotRunning");

            EnsureManagedConfig(installPath);
            var snapshot = CaptureManagedSnapshot(installPath);

            try
            {
                var store = LoadStore(installPath);
                mutate(store);
                SaveStore(installPath, store);

                WriteAllSiteConfigs(installPath, store);
                File.WriteAllText(GetIncludeFile(installPath),
                    NginxConfigBuilder.RenderSitesInclude(store.Sites), new UTF8Encoding(false));

                hostsWarning = SyncHostsFile();

                var (testOk, testOutput) = await TestConfigCoreAsync(installPath);
                if (!testOk)
                    throw new InvalidOperationException("Nginx.Apply.TestFailed: " + testOutput);

                var (code, output) = await TrySendSignalAsync(installPath, "reload", SignalTimeoutMs);
                if (code != 0)
                    throw new InvalidOperationException("Nginx.Apply.ReloadFailed: " + output);

                StateChanged?.Invoke();
                return hostsWarning;
            }
            catch
            {
                RestoreManagedSnapshot(installPath, snapshot);
                if (IsRunning(installPath))
                {
                    try { await TrySendSignalAsync(installPath, "reload", SignalTimeoutMs); } catch { /* 忽略 */ }
                }
                throw;
            }
        }
        finally
        {
            _siteLock.Release();
        }
    }

    private void WriteAllSiteConfigs(string installPath, NginxSiteStore store)
    {
        var dir = GetSiteConfigDir(installPath);
        Directory.CreateDirectory(dir);
        var validIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var site in store.Sites)
        {
            if (string.IsNullOrWhiteSpace(site.Id) || !IsSafeId(site.Id)) continue;
            validIds.Add(site.Id);
            var content = NginxConfigBuilder.RenderSiteConfig(site);
            File.WriteAllText(GetSiteConfigPath(installPath, site.Id), content, new UTF8Encoding(false));
        }

        // 清理已删除站点遗留的 conf
        try
        {
            foreach (var file in Directory.GetFiles(dir, "*.conf"))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (!validIds.Contains(id))
                {
                    try { File.Delete(file); } catch { /* 忽略 */ }
                }
            }
        }
        catch { /* 忽略 */ }
    }

    private sealed class ManagedSnapshot
    {
        public byte[]? MainConfig;
        public Dictionary<string, byte[]> ManagedFiles = new(StringComparer.OrdinalIgnoreCase);
        public bool HostsExisted;
        public string? HostsText;
    }

    private static byte[]? ReadFileBytesOrNull(string path)
    {
        try { return File.Exists(path) ? File.ReadAllBytes(path) : null; }
        catch { return null; }
    }

    private ManagedSnapshot CaptureManagedSnapshot(string installPath)
    {
        var snapshot = new ManagedSnapshot
        {
            MainConfig = ReadFileBytesOrNull(GetConfigPath(installPath))
        };

        try
        {
            var managedDir = GetManagedDir(installPath);
            if (Directory.Exists(managedDir))
            {
                foreach (var file in Directory.GetFiles(managedDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(managedDir, file);
                    snapshot.ManagedFiles[rel] = File.ReadAllBytes(file);
                }
            }
        }
        catch { /* 忽略 */ }

        try
        {
            var hostsPath = GetHostsPath();
            snapshot.HostsExisted = File.Exists(hostsPath);
            snapshot.HostsText = snapshot.HostsExisted ? File.ReadAllText(hostsPath) : null;
        }
        catch { /* 忽略 */ }

        return snapshot;
    }

    private void RestoreManagedSnapshot(string installPath, ManagedSnapshot snapshot)
    {
        try
        {
            var configPath = GetConfigPath(installPath);
            if (snapshot.MainConfig != null)
                File.WriteAllBytes(configPath, snapshot.MainConfig);
            else if (File.Exists(configPath))
                File.Delete(configPath);

            var managedDir = GetManagedDir(installPath);
            if (Directory.Exists(managedDir))
            {
                foreach (var file in Directory.GetFiles(managedDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(managedDir, file);
                    if (!snapshot.ManagedFiles.ContainsKey(rel))
                    {
                        try { File.Delete(file); } catch { /* 忽略 */ }
                    }
                }
            }
            Directory.CreateDirectory(managedDir);
            foreach (var (rel, bytes) in snapshot.ManagedFiles)
            {
                var dest = Path.Combine(managedDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.WriteAllBytes(dest, bytes);
            }
        }
        catch { /* 忽略回滚失败 */ }

        try
        {
            var hostsPath = GetHostsPath();
            if (snapshot.HostsExisted && snapshot.HostsText != null)
                File.WriteAllText(hostsPath, snapshot.HostsText, new UTF8Encoding(false));
        }
        catch { /* 忽略 hosts 回滚失败 */ }
    }

    #endregion

    #region hosts 同步

    private static string GetHostsPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    /// <summary>
    /// 重新生成所有已安装 Nginx 实例中“启用 + 域名模式 + 勾选同步 HOST”的 hosts 记录。
    /// 使用带标记的行，可在站点删除/停用/取消同步时自动清理。
    /// 返回 null 表示成功或无需修改；否则返回失败原因（如无管理员权限）。
    /// </summary>
    private string? SyncHostsFile()
    {
        try
        {
            var root = ResolveInstallRoot();
            var newEntries = new List<string>();
            if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
            {
                foreach (var dir in Directory.GetDirectories(root))
                {
                    if (!HasNginxBinaries(dir)) continue;
                    var store = TryLoadStore(dir);
                    var key = NormalizePathKey(dir);
                    foreach (var site in store.Sites)
                    {
                        if (site.State != NginxSiteState.Enabled) continue;
                        if (site.BindMode != NginxSiteBindMode.Domain || !site.SyncHost) continue;
                        foreach (var domain in NginxModelHelpers.SplitDomains(site.Domains))
                        {
                            if (domain.Contains('*')) continue; // hosts 不支持通配符
                            newEntries.Add(
                                $"127.0.0.1 {domain} {NginxDefaults.HostsMarkerPrefix}{key}|{site.Id}");
                        }
                    }
                }
            }

            var hostsPath = GetHostsPath();
            if (!File.Exists(hostsPath)) return "hosts file not found.";

            var originalText = File.ReadAllText(hostsPath);
            var originalLines = originalText.Replace("\r\n", "\n").Replace('\r', '\n')
                .Split('\n').ToList();
            if (originalLines.Count > 0 && originalLines[^1].Length == 0)
                originalLines.RemoveAt(originalLines.Count - 1);

            var keptLines = originalLines
                .Where(l => !l.Contains(NginxDefaults.HostsMarkerPrefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var existingMarkerCount = originalLines.Count - keptLines.Count;

            if (newEntries.Count == 0 && existingMarkerCount == 0) return null;

            var outputLines = new List<string>(keptLines);
            outputLines.AddRange(newEntries);
            var outputText = string.Join("\r\n", outputLines) + "\r\n";
            var normalizedOriginal = originalText.Replace("\r\n", "\n").Replace('\r', '\n')
                .Replace("\n", "\r\n");
            if (outputText == normalizedOriginal) return null;

            File.WriteAllText(hostsPath, outputText, new UTF8Encoding(false));
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return LocalizationService.Tr("Nginx.Hosts.NoPermission");
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static string NormalizePathKey(string path)
    {
        try
        {
            return Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .ToLowerInvariant();
        }
        catch
        {
            return path.Trim().ToLowerInvariant();
        }
    }

    #endregion

    #region 日志

    public string ReadLogTail(string installPath, int maxChars) =>
        FileServerLog.ReadTail(GetLogPath(installPath), maxChars);

    #endregion
}
