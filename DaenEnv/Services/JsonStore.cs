using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DaenEnv.Services;

/// <summary>
/// 通用 JSON 文件存储：同一文件串行读写；保存时先写临时文件再替换，防止写坏。
/// </summary>
public sealed class JsonStore<T> where T : new()
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileLocks = new();

    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly object _cacheLock = new();
    private T? _cache;

    public JsonStore(string filePath)
    {
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    private static SemaphoreSlim LockFor(string path) =>
        FileLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));

    public T Load()
    {
        lock (_cacheLock)
        {
            if (_cache != null) return _cache;
        }

        var semaphore = LockFor(_filePath);
        semaphore.Wait();
        try
        {
            T result;
            if (File.Exists(_filePath))
            {
                try
                {
                    var json = File.ReadAllText(_filePath);
                    result = JsonSerializer.Deserialize<T>(json, SerializerOptions) ?? new T();
                }
                catch
                {
                    result = new T();
                }
            }
            else
            {
                result = new T();
            }

            lock (_cacheLock)
            {
                _cache = result;
            }
            return result;
        }
        finally
        {
            semaphore.Release();
        }
    }

    public void Save(T data)
    {
        lock (_cacheLock)
        {
            _cache = data;
        }

        var semaphore = LockFor(_filePath);
        semaphore.Wait();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var json = JsonSerializer.Serialize(data, SerializerOptions);

            for (var attempt = 1; ; attempt++)
            {
                var tempPath = _filePath + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllText(tempPath, json);
                    if (File.Exists(_filePath))
                    {
                        File.Replace(tempPath, _filePath, null);
                    }
                    else
                    {
                        File.Move(tempPath, _filePath);
                    }
                    break;
                }
                catch (IOException) when (attempt < 4)
                {
                    try { File.Delete(tempPath); } catch { /* 忽略 */ }
                    Thread.Sleep(40 * attempt);
                }
            }
        }
        finally
        {
            semaphore.Release();
        }
    }

    public void Reload()
    {
        lock (_cacheLock)
        {
            _cache = default;
        }
    }
}
