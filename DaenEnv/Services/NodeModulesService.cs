using System.Diagnostics;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// node_modules 清理服务：
/// 使用内置 .NET 递归删除（无需安装 npm / rimraf）：
/// - 支持超长路径（统一加 \\?\ 前缀）；
/// - 自动清除只读属性；
/// - 遇到目录联接 / 符号链接只删除链接本身，不递归删除目标目录；
/// - 删除失败项会收集到 Errors 并继续清理其他内容，不静默吞错。
/// </summary>
public static class NodeModulesService
{
    public const string FolderName = "node_modules";
    private const string ExtendedPrefix = @"\\?\";
    private const string ExtendedUncPrefix = @"\\?\UNC\";
    private const int MaxRetry = 3;
    private const int RetryDelayMs = 120;
    private const int ProgressItemInterval = 32;
    private const int ProgressTimeIntervalMs = 120;

    /// <summary>
    /// 解析拖入路径：
    /// - 本身是 node_modules 文件夹 → 直接使用；
    /// - 是包含 node_modules 的项目文件夹 → 自动取其中的 node_modules；
    /// - 其他文件夹 → 抛出 NodeModules.NotNodeModules。
    /// </summary>
    public static string ResolveTarget(string? inputPath)
    {
        var raw = (inputPath ?? "").Trim().Trim('"');
        if (raw.Length == 0) throw new InvalidOperationException("NodeModules.PathEmpty");
        string full;
        try
        {
            full = Path.GetFullPath(raw)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("NodeModules.PathInvalid", ex);
        }

        if (!Directory.Exists(ToExtended(full)))
            throw new InvalidOperationException("NodeModules.FolderNotFound");

        var name = Path.GetFileName(full);
        if (name.Equals(FolderName, StringComparison.OrdinalIgnoreCase))
            return full;

        var nested = Path.Combine(full, FolderName);
        if (Directory.Exists(ToExtended(nested)))
            return nested;

        throw new InvalidOperationException("NodeModules.NotNodeModules");
    }

    /// <summary>异步删除指定 node_modules 目录</summary>
    public static Task<NodeModulesDeleteResult> DeleteAsync(
        string nodeModulesPath, IProgress<NodeModulesDeleteProgress>? progress, CancellationToken token)
    {
        return Task.Run(() => DeleteCore(nodeModulesPath, progress, token), CancellationToken.None);
    }

    private static NodeModulesDeleteResult DeleteCore(
        string nodeModulesPath, IProgress<NodeModulesDeleteProgress>? progress, CancellationToken token)
    {
        var sw = Stopwatch.StartNew();
        var result = new NodeModulesDeleteResult();
        var full = Path.GetFullPath(nodeModulesPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootExt = ToExtended(full);

        if (!Directory.Exists(rootExt))
        {
            result.Success = true;
            result.Errors.Add(LocalizationService.Tr("NodeModules.FolderNotFound"));
            return result;
        }

        var progressState = new ProgressState(progress, sw);
        try
        {
            DeleteDirectory(rootExt, rootExt, result, progressState, token);
            if (Directory.Exists(rootExt))
                DeleteWithRetry(() => Directory.Delete(rootExt, false), rootExt, result);
            if (!Directory.Exists(rootExt))
            {
                result.DeletedDirectories++;
                progressState.Report(rootExt, force: true);
            }
        }
        catch (OperationCanceledException)
        {
            result.Errors.Add(LocalizationService.Tr("NodeModules.Cancelled"));
        }
        catch (Exception ex)
        {
            result.Errors.Add(ex.Message);
        }

        result.Elapsed = sw.Elapsed;
        result.Success = result.Errors.Count == 0 && !Directory.Exists(rootExt);
        if (!result.Success && result.Errors.Count == 0)
            result.Errors.Add(LocalizationService.Tr("NodeModules.DeleteIncomplete"));
        return result;
    }

    private sealed class ProgressState
    {
        private readonly IProgress<NodeModulesDeleteProgress>? _progress;
        private readonly Stopwatch _sw;
        private long _lastReportMs = -1000;
        private int _sinceReport;

        public ProgressState(IProgress<NodeModulesDeleteProgress>? progress, Stopwatch sw)
        {
            _progress = progress;
            _sw = sw;
        }

        public void Report(string path, bool force = false)
        {
            if (_progress == null) return;
            _sinceReport++;
            var now = _sw.ElapsedMilliseconds;
            if (!force && _sinceReport < ProgressItemInterval &&
                now - _lastReportMs < ProgressTimeIntervalMs)
                return;
            _sinceReport = 0;
            _lastReportMs = now;
            _progress.Report(new NodeModulesDeleteProgress { CurrentPath = path });
        }
    }

    private static void DeleteDirectory(
        string extDir, string rootExt, NodeModulesDeleteResult result, ProgressState progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        // 根目录若本身是目录联接/符号链接，只删链接，绝不递归目标
        var rootAttr = File.GetAttributes(extDir);
        if ((rootAttr & FileAttributes.ReparsePoint) != 0)
        {
            DeleteReparsePoint(extDir, rootAttr, result, progress);
            return;
        }

        List<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(extDir).ToList();
        }
        catch (Exception ex)
        {
            result.Errors.Add($"{extDir}: {ex.Message}");
            return;
        }

        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            FileAttributes attrs;
            try
            {
                attrs = File.GetAttributes(entry);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"{entry}: {ex.Message}");
                continue;
            }

            var isDir = (attrs & FileAttributes.Directory) != 0;
            var isReparse = (attrs & FileAttributes.ReparsePoint) != 0;
            if (isReparse)
            {
                DeleteReparsePoint(entry, attrs, result, progress);
                continue;
            }
            if (isDir)
            {
                DeleteDirectory(entry, rootExt, result, progress, token);
                DeleteWithRetry(() => Directory.Delete(entry, false), entry, result);
                if (!Directory.Exists(entry))
                {
                    result.DeletedDirectories++;
                    progress.Report(entry);
                }
            }
            else
            {
                try
                {
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
                }
                catch { /* 忽略属性设置失败，后续删除会报错 */ }
                if (DeleteWithRetry(() => File.Delete(entry), entry, result))
                {
                    result.DeletedFiles++;
                    progress.Report(entry);
                }
            }
        }
    }

    private static void DeleteReparsePoint(
        string entry, FileAttributes attrs, NodeModulesDeleteResult result, ProgressState progress)
    {
        var isDir = (attrs & FileAttributes.Directory) != 0;
        var ok = DeleteWithRetry(() =>
        {
            if (isDir) Directory.Delete(entry, false);
            else File.Delete(entry);
        }, entry, result);
        if (!ok) return;
        if (isDir) result.DeletedDirectories++;
        else result.DeletedFiles++;
        progress.Report(entry);
    }

    private static bool DeleteWithRetry(Action action, string path, NodeModulesDeleteResult result)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < MaxRetry; attempt++)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                try
                {
                    if (File.Exists(path) || Directory.Exists(path))
                    {
                        var attr = File.GetAttributes(path);
                        if ((attr & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
                    }
                }
                catch { /* 忽略 */ }
                Thread.Sleep(RetryDelayMs * (attempt + 1));
            }
            catch (Exception ex)
            {
                last = ex;
                break;
            }
        }
        result.Errors.Add($"{path}: {last?.Message}");
        return false;
    }

    /// <summary>把普通绝对路径转换为 \\?\ 扩展路径，支持超长路径</summary>
    private static string ToExtended(string fullPath)
    {
        if (fullPath.StartsWith(ExtendedPrefix, StringComparison.Ordinal)) return fullPath;
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return ExtendedUncPrefix + fullPath[2..];
        return ExtendedPrefix + fullPath;
    }
}
