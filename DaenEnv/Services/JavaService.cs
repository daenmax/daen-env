using System.IO.Compression;
using System.Text.Json;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// Java 模块服务：
/// - 拉取远端 java.json（经代理 / GitHub 加速）；
/// - 扫描本地 JDK 安装目录识别已安装版本（只认 java.json 中存在的版本）；
/// - 复制 zip、解压安装、删除已安装 JDK；
/// - 判断/设置默认 JDK（通过 EnvService）。
/// </summary>
public sealed class JavaService
{
    /// <summary>java.json 远端原始地址（不带 GitHub 加速前缀）</summary>
    public const string CatalogRawUrl =
        "https://raw.githubusercontent.com/daenmax/daen-env/main/remote/java.json";

    /// <summary>默认 JDK 安装目录</summary>
    public const string DefaultInstallDir = @"C:\Program Files\Java";

    public static JavaService Instance { get; } = new();

    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private JavaCatalog? _catalog;

    /// <summary>数据加载成功或失败后触发（可能来自后台线程）</summary>
    public event Action? CatalogChanged;

    /// <summary>最近一次加载错误（成功时为空）</summary>
    public string LastError { get; private set; } = "";

    /// <summary>是否已完成过一次加载尝试（无论成功失败）</summary>
    public bool HasLoaded { get; private set; }

    private string CacheFile => Path.Combine(DataPathService.CacheDir, "java.json");

    /// <summary>当前 java.json 数据（未加载成功时为 null）</summary>
    public JavaCatalog? Catalog => _catalog;

    /// <summary>后台加载 java.json（已加载则直接返回）</summary>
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
                var catalog = JsonSerializer.Deserialize<JavaCatalog>(json, JsonStore<AppSettings>.SerializerOptions);
                if (catalog == null || catalog.Java.Count == 0)
                    throw new InvalidOperationException("Empty java catalog.");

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
                            var cached = JsonSerializer.Deserialize<JavaCatalog>(
                                cachedJson, JsonStore<AppSettings>.SerializerOptions);
                            if (cached != null && cached.Java.Count > 0)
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

    /// <summary>找到当前数据中的厂商（按 name 匹配）</summary>
    public JavaVendor? FindVendor(string vendorName)
    {
        return _catalog?.Java.FirstOrDefault(v =>
            v.Name.Equals(vendorName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 扫描安装目录，返回该厂商已安装的 JDK 列表（按 java.json 顺序）。
    /// 判定：一级子目录、存在 bin\java.exe、目录名包含该版本号；只有 zip 未解压不算已安装。
    /// </summary>
    public List<InstalledJava> ScanInstalled(string vendorName, string installDir)
    {
        var result = new List<InstalledJava>();
        var vendor = FindVendor(vendorName);
        if (vendor == null || string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            return result;

        var javaHome = EnvService.GetJavaHome();
        var normalizedJavaHome = NormalizePathSafe(javaHome);

        List<string> directories;
        try
        {
            directories = Directory.GetDirectories(installDir).ToList();
        }
        catch
        {
            return result;
        }

        // 每个版本只取匹配到的第一个目录；按版本号长度从长到短匹配，避免 27.0.1 匹配到 27.0.1.1
        var versionsByLength = vendor.Downloads
            .OrderByDescending(d => d.Version.Length)
            .ToList();
        var usedVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in directories)
        {
            var folderName = Path.GetFileName(dir);
            if (!File.Exists(Path.Combine(dir, "bin", "java.exe"))) continue;

            var matched = versionsByLength.FirstOrDefault(d =>
                !usedVersions.Contains(d.Version) &&
                folderName.Contains(d.Version, StringComparison.OrdinalIgnoreCase));

            if (matched == null) continue;

            usedVersions.Add(matched.Version);
            var zipPath = Path.Combine(installDir, matched.FileName);
            result.Add(new InstalledJava
            {
                Version = matched.Version,
                VendorName = vendor.Name,
                InstallPath = dir,
                ZipPath = File.Exists(zipPath) ? zipPath : "",
                IsDefault = !string.IsNullOrEmpty(normalizedJavaHome) &&
                            string.Equals(NormalizePathSafe(dir), normalizedJavaHome, StringComparison.OrdinalIgnoreCase)
            });
        }

        // 按 java.json 中版本顺序排序
        result = result
            .OrderBy(i => vendor.Downloads.FindIndex(d =>
                d.Version.Equals(i.Version, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        // 若没有任何目录匹配 JAVA_HOME，则不做默认标记（用户自装 JDK 不在此管理范围）
        return result;
    }

    /// <summary>某个版本是否已解压安装到指定目录</summary>
    public bool IsInstalled(string vendorName, JavaDownload download, string installDir)
    {
        return ScanInstalled(vendorName, installDir)
            .Any(i => i.Version.Equals(download.Version, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 从 temp 中的 zip 解压安装到安装目录：
    /// zip 保留在 temp 中，不复制到安装目录；
    /// 若目标第一层目录已存在（重装），先删除旧目录再解压。
    /// 返回解压后的第一层目录路径。
    /// </summary>
    public async Task<string> InstallFromZipAsync(
        string sourceZipPath, string installDir, Action<string>? onStatus = null)
    {
        if (!File.Exists(sourceZipPath))
            throw new FileNotFoundException("Zip not found", sourceZipPath);

        Directory.CreateDirectory(installDir);

        onStatus?.Invoke("extracting");
        string? rootFolder = null;
        await Task.Run(() =>
        {
            using var archive = ZipFile.OpenRead(sourceZipPath);

            // 找出第一层文件夹（最早出现的带目录项的条目）
            foreach (var entry in archive.Entries)
            {
                var normalized = entry.FullName.Replace('\\', '/');
                var slash = normalized.IndexOf('/');
                if (slash > 0)
                {
                    rootFolder = normalized[..slash];
                    break;
                }
            }

            // 重装：先删旧目录
            if (!string.IsNullOrEmpty(rootFolder))
            {
                var existing = Path.Combine(installDir, rootFolder);
                if (Directory.Exists(existing))
                {
                    Directory.Delete(existing, recursive: true);
                }
            }

            var installFull = Path.GetFullPath(installDir);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue; // 目录项

                var relative = entry.FullName.Replace('\\', Path.DirectorySeparatorChar);
                var destPath = Path.GetFullPath(Path.Combine(installFull, relative));
                if (!destPath.StartsWith(installFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue; // 防止 zip 路径穿越

                var destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDir))
                    Directory.CreateDirectory(destDir);
                entry.ExtractToFile(destPath, overwrite: true);
            }
        });

        if (string.IsNullOrEmpty(rootFolder))
            throw new InvalidOperationException("Cannot find top-level folder in zip.");
        var extracted = Path.Combine(installDir, rootFolder);
        if (!Directory.Exists(Path.Combine(extracted, "bin")))
            throw new InvalidOperationException("Extracted JDK directory is invalid.");

        onStatus?.Invoke("done");
        return extracted;
    }

    /// <summary>删除已安装 JDK（解压目录；安装目录中若存在历史遗留 zip 也一并清理）</summary>
    public void DeleteInstalled(InstalledJava installed)
    {
        if (string.IsNullOrWhiteSpace(installed.InstallPath))
            throw new ArgumentException("Install path is empty.");

        if (Directory.Exists(installed.InstallPath))
        {
            Directory.Delete(installed.InstallPath, recursive: true);
        }

        if (!string.IsNullOrWhiteSpace(installed.ZipPath) && File.Exists(installed.ZipPath))
        {
            File.Delete(installed.ZipPath);
        }
    }

    /// <summary>设置默认 JDK（需管理员权限）</summary>
    public void SetDefault(string installPath)
    {
        EnvService.SetDefaultJavaHome(installPath);
    }

    private static string NormalizePathSafe(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path.Trim().TrimEnd('\\', '/');
        }
    }
}
