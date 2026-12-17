using System.Text.Json;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// 数据库模块共享的远端目录（db.json）加载服务：
/// 统一拉取一次供 MySQL / PostgreSQL / Redis 使用，遵循代理与 GitHub 加速规则，并缓存到 data/cache/db.json。
/// </summary>
public sealed class DbCatalogService
{
    /// <summary>db.json 原始地址（使用 raw.githubusercontent 便于 GitHub 加速规则处理）</summary>
    public const string CatalogRawUrl =
        "https://raw.githubusercontent.com/daenmax/daen-env/main/remote/db.json";

    public static DbCatalogService Instance { get; } = new();

    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private DbCatalog? _catalog;

    /// <summary>数据加载成功或失败后触发（可能来自后台线程）</summary>
    public event Action? CatalogChanged;

    /// <summary>最近一次加载错误（成功时为空）</summary>
    public string LastError { get; private set; } = "";

    /// <summary>是否已完成过一次加载尝试（无论成功失败）</summary>
    public bool HasLoaded { get; private set; }

    /// <summary>当前 db.json 数据（未加载成功时为 null）</summary>
    public DbCatalog? Catalog => _catalog;

    private string CacheFile => Path.Combine(DataPathService.CacheDir, "db.json");

    /// <summary>后台加载 db.json（已加载则直接返回）</summary>
    public async Task EnsureCatalogLoadedAsync(bool force = false)
    {
        if (_catalog != null && !force) return;

        await _loadLock.WaitAsync();
        try
        {
            if (_catalog != null && !force) return;

            LastError = "";
            try
            {
                var finalUrl = UrlService.Resolve(CatalogRawUrl);
                using var client = ProxyService.CreateHttpClient(TimeSpan.FromSeconds(20));
                var json = await client.GetStringAsync(finalUrl);
                var catalog = JsonSerializer.Deserialize<DbCatalog>(json, JsonStore<AppSettings>.SerializerOptions);
                if (catalog == null ||
                    (catalog.MySql.Count == 0 && catalog.PostgreSql.Count == 0 && catalog.Redis.Count == 0))
                {
                    throw new InvalidOperationException("Empty db catalog.");
                }

                _catalog = catalog;
                try
                {
                    Directory.CreateDirectory(DataPathService.CacheDir);
                    await File.WriteAllTextAsync(CacheFile, json);
                }
                catch
                {
                    // 缓存写失败不影响使用
                }
            }
            catch (Exception ex)
            {
                LastError = ex.InnerException?.Message ?? ex.Message;
                // 网络失败时尝试使用本地缓存（如果有）
                if (_catalog == null)
                {
                    try
                    {
                        if (File.Exists(CacheFile))
                        {
                            var cachedJson = await File.ReadAllTextAsync(CacheFile);
                            var cached = JsonSerializer.Deserialize<DbCatalog>(
                                cachedJson, JsonStore<AppSettings>.SerializerOptions);
                            if (cached != null &&
                                (cached.MySql.Count > 0 || cached.PostgreSql.Count > 0 || cached.Redis.Count > 0))
                            {
                                _catalog = cached;
                                LastError = "";
                            }
                        }
                    }
                    catch
                    {
                        // 忽略缓存读取失败
                    }
                }
            }
            finally
            {
                HasLoaded = true;
            }

            CatalogChanged?.Invoke();
        }
        finally
        {
            _loadLock.Release();
        }
    }
}
