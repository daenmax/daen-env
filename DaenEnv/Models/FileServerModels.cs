namespace DaenEnv.Models;

/// <summary>
/// 文件服务器（FTP / WebDAV）用户账号。
/// 密码以明文保存在本地配置文件中（与 FTP/HTTP Basic 认证需要校验明文密码一致）。
/// </summary>
public sealed class FileServerUser
{
    /// <summary>用户名（登录账号）</summary>
    public string Username { get; set; } = "";

    /// <summary>密码</summary>
    public string Password { get; set; } = "";

    /// <summary>
    /// 用户根目录（相对于服务器根目录），"/" 表示服务器根目录本身，
    /// "/public" 表示服务器根目录下的 public 子目录。
    /// </summary>
    public string RootDirectory { get; set; } = FileServerDefaults.DefaultUserRootDirectory;

    /// <summary>是否拥有写入权限（上传 / 删除 / 重命名 / 新建目录等）</summary>
    public bool CanWrite { get; set; } = true;

    /// <summary>账号是否启用</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>复制一份，避免编辑弹窗直接修改正在使用的配置对象</summary>
    public FileServerUser Clone() => new()
    {
        Username = Username,
        Password = Password,
        RootDirectory = RootDirectory,
        CanWrite = CanWrite,
        Enabled = Enabled
    };
}

/// <summary>FTP 服务配置（保存到 &lt;数据目录&gt;\config\ftp.json）</summary>
public sealed class FtpConfig
{
    public int Port { get; set; } = FtpDefaults.DefaultPort;
    public string BindAddress { get; set; } = FtpDefaults.DefaultBindAddress;

    /// <summary>是否同时监听 IPv6 地址（如 127.0.0.1 叠加 ::1、0.0.0.0 叠加 ::）</summary>
    public bool BindIpv6 { get; set; } = false;

    /// <summary>根目录绝对路径；留空使用默认目录</summary>
    public string RootDirectory { get; set; } = "";

    public int MaxConnections { get; set; } = FtpDefaults.DefaultMaxConnections;

    /// <summary>空闲超时（秒），0 表示不限制</summary>
    public int IdleTimeoutSeconds { get; set; } = FtpDefaults.DefaultIdleTimeoutSeconds;

    /// <summary>被动模式（PASV）端口范围</summary>
    public int PasvMinPort { get; set; } = FtpDefaults.DefaultPasvMinPort;
    public int PasvMaxPort { get; set; } = FtpDefaults.DefaultPasvMaxPort;

    public List<FileServerUser> Users { get; set; } = new();
}

/// <summary>WebDAV 服务配置（保存到 &lt;数据目录&gt;\config\webdav.json）</summary>
public sealed class WebDavConfig
{
    public int Port { get; set; } = WebDavDefaults.DefaultPort;
    public string BindAddress { get; set; } = WebDavDefaults.DefaultBindAddress;

    /// <summary>是否同时监听 IPv6 地址</summary>
    public bool BindIpv6 { get; set; } = false;

    /// <summary>访问路径前缀（URL 路径），默认 /webdav；填 / 表示根路径</summary>
    public string PathPrefix { get; set; } = WebDavDefaults.DefaultPathPrefix;

    /// <summary>根目录绝对路径；留空使用默认目录</summary>
    public string RootDirectory { get; set; } = "";

    /// <summary>是否允许匿名只读访问（无需账号密码，仅可读取和列出目录）</summary>
    public bool AllowAnonymousReadOnly { get; set; } = false;

    public List<FileServerUser> Users { get; set; } = new();
}

/// <summary>文件服务器公共默认值与约束</summary>
public static class FileServerDefaults
{
    public const string DefaultUsername = "admin";
    public const string DefaultPassword = "admin";
    public const string DefaultUserRootDirectory = "/";
    public const int MinPort = 1;
    public const int MaxPort = 65535;

    public const string BindLocalhostIpv4 = "127.0.0.1";
    public const string BindLocalhostName = "localhost";
    public const string BindAll = "0.0.0.0";
}

/// <summary>FTP 默认值与约束</summary>
public static class FtpDefaults
{
    public const int DefaultPort = 21;
    public const string DefaultBindAddress = FileServerDefaults.BindLocalhostIpv4;
    public const int DefaultMaxConnections = 50;
    public const int MinMaxConnections = 1;
    public const int MaxMaxConnections = 1000;
    public const int DefaultIdleTimeoutSeconds = 300;
    public const int MinIdleTimeoutSeconds = 0;
    public const int MaxIdleTimeoutSeconds = 86400;
    public const int DefaultPasvMinPort = 50000;
    public const int DefaultPasvMaxPort = 50100;
    public const string ConfigFileName = "ftp.json";
    public const string LogFileName = "ftp.log";
    public const string RootFolderName = "ftp";
    public const string RootSubFolderName = "root";
}

/// <summary>WebDAV 默认值与约束</summary>
public static class WebDavDefaults
{
    public const int DefaultPort = 8080;
    public const string DefaultBindAddress = FileServerDefaults.BindLocalhostIpv4;
    public const string DefaultPathPrefix = "/webdav";
    public const string ConfigFileName = "webdav.json";
    public const string LogFileName = "webdav.log";
    public const string RootFolderName = "webdav";
    public const string RootSubFolderName = "root";
}
