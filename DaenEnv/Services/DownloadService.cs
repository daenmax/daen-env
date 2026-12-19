using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// 下载管理器服务：
/// - 所有任务先下载到 &lt;数据目录&gt;\temp；
/// - 支持 HTTP Range 断点续传、暂停/继续、全部暂停/继续、删除；
/// - 最大同时下载数读设置（默认 3），其余排队；
/// - 任务状态持久化到 &lt;数据目录&gt;\download\tasks.json；
/// - 下载前检查 temp 中是否已有同名且大小一致的文件，有则直接完成并通知调用方。
/// </summary>
public sealed class DownloadService
{
    public static DownloadService Instance { get; } = new();

    private const int BufferSize = 81920;
    private const int ProgressEventIntervalMs = 120;
    private const int PersistProgressIntervalMs = 1500;

    private readonly object _sync = new();
    private readonly List<DownloadTask> _tasks = new();
    private readonly Dictionary<string, CancellationTokenSource> _running = new();
    private readonly Dictionary<string, Func<DownloadTask, Task>> _callbacks = new();
    private readonly object _persistLock = new();
    private DateTime _lastProgressPersist = DateTime.MinValue;
    private bool _initialized;

    /// <summary>任务列表发生变化/进度更新时触发（可能在后台线程）</summary>
    public event Action? Changed;

    /// <summary>后台线程投递的下载完成后要执行的回调；由调用方注册</summary>
    private DownloadService()
    {
    }

    private string TasksFile => Path.Combine(DataPathService.DownloadDir, "tasks.json");

    /// <summary>初始化：加载持久化任务（App 启动时调用）</summary>
    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            Directory.CreateDirectory(DataPathService.TempDir);
            Directory.CreateDirectory(DataPathService.DownloadDir);

            var store = new JsonStore<List<DownloadTask>>(TasksFile);
            var loaded = store.Load();
            lock (_sync)
            {
                foreach (var task in loaded)
                {
                    if (task.Status == DownloadStatus.Removed) continue;
                    if (task.Status is DownloadStatus.Downloading or DownloadStatus.Queued)
                    {
                        // 上次退出时未完成：恢复为已暂停，保留已下载的部分
                        task.Status = DownloadStatus.Paused;
                    }
                    if (task.Status == DownloadStatus.Completed)
                    {
                        var path = GetTempFilePath(task);
                        if (!File.Exists(path))
                        {
                            task.Status = DownloadStatus.Failed;
                            task.ErrorMessage = LocalizationService.Tr("Download.Error.FileMissing");
                        }
                    }
                    _tasks.Add(task);
                }
            }
        }
        catch
        {
            // 加载失败使用空列表
        }
    }

    /// <summary>获取当前任务快照</summary>
    public List<DownloadTask> GetTasks()
    {
        lock (_sync)
        {
            return _tasks.ToList();
        }
    }

    /// <summary>获取正在活动（排队/下载中）的任务数量（主窗口角标用）</summary>
    public int ActiveCount
    {
        get
        {
            lock (_sync)
            {
                return _tasks.Count(t => t.Status is DownloadStatus.Queued or DownloadStatus.Downloading);
            }
        }
    }

    /// <summary>temp 中任务对应的文件路径</summary>
    public string GetTempFilePath(DownloadTask task) => Path.Combine(DataPathService.TempDir, task.FileName);

    /// <summary>temp 中某个文件名的路径</summary>
    public string GetTempFilePath(string fileName) => Path.Combine(DataPathService.TempDir, fileName);

    /// <summary>
    /// 投递下载任务。若已存在相同 URL 的未删除任务则复用；
    /// 若 temp 已有同名且大小一致的文件，立即完成并通知调用方。
    /// </summary>
    /// <param name="url">原始 URL（不包含加速前缀）</param>
    /// <param name="fileName">保存到 temp 的文件名</param>
    /// <param name="expectedSize">期望文件大小（字节；0 = 未知，运行时 HEAD 获取）</param>
    /// <param name="requestedBy">投递方标识</param>
    /// <param name="onCompleted">下载完成后的回调（在后台线程执行）</param>
    public DownloadTask Enqueue(
        string url, string fileName, long expectedSize, string requestedBy,
        Func<DownloadTask, Task>? onCompleted = null)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = Path.GetFileName(new Uri(url).AbsolutePath);

        Directory.CreateDirectory(DataPathService.TempDir);

        DownloadTask task;
        bool isNew = false;
        bool notifyImmediately = false;

        lock (_sync)
        {
            var existing = _tasks.FirstOrDefault(t =>
                t.Url.Equals(url, StringComparison.OrdinalIgnoreCase) &&
                t.Status != DownloadStatus.Removed);

            if (existing != null)
            {
                task = existing;
                if (expectedSize > 0) task.TotalSize = expectedSize;
            }
            else
            {
                task = new DownloadTask
                {
                    Url = url,
                    FileName = fileName,
                    TotalSize = expectedSize > 0 ? expectedSize : 0,
                    RequestedBy = requestedBy,
                    Status = DownloadStatus.Queued
                };
                _tasks.Add(task);
                isNew = true;
            }

            if (onCompleted != null)
            {
                _callbacks[task.Id] = onCompleted;
            }

            // 立刻检查 temp 是否已有完整文件（正在下载的任务由下载循环自行收尾）
            var tempPath = GetTempFilePath(task);
            if (task.Status != DownloadStatus.Downloading && File.Exists(tempPath))
            {
                var length = new FileInfo(tempPath).Length;
                if (task.TotalSize > 0 && length == task.TotalSize)
                {
                    task.DownloadedSize = length;
                    task.Status = DownloadStatus.Completed;
                    task.ErrorMessage = "";
                    notifyImmediately = true;
                }
                else if (task.Status == DownloadStatus.Completed && task.TotalSize <= 0)
                {
                    task.DownloadedSize = length;
                    notifyImmediately = true;
                }
                else if (task.TotalSize > 0 && length > task.TotalSize)
                {
                    // 大小不对，删除后重下
                    try { File.Delete(tempPath); } catch { /* 忽略 */ }
                    task.DownloadedSize = 0;
                }
                else
                {
                    task.DownloadedSize = length;
                }
            }

            if (!notifyImmediately)
            {
                // 复用已有任务：已暂停/失败的恢复排队；已完成但文件缺失/大小不符的重新排队
                if (task.Status is DownloadStatus.Paused or DownloadStatus.Failed)
                {
                    task.ErrorMessage = "";
                    task.Status = DownloadStatus.Queued;
                }
                else if (task.Status == DownloadStatus.Completed)
                {
                    task.Status = DownloadStatus.Queued;
                    task.DownloadedSize = 0;
                    task.ErrorMessage = "";
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* 忽略 */ }
                }
            }
        }

        SaveTasks(immediate: true);
        RaiseChanged();

        if (notifyImmediately)
        {
            NotifyCompleted(task);
        }
        else if (isNew || task.Status == DownloadStatus.Queued)
        {
            PumpQueue();
        }

        return task;
    }

    /// <summary>暂停任务</summary>
    public void Pause(DownloadTask task)
    {
        CancellationTokenSource? cts = null;
        lock (_sync)
        {
            if (task.Status == DownloadStatus.Queued)
            {
                task.Status = DownloadStatus.Paused;
            }
            else if (task.Status == DownloadStatus.Downloading)
            {
                _running.TryGetValue(task.Id, out cts);
            }
            else
            {
                return;
            }
        }
        cts?.Cancel();
        SaveTasks(immediate: true);
        RaiseChanged();
    }

    /// <summary>继续任务</summary>
    public void Resume(DownloadTask task)
    {
        lock (_sync)
        {
            if (task.Status is DownloadStatus.Paused or DownloadStatus.Failed)
            {
                task.ErrorMessage = "";
                task.Status = DownloadStatus.Queued;
            }
            else
            {
                return;
            }
        }
        SaveTasks(immediate: true);
        RaiseChanged();
        PumpQueue();
    }

    /// <summary>暂停所有任务</summary>
    public void PauseAll()
    {
        var toCancel = new List<CancellationTokenSource>();
        lock (_sync)
        {
            foreach (var task in _tasks)
            {
                if (task.Status == DownloadStatus.Queued)
                {
                    task.Status = DownloadStatus.Paused;
                }
                else if (task.Status == DownloadStatus.Downloading && _running.TryGetValue(task.Id, out var cts))
                {
                    toCancel.Add(cts);
                }
            }
        }
        foreach (var cts in toCancel)
        {
            try { cts.Cancel(); } catch { /* 忽略 */ }
        }
        SaveTasks(immediate: true);
        RaiseChanged();
    }

    /// <summary>继续所有已暂停/失败的任务</summary>
    public void ResumeAll()
    {
        lock (_sync)
        {
            foreach (var task in _tasks)
            {
                if (task.Status is DownloadStatus.Paused or DownloadStatus.Failed)
                {
                    task.ErrorMessage = "";
                    task.Status = DownloadStatus.Queued;
                }
            }
        }
        SaveTasks(immediate: true);
        RaiseChanged();
        PumpQueue();
    }

    /// <summary>删除任务并删除 temp 中对应的缓存/文件</summary>
    public void Remove(DownloadTask task)
    {
        CancellationTokenSource? cts = null;
        lock (_sync)
        {
            _callbacks.Remove(task.Id);
            _running.TryGetValue(task.Id, out cts);
            task.Status = DownloadStatus.Removed;
            _tasks.Remove(task);
        }

        if (cts != null)
        {
            try { cts.Cancel(); } catch { /* 忽略 */ }
            // 等下载循环退出后再删文件（最多等 2 秒），避免文件占用
            _ = Task.Run(async () =>
            {
                await Task.Delay(300);
                TryDeleteTempFile(task);
            });
        }
        else
        {
            TryDeleteTempFile(task);
        }

        SaveTasks(immediate: true);
        RaiseChanged();
        PumpQueue();
    }

    /// <summary>
    /// 清空全部下载任务记录。
    /// deleteTempFiles = true 时同时删除这些任务在 temp 中对应的已下载文件；
    /// false 只清空记录，保留 temp 文件。
    /// </summary>
    public void ClearAll(bool deleteTempFiles)
    {
        List<DownloadTask> removedTasks;
        var cancellations = new List<CancellationTokenSource>();

        lock (_sync)
        {
            if (_tasks.Count == 0) return;

            removedTasks = _tasks.ToList();
            foreach (var task in _tasks)
            {
                _callbacks.Remove(task.Id);
                if (_running.TryGetValue(task.Id, out var cts) && cts != null)
                    cancellations.Add(cts);
                task.Status = DownloadStatus.Removed;
            }
            _running.Clear();
            _tasks.Clear();
        }

        foreach (var cts in cancellations)
        {
            try { cts.Cancel(); } catch { /* 忽略 */ }
        }

        SaveTasks(immediate: true);
        RaiseChanged();
        PumpQueue();

        if (deleteTempFiles)
        {
            var paths = removedTasks
                .Select(GetTempFilePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            _ = Task.Run(() => DeleteTempFilesWithRetryAsync(paths));
        }
    }

    /// <summary>清空后删除对应 temp 文件；文件被下载流占用时重试，若用户马上又下载同名文件则跳过删除</summary>
    private async Task DeleteTempFilesWithRetryAsync(List<string> paths)
    {
        for (var attempt = 0; attempt < 15 && paths.Count > 0; attempt++)
        {
            if (attempt > 0) await Task.Delay(400);

            var pending = new List<string>();
            foreach (var path in paths)
            {
                if (IsTempFileInUse(path)) continue;
                if (!File.Exists(path)) continue;
                try
                {
                    File.Delete(path);
                }
                catch
                {
                    pending.Add(path);
                }
            }
            paths = pending;
        }
    }

    private bool IsTempFileInUse(string path)
    {
        var fileName = Path.GetFileName(path);
        lock (_sync)
        {
            return _tasks.Any(t =>
                t.Status != DownloadStatus.Removed &&
                t.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void TryDeleteTempFile(DownloadTask task)
    {
        try
        {
            var path = GetTempFilePath(task);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 文件暂被占用，忽略
        }
    }

    /// <summary>最大并发数设置变更后尝试拉起排队任务</summary>
    public void RefreshConcurrency()
    {
        PumpQueue();
    }

    /// <summary>按最大并发数启动排队任务</summary>
    private void PumpQueue()
    {
        List<DownloadTask> toStart = new();
        lock (_sync)
        {
            if (_running.Count >= SettingsService.Instance.Settings.MaxConcurrentDownloads) return;
            var slots = SettingsService.Instance.Settings.MaxConcurrentDownloads - _running.Count;
            foreach (var task in _tasks)
            {
                if (slots <= 0) break;
                if (task.Status != DownloadStatus.Queued) continue;
                if (_running.ContainsKey(task.Id)) continue;

                task.Status = DownloadStatus.Downloading;
                var cts = new CancellationTokenSource();
                _running[task.Id] = cts;
                toStart.Add(task);
                slots--;
            }
        }

        foreach (var task in toStart)
        {
            var token = _running[task.Id].Token;
            _ = Task.Run(() => DownloadLoopAsync(task, token));
        }

        if (toStart.Count > 0)
        {
            SaveTasks(immediate: true);
            RaiseChanged();
        }
    }

    /// <summary>单个任务的下载循环</summary>
    private async Task DownloadLoopAsync(DownloadTask task, CancellationToken token)
    {
        var lastEvent = DateTime.MinValue;
        try
        {
            Directory.CreateDirectory(DataPathService.TempDir);
            var tempPath = GetTempFilePath(task);
            var finalUrl = UrlService.Resolve(task.Url);

            // 记录本次下载实际使用的地址与网络方式（供下载管理器展示）
            var routeSettings = SettingsService.Instance.Settings;
            lock (_sync)
            {
                task.ResolvedUrl = finalUrl;
                task.DownloadProxyMode = routeSettings.ProxyMode;
                task.DownloadProxyHost = routeSettings.ProxyHost;
                task.DownloadProxyPort = routeSettings.ProxyPort;
                task.DownloadUsedGitHubAccelerator =
                    routeSettings.ProxyMode == ProxyMode.None &&
                    routeSettings.UseGitHubAccelerator &&
                    finalUrl.StartsWith(UrlService.GitHubProxyPrefix, StringComparison.OrdinalIgnoreCase) &&
                    !task.Url.StartsWith(UrlService.GitHubProxyPrefix, StringComparison.OrdinalIgnoreCase);
            }
            RaiseChanged();

            using var client = ProxyService.CreateHttpClient(TimeSpan.FromHours(6));
            client.Timeout = Timeout.InfiniteTimeSpan;

            // 1. 如果总大小未知，先 HEAD 获取
            if (task.TotalSize <= 0)
            {
                var remoteSize = await TryGetRemoteSizeAsync(client, finalUrl, token);
                if (remoteSize > 0)
                {
                    lock (_sync) { task.TotalSize = remoteSize; }
                }
            }

            // 2. 已存在文件：大小一致直接完成
            long existing = File.Exists(tempPath) ? new FileInfo(tempPath).Length : 0;
            if (existing > 0)
            {
                if (task.TotalSize > 0 && existing == task.TotalSize)
                {
                    lock (_sync)
                    {
                        task.DownloadedSize = existing;
                        task.Status = DownloadStatus.Completed;
                        task.ErrorMessage = "";
                        _running.Remove(task.Id);
                    }
                    SaveTasks(immediate: true);
                    RaiseChanged();
                    NotifyCompleted(task);
                    PumpQueue();
                    return;
                }
                if (task.TotalSize > 0 && existing > task.TotalSize)
                {
                    TryDeleteTempFile(task);
                    existing = 0;
                }
            }

            // 3. 构造请求（Range 续传）
            var request = new HttpRequestMessage(HttpMethod.Get, finalUrl);
            if (existing > 0)
            {
                request.Headers.Range = new RangeHeaderValue(existing, null);
            }

            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            var isPartial = response.StatusCode == HttpStatusCode.PartialContent;
            if (existing > 0 && !isPartial)
            {
                // 服务器不支持 Range：从头下载
                existing = 0;
            }

            // 更新总大小
            long? contentLength = response.Content.Headers.ContentLength;
            if (isPartial)
            {
                var total = response.Content.Headers.ContentRange?.Length;
                if (total is > 0)
                {
                    lock (_sync) { task.TotalSize = total.Value; }
                }
            }
            else if (contentLength is > 0)
            {
                lock (_sync) { task.TotalSize = existing + contentLength.Value; }
            }

            lock (_sync)
            {
                task.DownloadedSize = existing;
            }

            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(
                             tempPath,
                             existing > 0 ? FileMode.Append : FileMode.Create,
                             FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
            {
                var buffer = new byte[BufferSize];
                long totalRead = existing;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    totalRead += read;

                    lock (_sync)
                    {
                        task.DownloadedSize = totalRead;
                    }

                    var now = DateTime.UtcNow;
                    if ((now - lastEvent).TotalMilliseconds >= ProgressEventIntervalMs)
                    {
                        lastEvent = now;
                        RaiseChanged();
                        if ((now - _lastProgressPersist).TotalMilliseconds >= PersistProgressIntervalMs)
                        {
                            _lastProgressPersist = now;
                            SaveTasks(immediate: false);
                        }
                    }
                }

                await output.FlushAsync(token);
                lock (_sync)
                {
                    task.DownloadedSize = totalRead;
                }
            }

            // 4. 完成
            var finalLength = new FileInfo(tempPath).Length;
            lock (_sync)
            {
                task.DownloadedSize = finalLength;
                if (task.TotalSize <= 0) task.TotalSize = finalLength;
                task.Status = DownloadStatus.Completed;
                task.ErrorMessage = "";
                _running.Remove(task.Id);
            }
            SaveTasks(immediate: true);
            RaiseChanged();
            NotifyCompleted(task);
            PumpQueue();
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                _running.Remove(task.Id);
                if (task.Status != DownloadStatus.Removed)
                {
                    task.Status = DownloadStatus.Paused;
                }
            }
            SaveTasks(immediate: true);
            RaiseChanged();
            PumpQueue();
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                _running.Remove(task.Id);
                if (task.Status != DownloadStatus.Removed)
                {
                    task.Status = DownloadStatus.Failed;
                    task.ErrorMessage = ex.InnerException?.Message ?? ex.Message;
                }
            }
            SaveTasks(immediate: true);
            RaiseChanged();
            if (task.Status == DownloadStatus.Removed)
            {
                TryDeleteTempFile(task);
            }
            PumpQueue();
        }
    }

    /// <summary>HEAD 获取远端文件大小（失败返回 0）</summary>
    private static async Task<long> TryGetRemoteSizeAsync(
        HttpClient client, string url, CancellationToken token)
    {
        try
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, token);
            var headLength = response.Content.Headers.ContentLength;
            if (response.IsSuccessStatusCode && headLength is > 0)
                return headLength.Value;

            // 某些服务器不支持 HEAD：改用 Range: bytes=0-0 探测
            using var range = new HttpRequestMessage(HttpMethod.Get, url);
            range.Headers.Range = new RangeHeaderValue(0, 0);
            using var rangeResp = await client.SendAsync(range, HttpCompletionOption.ResponseHeadersRead, token);
            var total = rangeResp.Content.Headers.ContentRange?.Length;
            if (total is > 0) return total.Value;
            var rangeLength = rangeResp.Content.Headers.ContentLength;
            if (rangeResp.IsSuccessStatusCode && rangeLength is > 0)
                return rangeLength.Value;
        }
        catch
        {
            // 获取失败返回未知大小
        }
        return 0;
    }

    /// <summary>通知调用方下载完成（后台执行回调）</summary>
    private void NotifyCompleted(DownloadTask task)
    {
        Func<DownloadTask, Task>? callback;
        lock (_sync)
        {
            if (!_callbacks.TryGetValue(task.Id, out callback)) return;
            // 回调只执行一次
            _callbacks.Remove(task.Id);
        }

        if (callback == null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await callback(task);
            }
            catch
            {
                // 回调里的异常由调用方自己处理/提示
            }
        });
    }

    /// <summary>持久化任务列表</summary>
    private void SaveTasks(bool immediate)
    {
        if (!immediate &&
            (DateTime.UtcNow - _lastProgressPersist).TotalMilliseconds < PersistProgressIntervalMs)
            return;

        lock (_persistLock)
        {
            try
            {
                List<DownloadTask> snapshot;
                lock (_sync)
                {
                    snapshot = _tasks.Select(t => new DownloadTask
                    {
                        Id = t.Id,
                        Url = t.Url,
                        FileName = t.FileName,
                        TotalSize = t.TotalSize,
                        DownloadedSize = t.DownloadedSize,
                        Status = t.Status,
                        ErrorMessage = t.ErrorMessage,
                        RequestedBy = t.RequestedBy,
                        ResolvedUrl = t.ResolvedUrl,
                        DownloadProxyMode = t.DownloadProxyMode,
                        DownloadProxyHost = t.DownloadProxyHost,
                        DownloadProxyPort = t.DownloadProxyPort,
                        DownloadUsedGitHubAccelerator = t.DownloadUsedGitHubAccelerator
                    }).ToList();
                }
                Directory.CreateDirectory(DataPathService.DownloadDir);
                var json = JsonSerializer.Serialize(snapshot, JsonStore<AppSettings>.SerializerOptions);
                var file = TasksFile;
                var temp = file + $".{Guid.NewGuid():N}.tmp";
                File.WriteAllText(temp, json);
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            catch
            {
                // 持久化失败不影响下载
            }
        }
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); } catch { /* 忽略订阅方异常 */ }
    }
}
