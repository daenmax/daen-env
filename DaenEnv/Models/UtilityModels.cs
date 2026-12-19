namespace DaenEnv.Models;

/// <summary>HOST 备份文件信息（保存在数据目录 hosts 文件夹，文件名 hosts_备份名）</summary>
public sealed class HostsBackupInfo
{
    public string Name { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public long Size { get; set; }
}

/// <summary>当前全局 Git 身份（读取自 ~/.gitconfig 的 [user] 段）</summary>
public sealed class GitGlobalIdentity
{
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    /// <summary>本软件写入的 HostName（git 不识别该键，仅用于区分不同平台身份）</summary>
    public string HostName { get; set; } = "";
    public bool HasHostName { get; set; }
}

/// <summary>一个 Git 身份（从 ~/.ssh/config 的 Host 块 + 对应公钥注释中的邮箱解析得到）</summary>
public sealed class GitIdentityInfo
{
    /// <summary>Host 块在 ssh config 中的起始行（用于定位修改/删除）</summary>
    public int BlockIndex { get; set; }
    /// <summary>Host 别名（如 gitee.com / github.com）</summary>
    public string HostAlias { get; set; } = "";
    /// <summary>HostName（如 gitee.com / 172.16.111.14）</summary>
    public string HostName { get; set; } = "";
    /// <summary>用户名（ssh config User，同时作为 Git user.name）</summary>
    public string UserName { get; set; } = "";
    /// <summary>邮箱（来自 IdentityFile 对应 .pub 文件末尾注释）</summary>
    public string Email { get; set; } = "";
    /// <summary>私钥文件绝对路径</summary>
    public string IdentityFile { get; set; } = "";
    /// <summary>私钥文件名</summary>
    public string KeyName { get; set; } = "";
    /// <summary>是否为当前默认（全局）身份</summary>
    public bool IsDefault { get; set; }
    public string DisplayText => $"{UserName} <{Email}>";
}

/// <summary>新增 Git 身份请求</summary>
public sealed class GitIdentityCreateRequest
{
    public string UserName { get; set; } = "";
    public string Email { get; set; } = "";
    public string HostAlias { get; set; } = "";
    public string HostName { get; set; } = "";
    /// <summary>true = 创建新的 SSH 公私钥；false = 关联已有 SSH 公私钥</summary>
    public bool CreateNewKey { get; set; } = true;
    /// <summary>创建密钥时的自定义文件名（可留空自动生成）</summary>
    public string KeyName { get; set; } = "";
    public string KeyType { get; set; } = "ed25519";
    public string Passphrase { get; set; } = "";
    /// <summary>关联已有密钥时的密钥名（~/.ssh 下的文件名）</summary>
    public string ExistingKeyName { get; set; } = "";
}

/// <summary>修改 Git 身份请求</summary>
public sealed class GitIdentityEditRequest
{
    public string UserName { get; set; } = "";
    public string Email { get; set; } = "";
    public string HostAlias { get; set; } = "";
    public string HostName { get; set; } = "";
    /// <summary>使用的 SSH 密钥名（可切换为已有密钥）</summary>
    public string KeyName { get; set; } = "";
}

/// <summary>创建 SSH 密钥对时提交的信息</summary>
public sealed class SshKeyCreateRequest
{
    /// <summary>密钥文件名（保存到 ~/.ssh/&lt;Name&gt;）</summary>
    public string Name { get; set; } = "";
    /// <summary>密钥类型：ed25519 / rsa</summary>
    public string KeyType { get; set; } = "ed25519";
    /// <summary>注释（通常为邮箱或用途说明）</summary>
    public string Comment { get; set; } = "";
    /// <summary>私钥密码短语（可留空）</summary>
    public string Passphrase { get; set; } = "";
}

/// <summary>SSH 公私钥对信息（~/.ssh 下）</summary>
public sealed class SshKeyInfo
{
    public string Name { get; set; } = "";
    public string PrivateKeyPath { get; set; } = "";
    public string PublicKeyPath { get; set; } = "";
    public string KeyType { get; set; } = "";
    public string Comment { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string HostAlias { get; set; } = "";
}

/// <summary>项目文件夹当前 Git 身份信息（直接读取 .git\config）</summary>
public sealed class GitProjectIdentityInfo
{
    public string FolderPath { get; set; } = "";
    public string ConfigPath { get; set; } = "";
    public bool IsGitRepo { get; set; }
    public bool UsesPrivateIdentity { get; set; }
    public string EffectiveName { get; set; } = "";
    public string EffectiveEmail { get; set; } = "";
    public string LocalName { get; set; } = "";
    public string LocalEmail { get; set; } = "";
    public string GlobalName { get; set; } = "";
    public string GlobalEmail { get; set; } = "";
    public string GlobalHostName { get; set; } = "";
    public string MatchedIdentityHost { get; set; } = "";
    public string Error { get; set; } = "";
}

/// <summary>本地代理协议</summary>
public enum LocalProxyProtocol
{
    /// <summary>HTTP 代理（支持 CONNECT 隧道）</summary>
    Http,

    /// <summary>SOCKS5 代理</summary>
    Socks5
}

/// <summary>本地代理监听配置</summary>
public sealed class LocalProxyConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public LocalProxyProtocol Protocol { get; set; } = LocalProxyProtocol.Http;
    public string ListenAddress { get; set; } = LocalProxyDefaults.DefaultListenAddress;
    public int ListenPort { get; set; } = LocalProxyDefaults.DefaultHttpPort;

    /// <summary>是否要求客户端用户名密码认证</summary>
    public bool RequireAuth { get; set; } = false;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>是否把请求转发给上级代理</summary>
    public bool UpstreamEnabled { get; set; } = false;
    public LocalProxyProtocol UpstreamProtocol { get; set; } = LocalProxyProtocol.Http;
    public string UpstreamHost { get; set; } = "";
    public int UpstreamPort { get; set; } = 0;
    public string UpstreamUsername { get; set; } = "";
    public string UpstreamPassword { get; set; } = "";

    public LocalProxyConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        Protocol = Protocol,
        ListenAddress = ListenAddress,
        ListenPort = ListenPort,
        RequireAuth = RequireAuth,
        Username = Username,
        Password = Password,
        UpstreamEnabled = UpstreamEnabled,
        UpstreamProtocol = UpstreamProtocol,
        UpstreamHost = UpstreamHost,
        UpstreamPort = UpstreamPort,
        UpstreamUsername = UpstreamUsername,
        UpstreamPassword = UpstreamPassword
    };
}

/// <summary>本地代理配置存储文件（data/config/localproxy.json）</summary>
public sealed class LocalProxyStore
{
    public List<LocalProxyConfig> Proxies { get; set; } = new();
}

/// <summary>本地代理默认值与约束</summary>
public static class LocalProxyDefaults
{
    public const string DefaultListenAddress = "127.0.0.1";
    public const int DefaultHttpPort = 8888;
    public const int DefaultSocks5Port = 1080;
    public const int MinPort = 1;
    public const int MaxPort = 65535;
    public const string HttpScheme = "http";
    public const string Socks5Scheme = "socks5";
}

/// <summary>端口转发协议类型</summary>
public enum PortForwardProtocol
{
    /// <summary>TCP</summary>
    Tcp,

    /// <summary>UDP</summary>
    Udp
}

/// <summary>端口转发规则</summary>
public sealed class PortForwardRule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ListenAddress { get; set; } = PortForwardDefaults.DefaultListenAddress;
    public int ListenPort { get; set; } = PortForwardDefaults.DefaultListenPort;
    public PortForwardProtocol Protocol { get; set; } = PortForwardProtocol.Tcp;
    public string TargetAddress { get; set; } = PortForwardDefaults.DefaultTargetAddress;
    public int TargetPort { get; set; } = PortForwardDefaults.DefaultTargetPort;

    public PortForwardRule Clone() => new()
    {
        Id = Id,
        Name = Name,
        ListenAddress = ListenAddress,
        ListenPort = ListenPort,
        Protocol = Protocol,
        TargetAddress = TargetAddress,
        TargetPort = TargetPort
    };
}

/// <summary>端口转发规则存储文件（data/config/portforward.json）</summary>
public sealed class PortForwardStore
{
    public List<PortForwardRule> Rules { get; set; } = new();
}

/// <summary>端口转发默认值与约束</summary>
public static class PortForwardDefaults
{
    public const string DefaultListenAddress = "127.0.0.1";
    public const int DefaultListenPort = 8080;
    public const string DefaultTargetAddress = "127.0.0.1";
    public const int DefaultTargetPort = 8081;
    public const int MinPort = 1;
    public const int MaxPort = 65535;
    public const int MaxLogLinesPerRule = 400;
    public const int MaxLogChars = 120000;
}

/// <summary>端口扫描结果</summary>
public sealed class PortScanResult
{
    public string Target { get; set; } = "";
    public string ResolvedAddress { get; set; } = "";
    public int StartPort { get; set; }
    public int EndPort { get; set; }
    public List<int> OpenPorts { get; set; } = new();
    public TimeSpan Elapsed { get; set; }
    public string Error { get; set; } = "";
    public bool Cancelled { get; set; }
}

/// <summary>端口占用信息（端口检测结果）</summary>
public sealed class PortUsageInfo
{
    public string Protocol { get; set; } = "";
    public string LocalAddress { get; set; } = "";
    public int LocalPort { get; set; }
    public string State { get; set; } = "";
    public int Pid { get; set; }
    public string ProcessName { get; set; } = "";
    public string ProcessPath { get; set; } = "";
    public string StartTime { get; set; } = "";
    public string MemoryText { get; set; } = "";
    public string ProcessError { get; set; } = "";
}

/// <summary>node_modules 删除进度</summary>
public sealed class NodeModulesDeleteProgress
{
    public int DeletedFiles { get; set; }
    public int DeletedDirectories { get; set; }
    public string CurrentPath { get; set; } = "";
}

/// <summary>node_modules 删除结果</summary>
public sealed class NodeModulesDeleteResult
{
    public bool Success { get; set; }
    public int DeletedFiles { get; set; }
    public int DeletedDirectories { get; set; }
    public List<string> Errors { get; set; } = new();
    public TimeSpan Elapsed { get; set; }
}
