using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// MinIO 模块服务（对象存储，S3 兼容）：
/// - 仅支持固定版本 RELEASE.2025-04-22T22-12-26Z（保留完整旧版控制台的最后版本）；
/// - 下载为独立 minio.exe，安装到 &lt;安装根目录&gt;\&lt;版本&gt;\minio.exe；
/// - 管理 data\config\minio.json（监听地址、API/控制台端口、数据目录、访问账号/密钥）；
/// - 启动进程参数：server &lt;数据目录&gt; --address &lt;地址:API端口&gt; --console-address &lt;地址:控制台端口&gt;，
///   凭据通过 MINIO_ROOT_USER / MINIO_ROOT_PASSWORD 环境变量传入；
/// - 运行日志写入 data\logs\minio.log。
/// </summary>
public sealed class MinioService
{
    private const int StartTimeoutMs = 15000;
    private const int StopWaitMs = 5000;
    private const int PollIntervalMs = 200;
    private const int MaxLogTailChars = 1200;

    public static MinioService Instance { get; } = new();

    private readonly object _configLock = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private MinioConfig? _config;
    private Process? _process;

    /// <summary>服务启停状态变化（可能来自后台线程）</summary>
    public event Action? StateChanged;

    /// <summary>配置变化（可能来自后台线程）</summary>
    public event Action? ConfigChanged;

    private MinioService()
    {
    }

    /// <summary>固定支持的版本</summary>
    public string SupportedVersion => MinioDefaults.Version;

    /// <summary>下载原始地址（不含 GitHub 加速前缀，由下载服务统一处理）</summary>
    public string DownloadUrl => MinioDefaults.DownloadUrl;

    /// <summary>下载到 temp 的文件名</summary>
    public string DownloadFileName => MinioDefaults.DownloadFileName;

    /// <summary>配置文件路径（默认位于 MinIO 安装目录下：&lt;安装目录&gt;\config\minio.json）</summary>
    public string ConfigPath => Path.Combine(
        GetStorageRoot(), MinioDefaults.ConfigDirName, MinioDefaults.ConfigFileName);

    /// <summary>日志文件路径（默认位于 MinIO 安装目录下：&lt;安装目录&gt;\logs\minio.log）</summary>
    public string LogPath => Path.Combine(
        GetStorageRoot(), MinioDefaults.LogsDirName, MinioDefaults.LogFileName);

    /// <summary>默认数据目录（位于 MinIO 安装目录下：&lt;安装目录&gt;\data）</summary>
    public string DefaultDataDirectory =>
        Path.Combine(GetStorageRoot(), MinioDefaults.DataDirName);

    /// <summary>默认安装根目录：exe 同级\Extensions\MinIO</summary>
    public static string DefaultInstallDir =>
        Path.Combine(DataPathService.ExeDir, MySqlService.ExtensionsDirName, MinioDefaults.InstallDirName);

    /// <summary>
    /// 数据目录、配置文件、日志文件的存放根目录：优先使用设置中的 MinIO 安装目录，
    /// 目录无效时回退到默认安装根目录（exe 同级 Extensions\MinIO）。
    /// </summary>
    private string GetStorageRoot()
    {
        var root = ResolveInstallRoot();
        if (!string.IsNullOrEmpty(root)) return root;
        try
        {
            return Path.GetFullPath(DefaultInstallDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return DefaultInstallDir;
        }
    }

    private string DefaultDataDirectoryNormalized
    {
        get
        {
            try
            {
                return Path.GetFullPath(DefaultDataDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return DefaultDataDirectory;
            }
        }
    }

    #region 安装目录与安装状态

    /// <summary>
    /// 当前生效的 MinIO 安装根目录：
    /// 优先使用设置中的 MinIO 安装目录，留空使用 exe 同级 Extensions\MinIO；
    /// 无效（空 / 含不可用字符 / 非绝对路径）时返回空字符串。
    /// </summary>
    public string ResolveInstallRoot()
    {
        var custom = SettingsService.Instance.Settings.MinioInstallDir?.Trim() ?? "";
        if (custom.Length > 0)
        {
            if (!InstallPathValidator.IsValid(custom, out _)) return "";
            try
            {
                return Path.GetFullPath(custom)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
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
            return Path.GetFullPath(defaultDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return "";
        }
    }

    /// <summary>当前已安装目录（&lt;安装根目录&gt;\&lt;版本&gt;）；未安装返回空字符串</summary>
    public string ResolveInstallPath()
    {
        var root = ResolveInstallRoot();
        if (string.IsNullOrEmpty(root)) return "";
        var path = Path.Combine(root, MinioDefaults.Version);
        return File.Exists(Path.Combine(path, MinioDefaults.ExeName)) ? path : "";
    }

    /// <summary>扫描本地已安装的 MinIO（固定版本，最多返回 1 条）</summary>
    public List<InstalledMinio> ScanInstalled()
    {
        var result = new List<InstalledMinio>();
        var installPath = ResolveInstallPath();
        if (string.IsNullOrEmpty(installPath)) return result;

        var exePath = Path.Combine(installPath, MinioDefaults.ExeName);
        var installedAt = "";
        try { installedAt = Directory.GetCreationTime(installPath).ToString("yyyy-MM-dd HH:mm"); }
        catch { /* 忽略 */ }

        result.Add(new InstalledMinio
        {
            Version = MinioDefaults.Version,
            InstallPath = installPath,
            ExePath = exePath,
            IsRunning = IsRunningAt(installPath),
            InstalledAt = installedAt
        });
        return result;
    }

    /// <summary>本次构建的 MinIO 是否已安装</summary>
    public bool IsInstalled => !string.IsNullOrEmpty(ResolveInstallPath());

    #endregion

    #region 下载辅助

    /// <summary>temp 目录中的 MinIO 安装包（exe）路径</summary>
    public string GetTempExePath() => DownloadService.Instance.GetTempFilePath(MinioDefaults.DownloadFileName);

    /// <summary>查找当前 URL 对应的下载任务（可能不存在）</summary>
    public DownloadTask? FindDownloadTask() =>
        DownloadService.Instance.GetTasks().FirstOrDefault(t =>
            t.Url.Equals(MinioDefaults.DownloadUrl, StringComparison.OrdinalIgnoreCase) &&
            t.Status != DownloadStatus.Removed);

    /// <summary>temp 中是否已有完整可用的 MinIO 安装包</summary>
    public bool IsDownloaded()
    {
        var tempPath = GetTempExePath();
        if (!File.Exists(tempPath)) return false;

        long length;
        try { length = new FileInfo(tempPath).Length; }
        catch { return false; }
        if (length <= 0) return false;

        var task = FindDownloadTask();
        if (task != null && task.TotalSize > 0) return length == task.TotalSize;
        return true;
    }

    /// <summary>投递 MinIO 下载任务（固定版本 URL）</summary>
    public DownloadTask EnqueueDownload(Func<DownloadTask, Task>? onCompleted = null) =>
        DownloadService.Instance.Enqueue(
            MinioDefaults.DownloadUrl,
            MinioDefaults.DownloadFileName,
            0,
            $"minio:{MinioDefaults.Version}",
            onCompleted);

    #endregion

    #region 配置读写

    /// <summary>确保配置已从磁盘加载（首次访问自动创建默认配置）</summary>
    private void EnsureConfigLoadedLocked()
    {
        if (_config != null) return;

        var exists = File.Exists(ConfigPath);
        MinioConfig? loaded = null;
        if (exists)
        {
            try { loaded = new JsonStore<MinioConfig>(ConfigPath).Load(); }
            catch { loaded = null; }
        }
        loaded ??= new MinioConfig();
        NormalizeConfig(loaded);
        _config = loaded;

        if (!exists)
        {
            try { SaveConfigLocked(); } catch { /* 忽略 */ }
        }
    }

    /// <summary>加载配置时把损坏/越界字段修正为合法默认值，保证服务可用</summary>
    private void NormalizeConfig(MinioConfig config)
    {
        if (!FileServerUtils.IsValidPort(config.ApiPort)) config.ApiPort = MinioDefaults.DefaultApiPort;
        if (!FileServerUtils.IsValidPort(config.ConsolePort)) config.ConsolePort = MinioDefaults.DefaultConsolePort;
        if (config.ApiPort == config.ConsolePort)
        {
            config.ConsolePort = config.ApiPort == MinioDefaults.DefaultConsolePort
                ? MinioDefaults.DefaultApiPort
                : MinioDefaults.DefaultConsolePort;
        }

        config.BindAddress = string.IsNullOrWhiteSpace(config.BindAddress)
            ? MinioDefaults.DefaultBindAddress
            : config.BindAddress.Trim();
        if (!IsValidBindAddress(config.BindAddress))
            config.BindAddress = MinioDefaults.DefaultBindAddress;

        config.AccessKey = string.IsNullOrWhiteSpace(config.AccessKey)
            ? MinioDefaults.DefaultAccessKey
            : config.AccessKey.Trim();
        if (config.AccessKey.Length < MinioDefaults.MinAccessKeyLength)
            config.AccessKey = MinioDefaults.DefaultAccessKey;

        config.SecretKey = string.IsNullOrWhiteSpace(config.SecretKey)
            ? MinioDefaults.DefaultSecretKey
            : config.SecretKey.Trim();
        if (config.SecretKey.Length < MinioDefaults.MinSecretKeyLength)
            config.SecretKey = MinioDefaults.DefaultSecretKey;

        var dataDirectory = config.DataDirectory?.Trim() ?? "";
        if (dataDirectory.Length == 0)
        {
            config.DataDirectory = "";
        }
        else if (!TryNormalizeDataDirectory(dataDirectory, out var normalized))
        {
            config.DataDirectory = "";
        }
        else
        {
            // 与默认目录一致时保存空串，数据目录迁移后自动跟随新默认目录
            config.DataDirectory = normalized.Equals(DefaultDataDirectoryNormalized, StringComparison.OrdinalIgnoreCase)
                ? ""
                : normalized;
        }
    }

    private void SaveConfigLocked()
    {
        EnsureConfigLoadedLocked();
        new JsonStore<MinioConfig>(ConfigPath).Save(_config!);
    }

    /// <summary>获取配置快照（用于启动服务/展示）</summary>
    private MinioConfig GetConfigSnapshot()
    {
        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            return _config!.Clone();
        }
    }

    public string BindAddress
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.BindAddress; } }
    }

    public int ApiPort
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.ApiPort; } }
    }

    public int ConsolePort
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.ConsolePort; } }
    }

    public string AccessKey
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.AccessKey; } }
    }

    public string SecretKey
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.SecretKey; } }
    }

    /// <summary>当前生效数据目录（配置为空时返回默认数据目录）</summary>
    public string DataDirectory
    {
        get
        {
            var config = GetConfigSnapshot();
            return ResolveDataDirectory(config);
        }
    }

    private string ResolveDataDirectory(MinioConfig config)
    {
        var configured = config.DataDirectory?.Trim() ?? "";
        if (configured.Length == 0) return DefaultDataDirectoryNormalized;
        try
        {
            return Path.GetFullPath(configured)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return DefaultDataDirectoryNormalized;
        }
    }

    /// <summary>校验监听地址：允许 localhost 或任意 IP（IPv4/IPv6）</summary>
    public static bool IsValidBindAddress(string? bindAddress)
    {
        var text = bindAddress?.Trim() ?? "";
        if (text.Length == 0) return false;
        if (text.Equals(MinioDefaults.BindLocalhostName, StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(text, out _);
    }

    /// <summary>校验并规范化自定义数据目录（空字符串表示使用默认目录）</summary>
    public static bool TryNormalizeDataDirectory(string? raw, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var text = raw.Trim().Trim('"');
        if (text.Length == 0) return true;
        if (text.Any(c => c < 32 || Path.GetInvalidPathChars().Contains(c))) return false;
        try
        {
            if (!Path.IsPathFullyQualified(text)) return false;
            normalized = Path.GetFullPath(text)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>严格校验配置（原始 JSON 保存/常用配置保存使用）；失败抛出语言键或说明文本</summary>
    private static void ValidateConfigStrict(MinioConfig config)
    {
        if (!IsValidBindAddress(config.BindAddress))
            throw new InvalidOperationException("Minio.Config.BindInvalid");
        if (!FileServerUtils.IsValidPort(config.ApiPort) || !FileServerUtils.IsValidPort(config.ConsolePort))
            throw new InvalidOperationException("Minio.Config.PortInvalid");
        if (config.ApiPort == config.ConsolePort)
            throw new InvalidOperationException("Minio.Config.PortsSame");

        var accessKey = config.AccessKey?.Trim() ?? "";
        if (accessKey.Length < MinioDefaults.MinAccessKeyLength)
            throw new InvalidOperationException("Minio.Config.AccessKeyTooShort");
        var secretKey = config.SecretKey?.Trim() ?? "";
        if (secretKey.Length < MinioDefaults.MinSecretKeyLength)
            throw new InvalidOperationException("Minio.Config.SecretKeyTooShort");

        var dataDirectory = config.DataDirectory?.Trim() ?? "";
        if (dataDirectory.Length > 0 && !TryNormalizeDataDirectory(dataDirectory, out _))
            throw new InvalidOperationException("Minio.Config.DataDirInvalid");
    }

    /// <summary>更新常用配置（监听地址、API/控制台端口、数据目录、访问账号/密钥）</summary>
    public void UpdateCommonConfig(
        string bindAddress, int apiPort, int consolePort, string? dataDirectory,
        string accessKey, string secretKey)
    {
        var config = new MinioConfig
        {
            BindAddress = bindAddress?.Trim() ?? "",
            ApiPort = apiPort,
            ConsolePort = consolePort,
            DataDirectory = dataDirectory?.Trim() ?? "",
            AccessKey = accessKey?.Trim() ?? "",
            SecretKey = secretKey?.Trim() ?? ""
        };
        ValidateConfigStrict(config);
        NormalizeConfig(config);

        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            _config = config;
            SaveConfigLocked();
        }
        ConfigChanged?.Invoke();
    }

    /// <summary>读取原始 JSON 配置文本</summary>
    public string GetRawConfigText()
    {
        var snapshot = GetConfigSnapshot();
        return JsonSerializer.Serialize(snapshot, JsonStore<MinioConfig>.SerializerOptions);
    }

    /// <summary>校验并保存原始 JSON 配置文本（不会自动重启服务）</summary>
    public void SaveRawConfigText(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("FileServer.ConfigFile.Empty");

        MinioConfig parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<MinioConfig>(content, JsonStore<MinioConfig>.SerializerOptions)
                     ?? throw new InvalidOperationException("Minio.Config.Empty");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(ex.Message);
        }

        parsed.BindAddress = parsed.BindAddress?.Trim() ?? "";
        parsed.AccessKey = parsed.AccessKey?.Trim() ?? "";
        parsed.SecretKey = parsed.SecretKey?.Trim() ?? "";
        ValidateConfigStrict(parsed);
        NormalizeConfig(parsed);

        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            _config = parsed;
            SaveConfigLocked();
        }
        ConfigChanged?.Invoke();
    }

    #endregion

    #region 安装 / 卸载

    /// <summary>
    /// 安装 MinIO：把下载到 temp 的 exe 复制到 &lt;安装根目录&gt;\&lt;版本&gt;\minio.exe。
    /// 仅支持固定版本，不保留 temp 以外的额外副本。
    /// </summary>
    public async Task<string> InstallAsync(
        string version, string sourceExePath, string installRoot, Action<string>? onStatus = null)
    {
        if (!version.Equals(MinioDefaults.Version, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Minio.UnsupportedVersion");
        if (string.IsNullOrWhiteSpace(installRoot) || !InstallPathValidator.IsValid(installRoot, out _))
            throw new InvalidOperationException("Db.InstallDirRequired.Title");
        if (!File.Exists(sourceExePath))
            throw new FileNotFoundException("Downloaded MinIO executable not found.", sourceExePath);

        var targetDir = Path.Combine(installRoot.Trim(), version);
        var existed = Directory.Exists(targetDir);
        try
        {
            Directory.CreateDirectory(targetDir);
            onStatus?.Invoke("Minio.Status.Installing");

            var targetExe = Path.Combine(targetDir, MinioDefaults.ExeName);
            await Task.Run(() => File.Copy(sourceExePath, targetExe, overwrite: true));

            var info = new FileInfo(targetExe);
            if (!info.Exists || info.Length == 0)
                throw new InvalidOperationException("Minio.ExeMissing");

            onStatus?.Invoke("Minio.Status.Done");
            StateChanged?.Invoke();
            return targetDir;
        }
        catch
        {
            if (!existed)
            {
                try
                {
                    if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
                }
                catch
                {
                    // 清理失败忽略
                }
            }
            throw;
        }
    }

    /// <summary>卸载 MinIO：删除安装目录（保留数据目录与配置文件）</summary>
    public async Task UninstallAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            var installPath = ResolveInstallPath();
            if (string.IsNullOrEmpty(installPath)) return;
            if (IsRunningAt(installPath))
                throw new InvalidOperationException("Db.Uninstall.NeedStop");

            await Task.Run(() =>
            {
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        if (!Directory.Exists(installPath)) break;
                        Directory.Delete(installPath, recursive: true);
                        break;
                    }
                    catch
                    {
                        if (attempt == 4) throw;
                        Thread.Sleep(300);
                    }
                }
            });

            FileServerLog.Info(LogPath, "MinIO", $"Uninstalled: {installPath}");
            StateChanged?.Invoke();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    #endregion

    #region 启动 / 停止 / 运行状态

    /// <summary>MinIO 是否正在运行（当前安装路径下的进程）</summary>
    public bool IsRunning => IsRunningAt(ResolveInstallPath());

    /// <summary>指定安装路径下的 MinIO 进程是否正在运行</summary>
    public bool IsRunningAt(string? installPath)
    {
        if (string.IsNullOrEmpty(installPath)) return false;
        CleanupProcessReference();
        var process = _process;
        if (process != null)
        {
            try
            {
                if (!process.HasExited) return true;
            }
            catch
            {
                // 忽略
            }
        }
        return AnyProcessUnder(installPath);
    }

    private void CleanupProcessReference()
    {
        var process = _process;
        if (process == null) return;
        var exited = false;
        try { exited = process.HasExited; }
        catch { exited = true; }
        if (!exited) return;
        if (ReferenceEquals(Interlocked.CompareExchange(ref _process, null, process), process))
        {
            try { process.Dispose(); } catch { /* 忽略 */ }
        }
    }

    private static bool AnyProcessUnder(string installPath)
    {
        try
        {
            foreach (var process in Process.GetProcessesByName("minio"))
            {
                try
                {
                    var file = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(file) && IsPathUnder(file, installPath)) return true;
                }
                catch
                {
                    // 其他权限进程无法读取路径，忽略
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
        catch
        {
            return false;
        }
    }

    /// <summary>启动 MinIO 进程并等待 API/控制台端口就绪</summary>
    public async Task StartAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (IsRunning) return;

            var installPath = ResolveInstallPath();
            if (string.IsNullOrEmpty(installPath))
                throw new InvalidOperationException("Minio.ExeMissing");
            var exePath = Path.Combine(installPath, MinioDefaults.ExeName);
            if (!File.Exists(exePath))
                throw new InvalidOperationException("Minio.ExeMissing");

            var config = GetConfigSnapshot();
            var probeHost = GetProbeHost(config.BindAddress);
            if (IsPortInUse(probeHost, config.ApiPort))
                throw new PortOccupiedException(config.ApiPort);
            if (IsPortInUse(probeHost, config.ConsolePort))
                throw new PortOccupiedException(config.ConsolePort);

            var dataDir = ResolveDataDirectory(config);
            Directory.CreateDirectory(dataDir);

            var listenAddress = FormatListenAddress(config.BindAddress, config.ApiPort);
            var listenConsole = FormatListenAddress(config.BindAddress, config.ConsolePort);

            FileServerLog.Info(LogPath, "MinIO",
                $"Starting: exe={exePath}, data={dataDir}, address={listenAddress}, console={listenConsole}");

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = installPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("server");
            psi.ArgumentList.Add(dataDir);
            psi.ArgumentList.Add("--address");
            psi.ArgumentList.Add(listenAddress);
            psi.ArgumentList.Add("--console-address");
            psi.ArgumentList.Add(listenConsole);
            // 访问凭据通过环境变量传入；关闭自动更新检查，固定使用当前版本
            psi.Environment["MINIO_ROOT_USER"] = config.AccessKey;
            psi.Environment["MINIO_ROOT_PASSWORD"] = config.SecretKey;
            psi.Environment["MINIO_UPDATE"] = "off";

            var process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    FileServerLog.Info(LogPath, "MinIO", e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                // MinIO 的普通启动信息也走 stderr，仅把包含 ERROR/FATAL 的行记为错误级别
                if (e.Data.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
                    e.Data.Contains("FATAL", StringComparison.OrdinalIgnoreCase))
                    FileServerLog.Error(LogPath, "MinIO", e.Data);
                else
                    FileServerLog.Info(LogPath, "MinIO", e.Data);
            };

            try
            {
                if (!process.Start())
                    throw new InvalidOperationException("Minio.StartFailed");
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                _process = process;
            }
            catch (Exception ex)
            {
                try { process.Dispose(); } catch { /* 忽略 */ }
                FileServerLog.Error(LogPath, "MinIO", $"Failed to launch process: {ex.Message}");
                throw new InvalidOperationException(ex.Message, ex);
            }

            var deadline = Environment.TickCount64 + StartTimeoutMs;
            var ready = false;
            while (Environment.TickCount64 < deadline)
            {
                if (process.HasExited) break;
                if (IsEndpointReachable(probeHost, config.ApiPort) &&
                    IsEndpointReachable(probeHost, config.ConsolePort))
                {
                    ready = true;
                    break;
                }
                await Task.Delay(PollIntervalMs);
            }

            if (!ready)
            {
                var exited = false;
                var exitCode = 0;
                try
                {
                    exited = process.HasExited;
                    if (exited) exitCode = process.ExitCode;
                }
                catch
                {
                    // 忽略
                }

                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(StopWaitMs));
                }
                catch
                {
                    // 忽略
                }
                try { process.Dispose(); } catch { /* 忽略 */ }
                Interlocked.CompareExchange(ref _process, null, process);

                var tail = FileServerLog.ReadTail(LogPath, MaxLogTailChars);
                var reason = exited
                    ? string.Format(LocalizationService.Tr("Minio.StartExited"), exitCode)
                    : LocalizationService.Tr("Minio.StartTimeout");
                var message = string.IsNullOrWhiteSpace(tail) ? reason : $"{reason}\n{tail}";
                FileServerLog.Error(LogPath, "MinIO", $"Start failed: {reason}");
                StateChanged?.Invoke();
                throw new InvalidOperationException(message);
            }

            FileServerLog.Info(LogPath, "MinIO",
                $"Started: api={BuildUrl(GetConnectionHost(config.BindAddress), config.ApiPort)}, " +
                $"console={BuildUrl(GetConnectionHost(config.BindAddress), config.ConsolePort)}");
            StateChanged?.Invoke();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <summary>停止当前安装路径下的 MinIO 进程</summary>
    public async Task StopAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            var installPath = ResolveInstallPath();
            if (string.IsNullOrEmpty(installPath)) return;

            var processes = new Dictionary<int, Process>();
            var tracked = _process;
            if (tracked != null)
            {
                try
                {
                    if (!tracked.HasExited) processes[tracked.Id] = tracked;
                }
                catch
                {
                    // 忽略
                }
            }

            try
            {
                foreach (var process in Process.GetProcessesByName("minio"))
                {
                    try
                    {
                        var file = process.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(file) && IsPathUnder(file, installPath))
                        {
                            if (!processes.ContainsKey(process.Id)) processes[process.Id] = process;
                            else process.Dispose();
                        }
                        else
                        {
                            process.Dispose();
                        }
                    }
                    catch
                    {
                        try { process.Dispose(); } catch { /* 忽略 */ }
                    }
                }
            }
            catch
            {
                // 忽略
            }

            if (processes.Count == 0)
            {
                Interlocked.CompareExchange(ref _process, null, tracked);
                return;
            }

            foreach (var process in processes.Values)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // 忽略
                }
            }

            foreach (var process in processes.Values)
            {
                try
                {
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(StopWaitMs));
                }
                catch
                {
                    try { process.WaitForExit(2000); } catch { /* 忽略 */ }
                }
                try { process.Dispose(); } catch { /* 忽略 */ }
            }

            Interlocked.CompareExchange(ref _process, null, tracked);
            FileServerLog.Info(LogPath, "MinIO", "Server stopped");
            StateChanged?.Invoke();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private static bool IsPortInUse(string probeHost, int port)
    {
        // 同时探测本机回环和当前绑定地址，避免仅监听局域网 IP 时漏检
        if (IsEndpointReachable("127.0.0.1", port)) return true;
        if (probeHost.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)) return false;
        return IsEndpointReachable(probeHost, port);
    }

    private static string GetProbeHost(string bindAddress)
    {
        var bind = bindAddress?.Trim() ?? "";
        if (bind.Length == 0 ||
            bind.Equals(MinioDefaults.BindAll, StringComparison.OrdinalIgnoreCase))
            return "127.0.0.1";
        // localhost 保留主机名，ConnectAsync 会依次尝试解析出的 IPv4/IPv6 地址
        if (bind.Equals(MinioDefaults.BindLocalhostName, StringComparison.OrdinalIgnoreCase))
            return MinioDefaults.BindLocalhostName;
        return bind;
    }

    private static bool IsEndpointReachable(string host, int port)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync(host, port);
            if (!task.Wait(300)) return false;
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    #endregion

    #region 连接信息与日志

    /// <summary>对外连接主机名（监听 0.0.0.0 时使用 127.0.0.1）</summary>
    public string GetConnectionHost() => GetConnectionHost(BindAddress);

    private static string GetConnectionHost(string bindAddress)
    {
        var bind = bindAddress?.Trim() ?? "";
        if (bind.Equals(MinioDefaults.BindAll, StringComparison.OrdinalIgnoreCase))
            return MinioDefaults.DefaultBindAddress;
        if (bind.Length == 0) return MinioDefaults.DefaultBindAddress;
        return bind;
    }

    /// <summary>S3 API 地址（http://主机:API端口）</summary>
    public string GetApiUrl() => BuildUrl(GetConnectionHost(), ApiPort);

    /// <summary>控制台地址（http://主机:控制台端口）</summary>
    public string GetConsoleUrl() => BuildUrl(GetConnectionHost(), ConsolePort);

    private static string BuildUrl(string host, int port) =>
        $"http://{FormatHost(host)}:{port}";

    private static string FormatHost(string host) =>
        host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;

    /// <summary>生成 MinIO --address / --console-address 参数</summary>
    private static string FormatListenAddress(string bindAddress, int port) =>
        $"{FormatHost(bindAddress.Trim())}:{port}";

    public string ReadLogTail(int maxChars) => FileServerLog.ReadTail(LogPath, maxChars);

    public void ClearLog() => FileServerLog.Clear(LogPath);

    #endregion
}
