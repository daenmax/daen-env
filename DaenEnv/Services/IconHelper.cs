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
