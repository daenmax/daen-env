using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>一个发布版本</summary>
public sealed class ReleaseInfo
{
    public string Tag { get; set; } = "";
    public string Body { get; set; } = "";
    public string DownloadUrl { get; set; } = "";

    /// <summary>去掉 v 前缀的版本号文本</summary>
    public string VersionText => Tag.TrimStart('v', 'V');
}

/// <summary>检查更新结果</summary>
public sealed class UpdateCheckResult
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public List<ReleaseInfo> Releases { get; set; } = new();
    public ReleaseInfo? Latest => Releases.Count > 0 ? Releases[0] : null;
    public bool HasUpdate { get; set; }

    public List<ReleaseInfo> GetUpdatesSinceCurrent()
    {
        var current = UpdateService.ParseVersion(AppInfoService.Version);
        var newer = Releases
            .Where(r => UpdateService.ParseVersion(r.VersionText) > current)
            .ToList();
        return newer.Count > 0 ? newer : Releases.ToList();
    }
}

/// <summary>更新完成后重启的类型</summary>
public enum UpdateApplyKind
{
    Manual,
    Auto
}

/// <summary>
/// 应用更新服务（与 daen-launcher 逻辑保持一致）：
/// - 检查：GitHub 原始 / GitHub 代理两个渠道，均遵循代理设置；
/// - 下载：带进度，支持全局下载状态供关于页显示；
/// - 应用：批处理等待进程退出 → 覆盖 exe → 重启 → 清理；
/// - 重启后通过托盘提示更新完成；
/// - 当前仓库没有 Releases 时，检查失败/无数据按“已是最新版本”处理。
/// </summary>
public sealed class UpdateService
{
    public static UpdateService Instance { get; } = new();

    private const string GitHubRepository = "daenmax/daen-env";
    private const string GitHubProxyPrefix = UrlService.GitHubProxyPrefix;
    private const int MaxReleaseCount = 10;
    private const string UserAgent = "DaenEnv-Updater";
    private const string AssetFileName = AppInfoService.UpdateAssetFileName;

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);

    private static string PendingMarkerPath => Path.Combine(DataPathService.UpdateDir, "pending.json");

    // ===== 全局下载状态 =====
    public bool IsDownloading { get; private set; }
    public double DownloadProgress { get; private set; } = -1;
    public string DownloadingVersion { get; private set; } = "";
    public event Action? DownloadStateChanged;

    private void PublishDownloadState(bool downloading, double progress, string version)
    {
        IsDownloading = downloading;
        DownloadProgress = progress;
        DownloadingVersion = version;
        DownloadStateChanged?.Invoke();
    }

    private UpdateService()
    {
    }

    #region 检查更新

    /// <summary>检查更新（失败或无 Releases 时返回 Success=true 且 HasUpdate=false）</summary>
    public async Task<UpdateCheckResult> CheckAsync()
    {
        var channel = SettingsService.Instance.Settings.UpdateChannel;
        List<ReleaseInfo> releases = new();

        try
        {
            if (channel == UpdateChannel.GitHubProxy)
            {
                releases = await TryFetchAsync(() => FetchFromApiAsync(
                    GitHubProxyPrefix + AppInfoService.ReleasesApiUrl, useProxyDownloadPrefix: true));
                if (releases.Count == 0)
                {
                    releases = await TryFetchAsync(() => FetchFromApiAsync(
                        AppInfoService.ReleasesApiUrl, useProxyDownloadPrefix: true));
                }
                if (releases.Count == 0)
                {
                    releases = await TryFetchAsync(() => FetchFromAtomAsync(AppInfoService.ReleasesAtomUrl));
                }
            }
            else
            {
                releases = await TryFetchAsync(() => FetchFromAtomAsync(AppInfoService.ReleasesAtomUrl));
                if (releases.Count == 0)
                {
                    releases = await TryFetchAsync(() => FetchFromReleasesPageAsync(AppInfoService.ReleasesPageUrl));
                }
                if (releases.Count == 0)
                {
                    releases = await TryFetchAsync(() => FetchFromApiAsync(
                        AppInfoService.ReleasesApiUrl, useProxyDownloadPrefix: false));
                }
            }
        }
        catch
        {
            releases = new List<ReleaseInfo>();
        }

        if (releases.Count == 0)
        {
            // 需求：目前没有发布任何 Releases，检测失败就认为已是最新版本
            return new UpdateCheckResult { Success = true, HasUpdate = false };
        }

        releases = releases
            .OrderByDescending(r => ParseVersion(r.VersionText))
            .Take(MaxReleaseCount)
            .ToList();

        var current = ParseVersion(AppInfoService.Version);
        var hasUpdate = releases.Any(r => ParseVersion(r.VersionText) > current);
        return new UpdateCheckResult
        {
            Success = true,
            Releases = releases,
            HasUpdate = hasUpdate
        };
    }

    private static async Task<List<ReleaseInfo>> TryFetchAsync(Func<Task<List<ReleaseInfo>>> fetch)
    {
        try { return await fetch(); }
        catch { return new List<ReleaseInfo>(); }
    }

    private static async Task<List<ReleaseInfo>> FetchFromApiAsync(string url, bool useProxyDownloadPrefix)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var client = ProxyService.CreateHttpClient(CheckTimeout);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var doc = await JsonDocument.ParseAsync(stream);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return new List<ReleaseInfo>();

        var result = new List<ReleaseInfo>();
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            var tag = element.TryGetProperty("tag_name", out var tagElement)
                ? tagElement.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(tag)) continue;

            var body = element.TryGetProperty("body", out var bodyElement)
                ? bodyElement.GetString() ?? "" : "";

            var downloadUrl = "";
            if (element.TryGetProperty("assets", out var assets) &&
                assets.ValueKind == JsonValueKind.Array &&
                assets.GetArrayLength() > 0)
            {
                // 优先找固定文件名 DaenEnv.exe，否则取第一个资产
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var assetUrl = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(assetUrl)) continue;
                    if (string.IsNullOrEmpty(downloadUrl) || name.Equals(AssetFileName, StringComparison.OrdinalIgnoreCase))
                        downloadUrl = assetUrl;
                    if (name.Equals(AssetFileName, StringComparison.OrdinalIgnoreCase)) break;
                }
            }
            if (string.IsNullOrWhiteSpace(downloadUrl))
                downloadUrl = BuildDownloadUrl(tag);
            if (useProxyDownloadPrefix)
                downloadUrl = WithProxyPrefix(downloadUrl);

            result.Add(new ReleaseInfo { Tag = tag, Body = body, DownloadUrl = downloadUrl });
        }
        return result;
    }

    private static async Task<List<ReleaseInfo>> FetchFromAtomAsync(string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);

        using var client = ProxyService.CreateHttpClient(CheckTimeout);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        var xml = await response.Content.ReadAsStringAsync();
        var doc = XDocument.Parse(xml);
        XNamespace atom = "http://www.w3.org/2005/Atom";

        var result = new List<ReleaseInfo>();
        foreach (var entry in doc.Descendants(atom + "entry"))
        {
            var tag = entry.Element(atom + "title")?.Value?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(tag)) continue;
            var body = entry.Element(atom + "content")?.Value ?? "";
            result.Add(new ReleaseInfo
            {
                Tag = tag,
                Body = body,
                DownloadUrl = BuildDownloadUrl(tag)
            });
        }
        return result;
    }

    private static async Task<List<ReleaseInfo>> FetchFromReleasesPageAsync(string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);

        using var client = ProxyService.CreateHttpClient(CheckTimeout);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();

        var tags = Regex.Matches(html, @"/releases/tag/([^""'<>\s/]+)")
            .Cast<Match>()
            .Select(m => (Tag: Uri.UnescapeDataString(m.Groups[1].Value), Index: m.Index))
            .GroupBy(x => x.Tag, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(x => x.Index)
            .Take(MaxReleaseCount)
            .ToList();

        var bodies = Regex.Matches(html,
                @"<div\b[^>]*class=""[^""]*\bmarkdown-body\b[^""]*""[^>]*>(.*?)</div>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline)
            .Cast<Match>()
            .Select(m => (Html: m.Groups[1].Value, Index: m.Index))
            .OrderBy(x => x.Index)
            .ToList();

        var result = new List<ReleaseInfo>();
        for (var i = 0; i < tags.Count; i++)
        {
            var start = tags[i].Index;
            var end = i + 1 < tags.Count ? tags[i + 1].Index : int.MaxValue;
            var body = bodies.FirstOrDefault(b => b.Index > start && b.Index < end).Html ?? "";
            result.Add(new ReleaseInfo
            {
                Tag = tags[i].Tag,
                Body = body,
                DownloadUrl = BuildDownloadUrl(tags[i].Tag)
            });
        }
        return result;
    }

    private static string BuildDownloadUrl(string tag) =>
        $"https://github.com/{GitHubRepository}/releases/download/{tag}/{AssetFileName}";

    private static string WithProxyPrefix(string url) =>
        url.StartsWith(GitHubProxyPrefix, StringComparison.OrdinalIgnoreCase)
            ? url
            : GitHubProxyPrefix + url;

    /// <summary>解析版本号（v1.0.0 / 1.0.0-beta → Version）</summary>
    public static Version ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new Version(0, 0, 0);
        var match = Regex.Match(text, @"(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?");
        if (!match.Success) return new Version(0, 0, 0);
        var major = int.Parse(match.Groups[1].Value);
        var minor = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
        var build = match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0;
        var revision = match.Groups[4].Success ? int.Parse(match.Groups[4].Value) : 0;
        return new Version(major, minor, build, revision);
    }

    #endregion

    #region 更新说明纯文本化

    /// <summary>把 Markdown / HTML 更新说明转为纯文本</summary>
    public static string ToPlainText(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var text = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        text = Regex.Replace(text, @">\s*\n\s*<", "><");
        text = Regex.Replace(text, @"<br\s*/?>\s*\n\s*", "<br>", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"```[^\n]*\n?", "");
        text = Regex.Replace(text, @"<img\b[^>]*>", "", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<ol\b[^>]*>(.*?)</ol>", match =>
        {
            var index = 0;
            return Regex.Replace(match.Groups[1].Value, @"<li\b[^>]*>",
                _ => $"{++index}. ", RegexOptions.IgnoreCase);
        }, RegexOptions.IgnoreCase | RegexOptions.Singleline);
        text = Regex.Replace(text, @"<ul\b[^>]*>(.*?)</ul>",
            match => Regex.Replace(match.Groups[1].Value, @"<li\b[^>]*>", "• ", RegexOptions.IgnoreCase),
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        text = Regex.Replace(text, @"<li\b[^>]*>", "• ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"</(p|div|li|h[1-6])>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<[^>]+>", "");
        text = Regex.Replace(text, @"!\[[^\]]*\]\([^)]*\)", "");
        text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]*\)", "$1");

        var lines = new List<string>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (Regex.IsMatch(line.Trim(), @"^([-*_]\s*){3,}$")) { lines.Add(""); continue; }
            line = Regex.Replace(line, @"^\s{0,3}#{1,6}\s*", "");
            line = Regex.Replace(line, @"^\s*>\s?", "");
            line = Regex.Replace(line, @"^\s*[-*+]\s+", "• ");
            line = line.Replace("**", "").Replace("__", "").Replace("~~", "").Replace("`", "");
            lines.Add(line);
        }

        var builder = new StringBuilder();
        var blank = false;
        foreach (var line in lines)
        {
            if (line.Trim().Length == 0)
            {
                if (!blank && builder.Length > 0) builder.Append('\n');
                blank = true;
                continue;
            }
            blank = false;
            builder.Append(line.TrimStart()).Append('\n');
        }
        return builder.ToString().Trim();
    }

    public static string BuildReleaseNotesText(UpdateCheckResult result)
    {
        var builder = new StringBuilder();
        foreach (var release in result.GetUpdatesSinceCurrent())
        {
            var tag = release.Tag.StartsWith('v') || release.Tag.StartsWith('V')
                ? release.Tag : "v" + release.Tag;
            builder.AppendLine(tag);
            var notes = ToPlainText(release.Body);
            builder.AppendLine(notes.Length > 0
                ? notes
                : LocalizationService.Tr("About.Update.NoNotes"));
            builder.AppendLine();
        }
        return builder.ToString().Trim();
    }

    #endregion

    #region 下载与应用

    /// <summary>下载更新 exe，返回本地路径</summary>
    public async Task<string> DownloadAsync(string url, IProgress<double>? progress, CancellationToken token,
        string targetVersion = "")
    {
        PublishDownloadState(true, -1, targetVersion);
        try
        {
            using var client = ProxyService.CreateHttpClient(Timeout.InfiniteTimeSpan);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            linked.CancelAfter(DownloadTimeout);

            var finalUrl = UrlService.Resolve(url);
            using var response = await client.GetAsync(finalUrl, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength ?? -1;
            var targetDir = DataPathService.UpdateDir;
            Directory.CreateDirectory(targetDir);
            var targetPath = Path.Combine(targetDir, AssetFileName + ".new");

            var lastPublished = -1.0;
            await using (var source = await response.Content.ReadAsStreamAsync(linked.Token))
            await using (var target = new FileStream(targetPath, FileMode.Create, FileAccess.Write,
                             FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, linked.Token)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), linked.Token);
                    received += read;
                    if (total > 0)
                    {
                        var value = (double)received / total;
                        progress?.Report(value);
                        if (value - lastPublished >= 0.01)
                        {
                            lastPublished = value;
                            PublishDownloadState(true, value, targetVersion);
                        }
                    }
                }
            }

            ValidateDownloadedExe(targetPath);
            PublishDownloadState(false, 1, targetVersion);
            return targetPath;
        }
        catch
        {
            PublishDownloadState(false, -1, targetVersion);
            throw;
        }
    }

    private static void ValidateDownloadedExe(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length < 1024 * 100)
            throw new InvalidDataException(LocalizationService.Tr("About.Update.InvalidExe"));
        var header = new byte[2];
        if (stream.Read(header, 0, 2) != 2 || header[0] != 'M' || header[1] != 'Z')
            throw new InvalidDataException(LocalizationService.Tr("About.Update.InvalidExe"));
    }

    /// <summary>用下载好的 exe 替换当前程序并重启</summary>
    public void ApplyAndRestart(string downloadedExePath, UpdateApplyKind kind, ReleaseInfo? target)
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath) || !File.Exists(downloadedExePath))
            throw new FileNotFoundException(LocalizationService.Tr("About.Update.FileNotFound"));

        var exeDir = Path.GetDirectoryName(exePath);
        if (string.IsNullOrEmpty(exeDir))
            throw new UnauthorizedAccessException(LocalizationService.Tr("About.Update.DirNotWritable"));
        try
        {
            var probe = Path.Combine(exeDir, ".daen_update_write_test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch
        {
            throw new UnauthorizedAccessException(LocalizationService.Tr("About.Update.DirNotWritable"));
        }

        WritePendingMarker(kind, target);

        var scriptPath = Path.Combine(Path.GetDirectoryName(downloadedExePath)!, "apply-update.cmd");
        var processId = Environment.ProcessId;
        var script = string.Join("\r\n", new[]
        {
            "@echo off",
            "chcp 65001 >nul",
            ":wait",
            $"tasklist /nh /fi \"PID eq {processId}\" 2>nul | find \"{processId}\" >nul",
            "if not errorlevel 1 (",
            "  ping -n 2 127.0.0.1 >nul",
            "  goto wait",
            ")",
            $"copy /y \"{downloadedExePath}\" \"{exePath}\" >nul",
            $"del \"{downloadedExePath}\" >nul",
            $"start \"\" \"{exePath}\"",
            "del \"%~f0\""
        });
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });

        App.Instance.ExitApplication();
    }

    private static void WritePendingMarker(UpdateApplyKind kind, ReleaseInfo? target)
    {
        try
        {
            Directory.CreateDirectory(DataPathService.UpdateDir);
            var marker = new PendingUpdateMarker
            {
                Kind = kind,
                FromVersion = AppInfoService.Version,
                ToVersion = target?.VersionText ?? ""
            };
            File.WriteAllText(PendingMarkerPath, JsonSerializer.Serialize(marker), Encoding.UTF8);
        }
        catch
        {
            // 忽略
        }
    }

    /// <summary>启动时检查上次更新结果并托盘提示</summary>
    public void ShowPendingResultIfAny()
    {
        try
        {
            if (!File.Exists(PendingMarkerPath)) return;
            var json = File.ReadAllText(PendingMarkerPath);
            File.Delete(PendingMarkerPath);
            var marker = JsonSerializer.Deserialize<PendingUpdateMarker>(json);
            if (marker == null) return;
            if (!string.IsNullOrEmpty(marker.ToVersion) &&
                ParseVersion(marker.ToVersion) != ParseVersion(AppInfoService.Version))
                return;

            var title = LocalizationService.Tr("Update.Tray.DoneTitle");
            var message = LocalizationService.Tr(marker.Kind == UpdateApplyKind.Auto
                ? "Update.Tray.AutoDoneMessage" : "Update.Tray.DoneMessage");

            _ = Task.Run(async () =>
            {
                await Task.Delay(2500);
                App.Instance.ShowTrayNotification(title, message);
            });
        }
        catch
        {
            // 忽略
        }
    }

    #endregion

    #region 启动静默检查

    /// <summary>启动时静默检查更新</summary>
    public async Task RunStartupCheckAsync()
    {
        try
        {
            var settings = SettingsService.Instance.Settings;
            if (!settings.AutoCheckUpdate) return;

            await Task.Delay(3000);
            var result = await CheckAsync();
            if (!result.Success || !result.HasUpdate || result.Latest == null) return;

            if (settings.AutoDownloadUpdate)
            {
                try
                {
                    var path = await DownloadAsync(result.Latest.DownloadUrl, null,
                        CancellationToken.None, result.Latest.VersionText);
                    App.RunOnUi(() => ApplyAndRestart(path, UpdateApplyKind.Auto, result.Latest));
                }
                catch
                {
                    // 自动下载失败静默处理
                }
                return;
            }

            var title = LocalizationService.Tr("Update.Tray.FoundTitle");
            var message = string.Format(LocalizationService.Tr("Update.Tray.FoundMessage"),
                AppInfoService.Version, result.Latest.VersionText);
            App.Instance.ShowTrayNotification(title, message);
        }
        catch
        {
            // 静默检查失败不打扰用户
        }
    }

    #endregion

    private sealed class PendingUpdateMarker
    {
        public UpdateApplyKind Kind { get; set; } = UpdateApplyKind.Manual;
        public string FromVersion { get; set; } = "";
        public string ToVersion { get; set; } = "";
    }
}
