using System.Net;
using System.Net.Sockets;
using System.Text;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// 本地代理服务（进程内 HTTP / SOCKS5 代理服务器）：
/// - 配置保存到 data/config/localproxy.json，可添加多条 HTTP / SOCKS5 代理配置并独立启停；
/// - 支持客户端用户名密码认证（HTTP Basic / SOCKS5 RFC 1929）；
/// - 支持配置上级代理（HTTP / SOCKS5），例如本机监听 7777 转发到 7890；
/// - HTTP 代理支持普通 HTTP 请求转发与 HTTPS CONNECT 隧道；SOCKS5 支持 CONNECT。
/// </summary>
public sealed class LocalProxyService
{
    private const int MaxHeaderBytes = 65536;
    private const int ConnectTimeoutMs = 15000;
    private const int MaxLogLines = 800;
    private const int MaxLogChars = 200000;

    public static LocalProxyService Instance { get; } = new();

    private readonly object _configLock = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Dictionary<string, RunningProxy> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _logLock = new();
    private readonly HashSet<string> _loggingEnabled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Queue<string>> _logs = new(StringComparer.OrdinalIgnoreCase);
    private LocalProxyStore? _store;

    /// <summary>配置或运行状态变化</summary>
    public event Action? Changed;

    /// <summary>日志变化（仅当对应日志窗口打开时才会触发）</summary>
    public event Action? LogsChanged;

    private LocalProxyService()
    {
    }

    private string StorePath => Path.Combine(DataPathService.ConfigDir, "localproxy.json");

    #region 配置读写与校验

    private LocalProxyStore EnsureStoreLocked()
    {
        if (_store != null) return _store;
        try
        {
            if (File.Exists(StorePath))
            {
                _store = new JsonStore<LocalProxyStore>(StorePath).Load() ?? new LocalProxyStore();
                _store.Proxies ??= new List<LocalProxyConfig>();
            }
            else _store = new LocalProxyStore();
        }
        catch
        {
            _store = new LocalProxyStore();
        }
        return _store;
    }

    private void SaveStoreLocked()
    {
        Directory.CreateDirectory(DataPathService.ConfigDir);
        new JsonStore<LocalProxyStore>(StorePath).Save(EnsureStoreLocked());
    }

    public List<LocalProxyConfig> GetConfigs()
    {
        lock (_configLock)
        {
            return EnsureStoreLocked().Proxies.Select(p => p.Clone()).ToList();
        }
    }

    public LocalProxyConfig? GetConfig(string id)
    {
        lock (_configLock)
        {
            return EnsureStoreLocked().Proxies
                .FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Clone();
        }
    }

    private static bool IsValidHostOrIp(string host)
    {
        if (host.Length == 0) return false;
        if (IPAddress.TryParse(host, out _)) return true;
        if (host.Any(c => char.IsWhiteSpace(c) || c == '/' || c == '\\' || c == ';' ||
                          c == '?' || c == '#' || c == '@' || c == ':'))
            return false;
        return Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;
    }

    private static LocalProxyConfig NormalizeAndValidate(LocalProxyConfig input)
    {
        var cfg = input.Clone();
        cfg.Name = cfg.Name?.Trim() ?? "";
        cfg.Username = cfg.Username?.Trim() ?? "";
        cfg.Password = cfg.Password ?? "";
        cfg.UpstreamHost = cfg.UpstreamHost?.Trim() ?? "";
        cfg.UpstreamUsername = cfg.UpstreamUsername?.Trim() ?? "";
        cfg.UpstreamPassword = cfg.UpstreamPassword ?? "";

        if (string.IsNullOrWhiteSpace(cfg.Id) ||
            cfg.Id.Any(c => !char.IsLetterOrDigit(c) && c != '_' && c != '-'))
            cfg.Id = Guid.NewGuid().ToString("N");

        if (!Enum.IsDefined(cfg.Protocol))
            throw new InvalidOperationException("LocalProxy.Validate.Protocol");
        if (!IPAddress.TryParse(cfg.ListenAddress?.Trim(), out var listenIp))
            throw new InvalidOperationException("LocalProxy.Validate.ListenAddress");
        cfg.ListenAddress = listenIp.ToString();
        if (cfg.ListenPort < LocalProxyDefaults.MinPort || cfg.ListenPort > LocalProxyDefaults.MaxPort)
            throw new InvalidOperationException("LocalProxy.Validate.ListenPort");

        if (cfg.RequireAuth)
        {
            if (cfg.Username.Length == 0)
                throw new InvalidOperationException("LocalProxy.Validate.UsernameRequired");
            if (cfg.Password.Length == 0)
                throw new InvalidOperationException("LocalProxy.Validate.PasswordRequired");
            if (Encoding.UTF8.GetByteCount(cfg.Username) > 255 ||
                Encoding.UTF8.GetByteCount(cfg.Password) > 255)
                throw new InvalidOperationException("LocalProxy.Validate.AuthTooLong");
        }
        else
        {
            cfg.Username = "";
            cfg.Password = "";
        }

        if (cfg.UpstreamEnabled)
        {
            if (!Enum.IsDefined(cfg.UpstreamProtocol))
                throw new InvalidOperationException("LocalProxy.Validate.UpstreamProtocol");
            if (!IsValidHostOrIp(cfg.UpstreamHost))
                throw new InvalidOperationException("LocalProxy.Validate.UpstreamHost");
            if (cfg.UpstreamPort < LocalProxyDefaults.MinPort || cfg.UpstreamPort > LocalProxyDefaults.MaxPort)
                throw new InvalidOperationException("LocalProxy.Validate.UpstreamPort");
            if (Encoding.UTF8.GetByteCount(cfg.UpstreamUsername) > 255 ||
                Encoding.UTF8.GetByteCount(cfg.UpstreamPassword) > 255)
                throw new InvalidOperationException("LocalProxy.Validate.AuthTooLong");
        }
        else
        {
            cfg.UpstreamProtocol = LocalProxyProtocol.Http;
            cfg.UpstreamHost = "";
            cfg.UpstreamPort = 0;
            cfg.UpstreamUsername = "";
            cfg.UpstreamPassword = "";
        }
        return cfg;
    }

    /// <summary>对外连接主机（监听 0.0.0.0 时显示 127.0.0.1）</summary>
    public static string GetConnectionHost(string listenAddress)
    {
        if (IPAddress.TryParse(listenAddress, out var ip))
        {
            if (ip.Equals(IPAddress.Any)) return "127.0.0.1";
            if (ip.Equals(IPAddress.IPv6Any)) return "::1";
        }
        return listenAddress;
    }

    public static string GetConnectionUrl(LocalProxyConfig cfg, bool includeCredentials)
    {
        var host = GetConnectionHost(cfg.ListenAddress);
        if (host.Contains(':') && !host.StartsWith('[')) host = $"[{host}]";
        var scheme = cfg.Protocol == LocalProxyProtocol.Socks5
            ? LocalProxyDefaults.Socks5Scheme
            : LocalProxyDefaults.HttpScheme;
        var auth = "";
        if (includeCredentials && cfg.RequireAuth)
        {
            auth = $"{Uri.EscapeDataString(cfg.Username)}:{Uri.EscapeDataString(cfg.Password)}@";
        }
        return $"{scheme}://{auth}{host}:{cfg.ListenPort}";
    }

    public LocalProxyConfig AddConfig(LocalProxyConfig config)
    {
        var cfg = NormalizeAndValidate(config);
        lock (_configLock)
        {
            var store = EnsureStoreLocked();
            if (store.Proxies.Any(p => p.Id.Equals(cfg.Id, StringComparison.OrdinalIgnoreCase)))
                cfg.Id = Guid.NewGuid().ToString("N");
            store.Proxies.Add(cfg);
            SaveStoreLocked();
            return cfg.Clone();
        }
    }

    #endregion

    #region 启动 / 停止 / 编辑 / 删除

    public bool IsRunning(string id)
    {
        lock (_configLock)
        {
            return _running.ContainsKey(id);
        }
    }

    /// <summary>是否存在正在运行的代理规则（供退出时判断是否需要提示退出进度）</summary>
    public bool HasRunningServices
    {
        get
        {
            lock (_configLock)
            {
                return _running.Count > 0;
            }
        }
    }

    public async Task UpdateConfigAsync(LocalProxyConfig config)
    {
        var cfg = NormalizeAndValidate(config);
        await _lifecycleLock.WaitAsync();
        bool wasRunning;
        try
        {
            lock (_configLock)
            {
                var store = EnsureStoreLocked();
                var index = store.Proxies.FindIndex(p => p.Id.Equals(cfg.Id, StringComparison.OrdinalIgnoreCase));
                if (index < 0) throw new InvalidOperationException("LocalProxy.Rule.NotFound");
                wasRunning = _running.ContainsKey(cfg.Id);
            }
            if (wasRunning) await StopCoreAsync(cfg.Id);
            lock (_configLock)
            {
                var store = EnsureStoreLocked();
                var index = store.Proxies.FindIndex(p => p.Id.Equals(cfg.Id, StringComparison.OrdinalIgnoreCase));
                if (index < 0) throw new InvalidOperationException("LocalProxy.Rule.NotFound");
                store.Proxies[index] = cfg;
                SaveStoreLocked();
            }
            if (wasRunning) await StartCoreAsync(cfg);
        }
        finally
        {
            _lifecycleLock.Release();
        }
        Changed?.Invoke();
    }

    public async Task DeleteConfigAsync(string id)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            await StopCoreAsync(id);
            lock (_configLock)
            {
                var store = EnsureStoreLocked();
                store.Proxies.RemoveAll(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                SaveStoreLocked();
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
        Changed?.Invoke();
    }

    public async Task StartAsync(string id)
    {
        LocalProxyConfig? cfg;
        lock (_configLock)
        {
            if (_running.ContainsKey(id)) return;
            cfg = EnsureStoreLocked().Proxies
                .FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Clone();
        }
        if (cfg == null) throw new InvalidOperationException("LocalProxy.Rule.NotFound");
        cfg = NormalizeAndValidate(cfg);

        await _lifecycleLock.WaitAsync();
        try
        {
            lock (_configLock)
            {
                if (_running.ContainsKey(id)) return;
            }
            await StartCoreAsync(cfg);
        }
        finally
        {
            _lifecycleLock.Release();
        }
        Changed?.Invoke();
    }

    public async Task StopAsync(string id)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            await StopCoreAsync(id);
        }
        finally
        {
            _lifecycleLock.Release();
        }
        Changed?.Invoke();
    }

    public async Task StopAllAsync()
    {
        List<string> ids;
        lock (_configLock) ids = _running.Keys.ToList();
        foreach (var id in ids)
        {
            try { await StopAsync(id); } catch { /* 忽略 */ }
        }
    }

    private sealed class RunningProxy
    {
        public required LocalProxyConfig Config;
        public required CancellationTokenSource Cts;
        public TcpListener? Listener;
        public Task? LoopTask;
    }

    private async Task StartCoreAsync(LocalProxyConfig cfg)
    {
        var ip = IPAddress.Parse(cfg.ListenAddress);
        var listener = new TcpListener(ip, cfg.ListenPort);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            throw new PortOccupiedException(cfg.ListenPort);
        }

        var cts = new CancellationTokenSource();
        var running = new RunningProxy { Config = cfg, Cts = cts, Listener = listener };
        running.LoopTask = cfg.Protocol == LocalProxyProtocol.Socks5
            ? Task.Run(() => Socks5AcceptLoopAsync(cfg, listener, cts.Token))
            : Task.Run(() => HttpAcceptLoopAsync(cfg, listener, cts.Token));

        lock (_configLock)
        {
            _running[cfg.Id] = running;
        }
        AddLog(cfg, $"开始监听 {cfg.ListenAddress}:{cfg.ListenPort}（{cfg.Protocol}）");
    }

    private async Task StopCoreAsync(string id)
    {
        RunningProxy? running;
        lock (_configLock)
        {
            if (!_running.TryGetValue(id, out running)) return;
            _running.Remove(id);
        }
        AddLog(running.Config, "正在停止代理...");
        try { running.Cts.Cancel(); } catch { /* 忽略 */ }
        try { running.Listener?.Stop(); } catch { /* 忽略 */ }
        try
        {
            if (running.LoopTask != null)
                await Task.WhenAny(running.LoopTask, Task.Delay(1200));
        }
        catch { /* 忽略 */ }
        running.Cts.Dispose();
    }

    #endregion

    #region HTTP 代理服务器

    private async Task HttpAcceptLoopAsync(LocalProxyConfig cfg, TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (token.IsCancellationRequested) { break; }
            catch { continue; }
            _ = Task.Run(() => HandleHttpClientAsync(cfg, client, token), CancellationToken.None);
        }
    }

    private sealed class HttpRequestHead
    {
        public string Method { get; set; } = "";
        public string Target { get; set; } = "";
        public string Version { get; set; } = "HTTP/1.1";
        public List<(string Name, string Value)> Headers { get; } = new();

        public string? GetHeader(string name)
        {
            foreach (var (n, v) in Headers)
                if (n.Equals(name, StringComparison.OrdinalIgnoreCase)) return v;
            return null;
        }

        public void RemoveHeader(string name) =>
            Headers.RemoveAll(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        public void SetHeader(string name, string value)
        {
            RemoveHeader(name);
            Headers.Add((name, value));
        }

        public string Build(string method, string target)
        {
            var sb = new StringBuilder();
            sb.Append(method).Append(' ').Append(target).Append(' ').Append(Version).Append("\r\n");
            foreach (var (name, value) in Headers)
                sb.Append(name).Append(": ").Append(value).Append("\r\n");
            sb.Append("\r\n");
            return sb.ToString();
        }
    }

    private async Task HandleHttpClientAsync(LocalProxyConfig cfg, TcpClient client, CancellationToken token)
    {
        using (client)
        {
            var remote = "";
            try { remote = client.Client.RemoteEndPoint?.ToString() ?? ""; } catch { /* 忽略 */ }
            AddLog(cfg, $"HTTP 收到连接 {remote}");
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var (headText, leftover) = await ReadHeaderAsync(stream, token);
                if (headText == null) return;
                var req = ParseHttpRequest(headText);
                if (req == null)
                {
                    AddLog(cfg, "无效的 HTTP 请求");
                    await SendHttpResponseAsync(stream, 400, "Bad Request", null, token);
                    return;
                }
                AddLog(cfg, $"请求：{req.Method} {req.Target}");

                if (cfg.RequireAuth && !CheckHttpBasicAuth(req, cfg))
                {
                    AddLog(cfg, "认证失败，返回 407");
                    await SendHttpResponseAsync(stream, 407, "Proxy Authentication Required",
                        "Proxy-Authenticate: Basic realm=\"DaenEnv Proxy\"\r\n", token);
                    return;
                }
                if (cfg.RequireAuth) AddLog(cfg, $"认证成功：{cfg.Username}");

                if (req.Method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                    await HandleHttpConnectAsync(cfg, req, stream, leftover, token);
                else
                    await HandleHttpForwardAsync(cfg, req, stream, leftover, token);
            }
            catch (OperationCanceledException) { /* 停止或取消 */ }
            catch (IOException ex) { AddLog(cfg, $"连接断开：{ex.Message}"); }
            catch (SocketException ex) { AddLog(cfg, $"连接异常：{ex.Message}"); }
            catch (Exception ex) { AddLog(cfg, $"处理失败：{ex.Message}"); }
        }
    }

    private static HttpRequestHead? ParseHttpRequest(string headText)
    {
        var lines = headText.Replace("\r\n", "\n").Split('\n');
        if (lines.Length == 0) return null;
        var first = lines[0].Trim();
        var parts = first.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        var req = new HttpRequestHead
        {
            Method = parts[0],
            Target = parts[1],
            Version = parts.Length > 2 ? parts[2] : "HTTP/1.1"
        };
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0) continue;
            var idx = line.IndexOf(':');
            if (idx <= 0) continue;
            req.Headers.Add((line[..idx].Trim(), line[(idx + 1)..].Trim()));
        }
        return req;
    }

    private static bool CheckHttpBasicAuth(HttpRequestHead req, LocalProxyConfig cfg)
    {
        var auth = req.GetHeader("Proxy-Authorization");
        if (string.IsNullOrWhiteSpace(auth)) return false;
        if (!auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(auth[6..].Trim()));
            return decoded.Equals($"{cfg.Username}:{cfg.Password}", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseHostPort(string text, int defaultPort, out string host, out int port)
    {
        host = "";
        port = defaultPort;
        text = (text ?? "").Trim();
        if (text.Length == 0) return false;
        if (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close <= 1) return false;
            host = text[1..close];
            var rest = text[(close + 1)..];
            if (rest.StartsWith(':') && rest.Length > 1)
            {
                if (!int.TryParse(rest[1..], out port) || port < 1 || port > 65535) return false;
            }
            return host.Length > 0;
        }
        var colon = text.LastIndexOf(':');
        if (colon > 0 && text.IndexOf(':') == colon &&
            int.TryParse(text[(colon + 1)..], out var parsedPort))
        {
            if (parsedPort < 1 || parsedPort > 65535) return false;
            host = text[..colon];
            port = parsedPort;
            return host.Length > 0;
        }
        host = text;
        return host.Length > 0;
    }

    private async Task HandleHttpConnectAsync(
        LocalProxyConfig cfg, HttpRequestHead req, Stream clientStream, byte[] leftover, CancellationToken token)
    {
        if (!TryParseHostPort(req.Target, 443, out var host, out var port))
        {
            await SendHttpResponseAsync(clientStream, 400, "Bad Request", null, token);
            return;
        }

        TcpClient? outgoing = null;
        AddLog(cfg, cfg.UpstreamEnabled
            ? $"CONNECT {host}:{port} → 经上级 {cfg.UpstreamProtocol} {cfg.UpstreamHost}:{cfg.UpstreamPort}"
            : $"CONNECT {host}:{port} → 直连");
        try
        {
            outgoing = cfg.UpstreamEnabled
                ? await ConnectViaUpstreamAsync(cfg, host, port, token)
                : await ConnectTcpAsync(host, port, token);
            var outStream = outgoing.GetStream();
            await clientStream.WriteAsync(
                Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), token);
            AddLog(cfg, $"CONNECT {host}:{port} 隧道已建立");
            if (leftover.Length > 0)
                await outStream.WriteAsync(leftover, token);
            await RelayAsync(clientStream, outStream, token);
            AddLog(cfg, $"CONNECT {host}:{port} 隧道已关闭");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AddLog(cfg, $"CONNECT {host}:{port} 失败：{ex.Message}");
            if (outgoing == null)
            {
                try { await SendHttpResponseAsync(clientStream, 502, "Bad Gateway", null, token); }
                catch { /* 忽略 */ }
            }
        }
        finally
        {
            try { outgoing?.Dispose(); } catch { /* 忽略 */ }
        }
    }

    private async Task HandleHttpForwardAsync(
        LocalProxyConfig cfg, HttpRequestHead req, Stream clientStream, byte[] leftover, CancellationToken token)
    {
        string host;
        int port;
        string originTarget;
        string absoluteTarget;
        Uri? uri = null;

        if (Uri.TryCreate(req.Target, UriKind.Absolute, out var parsed) &&
            (parsed.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            uri = parsed;
            host = parsed.Host;
            port = parsed.IsDefaultPort ? (parsed.Scheme == "https" ? 443 : 80) : parsed.Port;
            originTarget = string.IsNullOrEmpty(parsed.PathAndQuery) ? "/" : parsed.PathAndQuery;
            absoluteTarget = req.Target;
        }
        else
        {
            var hostHeader = req.GetHeader("Host") ?? "";
            if (!TryParseHostPort(hostHeader, 80, out host, out port))
            {
                await SendHttpResponseAsync(clientStream, 400, "Bad Request", null, token);
                return;
            }
            originTarget = req.Target.StartsWith('/') ? req.Target : "/" + req.Target;
            absoluteTarget = $"http://{hostHeader}{originTarget}";
        }

        var viaHttpUpstream = cfg.UpstreamEnabled && cfg.UpstreamProtocol == LocalProxyProtocol.Http;
        if (string.IsNullOrWhiteSpace(req.GetHeader("Host")))
        {
            var hostDisplay = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
            var defaultPort = uri?.Scheme == "https" ? 443 : 80;
            req.SetHeader("Host", port == defaultPort ? hostDisplay : $"{hostDisplay}:{port}");
        }
        req.RemoveHeader("Proxy-Connection");
        req.RemoveHeader("Proxy-Authorization");
        req.RemoveHeader("Connection");
        req.SetHeader("Connection", "close");

        if (viaHttpUpstream && cfg.UpstreamUsername.Length > 0)
        {
            var authToken = Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{cfg.UpstreamUsername}:{cfg.UpstreamPassword}"));
            req.SetHeader("Proxy-Authorization", "Basic " + authToken);
        }

        var requestTarget = viaHttpUpstream ? absoluteTarget : originTarget;
        var headerBytes = Encoding.Latin1.GetBytes(req.Build(req.Method, requestTarget));

        TcpClient? outgoing = null;
        AddLog(cfg, viaHttpUpstream
            ? $"转发 {req.Method} {host}:{port} → 经上级 HTTP {cfg.UpstreamHost}:{cfg.UpstreamPort}"
            : cfg.UpstreamEnabled
                ? $"转发 {req.Method} {host}:{port} → 经上级 SOCKS5 {cfg.UpstreamHost}:{cfg.UpstreamPort}"
                : $"转发 {req.Method} {host}:{port} → 直连");
        try
        {
            if (viaHttpUpstream)
                outgoing = await ConnectTcpAsync(cfg.UpstreamHost, cfg.UpstreamPort, token);
            else if (cfg.UpstreamEnabled)
                outgoing = await ConnectViaUpstreamAsync(cfg, host, port, token);
            else
                outgoing = await ConnectTcpAsync(host, port, token);

            var outStream = outgoing.GetStream();
            await outStream.WriteAsync(headerBytes, token);
            if (leftover.Length > 0)
                await outStream.WriteAsync(leftover, token);
            AddLog(cfg, $"连接已建立：{host}:{port}");

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            var clientToServer = CopyStreamAsync(clientStream, outStream, linked.Token);
            var serverToClient = CopyStreamAsync(outStream, clientStream, linked.Token);
            await serverToClient;
            linked.Cancel();
            try { await clientToServer; } catch { /* 忽略 */ }
            AddLog(cfg, $"转发完成：{req.Method} {host}:{port}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AddLog(cfg, $"转发 {host}:{port} 失败：{ex.Message}");
            if (outgoing == null)
            {
                try { await SendHttpResponseAsync(clientStream, 502, "Bad Gateway", null, token); }
                catch { /* 忽略 */ }
            }
        }
        finally
        {
            try { outgoing?.Dispose(); } catch { /* 忽略 */ }
        }
    }

    private static async Task SendHttpResponseAsync(
        Stream stream, int code, string reason, string? extraHeaders, CancellationToken token)
    {
        var body = Encoding.UTF8.GetBytes($"{code} {reason}");
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(code).Append(' ').Append(reason).Append("\r\n");
        if (!string.IsNullOrEmpty(extraHeaders)) sb.Append(extraHeaders);
        sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
        sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        sb.Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), token);
        await stream.WriteAsync(body, token);
    }

    #endregion

    #region SOCKS5 代理服务器

    private async Task Socks5AcceptLoopAsync(LocalProxyConfig cfg, TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (token.IsCancellationRequested) { break; }
            catch { continue; }
            _ = Task.Run(() => HandleSocks5ClientAsync(cfg, client, token), CancellationToken.None);
        }
    }

    private async Task HandleSocks5ClientAsync(LocalProxyConfig cfg, TcpClient client, CancellationToken token)
    {
        using (client)
        {
            var remote = "";
            try { remote = client.Client.RemoteEndPoint?.ToString() ?? ""; } catch { /* 忽略 */ }
            AddLog(cfg, $"SOCKS5 收到连接 {remote}");
            try
            {
                client.NoDelay = true;
                await HandleSocks5SessionAsync(cfg, client.GetStream(), token);
            }
            catch (OperationCanceledException) { /* 停止或取消 */ }
            catch (EndOfStreamException) { /* 客户端断开 */ }
            catch (IOException ex) { AddLog(cfg, $"SOCKS5 断开：{ex.Message}"); }
            catch (SocketException ex) { AddLog(cfg, $"SOCKS5 异常：{ex.Message}"); }
            catch (Exception ex) { AddLog(cfg, $"SOCKS5 失败：{ex.Message}"); }
        }
    }

    private async Task HandleSocks5SessionAsync(LocalProxyConfig cfg, Stream stream, CancellationToken token)
    {
        var greeting = await ReadExactAsync(stream, 2, token);
        if (greeting[0] != 5) return;
        var methods = await ReadExactAsync(stream, greeting[1], token);

        if (cfg.RequireAuth)
        {
            if (!methods.Contains((byte)0x02))
            {
                await stream.WriteAsync(new byte[] { 5, 0xFF }, token);
                return;
            }
            await stream.WriteAsync(new byte[] { 5, 0x02 }, token);

            var authHead = await ReadExactAsync(stream, 2, token);
            if (authHead[0] != 1) return;
            var userBytes = await ReadExactAsync(stream, authHead[1], token);
            var passLen = (await ReadExactAsync(stream, 1, token))[0];
            var passBytes = await ReadExactAsync(stream, passLen, token);
            var user = Encoding.UTF8.GetString(userBytes);
            var pass = Encoding.UTF8.GetString(passBytes);
            if (user.Equals(cfg.Username, StringComparison.Ordinal) &&
                pass.Equals(cfg.Password, StringComparison.Ordinal))
            {
                AddLog(cfg, $"SOCKS5 认证成功：{user}");
                await stream.WriteAsync(new byte[] { 1, 0 }, token);
            }
            else
            {
                AddLog(cfg, "SOCKS5 认证失败");
                await stream.WriteAsync(new byte[] { 1, 1 }, token);
                return;
            }
        }
        else
        {
            if (!methods.Contains((byte)0x00))
            {
                await stream.WriteAsync(new byte[] { 5, 0xFF }, token);
                return;
            }
            await stream.WriteAsync(new byte[] { 5, 0x00 }, token);
        }

        var head = await ReadExactAsync(stream, 4, token);
        if (head[0] != 5) return;
        if (head[1] != 1)
        {
            await SendSocks5ReplyAsync(stream, 7, token);
            return;
        }

        string targetHost;
        switch (head[3])
        {
            case 1:
            {
                var addr = await ReadExactAsync(stream, 4, token);
                targetHost = new IPAddress(addr).ToString();
                break;
            }
            case 3:
            {
                var len = (await ReadExactAsync(stream, 1, token))[0];
                var nameBytes = await ReadExactAsync(stream, len, token);
                targetHost = Encoding.UTF8.GetString(nameBytes);
                break;
            }
            case 4:
            {
                var addr = await ReadExactAsync(stream, 16, token);
                targetHost = new IPAddress(addr).ToString();
                break;
            }
            default:
                await SendSocks5ReplyAsync(stream, 8, token);
                return;
        }
        var portBytes = await ReadExactAsync(stream, 2, token);
        var targetPort = (portBytes[0] << 8) | portBytes[1];
        if (targetHost.Length == 0 || targetPort <= 0)
        {
            await SendSocks5ReplyAsync(stream, 1, token);
            return;
        }

        TcpClient? outgoing = null;
        var replied = false;
        AddLog(cfg, cfg.UpstreamEnabled
            ? $"SOCKS5 CONNECT {targetHost}:{targetPort} → 经上级 {cfg.UpstreamProtocol} {cfg.UpstreamHost}:{cfg.UpstreamPort}"
            : $"SOCKS5 CONNECT {targetHost}:{targetPort} → 直连");
        try
        {
            outgoing = cfg.UpstreamEnabled
                ? await ConnectViaUpstreamAsync(cfg, targetHost, targetPort, token)
                : await ConnectTcpAsync(targetHost, targetPort, token);

            await SendSocks5ReplyAsync(stream, 0, token);
            replied = true;
            AddLog(cfg, $"SOCKS5 CONNECT {targetHost}:{targetPort} 已建立");
            await RelayAsync(stream, outgoing.GetStream(), token);
            AddLog(cfg, $"SOCKS5 CONNECT {targetHost}:{targetPort} 已关闭");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SocketException ex)
        {
            AddLog(cfg, $"SOCKS5 CONNECT {targetHost}:{targetPort} 失败：{ex.Message}");
            if (!replied) await TrySendSocks5FailureAsync(stream, 5, token);
        }
        catch (Exception ex)
        {
            AddLog(cfg, $"SOCKS5 CONNECT {targetHost}:{targetPort} 失败：{ex.Message}");
            if (!replied) await TrySendSocks5FailureAsync(stream, 1, token);
        }
        finally
        {
            try { outgoing?.Dispose(); } catch { /* 忽略 */ }
        }
    }

    private static async Task SendSocks5ReplyAsync(Stream stream, byte rep, CancellationToken token)
    {
        var reply = new byte[] { 5, rep, 0, 1, 0, 0, 0, 0, 0, 0 };
        await stream.WriteAsync(reply, token);
    }

    private static async Task TrySendSocks5FailureAsync(Stream stream, byte rep, CancellationToken token)
    {
        try { await SendSocks5ReplyAsync(stream, rep, token); } catch { /* 忽略 */ }
    }

    #endregion

    #region 上级代理连接（HTTP CONNECT / SOCKS5）

    private static async Task<TcpClient> ConnectTcpAsync(string host, int port, CancellationToken token)
    {
        var tcp = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(ConnectTimeoutMs);
        try
        {
            await tcp.ConnectAsync(host, port, timeoutCts.Token);
            return tcp;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>连接到上级代理并建立到目标的隧道（返回的 TcpClient 流已连到目标）</summary>
    private static async Task<TcpClient> ConnectViaUpstreamAsync(
        LocalProxyConfig cfg, string targetHost, int targetPort, CancellationToken token)
    {
        var tcp = await ConnectTcpAsync(cfg.UpstreamHost, cfg.UpstreamPort, token);
        try
        {
            var stream = tcp.GetStream();
            if (cfg.UpstreamProtocol == LocalProxyProtocol.Socks5)
            {
                await Socks5ClientNegotiateAsync(stream, cfg.UpstreamUsername, cfg.UpstreamPassword, token);
                await Socks5ClientConnectTargetAsync(stream, targetHost, targetPort, token);
            }
            else
            {
                await HttpUpstreamConnectAsync(
                    stream, targetHost, targetPort, cfg.UpstreamUsername, cfg.UpstreamPassword, token);
            }
            return tcp;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    private static async Task HttpUpstreamConnectAsync(
        Stream stream, string targetHost, int targetPort,
        string username, string password, CancellationToken token)
    {
        var hostDisplay = targetHost.Contains(':') && !targetHost.StartsWith('[')
            ? $"[{targetHost}]"
            : targetHost;
        var authority = $"{hostDisplay}:{targetPort}";
        var sb = new StringBuilder();
        sb.Append("CONNECT ").Append(authority).Append(" HTTP/1.1\r\n");
        sb.Append("Host: ").Append(authority).Append("\r\n");
        if (!string.IsNullOrEmpty(username))
        {
            var token64 = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
            sb.Append("Proxy-Authorization: Basic ").Append(token64).Append("\r\n");
        }
        sb.Append("Proxy-Connection: Keep-Alive\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), token);

        var (header, _) = await ReadHeaderAsync(stream, token);
        if (header == null) throw new IOException("Upstream HTTP proxy closed the connection.");
        var firstLine = header.Split('\n')[0].Trim();
        var parts = firstLine.Split(' ', 3);
        if (parts.Length < 2 || !int.TryParse(parts[1], out var status) || status < 200 || status >= 300)
            throw new IOException("Upstream HTTP CONNECT failed: " + firstLine);
    }

    private static async Task Socks5ClientNegotiateAsync(
        Stream stream, string? username, string? password, CancellationToken token)
    {
        var hasCredentials = !string.IsNullOrEmpty(username);
        var methods = hasCredentials ? new byte[] { 5, 2, 0, 2 } : new byte[] { 5, 1, 0 };
        await stream.WriteAsync(methods, token);
        var reply = await ReadExactAsync(stream, 2, token);
        if (reply[0] != 5 || reply[1] == 0xFF)
            throw new IOException("SOCKS5 upstream authentication negotiation failed.");
        if (reply[1] == 0x02)
        {
            if (!hasCredentials) throw new IOException("SOCKS5 upstream requires username/password.");
            var userBytes = Encoding.UTF8.GetBytes(username!);
            var passBytes = Encoding.UTF8.GetBytes(password ?? "");
            if (userBytes.Length > 255 || passBytes.Length > 255)
                throw new IOException("SOCKS5 credentials are too long.");
            var packet = new List<byte> { 1, (byte)userBytes.Length };
            packet.AddRange(userBytes);
            packet.Add((byte)passBytes.Length);
            packet.AddRange(passBytes);
            await stream.WriteAsync(packet.ToArray(), token);
            var auth = await ReadExactAsync(stream, 2, token);
            if (auth[1] != 0) throw new IOException("SOCKS5 upstream authentication failed.");
        }
        else if (reply[1] != 0x00)
        {
            throw new IOException("SOCKS5 upstream selected an unsupported auth method.");
        }
    }

    private static async Task Socks5ClientConnectTargetAsync(
        Stream stream, string targetHost, int targetPort, CancellationToken token)
    {
        var packet = new List<byte> { 5, 1, 0 };
        if (IPAddress.TryParse(targetHost, out var ip))
        {
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                packet.Add(1);
                packet.AddRange(ip.GetAddressBytes());
            }
            else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                packet.Add(4);
                packet.AddRange(ip.GetAddressBytes());
            }
            else
            {
                AddDomainAddress(packet, targetHost);
            }
        }
        else
        {
            AddDomainAddress(packet, targetHost);
        }
        packet.Add((byte)((targetPort >> 8) & 0xFF));
        packet.Add((byte)(targetPort & 0xFF));
        await stream.WriteAsync(packet.ToArray(), token);

        var head = await ReadExactAsync(stream, 4, token);
        if (head[0] != 5 || head[1] != 0)
            throw new IOException($"SOCKS5 upstream connect failed (code {head[1]}).");
        switch (head[3])
        {
            case 1:
                await ReadExactAsync(stream, 4, token);
                break;
            case 3:
                var len = (await ReadExactAsync(stream, 1, token))[0];
                if (len > 0) await ReadExactAsync(stream, len, token);
                break;
            case 4:
                await ReadExactAsync(stream, 16, token);
                break;
            default:
                throw new IOException("SOCKS5 upstream returned an invalid address type.");
        }
        await ReadExactAsync(stream, 2, token);
    }

    private static void AddDomainAddress(List<byte> packet, string domain)
    {
        var bytes = Encoding.UTF8.GetBytes(domain);
        if (bytes.Length > 255) throw new IOException("Domain name is too long for SOCKS5.");
        packet.Add(3);
        packet.Add((byte)bytes.Length);
        packet.AddRange(bytes);
    }

    #endregion

    #region 流工具

    private static async Task<(string? Header, byte[] Leftover)> ReadHeaderAsync(Stream stream, CancellationToken token)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
            if (read <= 0) return (null, Array.Empty<byte>());
            ms.Write(buffer, 0, read);
            var data = ms.ToArray();
            var end = FindHeaderEnd(data);
            if (end >= 0)
            {
                var header = Encoding.Latin1.GetString(data, 0, end);
                var leftover = end + 4 < data.Length ? data[(end + 4)..] : Array.Empty<byte>();
                return (header, leftover);
            }
            if (ms.Length > MaxHeaderBytes) return (null, Array.Empty<byte>());
        }
    }

    private static int FindHeaderEnd(byte[] data)
    {
        for (var i = 0; i + 3 < data.Length; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int count, CancellationToken token)
    {
        if (count <= 0) return Array.Empty<byte>();
        var buffer = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), token);
            if (read <= 0) throw new EndOfStreamException();
            offset += read;
        }
        return buffer;
    }

    private static async Task RelayAsync(Stream a, Stream b, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        var t1 = CopyStreamAsync(a, b, linked.Token);
        var t2 = CopyStreamAsync(b, a, linked.Token);
        await Task.WhenAny(t1, t2);
        linked.Cancel();
        try { await Task.WhenAll(t1, t2); } catch { /* 忽略 */ }
    }

    private static async Task CopyStreamAsync(Stream source, Stream dest, CancellationToken token)
    {
        var buffer = new byte[65536];
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
                if (read <= 0) break;
                await dest.WriteAsync(buffer.AsMemory(0, read), token);
            }
        }
        catch (OperationCanceledException) { /* 取消 */ }
        catch (IOException) { /* 连接断开 */ }
        catch (ObjectDisposedException) { /* 已关闭 */ }
        try { dest.Close(); } catch { /* 忽略 */ }
    }

    #endregion

    #region 日志（仅在日志窗口打开期间记录）

    /// <summary>开启日志（打开日志窗口时调用），同时清空旧日志</summary>
    public void EnableLogging(string id)
    {
        lock (_logLock)
        {
            _loggingEnabled.Add(id);
            _logs[id] = new Queue<string>();
        }
        LogsChanged?.Invoke();
    }

    /// <summary>关闭日志（日志窗口关闭时调用），之后不再记录任何日志</summary>
    public void DisableLogging(string id)
    {
        lock (_logLock)
        {
            _loggingEnabled.Remove(id);
            _logs.Remove(id);
        }
        LogsChanged?.Invoke();
    }

    public bool IsLoggingEnabled(string id)
    {
        lock (_logLock) return _loggingEnabled.Contains(id);
    }

    public string GetLogsText(string id)
    {
        lock (_logLock)
        {
            if (!_logs.TryGetValue(id, out var queue)) return "";
            var text = string.Join("\r\n", queue);
            if (text.Length > MaxLogChars) text = text[^MaxLogChars..];
            return text;
        }
    }

    public void ClearLogs(string id)
    {
        lock (_logLock)
        {
            if (_logs.TryGetValue(id, out var queue)) queue.Clear();
        }
        LogsChanged?.Invoke();
    }

    private void AddLog(LocalProxyConfig cfg, string message)
    {
        if (string.IsNullOrEmpty(cfg.Id)) return;
        lock (_logLock)
        {
            if (!_loggingEnabled.Contains(cfg.Id)) return;
            if (!_logs.TryGetValue(cfg.Id, out var queue))
            {
                queue = new Queue<string>();
                _logs[cfg.Id] = queue;
            }
            queue.Enqueue($"[{DateTime.Now:HH:mm:ss.fff}] {message}");
            while (queue.Count > MaxLogLines) queue.Dequeue();
        }
        LogsChanged?.Invoke();
    }

    #endregion
}
