using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// 端口转发服务（进程内 TCP / UDP 转发）：
/// - 规则持久化到 data/config/portforward.json；
/// - 每条规则支持独立启动/停止，监听地址支持 127 / 局域网 IP / 0.0.0.0；
/// - 勾选“显示日志”的规则在内存中保留最近日志（不落盘，退出即清空）。
/// </summary>
public sealed class PortForwardService
{
    public static PortForwardService Instance { get; } = new();

    private readonly object _configLock = new();
    private readonly object _logLock = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Dictionary<string, RunningForward> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loggingEnabled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Queue<string>> _logs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PortForwardRule> _runningSnapshots = new(StringComparer.OrdinalIgnoreCase);
    private PortForwardStore? _store;

    /// <summary>规则/运行状态变化</summary>
    public event Action? Changed;

    /// <summary>日志变化（后台线程触发）</summary>
    public event Action? LogsChanged;

    private PortForwardService()
    {
    }

    private string StorePath => Path.Combine(DataPathService.ConfigDir, "portforward.json");

    #region 配置读写

    private PortForwardStore EnsureStoreLocked()
    {
        if (_store != null) return _store;
        try
        {
            if (File.Exists(StorePath))
            {
                _store = new JsonStore<PortForwardStore>(StorePath).Load() ?? new PortForwardStore();
                _store.Rules ??= new List<PortForwardRule>();
            }
            else _store = new PortForwardStore();
        }
        catch
        {
            _store = new PortForwardStore();
        }
        return _store;
    }

    private void SaveStoreLocked()
    {
        Directory.CreateDirectory(DataPathService.ConfigDir);
        new JsonStore<PortForwardStore>(StorePath).Save(EnsureStoreLocked());
    }

    public List<PortForwardRule> GetRules()
    {
        lock (_configLock)
        {
            return EnsureStoreLocked().Rules.Select(r => r.Clone()).ToList();
        }
    }

    public PortForwardRule? GetRule(string id)
    {
        lock (_configLock)
        {
            return EnsureStoreLocked().Rules
                .FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Clone();
        }
    }

    private static bool TryNormalizeIpv4(string? raw, out string normalized)
    {
        normalized = "";
        if (!IPAddress.TryParse((raw ?? "").Trim(), out var ip) ||
            ip.AddressFamily != AddressFamily.InterNetwork)
            return false;
        normalized = ip.ToString();
        return true;
    }

    private static bool IsValidTargetHost(string target)
    {
        if (target.Length == 0) return false;
        if (IPAddress.TryParse(target, out _)) return true;
        if (target.Any(c => char.IsWhiteSpace(c) || c == '/' || c == '\\' || c == ';' || c == ':'))
            return false;
        return Uri.CheckHostName(target) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;
    }

    private static PortForwardRule NormalizeAndValidate(PortForwardRule rule)
    {
        var result = rule.Clone();
        result.Name = result.Name?.Trim() ?? "";
        if (!TryNormalizeIpv4(result.ListenAddress, out var listenIp))
            throw new InvalidOperationException("PortForward.Validate.ListenAddress");
        result.ListenAddress = listenIp;
        if (result.ListenPort < PortForwardDefaults.MinPort || result.ListenPort > PortForwardDefaults.MaxPort)
            throw new InvalidOperationException("PortForward.Validate.ListenPort");
        if (!Enum.IsDefined(result.Protocol))
            throw new InvalidOperationException("PortForward.Validate.Protocol");
        result.TargetAddress = result.TargetAddress?.Trim() ?? "";
        if (!IsValidTargetHost(result.TargetAddress))
            throw new InvalidOperationException("PortForward.Validate.TargetAddress");
        if (result.TargetPort < PortForwardDefaults.MinPort || result.TargetPort > PortForwardDefaults.MaxPort)
            throw new InvalidOperationException("PortForward.Validate.TargetPort");
        if (string.IsNullOrWhiteSpace(result.Id) ||
            result.Id.Any(c => !char.IsLetterOrDigit(c) && c != '_' && c != '-'))
            result.Id = Guid.NewGuid().ToString("N");
        return result;
    }

    public PortForwardRule AddRule(PortForwardRule rule)
    {
        var normalized = NormalizeAndValidate(rule);
        lock (_configLock)
        {
            var store = EnsureStoreLocked();
            if (store.Rules.Any(r => r.Id.Equals(normalized.Id, StringComparison.OrdinalIgnoreCase)))
                normalized.Id = Guid.NewGuid().ToString("N");
            store.Rules.Add(normalized);
            SaveStoreLocked();
            return normalized.Clone();
        }
    }

    #endregion

    #region 启动 / 停止

    public bool IsRunning(string id)
    {
        lock (_configLock)
        {
            return _running.ContainsKey(id);
        }
    }

    /// <summary>是否存在正在运行的端口转发规则（供退出时判断是否需要提示退出进度）</summary>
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

    public async Task UpdateRuleAsync(PortForwardRule rule)
    {
        var normalized = NormalizeAndValidate(rule);
        bool wasRunning;
        await _lifecycleLock.WaitAsync();
        try
        {
            lock (_configLock)
            {
                var store = EnsureStoreLocked();
                var index = store.Rules.FindIndex(r => r.Id.Equals(normalized.Id, StringComparison.OrdinalIgnoreCase));
                if (index < 0) throw new InvalidOperationException("PortForward.Rule.NotFound");
                wasRunning = _running.ContainsKey(normalized.Id);
            }
            if (wasRunning) await StopCoreAsync(normalized.Id);
            lock (_configLock)
            {
                var store = EnsureStoreLocked();
                var index = store.Rules.FindIndex(r => r.Id.Equals(normalized.Id, StringComparison.OrdinalIgnoreCase));
                if (index < 0) throw new InvalidOperationException("PortForward.Rule.NotFound");
                store.Rules[index] = normalized;
                SaveStoreLocked();
            }
            if (wasRunning) await StartCoreAsync(normalized);
        }
        finally
        {
            _lifecycleLock.Release();
        }
        Changed?.Invoke();
    }

    public async Task DeleteRuleAsync(string id)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            await StopCoreAsync(id);
            lock (_configLock)
            {
                var store = EnsureStoreLocked();
                store.Rules.RemoveAll(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                SaveStoreLocked();
                lock (_logLock) _logs.Remove(id);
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
        PortForwardRule? rule;
        lock (_configLock)
        {
            if (_running.ContainsKey(id)) return;
            rule = EnsureStoreLocked().Rules
                .FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Clone();
        }
        if (rule == null) throw new InvalidOperationException("PortForward.Rule.NotFound");
        rule = NormalizeAndValidate(rule);

        await _lifecycleLock.WaitAsync();
        try
        {
            lock (_configLock)
            {
                if (_running.ContainsKey(id)) return;
            }
            await StartCoreAsync(rule);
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

    private async Task StartCoreAsync(PortForwardRule rule)
    {
        var cts = new CancellationTokenSource();
        var running = new RunningForward { Rule = rule, Cts = cts };

        if (rule.Protocol == PortForwardProtocol.Tcp)
        {
            var ip = IPAddress.Parse(rule.ListenAddress);
            var listener = new TcpListener(ip, rule.ListenPort);
            try
            {
                listener.Start();
            }
            catch (SocketException)
            {
                cts.Dispose();
                throw new PortOccupiedException(rule.ListenPort);
            }
            running.TcpListener = listener;
            running.LoopTask = Task.Run(() => TcpAcceptLoopAsync(rule, listener, cts.Token));
        }
        else
        {
            var ip = IPAddress.Parse(rule.ListenAddress);
            UdpClient udp;
            try
            {
                udp = new UdpClient(new IPEndPoint(ip, rule.ListenPort));
            }
            catch (SocketException)
            {
                cts.Dispose();
                throw new PortOccupiedException(rule.ListenPort);
            }
            running.UdpListener = udp;
            running.LoopTask = Task.Run(() => UdpReceiveLoopAsync(rule, udp, running, cts.Token));
        }

        lock (_configLock)
        {
            _running[rule.Id] = running;
            _runningSnapshots[rule.Id] = rule.Clone();
        }
        AddLog(rule.Id, $"开始监听 {rule.Protocol.ToString().ToUpperInvariant()} {rule.ListenAddress}:{rule.ListenPort} → {rule.TargetAddress}:{rule.TargetPort}");
    }

    private async Task StopCoreAsync(string id)
    {
        RunningForward? running;
        lock (_configLock)
        {
            if (!_running.TryGetValue(id, out running)) return;
            _running.Remove(id);
            _runningSnapshots.Remove(id);
        }

        AddLog(id, "正在停止...");
        try { running.Cts.Cancel(); } catch { /* 忽略 */ }
        try { running.TcpListener?.Stop(); } catch { /* 忽略 */ }
        try { running.UdpListener?.Dispose(); } catch { /* 忽略 */ }

        if (running.Protocol == PortForwardProtocol.Udp)
        {
            foreach (var session in running.UdpSessions.Values)
            {
                try { session.Cancel(); } catch { /* 忽略 */ }
            }
            running.UdpSessions.Clear();
        }

        try
        {
            if (running.LoopTask != null)
                await Task.WhenAny(running.LoopTask, Task.Delay(1500));
        }
        catch { /* 忽略 */ }
        running.Cts.Dispose();
        AddLog(id, "已停止");
    }

    private sealed class RunningForward
    {
        public required PortForwardRule Rule;
        public required CancellationTokenSource Cts;
        public TcpListener? TcpListener;
        public UdpClient? UdpListener;
        public Task? LoopTask;
        public ConcurrentDictionary<IPEndPoint, UdpSession> UdpSessions { get; } = new();
        public PortForwardProtocol Protocol => Rule.Protocol;
    }

    private sealed class UdpSession : IDisposable
    {
        public required IPEndPoint ClientEndPoint;
        public required UdpClient Upstream;
        public required CancellationTokenSource Cts;
        public long LastActivityTicks;

        public void Cancel() => Cts.Cancel();

        public void Dispose()
        {
            try { Cts.Cancel(); } catch { /* 忽略 */ }
            try { Upstream.Dispose(); } catch { /* 忽略 */ }
            try { Cts.Dispose(); } catch { /* 忽略 */ }
        }
    }

    #endregion

    #region TCP 转发

    private async Task TcpAcceptLoopAsync(PortForwardRule rule, TcpListener listener, CancellationToken token)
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
            catch (Exception ex)
            {
                AddLog(rule.Id, $"接受连接失败：{ex.Message}");
                continue;
            }
            _ = Task.Run(() => HandleTcpClientAsync(rule, client, token), CancellationToken.None);
        }
    }

    private async Task HandleTcpClientAsync(PortForwardRule rule, TcpClient client, CancellationToken token)
    {
        var remote = "";
        try { remote = client.Client.RemoteEndPoint?.ToString() ?? ""; } catch { /* 忽略 */ }
        AddLog(rule.Id, $"TCP 连接 {remote} → {rule.TargetAddress}:{rule.TargetPort}");
        try
        {
            using var target = new TcpClient();
            await target.ConnectAsync(rule.TargetAddress, rule.TargetPort, token);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            var clientStream = client.GetStream();
            var targetStream = target.GetStream();
            var up = CopyAsync(clientStream, targetStream, linked.Token);
            var down = CopyAsync(targetStream, clientStream, linked.Token);
            var first = await Task.WhenAny(up, down);
            linked.Cancel();
            try { await Task.WhenAll(up, down); } catch { /* 连接关闭 */ }
            AddLog(rule.Id, $"TCP 连接关闭 {remote}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AddLog(rule.Id, $"TCP 转发失败 {remote}：{ex.Message}");
        }
        catch (OperationCanceledException)
        {
            // 停止服务时取消
        }
        finally
        {
            try { client.Close(); } catch { /* 忽略 */ }
        }
    }

    private static async Task CopyAsync(Stream source, Stream dest, CancellationToken token)
    {
        var buffer = new byte[81920];
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
            if (read <= 0) break;
            await dest.WriteAsync(buffer.AsMemory(0, read), token);
        }
        try { dest.Close(); } catch { /* 忽略 */ }
    }

    #endregion

    #region UDP 转发

    private async Task UdpReceiveLoopAsync(
        PortForwardRule rule, UdpClient listener, RunningForward running, CancellationToken token)
    {
        var cleanupTask = Task.Run(() => UdpCleanupLoopAsync(running, token), CancellationToken.None);
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await listener.ReceiveAsync(token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                AddLog(rule.Id, $"UDP 接收失败：{ex.Message}");
                continue;
            }

            var clientEp = received.RemoteEndPoint;
            try
            {
                if (!running.UdpSessions.TryGetValue(clientEp, out var session))
                {
                    var upstream = new UdpClient();
                    upstream.Connect(rule.TargetAddress, rule.TargetPort);
                    var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    session = new UdpSession
                    {
                        ClientEndPoint = clientEp,
                        Upstream = upstream,
                        Cts = sessionCts,
                        LastActivityTicks = Stopwatch.GetTimestamp()
                    };
                    running.UdpSessions[clientEp] = session;
                    AddLog(rule.Id, $"UDP 会话 {clientEp} → {rule.TargetAddress}:{rule.TargetPort}");
                    _ = Task.Run(() => UdpUpstreamReceiveLoopAsync(rule, listener, session, token), CancellationToken.None);
                }
                session.LastActivityTicks = Stopwatch.GetTimestamp();
                await session.Upstream.SendAsync(received.Buffer, received.Buffer.Length);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AddLog(rule.Id, $"UDP 转发失败 {clientEp}：{ex.Message}");
            }
        }

        try { await Task.WhenAny(cleanupTask, Task.Delay(500)); } catch { /* 忽略 */ }
    }

    private async Task UdpUpstreamReceiveLoopAsync(
        PortForwardRule rule, UdpClient listener, UdpSession session, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && !session.Cts.IsCancellationRequested)
            {
                var response = await session.Upstream.ReceiveAsync(session.Cts.Token);
                session.LastActivityTicks = Stopwatch.GetTimestamp();
                await listener.SendAsync(response.Buffer, response.Buffer.Length, session.ClientEndPoint);
            }
        }
        catch (OperationCanceledException) { /* 会话结束 */ }
        catch (ObjectDisposedException) { /* 会话结束 */ }
        catch (Exception ex)
        {
            AddLog(rule.Id, $"UDP 响应失败 {session.ClientEndPoint}：{ex.Message}");
        }
    }

    private static async Task UdpCleanupLoopAsync(RunningForward running, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), token);
                var now = Stopwatch.GetTimestamp();
                foreach (var pair in running.UdpSessions.ToList())
                {
                    var idle = Stopwatch.GetElapsedTime(pair.Value.LastActivityTicks, now);
                    if (idle < TimeSpan.FromMinutes(2)) continue;
                    if (running.UdpSessions.TryRemove(pair.Key, out var removed))
                    {
                        removed.Cancel();
                        removed.Dispose();
                    }
                }
            }
        }
        catch (OperationCanceledException) { /* 停止 */ }
    }

    #endregion

    #region 日志（仅在日志窗口打开期间记录）

    /// <summary>开启某条转发规则的日志（打开日志窗口时调用），同时清空旧日志</summary>
    public void EnableLogging(string ruleId)
    {
        lock (_logLock)
        {
            _loggingEnabled.Add(ruleId);
            _logs[ruleId] = new Queue<string>();
        }
        LogsChanged?.Invoke();
    }

    /// <summary>关闭日志（日志窗口关闭时调用），之后不再输出日志</summary>
    public void DisableLogging(string ruleId)
    {
        lock (_logLock)
        {
            _loggingEnabled.Remove(ruleId);
            _logs.Remove(ruleId);
        }
        LogsChanged?.Invoke();
    }

    public bool IsLoggingEnabled(string ruleId)
    {
        lock (_logLock) return _loggingEnabled.Contains(ruleId);
    }

    public string GetLogsText(string ruleId)
    {
        lock (_logLock)
        {
            if (!_logs.TryGetValue(ruleId, out var queue)) return "";
            var text = string.Join("\r\n", queue);
            if (text.Length > PortForwardDefaults.MaxLogChars)
                text = text[^PortForwardDefaults.MaxLogChars..];
            return text;
        }
    }

    public void ClearLogs(string ruleId)
    {
        lock (_logLock)
        {
            if (_logs.TryGetValue(ruleId, out var queue)) queue.Clear();
        }
        LogsChanged?.Invoke();
    }

    private void AddLog(string ruleId, string message)
    {
        string ruleName;
        lock (_configLock)
        {
            var snapshot = _runningSnapshots.TryGetValue(ruleId, out var running)
                ? running
                : EnsureStoreLocked().Rules
                    .FirstOrDefault(r => r.Id.Equals(ruleId, StringComparison.OrdinalIgnoreCase));
            ruleName = snapshot != null && !string.IsNullOrWhiteSpace(snapshot.Name)
                ? snapshot.Name
                : ruleId[..Math.Min(8, ruleId.Length)];
        }

        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        lock (_logLock)
        {
            if (!_loggingEnabled.Contains(ruleId)) return;
            if (!_logs.TryGetValue(ruleId, out var queue))
            {
                queue = new Queue<string>();
                _logs[ruleId] = queue;
            }
            queue.Enqueue(line);
            while (queue.Count > PortForwardDefaults.MaxLogLinesPerRule)
                queue.Dequeue();
        }
        LogsChanged?.Invoke();
    }

    #endregion
}
