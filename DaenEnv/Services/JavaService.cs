using System.IO.Compression;
using System.Text;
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

    /// <summary>厂商安装目录前缀（用于区分不同厂商的同版本 JDK）</summary>
    public static string GetVendorDirectoryPrefix(string vendorName) => vendorName switch
    {
        "OpenJDK JDK" => "OpenJDK",
        "Oracle JDK" => "OracleJDK",
        "Azul Zulu" => "AzulZulu",
        _ => new string(vendorName.Where(char.IsLetterOrDigit).ToArray())
    };

    /// <summary>安装后的版本目录名：如 OpenJDK27.0.1.1 / AzulZulu27.0.1.1</summary>
    public static string GetInstallFolderName(string vendorName, string version) =>
        GetVendorDirectoryPrefix(vendorName) + version;

    private static bool HasJavaExecutable(string dir) =>
        File.Exists(Path.Combine(dir, "bin", "java.exe"));

    private static string FindInstalledDir(string vendorName, string version, string installDir)
    {
        // 新命名：<厂商前缀><版本号>，优先匹配
        var expected = Path.Combine(installDir, GetInstallFolderName(vendorName, version));
        if (HasJavaExecutable(expected)) return expected;

        // 兼容旧版解压目录（如 jdk-27.0.1.1 / zulu27...），按厂商特征归属
        try
        {
            foreach (var dir in Directory.GetDirectories(installDir))
            {
                if (!HasJavaExecutable(dir)) continue;
                var name = Path.GetFileName(dir);
                if (!name.Contains(version, StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsVendorDirectoryMatch(vendorName, name, dir)) continue;
                return dir;
            }
        }
        catch { /* 忽略 */ }
        return "";
    }

    private static bool IsVendorDirectoryMatch(string vendorName, string folderName, string dir)
    {
        var lower = folderName.ToLowerInvariant();
        var prefix = GetVendorDirectoryPrefix(vendorName).ToLowerInvariant();
        if (lower.StartsWith(prefix, StringComparison.Ordinal)) return true;

        var implementor = ReadReleaseInfo(dir).Implementor.ToLowerInvariant();
        if (lower.Contains("zulu") || lower.Contains("azul") || implementor.Contains("azul"))
            return vendorName.Equals("Azul Zulu", StringComparison.OrdinalIgnoreCase);
        if (lower.Contains("openjdk"))
            return vendorName.Equals("OpenJDK JDK", StringComparison.OrdinalIgnoreCase);
        if (lower.Contains("oracle"))
            return vendorName.Equals("Oracle JDK", StringComparison.OrdinalIgnoreCase);

        // 旧版 OpenJDK / Oracle JDK 的 zip 首层都是 jdk-<版本>，仅允许这两个厂商匹配
        return vendorName.Equals("OpenJDK JDK", StringComparison.OrdinalIgnoreCase) ||
               vendorName.Equals("Oracle JDK", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 扫描安装目录，返回该厂商已安装的 JDK 列表（按 java.json 顺序）。
    /// 优先使用带厂商前缀的目录（如 OpenJDK27.0.1.1）；
    /// 对旧版本解压目录做厂商归属判断，避免不同厂商同版本号互相显示。
    /// </summary>
    public List<InstalledJava> ScanInstalled(string vendorName, string installDir)
    {
        var result = new List<InstalledJava>();
        var vendor = FindVendor(vendorName);
        if (vendor == null || string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            return result;

        var javaHome = EnvService.GetJavaHome();
        var normalizedJavaHome = NormalizePathSafe(javaHome);

        foreach (var matched in vendor.Downloads)
        {
            var dir = FindInstalledDir(vendor.Name, matched.Version, installDir);
            if (string.IsNullOrEmpty(dir)) continue;

            var zipPath = Path.Combine(installDir, matched.FileName);
            var release = ReadReleaseInfo(dir);
            var installedAt = "";
            try { installedAt = Directory.GetCreationTime(dir).ToString("yyyy-MM-dd HH:mm"); }
            catch { /* 忽略 */ }
            result.Add(new InstalledJava
            {
                Version = matched.Version,
                VendorName = vendor.Name,
                InstallPath = dir,
                ZipPath = File.Exists(zipPath) ? zipPath : "",
                IsDefault = !string.IsNullOrEmpty(normalizedJavaHome) &&
                            string.Equals(NormalizePathSafe(dir), normalizedJavaHome, StringComparison.OrdinalIgnoreCase),
                JavaVersion = string.IsNullOrWhiteSpace(release.JavaVersion) ? matched.Version : release.JavaVersion,
                Implementor = string.IsNullOrWhiteSpace(release.Implementor) ? vendor.Name : release.Implementor,
                Platform = release.Platform,
                InstalledAt = installedAt,
                NetPropertiesPath = FindNetPropertiesPath(dir) ?? ""
            });
        }

        return result;
    }

    /// <summary>某个版本是否已解压安装到指定目录</summary>
    public bool IsInstalled(string vendorName, JavaDownload download, string installDir)
    {
        return ScanInstalled(vendorName, installDir)
            .Any(i => i.Version.Equals(download.Version, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 从 temp 中的 zip 解压安装到 &lt;安装目录&gt;\&lt;厂商前缀&gt;&lt;版本号&gt;：
    /// zip 保留在 temp 中；自动去掉 zip 首层目录；重装时先删除同厂商同版本旧目录。
    /// </summary>
    public async Task<string> InstallFromZipAsync(
        string sourceZipPath, string installDir, string vendorName, string version,
        Action<string>? onStatus = null)
    {
        if (!File.Exists(sourceZipPath))
            throw new FileNotFoundException("Zip not found", sourceZipPath);
        if (string.IsNullOrWhiteSpace(vendorName) || string.IsNullOrWhiteSpace(version))
            throw new ArgumentException("Vendor or version is empty.");

        Directory.CreateDirectory(installDir);
        var targetDir = Path.Combine(installDir, GetInstallFolderName(vendorName, version));

        onStatus?.Invoke("extracting");
        await Task.Run(() => ExtractZipFlattened(sourceZipPath, targetDir));

        if (!File.Exists(Path.Combine(targetDir, "bin", "java.exe")))
            throw new InvalidOperationException("Extracted JDK directory is invalid.");

        onStatus?.Invoke("done");
        return targetDir;
    }

    private static void ExtractZipFlattened(string zipPath, string targetDir)
    {
        if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
        Directory.CreateDirectory(targetDir);

        using var archive = ZipFile.OpenRead(zipPath);

        // 找出 zip 第一层文件夹前缀（不同发行版首层目录名不同）
        string? rootPrefix = null;
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            var slash = normalized.IndexOf('/');
            if (slash > 0)
            {
                rootPrefix = normalized[..(slash + 1)];
                break;
            }
        }

        var targetFull = Path.GetFullPath(targetDir);
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (rootPrefix != null &&
                normalized.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized[rootPrefix.Length..];
            }
            normalized = normalized.TrimStart('/');
            if (normalized.Length == 0) continue;

            var destPath = Path.GetFullPath(
                Path.Combine(targetFull, normalized.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(targetFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue; // 防止 zip 路径穿越

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }
            var destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            entry.ExtractToFile(destPath, overwrite: true);
        }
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

    /// <summary>读取 JDK release 文件中的版本、发行商与平台架构信息</summary>
    public static (string JavaVersion, string Implementor, string Platform) ReadReleaseInfo(string jdkDir)
    {
        try
        {
            var file = Path.Combine(jdkDir, "release");
            if (!File.Exists(file)) return ("", "", "");
            var version = "";
            var implementor = "";
            var platform = "";
            foreach (var line in File.ReadLines(file))
            {
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim().Trim('"');
                if (key.Equals("JAVA_VERSION", StringComparison.OrdinalIgnoreCase)) version = value;
                else if (key.Equals("IMPLEMENTOR", StringComparison.OrdinalIgnoreCase)) implementor = value;
                else if (key.Equals("OS_ARCH", StringComparison.OrdinalIgnoreCase)) platform = value;
            }
            return (version, implementor, platform);
        }
        catch
        {
            return ("", "", "");
        }
    }

    /// <summary>查找 JDK 中的 net.properties 配置文件（不存在返回 null）</summary>
    public static string? FindNetPropertiesPath(string jdkDir)
    {
        var candidates = new[]
        {
            Path.Combine(jdkDir, "conf", "net.properties"),
            Path.Combine(jdkDir, "jre", "lib", "net.properties"),
            Path.Combine(jdkDir, "lib", "net.properties")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>保存 net.properties 文件（UTF-8 无 BOM，统一换行为 \r\n）</summary>
    public static void SaveNetProperties(string filePath, string content)
    {
        var normalized = content.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        File.WriteAllText(filePath, normalized, new UTF8Encoding(false));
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
