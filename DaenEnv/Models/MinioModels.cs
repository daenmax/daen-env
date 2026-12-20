namespace DaenEnv.Models;

/// <summary>
/// MinIO 服务配置（保存到 &lt;数据目录&gt;\config\minio.json）。
/// 密码明文保存（启动进程时通过环境变量 MINIO_ROOT_USER / MINIO_ROOT_PASSWORD 传入）。
/// </summary>
public sealed class MinioConfig
{
    /// <summary>监听地址（127.0.0.1 / localhost / 0.0.0.0 / 局域网 IP）</summary>
    public string BindAddress { get; set; } = MinioDefaults.DefaultBindAddress;

    /// <summary>S3 API 端口（默认 9000）</summary>
    public int ApiPort { get; set; } = MinioDefaults.DefaultApiPort;

    /// <summary>Web 控制台端口（默认 9001）</summary>
    public int ConsolePort { get; set; } = MinioDefaults.DefaultConsolePort;

    /// <summary>数据目录（绝对路径；留空使用默认数据目录）</summary>
    public string DataDirectory { get; set; } = "";

    /// <summary>访问账号（Root User，对应 MINIO_ROOT_USER）</summary>
    public string AccessKey { get; set; } = MinioDefaults.DefaultAccessKey;

    /// <summary>访问密钥（Root Password，对应 MINIO_ROOT_PASSWORD）</summary>
    public string SecretKey { get; set; } = MinioDefaults.DefaultSecretKey;

    /// <summary>复制一份，避免编辑/启动过程直接修改正在使用的配置对象</summary>
    public MinioConfig Clone() => new()
    {
        BindAddress = BindAddress,
        ApiPort = ApiPort,
        ConsolePort = ConsolePort,
        DataDirectory = DataDirectory,
        AccessKey = AccessKey,
        SecretKey = SecretKey
    };
}

/// <summary>本地扫描到的已安装 MinIO 信息</summary>
public sealed class InstalledMinio
{
    /// <summary>版本（RELEASE.xxxx）</summary>
    public string Version { get; set; } = "";

    /// <summary>安装目录（&lt;安装根目录&gt;\&lt;版本&gt;）</summary>
    public string InstallPath { get; set; } = "";

    /// <summary>minio.exe 路径</summary>
    public string ExePath { get; set; } = "";

    /// <summary>是否正在运行</summary>
    public bool IsRunning { get; set; }

    /// <summary>安装时间文本（yyyy-MM-dd HH:mm）</summary>
    public string InstalledAt { get; set; } = "";
}

/// <summary>MinIO 模块默认值与固定版本（禁止业务代码散落硬编码）</summary>
public static class MinioDefaults
{
    /// <summary>
    /// 固定支持的 MinIO 版本：阉割版之前保留完整旧版控制台的最后一个版本。
    /// 不提供版本升级/选择，避免升级到控制台被精简的新版本。
    /// </summary>
    public const string Version = "RELEASE.2025-04-22T22-12-26Z";

    /// <summary>官方 GitHub Release 下载地址（可经代理 / GitHub 加速规则处理）</summary>
    public const string DownloadUrl =
        "https://github.com/minio/minio/releases/download/RELEASE.2025-04-22T22-12-26Z/minio.windows-amd64.RELEASE.2025-04-22T22-12-26Z.exe";

    /// <summary>下载到 temp 目录时使用的文件名</summary>
    public const string DownloadFileName =
        "minio.windows-amd64.RELEASE.2025-04-22T22-12-26Z.exe";

    /// <summary>安装后的可执行文件名</summary>
    public const string ExeName = "minio.exe";

    /// <summary>协议/服务显示名</summary>
    public const string ProtocolName = "MinIO";

    /// <summary>官网地址</summary>
    public const string WebsiteUrl = "https://min.io/";

    /// <summary>安装根目录默认名称（exe 同级 Extensions\MinIO）</summary>
    public const string InstallDirName = "MinIO";

    /// <summary>配置文件名称（&lt;数据目录&gt;\config\minio.json）</summary>
    public const string ConfigFileName = "minio.json";

    /// <summary>日志文件名称（&lt;数据目录&gt;\logs\minio.log）</summary>
    public const string LogFileName = "minio.log";

    /// <summary>默认数据目录名称（位于 MinIO 安装目录下）</summary>
    public const string DataDirName = "data";

    /// <summary>默认配置目录名称（位于 MinIO 安装目录下）</summary>
    public const string ConfigDirName = "config";

    /// <summary>默认日志目录名称（位于 MinIO 安装目录下）</summary>
    public const string LogsDirName = "logs";

    public const int DefaultApiPort = 9000;
    public const int DefaultConsolePort = 9001;
    public const int MinPort = 1;
    public const int MaxPort = 65535;

    public const string DefaultBindAddress = "127.0.0.1";
    public const string BindLocalhostName = "localhost";
    public const string BindAll = "0.0.0.0";

    public const string DefaultAccessKey = "minioadmin";
    public const string DefaultSecretKey = "minioadmin";

    /// <summary>MinIO 要求 Root User 至少 3 个字符</summary>
    public const int MinAccessKeyLength = 3;

    /// <summary>MinIO 要求 Root Password 至少 8 个字符</summary>
    public const int MinSecretKeyLength = 8;
}
