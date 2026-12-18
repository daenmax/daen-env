using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using DaenEnv.Models;
using NWebDav.Server;
using NWebDav.Server.Http;
using NWebDav.Server.HttpListener;
using NWebDav.Server.Locking;
using NWebDav.Server.Stores;

namespace DaenEnv.Services;

/// <summary>
/// 进程内 WebDAV 服务（基于 NWebDav.Server + HttpListener）：
/// - 不依赖外部程序，随软件启动/停止；
/// - 配置保存在 &lt;数据目录&gt;\config\webdav.json；
/// - HTTP Basic 认证，支持按用户配置根目录与读写/只读权限，可选匿名只读访问；
/// - 运行日志写入 &lt;数据目录&gt;\logs\webdav.log。
/// </summary>
public sealed class WebDavService : IFileServerService
{
    public static WebDavService Instance { get; } = new();

    private static readonly HashSet<string> WriteMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "PUT", "DELETE", "MKCOL", "MOVE", "COPY", "PROPPATCH", "LOCK", "UNLOCK", "POST"
    };

    private readonly object _configLock = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly ConcurrentDictionary<string, WebDavDispatcher> _dispatchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Task, byte> _inflight = new();

    private WebDavConfig? _config;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private bool _running;
    private int _activeRequests;

    static WebDavService()
    {
        // NWebDav 内部日志只记录警告及以上，请求日志由本服务自行记录
        NWebDav.Server.Logging.LoggerFactory.Factory = new FileWebDavLoggerFactory();
    }

    private WebDavService()
    {
    }

    public string ConfigPath => Path.Combine(DataPathService.ConfigDir, WebDavDefaults.ConfigFileName);
    public string LogPath => Path.Combine(DataPathService.LogsDir, WebDavDefaults.LogFileName);
    public string ProtocolName => "WebDAV";
    public string IconResource => IconHelper.IconWebDavResource;
    public string DefaultRootDirectory =>
        Path.Combine(DataPathService.DataRoot, WebDavDefaults.RootFolderName, WebDavDefaults.RootSubFolderName);

    public event Action? StateChanged;
    public event Action? ConfigChanged;

    #region 配置读写

    private void EnsureConfigLoadedLocked()
    {
        if (_config != null) return;

        var exists = File.Exists(ConfigPath);
        WebDavConfig? loaded = null;
        if (exists)
        {
            try { loaded = new JsonStore<WebDavConfig>(ConfigPath).Load(); }
            catch { loaded = null; }
        }
        loaded ??= new WebDavConfig();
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

    private static bool IsValidBindAddress(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var text = raw.Trim();
        if (text.Equals(FileServerDefaults.BindLocalhostName, StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(text, out var address) &&
               address.AddressFamily == AddressFamily.InterNetwork;
    }

    private static void NormalizeConfig(WebDavConfig config)
    {
        if (!FileServerUtils.IsValidPort(config.Port)) config.Port = WebDavDefaults.DefaultPort;
        config.BindAddress = IsValidBindAddress(config.BindAddress)
            ? config.BindAddress.Trim()
            : WebDavDefaults.DefaultBindAddress;
        if (!TryNormalizePathPrefix(config.PathPrefix, out var prefix))
            prefix = WebDavDefaults.DefaultPathPrefix;
        config.PathPrefix = prefix;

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
        new JsonStore<WebDavConfig>(ConfigPath).Save(_config!);
    }

    private WebDavConfig GetConfigSnapshot()
    {
        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            return new WebDavConfig
            {
                Port = _config!.Port,
                BindAddress = _config.BindAddress,
                BindIpv6 = _config.BindIpv6,
                PathPrefix = _config.PathPrefix,
                RootDirectory = _config.RootDirectory,
                AllowAnonymousReadOnly = _config.AllowAnonymousReadOnly,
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

    /// <summary>当前访问路径前缀（规范化结果，如 /webdav 或 /）</summary>
    public string PathPrefix
    {
        get
        {
            lock (_configLock)
            {
                EnsureConfigLoadedLocked();
                return TryNormalizePathPrefix(_config!.PathPrefix, out var normalized)
                    ? normalized
                    : WebDavDefaults.DefaultPathPrefix;
            }
        }
    }

    /// <summary>访问路径带结尾斜杠（根路径为 "/"，否则如 "/webdav/"）</summary>
    public string PathWithTrailingSlash =>
        PathPrefix == "/" ? "/" : PathPrefix.TrimEnd('/') + "/";

    /// <summary>
    /// 规范化 WebDAV 访问路径前缀：
    /// - 空 / 仅空白 -> 默认 /webdav；
    /// - 允许 "/" 表示根路径；
    /// - 统一为正斜杠开头、无结尾斜杠，如 /webdav 或 /files/webdav；
    /// - 每一段仅允许字母、数字、- _ . ~。
    /// </summary>
    public static bool TryNormalizePathPrefix(string? raw, out string normalized)
    {
        normalized = WebDavDefaults.DefaultPathPrefix;
        if (string.IsNullOrWhiteSpace(raw)) return true;

        var text = raw.Trim().Replace('\\', '/');
        if (text == "/") { normalized = "/"; return true; }

        text = "/" + text.Trim('/');
        if (text == "/") { normalized = "/"; return true; }

        var segments = text.Split('/');
        var result = new List<string>();
        for (var i = 1; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length == 0) return false;
            if (segment is "." or "..") return false;
            foreach (var c in segment)
            {
                var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                         (c >= '0' && c <= '9') || c is '-' or '_' or '.' or '~';
                if (!ok) return false;
            }
            result.Add(segment);
        }
        normalized = "/" + string.Join("/", result);
        return true;
    }

    public int Port
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.Port; } }
    }

    public bool AllowAnonymousReadOnly
    {
        get { lock (_configLock) { EnsureConfigLoadedLocked(); return _config!.AllowAnonymousReadOnly; } }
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

    public int ActiveConnections => Volatile.Read(ref _activeRequests);

    public int UserCount => GetUsers().Count;

    public IReadOnlyList<FileServerUser> GetUsers()
    {
        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            return _config!.Users.Select(u => u.Clone()).ToList();
        }
    }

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
            var existing = _config.Users[index];
            if (_config.Users.Any(u =>
                    !ReferenceEquals(u, existing) &&
                    u.Username.Equals(newName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("FileServer.Users.UsernameExists");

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
        return JsonSerializer.Serialize(snapshot, JsonStore<WebDavConfig>.SerializerOptions);
    }

    public void SaveRawConfigText(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidOperationException("FileServer.ConfigFile.Empty");
        WebDavConfig parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<WebDavConfig>(content, JsonStore<WebDavConfig>.SerializerOptions)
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

    private static void ValidateConfigStrict(WebDavConfig config)
    {
        if (!FileServerUtils.IsValidPort(config.Port))
            throw new InvalidOperationException("Port must be between 1 and 65535.");
        if (!IsValidBindAddress(config.BindAddress))
            throw new InvalidOperationException("BindAddress must be an IPv4 address or 'localhost'.");
        if (!TryNormalizePathPrefix(config.PathPrefix, out _))
            throw new InvalidOperationException("PathPrefix may only contain letters, digits, '-', '_', '.', '~' separated by '/'.");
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

    public void UpdateCommonConfig(int port, string bindAddress, bool bindIpv6, bool allowAnonymousReadOnly, string pathPrefix)
    {
        if (!FileServerUtils.IsValidPort(port))
            throw new ArgumentOutOfRangeException(nameof(port));
        if (!IsValidBindAddress(bindAddress))
            throw new ArgumentException("Invalid bind address.", nameof(bindAddress));
        if (!TryNormalizePathPrefix(pathPrefix, out var normalizedPrefix))
            throw new ArgumentException("Invalid path prefix.", nameof(pathPrefix));

        lock (_configLock)
        {
            EnsureConfigLoadedLocked();
            _config!.Port = port;
            _config.BindAddress = bindAddress.Trim();
            _config.BindIpv6 = bindIpv6;
            _config.PathPrefix = normalizedPrefix;
            _config.AllowAnonymousReadOnly = allowAnonymousReadOnly;
            SaveConfigLocked();
        }
        ConfigChanged?.Invoke();
    }

    #endregion

    #region 启动 / 停止

    /// <summary>按监听地址 + IPv6 开关生成 HttpListener 前缀列表（包含访问路径前缀）</summary>
    private static List<string> BuildListenerPrefixes(
        string bindAddress, bool ipv6, int port, string pathPrefix)
    {
        var path = pathPrefix == "/" ? "/" : pathPrefix.TrimEnd('/') + "/";
        var hosts = new List<string>();
        if (bindAddress.Equals(FileServerDefaults.BindAll, StringComparison.OrdinalIgnoreCase))
        {
            hosts.Add("+");
        }
        else
        {
            if (bindAddress.Equals(FileServerDefaults.BindLocalhostName, StringComparison.OrdinalIgnoreCase))
                hosts.Add("localhost");
            else
                hosts.Add(bindAddress);

            if (ipv6)
            {
                if (bindAddress.Equals(FileServerDefaults.BindLocalhostIpv4, StringComparison.OrdinalIgnoreCase) ||
                    bindAddress.Equals(FileServerDefaults.BindLocalhostName, StringComparison.OrdinalIgnoreCase))
                    hosts.Add("[::1]");
                else
                    hosts.Add("[::]");
            }
        }

        return hosts
            .Select(h => $"http://{h}:{port}{path}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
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
            var pathPrefix = TryNormalizePathPrefix(cfg.PathPrefix, out var normalizedPrefix)
                ? normalizedPrefix
                : WebDavDefaults.DefaultPathPrefix;
            var prefixes = BuildListenerPrefixes(cfg.BindAddress, cfg.BindIpv6, cfg.Port, pathPrefix);

            var listener = new HttpListener();
            foreach (var prefix in prefixes) listener.Prefixes.Add(prefix);
            // 手动解析 Basic 认证：HttpListener 自带的 Basic 模式会把 401 响应的
            // WWW-Authenticate 强制改写为 Basic realm=""，手动处理可返回完整的 realm
            listener.AuthenticationSchemes = AuthenticationSchemes.Anonymous;

            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                try { listener.Close(); } catch { /* 忽略 */ }
                var prefixText = string.Join(", ", prefixes);
                FileServerLog.Error(LogPath, "WebDAV", $"Failed to listen on {prefixText}: {ex.Message}");
                var message = $"Failed to listen on {prefixText}: {ex.Message}";
                if (ex is HttpListenerException { ErrorCode: 5 } && !AdminService.IsAdmin())
                {
                    message += " Access denied: use 127.0.0.1/localhost, run as administrator, or add a URL ACL (netsh http add urlacl).";
                }
                throw new InvalidOperationException(message, ex);
            }

            var cts = new CancellationTokenSource();
            _listener = listener;
            _cts = cts;
            _acceptTask = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
            Volatile.Write(ref _running, true);

            FileServerLog.Info(LogPath, "WebDAV",
                $"Server started on {string.Join(", ", prefixes)} (bind={cfg.BindAddress}, ipv6={cfg.BindIpv6}, path={pathPrefix}), root={root}, users={cfg.Users.Count}, anonymousReadOnly={cfg.AllowAnonymousReadOnly}");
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

            var listener = _listener;
            var cts = _cts;
            var acceptTask = _acceptTask;
            _listener = null;
            _cts = null;
            _acceptTask = null;
            Volatile.Write(ref _running, false);

            try { cts?.Cancel(); } catch { /* 忽略 */ }
            try { listener?.Stop(); } catch { /* 忽略 */ }
            try { listener?.Close(); } catch { /* 忽略 */ }

            try
            {
                if (acceptTask != null)
                    await Task.WhenAny(acceptTask, Task.Delay(2000));
            }
            catch { /* 忽略 */ }

            try
            {
                var tasks = _inflight.Keys.ToArray();
                if (tasks.Length > 0)
                    await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(2000));
            }
            catch { /* 忽略 */ }

            try { cts?.Dispose(); } catch { /* 忽略 */ }
            FileServerLog.Info(LogPath, "WebDAV", "Server stopped");
            StateChanged?.Invoke();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    #endregion

    #region 请求处理

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                if (cancellationToken.IsCancellationRequested) break;
                await Task.Delay(50);
                continue;
            }
            catch (Exception ex)
            {
                if (cancellationToken.IsCancellationRequested) break;
                FileServerLog.Error(LogPath, "WebDAV", $"Accept loop error: {ex.Message}");
                await Task.Delay(100);
                continue;
            }

            var task = Task.Run(() => HandleContextAsync(context));
            _inflight[task] = 0;
            _ = task.ContinueWith(t => { _inflight.TryRemove(t, out _); }, TaskScheduler.Default);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext context)
    {
        Interlocked.Increment(ref _activeRequests);
        var request = context.Request;
        var method = request.HttpMethod?.ToUpperInvariant() ?? "";
        string? authUser = null;
        try
        {
            var cfg = GetConfigSnapshot();
            FileServerUser? user = null;
            var anonymous = false;

            var authHeader = request.Headers["Authorization"];
            if (!string.IsNullOrWhiteSpace(authHeader))
            {
                if (!TryParseBasicAuth(authHeader, out var username, out var password))
                {
                    FileServerLog.Warn(LogPath, "WebDAV-Auth",
                        $"Login failed (invalid header) from {request.RemoteEndPoint}");
                    SendUnauthorized(context);
                    return;
                }
                user = AuthenticateUser(username, password);
                if (user == null)
                {
                    FileServerLog.Warn(LogPath, "WebDAV-Auth",
                        $"Login failed for user '{username}' from {request.RemoteEndPoint}");
                    SendUnauthorized(context);
                    return;
                }
                authUser = user.Username;
                FileServerLog.Info(LogPath, "WebDAV-Auth",
                    $"Login succeeded for user '{user.Username}' from {request.RemoteEndPoint}");
            }
            else if (cfg.AllowAnonymousReadOnly)
            {
                anonymous = true;
                authUser = "anonymous";
            }
            else
            {
                SendUnauthorized(context);
                return;
            }

            var readOnly = anonymous || user == null || !user.CanWrite;
            if (readOnly && WriteMethods.Contains(method))
            {
                try
                {
                    context.Response.StatusCode = 403;
                    context.Response.StatusDescription = "Forbidden";
                    context.Response.Close();
                }
                catch { /* 忽略 */ }
                FileServerLog.Warn(LogPath, "WebDAV",
                    $"{method} {request.RawUrl} user={authUser} -> 403 (read-only)");
                return;
            }

            var baseRoot = RootDirectory;
            Directory.CreateDirectory(baseRoot);
            var relativeRoot = user?.RootDirectory ?? FileServerDefaults.DefaultUserRootDirectory;
            var userRoot = FileServerUtils.ResolveUserRootDirectory(baseRoot, relativeRoot);
            Directory.CreateDirectory(userRoot);

            var dispatcher = GetDispatcher(userRoot);
            var principal = new GenericPrincipal(
                new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, authUser ?? "") },
                    anonymous ? "Anonymous" : "Basic"),
                Array.Empty<string>());
            var davContext = new PrincipalHttpContext(new HttpContext(context), principal);

            await dispatcher.DispatchRequestAsync(davContext);
            var status = context.Response.StatusCode;
            FileServerLog.Info(LogPath, "WebDAV",
                $"{method} {request.RawUrl} user={authUser} -> {status}");
        }
        catch (Exception ex)
        {
            FileServerLog.Error(LogPath, "WebDAV",
                $"Request error {method} {request.RawUrl}: {ex.Message}");
            try
            {
                context.Response.StatusCode = 500;
                context.Response.Close();
            }
            catch { /* 忽略 */ }
        }
        finally
        {
            Interlocked.Decrement(ref _activeRequests);
        }
    }

    /// <summary>解析 HTTP Basic 认证头（Base64 解码 user:password，按 UTF-8 处理）</summary>
    private static bool TryParseBasicAuth(string header, out string username, out string password)
    {
        username = "";
        password = "";
        var text = header.Trim();
        if (!text.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
        var token = text["Basic ".Length..].Trim();
        if (token.Length == 0) return false;
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(token));
            var colon = decoded.IndexOf(':');
            if (colon < 0) return false;
            username = decoded[..colon];
            password = decoded[(colon + 1)..];
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void SendUnauthorized(HttpListenerContext context)
    {
        try
        {
            context.Response.StatusCode = 401;
            context.Response.Headers["WWW-Authenticate"] = "Basic realm=\"DaenEnv WebDAV\"";
            context.Response.Close();
        }
        catch { /* 忽略 */ }
    }

    /// <summary>把指定的登录用户 Principal 注入 NWebDav 请求上下文</summary>
    private sealed class PrincipalHttpContext : IHttpContext
    {
        private readonly IHttpContext _inner;
        private readonly IHttpSession _session;

        public PrincipalHttpContext(IHttpContext inner, IPrincipal principal)
        {
            _inner = inner;
            _session = new FixedHttpSession(principal);
        }

        public IHttpRequest Request => _inner.Request;
        public IHttpResponse Response => _inner.Response;
        public IHttpSession Session => _session;

        public Task CloseAsync() => _inner.CloseAsync();

        private sealed class FixedHttpSession : IHttpSession
        {
            public FixedHttpSession(IPrincipal principal) => Principal = principal;
            public IPrincipal Principal { get; }
        }
    }

    private WebDavDispatcher GetDispatcher(string userRoot)
    {
        var prefix = PathPrefix;
        var root = userRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var key = root + "|" + prefix;
        return _dispatchers.GetOrAdd(key, _ =>
        {
            var store = new DiskStore(root, isWritable: true, new InMemoryLockingManager());
            return new WebDavDispatcher(new PrefixStore(store, prefix), new RequestHandlerFactory());
        });
    }

    /// <summary>
    /// 访问路径前缀存储包装器：
    /// 请求 URL 保留 /webdav 前缀（用于生成正确的 PROPFIND href / Destination 等），
    /// 委托给 DiskStore 前把前缀剥离，使文件位于存储根目录而不是 &lt;root&gt;\webdav 下。
    /// </summary>
    private sealed class PrefixStore : IStore
    {
        private readonly IStore _inner;
        private readonly string _prefix;

        public PrefixStore(IStore inner, string prefix)
        {
            _inner = inner;
            _prefix = prefix;
        }

        public Task<IStoreItem?> GetItemAsync(Uri uri, IHttpContext httpContext) =>
            _inner.GetItemAsync(StripPrefix(uri), httpContext);

        public Task<IStoreCollection?> GetCollectionAsync(Uri uri, IHttpContext httpContext) =>
            _inner.GetCollectionAsync(StripPrefix(uri), httpContext);

        private Uri StripPrefix(Uri uri)
        {
            if (_prefix == "/") return uri;
            var path = uri.AbsolutePath;
            string stripped;
            if (path.Equals(_prefix, StringComparison.OrdinalIgnoreCase))
                stripped = "/";
            else if (path.StartsWith(_prefix + "/", StringComparison.OrdinalIgnoreCase))
                stripped = path[_prefix.Length..];
            else
                stripped = "/";
            return new Uri(uri.GetLeftPart(UriPartial.Authority) + stripped + uri.Query);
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
        return $"http://{host}:{Port}{PathWithTrailingSlash}";
    }

    #endregion

    #region NWebDav 日志适配

    private sealed class FileWebDavLoggerFactory : NWebDav.Server.Logging.ILoggerFactory
    {
        public NWebDav.Server.Logging.ILogger CreateLogger(Type type) => new FileWebDavLogger(type.Name);
    }

    private sealed class FileWebDavLogger : NWebDav.Server.Logging.ILogger
    {
        private readonly string _name;

        public FileWebDavLogger(string name) => _name = name;

        public bool IsLogEnabled(NWebDav.Server.Logging.LogLevel logLevel) =>
            logLevel >= NWebDav.Server.Logging.LogLevel.Warning;

        public void Log(
            NWebDav.Server.Logging.LogLevel logLevel, Func<string> messageFunc, Exception? exception = null)
        {
            if (!IsLogEnabled(logLevel)) return;
            var message = messageFunc();
            if (exception != null) message += " | " + exception.Message;
            var level = logLevel switch
            {
                NWebDav.Server.Logging.LogLevel.Warning => "WARN",
                NWebDav.Server.Logging.LogLevel.Error => "ERROR",
                NWebDav.Server.Logging.LogLevel.Fatal => "FATAL",
                _ => "INFO"
            };
            FileServerLog.Write(WebDavService.Instance.LogPath, level, _name, message);
        }
    }

    #endregion
}
