using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;

namespace DaenEnv.Services;

/// <summary>
/// 文件服务器日志工具：
/// - 把运行日志追加到 &lt;数据目录&gt;\logs\*.log（带时间戳与级别）；
/// - 单文件超过 5MB 自动滚动为 .old；
/// - 提供读取末尾内容与清空日志能力（供日志窗口使用）。
/// </summary>
public static class FileServerLog
{
    private const long MaxLogBytes = 5 * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    private static object LockFor(string path) => Locks.GetOrAdd(path, _ => new object());

    /// <summary>写入一条日志（失败静默忽略，不影响服务运行）</summary>
    public static void Write(string logPath, string level, string category, string message)
    {
        try
        {
            lock (LockFor(logPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                RotateIfNeeded(logPath);
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] [{category}] {message.Replace("\r", "").Replace("\n", " ")}{Environment.NewLine}";
                File.AppendAllText(logPath, line, new UTF8Encoding(false));
            }
        }
        catch
        {
            // 日志写入失败忽略
        }
    }

    public static void Info(string logPath, string category, string message) =>
        Write(logPath, "INFO", category, message);

    public static void Warn(string logPath, string category, string message) =>
        Write(logPath, "WARN", category, message);

    public static void Error(string logPath, string category, string message) =>
        Write(logPath, "ERROR", category, message);

    private static void RotateIfNeeded(string logPath)
    {
        try
        {
            var info = new FileInfo(logPath);
            if (!info.Exists || info.Length < MaxLogBytes) return;
            var oldPath = logPath + ".old";
            if (File.Exists(oldPath)) File.Delete(oldPath);
            File.Move(logPath, oldPath);
        }
        catch
        {
            // 滚动失败忽略
        }
    }

    /// <summary>读取日志文件末尾内容</summary>
    public static string ReadTail(string logPath, int maxChars)
    {
        try
        {
            if (!File.Exists(logPath)) return "";
            using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = stream.Length;
            var start = Math.Max(0, length - maxChars);
            stream.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd();
            return start > 0 ? "..." + Environment.NewLine + text : text;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>清空日志文件</summary>
    public static void Clear(string logPath)
    {
        try
        {
            lock (LockFor(logPath))
            {
                if (File.Exists(logPath)) File.Delete(logPath);
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            }
        }
        catch
        {
            // 忽略
        }
    }
}

/// <summary>把 Microsoft.Extensions.Logging（FubarDev.FtpServer 内部日志）转发到日志文件</summary>
public sealed class FileServerLoggerProvider : ILoggerProvider
{
    private readonly string _logPath;
    private readonly LogLevel _minLevel;

    public FileServerLoggerProvider(string logPath, LogLevel minLevel = LogLevel.Information)
    {
        _logPath = logPath;
        _minLevel = minLevel;
    }

    public ILogger CreateLogger(string categoryName) => new FileServerLogger(_logPath, categoryName, _minLevel);

    public void Dispose()
    {
    }

    private sealed class FileServerLogger : ILogger
    {
        private readonly string _logPath;
        private readonly string _category;
        private readonly LogLevel _minLevel;

        public FileServerLogger(string logPath, string category, LogLevel minLevel)
        {
            _logPath = logPath;
            _category = category;
            _minLevel = minLevel;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= _minLevel && logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var level = logLevel switch
            {
                LogLevel.Trace or LogLevel.Debug => "DEBUG",
                LogLevel.Information => "INFO",
                LogLevel.Warning => "WARN",
                LogLevel.Error => "ERROR",
                LogLevel.Critical => "FATAL",
                _ => "INFO"
            };
            var shortCategory = _category.Contains('.') ? _category[(_category.LastIndexOf('.') + 1)..] : _category;
            var message = formatter(state, exception);
            if (exception != null) message += " | " + exception.Message;
            FileServerLog.Write(_logPath, level, shortCategory, message);
        }
    }
}
