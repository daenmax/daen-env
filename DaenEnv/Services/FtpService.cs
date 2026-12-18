using System.Net;
using System.Security.Claims;
using System.Text.Json;
using DaenEnv.Models;
using FubarDev.FtpServer;
using FubarDev.FtpServer.AccountManagement;
using FubarDev.FtpServer.BackgroundTransfer;
using FubarDev.FtpServer.FileSystem;
using FubarDev.FtpServer.FileSystem.DotNet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DaenEnv.Services;

/// <summary>
/// 进程内 FTP 服务器服务（基于 FubarDev.FtpServer 3.x）：
/// - 不依赖外部程序，随软件启动/停止；
/// - 配置保存在 &lt;数据目录&gt;\config\ftp.json（端口、监听地址、根目录、最大连接数、空闲超时、被动端口范围、用户列表）；
/// - 每个用户可配置独立根目录（相对于服务器根目录）与读写/只读权限；
/// - 运行日志写入 &lt;数据目录&gt;\logs\ftp.log。
/// </summary>
public sealed class FtpService : IFileServerService
{
    /// <summary>FTP 登录凭据中携带用户根目录/写权限的自定义 Claim 类型</summary>
    private const string ClaimWrite = "http://schemas.daen-env.com/claims/ftp/write";
    private const string ClaimRoot = "http://schemas.daen-env.com/claims/ftp/root";

    public static FtpService Instance { get; } = new();

    private readonly object _configLock = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private FtpConfig? _config;
    private bool _running;
    private ServiceProvider? _serviceProvider;
    private IFtpServerHost? _host;
    private IFtpServer? _server;

    private FtpService()
    {
    }

    public string ConfigPath => Path.Combine(DataPathService.ConfigDir, FtpDefaults.ConfigFileName);
    public string LogPath => Path.Combine(DataPathService.LogsDir, FtpDefaults.LogFileName);
    public string ProtocolName => "FTP";
    public string IconResource => IconHelper.IconFtpResource;
    public string DefaultRootDirectory =>
        Path.Combine(DataPathService.DataRoot, FtpDefaults.RootFolderName, FtpDefaults.RootSubFolderName);

    public event Action? StateChanged;
    public event Action? ConfigChanged;

    #region 配置读写

    /// <summary>确保配置已从磁盘加载（首次访问自动创建默认配置与默认账号 admin/admin）</summary>
    private void EnsureConfigLoadedLocked()
    {
        if (_config != null) return;

        var exists = File.Exists(ConfigPath);
        FtpConfig? loaded = null;
        if (exists)
        {
            try { loaded = new JsonStore<FtpConfig>(ConfigPath).Load(); }
            catch { loaded = null; }
        }
        loaded ??= new FtpConfig();
        if (loaded.Users == null) loaded.Users = new List<FileServerUser>();
        if (loaded.Users.Count == 0 && !exists)
            loaded.Users.Add(CreateDefaultUser());

        NormalizeConfig(loaded);
        _config = loaded;

        if (!exists)
        {
            try { SaveConfigLocked(); } catch { /* 忽略 */ }
        }
    }

    private static FileServerUser CreateDefaultUser() => new()
    {
        Username = FileServerDefaults.DefaultUsername,
        Password = FileServerDefaults.DefaultPassword,
        RootDirectory = FileServerDefaults.DefaultUserRootDirectory,
        CanWrite = true,
        Enabled = true
    };

    /// <summary>加载配置时把越界/损坏字段修正为合法值，保证服务可用</summary>
    private static void NormalizeConfig(FtpConfig config)
    {
        if (!FileServerUtils.IsValidPort(config.Port)) config.Port = FtpDefaults.DefaultPort;
        config.BindAddress = string.IsNullOrWhiteSpace(config.BindAddress)
            ? FtpDefaults.DefaultBindAddress
            : config.BindAddress.Trim();
        if (!IPAddress.TryParse(config.BindAddress, out _))
            config.BindAddress = FtpDefaults.DefaultBindAddress;

        config.MaxConnections = Math.Clamp(
            config.MaxConnections, FtpDefaults.MinMaxConnections, FtpDefaults.MaxMaxConnections);
        config.IdleTimeoutSeconds = Math.Clamp(
            config.IdleTimeoutSeconds, FtpDefaults.MinIdleTimeoutSeconds, FtpDefaults.MaxIdleTimeoutSeconds);

        if (!FileServerUtils.IsValidPort(config.PasvMinPort) ||
            !FileServerUtils.IsValidPort(config.PasvMaxPort) ||
            config.PasvMinPort > config.PasvMaxPort)
        {
            config.PasvMinPort = FtpDefaults.DefaultPasvMinPort;
            config.PasvMaxPort = FtpDefaults.DefaultPasvMaxPort;
        }

        if (config.Users == null) config.Users = new List<FileServerUser>();
        foreach (var user in config.Users)
        {
            user.Username = user.Username?.Trim() ?? "";
            user.Password ??= "";
            if (!FileServerUtils.TryNormalizeUserRootDirectory(user.RootDirectory, out var normalized))
                normalized = FileServerDefaults.DefaultUserRootDirectory;
            user.RootDirectory = normalized;
        }
    }

    private void SaveConfigLocked()
    {
        EnsureConfigLoadedLocked();
        new JsonStore<FtpConfig>(ConfigPath).Save(_config!);
    }

    /// <summary>读取配置快照（用于启动服务）</summary>
    private FtpConfig GetConfigSnapshot()
    {
        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            return new FtpConfig
            {
                Port = _config!.Port,
                BindAddress = _config.BindAddress,
                BindIpv6 = _config.BindIpv6,
                RootDirectory = _config.RootDirectory,
                MaxConnections = _config.MaxConnections,
                IdleTimeoutSeconds = _config.IdleTimeoutSeconds,
                PasvMinPort = _config.PasvMinPort,
                PasvMaxPort = _config.PasvMaxPort,
                Users = _config.Users.Select(u => u.Clone()).ToList()
            };
        }
    }

    public string BindAddress
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.BindAddress; } }
    }

    public bool BindIpv6
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.BindIpv6; } }
    }

    public int Port
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.Port; } }
    }

    public int MaxConnections
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.MaxConnections; } }
    }

    public int IdleTimeoutSeconds
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.IdleTimeoutSeconds; } }
    }

    public int PasvMinPort
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.PasvMinPort; } }
    }

    public int PasvMaxPort
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.PasvMaxPort; } }
    }

    public string RootDirectory
    {
        get
        {
            string configured;
            lock (_configLock)
            {
                EnsureConfigLoadedLocked();
                configured = _config!.RootDirectory?.Trim() ?? "";
            }
            if (configured.Length == 0) return DefaultRootDirectory;
            try
            {
                return Path.GetFullPath(configured)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return DefaultRootDirectory;
            }
        }
    }

    public bool IsRunning => Volatile.Read(ref _running);

    public int ActiveConnections => (int)(_server?.Statistics?.ActiveConnections ?? 0);

    public int UserCount => GetUsers().Count;

    public bool AllowAnonymousReadOnly => false;

    public IReadOnlyList<FileServerUser> GetUsers()
    {
        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            return _config!.Users.Select(u => u.Clone()).ToList();
        }
    }

    /// <summary>登录校验：用户名不区分大小写、密码区分大小写，且账号需启用</summary>
    private FileServerUser? AuthenticateUser(string username, string password)
    {
        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            var user = _config!.Users.FirstOrDefault(u =>
                u.Enabled &&
                u.Username.Equals(username, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(u.Password, password, StringComparison.Ordinal));
            return user?.Clone();
        }
    }

    public void AddUser(FileServerUser user)
    {
        if (!FileServerUtils.IsValidUsername(user.Username, out var errorKey))
            throw new InvalidOperationException(errorKey);
        if (!FileServerUtils.TryNormalizeUserRootDirectory(user.RootDirectory, out var root))
            throw new InvalidOperationException("FileServer.Users.RootInvalid");
        var name = user.Username.Trim();

        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            if (_config!.Users.Any(u => u.Username.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("FileServer.Users.UsernameExists");
            _config.Users.Add(new FileServerUser
            {
                Username = name,
                Password = user.Password ?? "",
                RootDirectory = root,
                CanWrite = user.CanWrite,
                Enabled = user.Enabled
            });
            SaveConfigLocked();
        }
        ConfigChanged?.Invoke();
    }

    public void UpdateUser(string originalUsername, FileServerUser user)
    {
        if (!FileServerUtils.IsValidUsername(user.Username, out var errorKey))
            throw new InvalidOperationException(errorKey);
        if (!FileServerUtils.TryNormalizeUserRootDirectory(user.RootDirectory, out var root))
            throw new InvalidOperationException("FileServer.Users.RootInvalid");
        var newName = user.Username.Trim();

        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            var index = _config!.Users.FindIndex(u =>
                u.Username.Equals(originalUsername, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new InvalidOperationException("User not found.");
            if (_config.Users.Any((u) =>
                    !ReferenceEquals(u, _config.Users[index]) &&
                    u.Username.Equals(newName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("FileServer.Users.UsernameExists");

            var existing = _config.Users[index];
            // 至少保留一个启用用户
            if (existing.Enabled && !user.Enabled &&
                _config.Users.Count(u => u.Enabled && !ReferenceEquals(u, existing)) == 0)
                throw new InvalidOperationException("FileServer.Users.LastEnabled");

            existing.Username = newName;
            existing.Password = user.Password ?? "";
            existing.RootDirectory = root;
            existing.CanWrite = user.CanWrite;
            existing.Enabled = user.Enabled;
            SaveConfigLocked();
        }
        ConfigChanged?.Invoke();
    }

    public void RemoveUser(string username)
    {
        if (FileServerUtils.IsProtectedAdmin(username))
            throw new InvalidOperationException("FileServer.Users.AdminProtected");
        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            var index = _config!.Users.FindIndex(u =>
                u.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return;
            var existing = _config.Users[index];
            if (existing.Enabled && _config.Users.Count(u => u.Enabled && !ReferenceEquals(u, existing)) == 0)
                throw new InvalidOperationException("FileServer.Users.LastEnabled");
            _config.Users.RemoveAt(index);
            SaveConfigLocked();
        }
        ConfigChanged?.Invoke();
    }

    public void SetRootDirectory(string path)
    {
        if (!FileServerUtils.TryNormalizeRootDirectory(path, out var normalized, out var error))
            throw new InvalidOperationException(error);
        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            // 与默认目录一致时保存为空串，数据目录迁移后自动跟随新默认目录
            _config!.RootDirectory = normalized.Equals(
                DefaultRootDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase)
                ? ""
                : normalized;
            SaveConfigLocked();
        }
        ConfigChanged?.Invoke();
    }

    public string GetRawConfigText()
    {
        var snapshot = GetConfigSnapshot();
        return JsonSerializer.Serialize(snapshot, JsonStore<FtpConfig>.SerializerOptions);
    }

    public void SaveRawConfigText(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("FileServer.ConfigFile.Empty");
        FtpConfig parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<FtpConfig>(content, JsonStore<FtpConfig>.SerializerOptions)
                     ?? throw new InvalidOperationException("Empty configuration.");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(ex.Message);
        }

        if (parsed.Users == null) parsed.Users = new List<FileServerUser>();
        ValidateConfigStrict(parsed);

        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            _config = parsed;
            NormalizeConfig(_config);
            SaveConfigLocked();
        }
        ConfigChanged?.Invoke();
    }

    /// <summary>严格校验（用于原始配置文件保存）：非法值直接报错而不是静默修正</summary>
    private static void ValidateConfigStrict(FtpConfig config)
    {
        if (!FileServerUtils.IsValidPort(config.Port))
            throw new InvalidOperationException("Port must be between 1 and 65535.");
        if (string.IsNullOrWhiteSpace(config.BindAddress) || !IPAddress.TryParse(config.BindAddress.Trim(), out _))
            throw new InvalidOperationException("BindAddress must be a valid IP address.");
        if (config.MaxConnections < FtpDefaults.MinMaxConnections || config.MaxConnections > FtpDefaults.MaxMaxConnections)
            throw new InvalidOperationException($"MaxConnections must be between {FtpDefaults.MinMaxConnections} and {FtpDefaults.MaxMaxConnections}.");
        if (config.IdleTimeoutSeconds < FtpDefaults.MinIdleTimeoutSeconds || config.IdleTimeoutSeconds > FtpDefaults.MaxIdleTimeoutSeconds)
            throw new InvalidOperationException($"IdleTimeoutSeconds must be between {FtpDefaults.MinIdleTimeoutSeconds} and {FtpDefaults.MaxIdleTimeoutSeconds}.");
        if (!FileServerUtils.IsValidPort(config.PasvMinPort) || !FileServerUtils.IsValidPort(config.PasvMaxPort) ||
            config.PasvMinPort > config.PasvMaxPort)
            throw new InvalidOperationException("PasvMinPort/PasvMaxPort must be a valid port range.");
        if (!string.IsNullOrWhiteSpace(config.RootDirectory) && !Path.IsPathFullyQualified(config.RootDirectory.Trim()))
            throw new InvalidOperationException("RootDirectory must be an absolute path or empty.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var user in config.Users)
        {
            if (!FileServerUtils.IsValidUsername(user.Username, out _))
                throw new InvalidOperationException($"Invalid username: '{user.Username}'.");
            if (!seen.Add(user.Username.Trim()))
                throw new InvalidOperationException($"Duplicate username: '{user.Username}'.");
            if (!FileServerUtils.TryNormalizeUserRootDirectory(user.RootDirectory, out _))
                throw new InvalidOperationException($"Invalid user root directory: '{user.RootDirectory}'.");
        }
    }

    /// <summary>更新常用配置（端口/监听地址/最大连接数/空闲超时/被动端口范围）</summary>
    public void UpdateCommonConfig(
        int port, string bindAddress, bool bindIpv6, int maxConnections, int idleTimeoutSeconds,
        int pasvMinPort, int pasvMaxPort)
    {
        if (!FileServerUtils.IsValidPort(port))
            throw new ArgumentOutOfRangeException(nameof(port));
        if (string.IsNullOrWhiteSpace(bindAddress) || !IPAddress.TryParse(bindAddress.Trim(), out _))
            throw new ArgumentException("Invalid bind address.", nameof(bindAddress));
        if (maxConnections < FtpDefaults.MinMaxConnections || maxConnections > FtpDefaults.MaxMaxConnections)
            throw new ArgumentOutOfRangeException(nameof(maxConnections));
        if (idleTimeoutSeconds < FtpDefaults.MinIdleTimeoutSeconds || idleTimeoutSeconds > FtpDefaults.MaxIdleTimeoutSeconds)
            throw new ArgumentOutOfRangeException(nameof(idleTimeoutSeconds));
        if (!FileServerUtils.IsValidPort(pasvMinPort) || !FileServerUtils.IsValidPort(pasvMaxPort) ||
            pasvMinPort > pasvMaxPort)
            throw new ArgumentOutOfRangeException(nameof(pasvMinPort));

        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            _config!.Port = port;
            _config.BindAddress = bindAddress.Trim();
            _config.BindIpv6 = bindIpv6;
            _config.MaxConnections = maxConnections;
            _config.IdleTimeoutSeconds = idleTimeoutSeconds;
            _config.PasvMinPort = pasvMinPort;
            _config.PasvMaxPort = pasvMaxPort;
            SaveConfigLocked();
        }
        ConfigChanged?.Invoke();
    }

    #endregion

    #region 启动 / 停止

    /// <summary>
    /// 把监听地址 + IPv6 开关转换为 FubarDev.FtpServer 的 ServerAddress：
    /// - 不启用 IPv6：直接使用 IPv4 地址；
    /// - 127.0.0.1 / localhost + IPv6：使用 localhost（解析为 127.0.0.1 与 ::1，同时监听双栈）；
    /// - 0.0.0.0 / 局域网 IP + IPv6：使用 "*"（同时监听所有 IPv4 与 IPv6 地址）。
    /// </summary>
    public static string ResolveServerAddress(string bindAddress, bool ipv6)
    {
        var bind = bindAddress?.Trim() ?? "";
        if (!ipv6) return bind;
        if (bind.Contains(':')) return bind; // 已是 IPv6 字面量
        if (bind.Equals(FileServerDefaults.BindLocalhostIpv4, StringComparison.OrdinalIgnoreCase) ||
            bind.Equals(FileServerDefaults.BindLocalhostName, StringComparison.OrdinalIgnoreCase))
            return "localhost";
        return "*";
    }

    public async Task StartAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (IsRunning) return;

            var cfg = GetConfigSnapshot();
            if (FileServerUtils.IsPortOpen(cfg.Port))
                throw new PortOccupiedException(cfg.Port);

            var root = RootDirectory;
            Directory.CreateDirectory(root);
            var serverAddress = ResolveServerAddress(cfg.BindAddress, cfg.BindIpv6);

            var services = new ServiceCollection();
            services.AddLogging(builder =>
            {
                builder.SetMinimumLevel(LogLevel.Information);
                builder.AddProvider(new FileServerLoggerProvider(LogPath, LogLevel.Information));
            });
            services.AddFtpServer(builder => builder.EnableDefaultChecks());
            services.AddSingleton<IMembershipProvider>(new FtpMembershipProvider(this));
            services.AddSingleton<IFileSystemClassFactory>(new FtpFileSystemFactory(this));
            services.Configure<FtpServerOptions>(opt =>
            {
                opt.ServerAddress = serverAddress;
                opt.Port = cfg.Port;
                opt.MaxActiveConnections = cfg.MaxConnections;
                opt.ConnectionInactivityCheckInterval = TimeSpan.FromSeconds(30);
            });
            services.Configure<FtpConnectionOptions>(opt =>
            {
                opt.InactivityTimeout = cfg.IdleTimeoutSeconds > 0
                    ? TimeSpan.FromSeconds(cfg.IdleTimeoutSeconds)
                    : null;
            });
            services.Configure<SimplePasvOptions>(opt =>
            {
                opt.PasvMinPort = cfg.PasvMinPort;
                opt.PasvMaxPort = cfg.PasvMaxPort;
            });

            var provider = services.BuildServiceProvider();
            try
            {
                var host = provider.GetRequiredService<IFtpServerHost>();
                await host.StartAsync();
                _serviceProvider = provider;
                _host = host;
                _server = provider.GetService<IFtpServer>();
                Volatile.Write(ref _running, true);
            }
            catch (Exception ex)
            {
                try { await provider.DisposeAsync(); } catch { /* 忽略 */ }
                FileServerLog.Error(LogPath, "FTP", $"Failed to start: {ex.Message}");
                throw new InvalidOperationException(ex.Message, ex);
            }

            FileServerLog.Info(LogPath, "FTP",
                $"Server started on {serverAddress} (bind={cfg.BindAddress}, ipv6={cfg.BindIpv6}):{cfg.Port}, root={root}, users={cfg.Users.Count}");
            StateChanged?.Invoke();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (!IsRunning) return;

            var host = _host;
            var provider = _serviceProvider;
            _host = null;
            _serviceProvider = null;
            _server = null;
            Volatile.Write(ref _running, false);

            try
            {
                if (host != null) await host.StopAsync();
            }
            catch (Exception ex)
            {
                FileServerLog.Warn(LogPath, "FTP", $"Stop warning: {ex.Message}");
            }
            finally
            {
                if (provider != null)
                {
                    try { await provider.DisposeAsync(); } catch { /* 忽略 */ }
                }
            }

            FileServerLog.Info(LogPath, "FTP", "Server stopped");
            StateChanged?.Invoke();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    #endregion

    #region 日志与连接信息

    public string ReadLogTail(int maxChars) => FileServerLog.ReadTail(LogPath, maxChars);

    public void ClearLog() => FileServerLog.Clear(LogPath);

    public string GetConnectionHost()
    {
        var bind = BindAddress;
        if (bind.Equals(FileServerDefaults.BindAll, StringComparison.OrdinalIgnoreCase))
            return FileServerDefaults.BindLocalhostIpv4;
        return bind;
    }

    public string GetConnectionUrl()
    {
        var host = GetConnectionHost();
        if (host.Contains(':') && !host.StartsWith('[')) host = $"[{host}]";
        return $"ftp://{host}:{Port}/";
    }

    #endregion

    #region FubarDev 集成：认证与文件系统

    /// <summary>FTP 登录认证：读取实时配置，成功后把用户根目录/权限写入 Claims 供文件系统工厂使用</summary>
    private sealed class FtpMembershipProvider : IMembershipProvider
    {
        private readonly FtpService _service;

        public FtpMembershipProvider(FtpService service) => _service = service;

        public Task<MemberValidationResult> ValidateUserAsync(string username, string password)
        {
            var user = _service.AuthenticateUser(username, password);
            if (user == null)
            {
                FileServerLog.Warn(_service.LogPath, "FTP-Auth", $"Login failed for user '{username}'");
                return Task.FromResult(new MemberValidationResult(MemberValidationStatus.InvalidLogin));
            }

            var claims = new[]
            {
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(FtpClaimTypes.HomePath, "/"),
                new Claim(FtpClaimTypes.UserId, "0"),
                new Claim(FtpClaimTypes.GroupId, "0"),
                new Claim(ClaimWrite, user.CanWrite ? "true" : "false"),
                new Claim(ClaimRoot, user.RootDirectory)
            };
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "Password"));
            FileServerLog.Info(_service.LogPath, "FTP-Auth",
                $"Login succeeded for user '{user.Username}' (root={user.RootDirectory}, write={user.CanWrite})");
            return Task.FromResult(new MemberValidationResult(MemberValidationStatus.AuthenticatedUser, principal));
        }
    }

    /// <summary>按用户 Claims 中的根目录与权限创建文件系统（只读用户使用只读包装器）</summary>
    private sealed class FtpFileSystemFactory : IFileSystemClassFactory
    {
        private readonly FtpService _service;

        public FtpFileSystemFactory(FtpService service) => _service = service;

        public Task<IUnixFileSystem> Create(IAccountInformation accountInformation)
        {
            var principal = accountInformation.FtpUser;
            var username = principal?.Identity?.Name ?? "";
            var rootRelative = principal?.FindFirst(ClaimRoot)?.Value;
            var writable = !string.Equals(
                principal?.FindFirst(ClaimWrite)?.Value, "false", StringComparison.OrdinalIgnoreCase);

            var baseRoot = _service.RootDirectory;
            Directory.CreateDirectory(baseRoot);

            string userRoot;
            try
            {
                userRoot = FileServerUtils.ResolveUserRootDirectory(baseRoot, rootRelative);
            }
            catch
            {
                userRoot = baseRoot;
            }
            Directory.CreateDirectory(userRoot);

            IUnixFileSystem fileSystem = new DotNetFileSystem(userRoot, allowNonEmptyDirectoryDelete: true);
            if (!writable) fileSystem = new ReadOnlyUnixFileSystem(fileSystem);

            FileServerLog.Info(_service.LogPath, "FTP-FS",
                $"User '{username}' mounted root '{userRoot}' (write={writable})");
            return Task.FromResult(fileSystem);
        }
    }

    /// <summary>只读文件系统包装器：写操作统一抛出 UnauthorizedAccessException，由 FTP 服务端返回失败响应</summary>
    private sealed class ReadOnlyUnixFileSystem : IUnixFileSystem
    {
        private readonly IUnixFileSystem _inner;

        public ReadOnlyUnixFileSystem(IUnixFileSystem inner) => _inner = inner;

        public IUnixDirectoryEntry Root => _inner.Root;
        public bool SupportsAppend => _inner.SupportsAppend;
        public bool SupportsNonEmptyDirectoryDelete => _inner.SupportsNonEmptyDirectoryDelete;
        public StringComparer FileSystemEntryComparer => _inner.FileSystemEntryComparer;

        public Task<IReadOnlyList<IUnixFileSystemEntry>> GetEntriesAsync(
            IUnixDirectoryEntry directoryEntry, CancellationToken cancellationToken) =>
            _inner.GetEntriesAsync(directoryEntry, cancellationToken);

        public Task<IUnixFileSystemEntry?> GetEntryByNameAsync(
            IUnixDirectoryEntry directoryEntry, string name, CancellationToken cancellationToken) =>
            _inner.GetEntryByNameAsync(directoryEntry, name, cancellationToken);

        public Task<Stream> OpenReadAsync(
            IUnixFileEntry fileEntry, long startPosition, CancellationToken cancellationToken) =>
            _inner.OpenReadAsync(fileEntry, startPosition, cancellationToken);

        public Task<IUnixFileSystemEntry> MoveAsync(
            IUnixDirectoryEntry parent, IUnixFileSystemEntry source, IUnixDirectoryEntry target,
            string fileName, CancellationToken cancellationToken) =>
            throw ReadOnlyError();

        public Task UnlinkAsync(IUnixFileSystemEntry entry, CancellationToken cancellationToken) =>
            throw ReadOnlyError();

        public Task<IUnixDirectoryEntry> CreateDirectoryAsync(
            IUnixDirectoryEntry targetDirectory, string directoryName, CancellationToken cancellationToken) =>
            throw ReadOnlyError();

        public Task<IBackgroundTransfer?> AppendAsync(
            IUnixFileEntry fileEntry, long? startPosition, Stream data, CancellationToken cancellationToken) =>
            throw ReadOnlyError();

        public Task<IBackgroundTransfer?> CreateAsync(
            IUnixDirectoryEntry targetDirectory, string fileName, Stream data, CancellationToken cancellationToken) =>
            throw ReadOnlyError();

        public Task<IBackgroundTransfer?> ReplaceAsync(
            IUnixFileEntry fileEntry, Stream data, CancellationToken cancellationToken) =>
            throw ReadOnlyError();

        public Task<IUnixFileSystemEntry> SetMacTimeAsync(
            IUnixFileSystemEntry entry, DateTimeOffset? modify, DateTimeOffset? access,
            DateTimeOffset? create, CancellationToken cancellationToken) =>
            throw ReadOnlyError();

        private static Exception ReadOnlyError() =>
            new FubarDev.FtpServer.FileSystem.Error.FileUnavailableException(
                "Permission denied: user has read-only access.");
    }

    #endregion
}
