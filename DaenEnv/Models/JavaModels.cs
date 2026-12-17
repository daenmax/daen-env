namespace DaenEnv.Models;

/// <summary>java.json 根对象</summary>
public sealed class JavaCatalog
{
    public List<JavaVendor> Java { get; set; } = new();
}

/// <summary>一个 Java 厂商（OpenJDK JDK / Oracle JDK / Azul Zulu）</summary>
public sealed class JavaVendor
{
    /// <summary>厂商显示名（与 java.json 中的 name 一致）</summary>
    public string Name { get; set; } = "";

    /// <summary>可下载版本列表（顺序即界面展示顺序）</summary>
    public List<JavaDownload> Downloads { get; set; } = new();
}

/// <summary>一个可下载的 Java 版本</summary>
public sealed class JavaDownload
{
    /// <summary>版本号（如 27.0.1.1、1.8.0_511）</summary>
    public string Version { get; set; } = "";

    /// <summary>下载地址（原始地址，不包含 GitHub 加速前缀）</summary>
    public string Url { get; set; } = "";

    /// <summary>文件大小（字节；java.json 中补充，缺失时为 0，运行时用 HEAD 获取）</summary>
    public long Size { get; set; }

    /// <summary>从 URL 推导出的文件名（如 jdk-8u511-windows-x64.zip）</summary>
    public string FileName
    {
        get
        {
            try
            {
                var path = new Uri(Url).AbsolutePath;
                return Path.GetFileName(path);
            }
            catch
            {
                return "";
            }
        }
    }
}

/// <summary>本地扫描到的已安装 JDK</summary>
public sealed class InstalledJava
{
    /// <summary>对应 java.json 中的版本号</summary>
    public string Version { get; set; } = "";

    /// <summary>厂商名称</summary>
    public string VendorName { get; set; } = "";

    /// <summary>解压后的 JDK 目录（如 C:\Program Files\Java\jdk-21.0.2）</summary>
    public string InstallPath { get; set; } = "";

    /// <summary>安装目录中的 zip 文件路径（存在时才有值）</summary>
    public string ZipPath { get; set; } = "";

    /// <summary>是否为当前默认（JAVA_HOME 指向此目录）</summary>
    public bool IsDefault { get; set; }

    /// <summary>release 文件中的实际 Java 版本（如 21.0.2）</summary>
    public string JavaVersion { get; set; } = "";

    /// <summary>发行商 / 实现厂商（release IMPLEMENTOR 或厂商名）</summary>
    public string Implementor { get; set; } = "";

    /// <summary>平台架构（如 x86_64 / amd64）</summary>
    public string Platform { get; set; } = "";

    /// <summary>安装时间（目录创建时间）</summary>
    public string InstalledAt { get; set; } = "";

    /// <summary>net.properties 路径（JDK 9+ 为 conf\net.properties，JDK 8 为 jre\lib\net.properties）</summary>
    public string NetPropertiesPath { get; set; } = "";
}
