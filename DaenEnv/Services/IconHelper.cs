using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace DaenEnv.Services;

/// <summary>从嵌入资源加载图片/图标（单文件发布不依赖外部文件）</summary>
public static class IconHelper
{
    public const string LogoPngResource = "DaenEnv.Assets.logo.logo_64.png";
    public const string LogoIcoResource = "DaenEnv.Assets.logo.logo.ico";

    // ===== 侧边栏一级分类图标（嵌入资源） =====
    public const string IconJavaResource = "DaenEnv.Assets.icons.ic_java.png";
    public const string IconDatabaseResource = "DaenEnv.Assets.icons.ic_database.png";
    public const string IconFileServerResource = "DaenEnv.Assets.icons.ic_fileserver.png";
    public const string IconWebServerResource = "DaenEnv.Assets.icons.ic_webserver.png";
    public const string IconUtilitiesResource = "DaenEnv.Assets.icons.ic_utilities.png";

    // ===== 侧边栏二级分类图标（嵌入资源） =====
    public const string IconOpenJdkResource = "DaenEnv.Assets.icons.ic_openjdk.png";
    public const string IconOracleResource = "DaenEnv.Assets.icons.ic_oracle.png";
    public const string IconAzulResource = "DaenEnv.Assets.icons.ic_azul.png";
    public const string IconMySqlResource = "DaenEnv.Assets.icons.ic_mysql.png";
    public const string IconPostgreSqlResource = "DaenEnv.Assets.icons.ic_postgresql.png";
    public const string IconRedisResource = "DaenEnv.Assets.icons.ic_redis.png";
    public const string IconFtpResource = "DaenEnv.Assets.icons.ic_ftp.png";
    public const string IconWebDavResource = "DaenEnv.Assets.icons.ic_webdav.png";
    public const string IconNginxSubResource = "DaenEnv.Assets.icons.ic_nginx_sub.png";
    public const string IconSiteResource = "DaenEnv.Assets.icons.ic_site.png";

    /// <summary>
    /// 把内嵌的应用 ico 释放到缓存目录，供窗口任务栏图标（WM_SETICON）使用。
    /// 每次启动与内嵌资源比对，避免升级换 logo 后继续使用旧缓存。
    /// </summary>
    public static string? EnsureAppIconExtracted()
    {
        try
        {
            var cacheDir = DataPathService.CacheDir;
            Directory.CreateDirectory(cacheDir);
            var icoPath = Path.Combine(cacheDir, "app.ico");

            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream(LogoIcoResource);
            if (stream == null) return null;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var bytes = memory.ToArray();

            var needsWrite = true;
            if (File.Exists(icoPath))
            {
                var cached = File.ReadAllBytes(icoPath);
                needsWrite = cached.Length != bytes.Length || !cached.AsSpan().SequenceEqual(bytes);
            }
            if (needsWrite) File.WriteAllBytes(icoPath, bytes);
            return File.Exists(icoPath) ? icoPath : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>加载嵌入的 PNG 为 BitmapImage</summary>
    public static async Task<BitmapImage?> LoadEmbeddedBitmapAsync(string resourceName)
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            await using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return null;

            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            var bytes = memory.ToArray();

            using var ras = new InMemoryRandomAccessStream();
            await ras.WriteAsync(bytes.AsBuffer());
            ras.Seek(0);

            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(ras);
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>加载嵌入的 ICO 为 System.Drawing.Icon</summary>
    public static System.Drawing.Icon? LoadEmbeddedIcon(string resourceName)
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return null;
            return new System.Drawing.Icon(stream);
        }
        catch
        {
            return null;
        }
    }
}
