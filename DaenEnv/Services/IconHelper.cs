using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Win32;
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
    public const string IconMinioResource = "DaenEnv.Assets.icons.ic_minio.png";
    public const string IconNginxSubResource = "DaenEnv.Assets.icons.ic_nginx_sub.png";
    public const string IconSiteResource = "DaenEnv.Assets.icons.ic_site.png";

    private const string AppUserModelIdRegistryPath = @"Software\Classes\AppUserModelId";
    private const string GeneratedAumidPrefix = "NotifyIconGeneratedAumid_";
    private const int DefaultNotificationIconSize = 38;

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

    /// <summary>
    /// 刷新 Windows 为托盘/气泡通知生成的 AUMID 应用图标缓存：
    /// Windows 首次显示 Shell_NotifyIcon 通知时，会把当时的应用图标缓存到
    /// %TEMP%\NotifyIconGeneratedAumid_*.png，并在 HKCU\Software\Classes\AppUserModelId
    /// 下登记 DisplayName 与 IconUri。软件升级替换 exe 后这份缓存不会自动更新，
    /// 导致更新完成等通知里仍然显示旧 Logo；启动时用当前内嵌 Logo 覆写缓存文件即可。
    /// </summary>
    public static void RefreshNotificationIconCache()
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(AppUserModelIdRegistryPath, writable: false);
            if (root == null) return;

            foreach (var subName in root.GetSubKeyNames())
            {
                if (!subName.StartsWith(GeneratedAumidPrefix, StringComparison.OrdinalIgnoreCase)) continue;

                string? displayName;
                string? iconUri;
                using (var key = root.OpenSubKey(subName, writable: false))
                {
                    if (key == null) continue;
                    displayName = key.GetValue("DisplayName") as string;
                    iconUri = key.GetValue("IconUri") as string;
                }

                // 只处理本应用的通知缓存，避免影响其他软件
                if (!string.Equals(displayName?.Trim(), AppInfoService.AppName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrWhiteSpace(iconUri)) continue;

                var cachePath = iconUri.Trim();
                if (!Path.IsPathRooted(cachePath)) continue;

                var width = DefaultNotificationIconSize;
                var height = DefaultNotificationIconSize;
                TryReadPngSize(cachePath, ref width, ref height);

                var bytes = RenderLogoPng(width, height);
                if (bytes == null) continue;
                var directory = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllBytes(cachePath, bytes);
            }
        }
        catch
        {
            // 刷新失败不影响其它功能
        }
    }

    /// <summary>从已有 PNG 缓存读取宽高，保持与系统生成尺寸一致</summary>
    private static void TryReadPngSize(string path, ref int width, ref int height)
    {
        try
        {
            if (!File.Exists(path)) return;
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[24];
            if (stream.Read(header) != 24) return;
            if (header[0] != 0x89 || header[1] != 0x50 || header[2] != 0x4E || header[3] != 0x47) return;
            var w = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
            var h = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
            if (w is > 0 and <= 512) width = w;
            if (h is > 0 and <= 512) height = h;
        }
        catch
        {
            // 使用默认尺寸
        }
    }

    /// <summary>把内嵌 logo_64.png 渲染为指定尺寸的 PNG 字节</summary>
    private static byte[]? RenderLogoPng(int width, int height)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(LogoPngResource);
            if (stream == null) return null;
            using var source = new System.Drawing.Bitmap(stream);
            using var output = new System.Drawing.Bitmap(
                width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var graphics = System.Drawing.Graphics.FromImage(output))
            {
                graphics.Clear(System.Drawing.Color.Transparent);
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                graphics.DrawImage(source, new System.Drawing.Rectangle(0, 0, width, height));
            }
            using var memory = new MemoryStream();
            output.Save(memory, System.Drawing.Imaging.ImageFormat.Png);
            return memory.ToArray();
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
