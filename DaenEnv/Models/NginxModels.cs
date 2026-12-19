using System.Text.Json.Serialization;

namespace DaenEnv.Models;

/// <summary>
/// web.json 根对象：Web 服务器分类下的可下载软件目录。
/// 当前包含 Nginx：版本号 -> 下载地址。
/// </summary>
public sealed class WebCatalog
{
    /// <summary>Nginx：版本号 -> 下载地址</summary>
    [JsonPropertyName("Nginx")]
    public Dictionary<string, string> Nginx { get; set; } = new();
}

/// <summary>一个可下载的 Nginx 版本（由 web.json 解析得到）</summary>
public sealed class NginxDownload
{
    public string Version { get; set; } = "";

    /// <summary>下载地址（原始地址，不包含 GitHub 加速前缀）</summary>
    public string Url { get; set; } = "";

    /// <summary>从 URL 推导出的文件名（如 nginx-1.31.11.zip）</summary>
    public string FileName
    {
        get
        {
            try { return Path.GetFileName(new Uri(Url).AbsolutePath); }
            catch { return ""; }
        }
    }
}

/// <summary>本地扫描到的已安装 Nginx 实例</summary>
public sealed class InstalledNginx
{
    public string Version { get; set; } = "";
    public string InstallPath { get; set; } = "";

    /// <summary>是否正在运行</summary>
    public bool IsRunning { get; set; }

    /// <summary>主配置路径（conf\nginx.conf）</summary>
    public string ConfigPath { get; set; } = "";

    /// <summary>错误日志路径（logs\error.log）</summary>
    public string LogPath { get; set; } = "";

    /// <summary>已配置的站点数量</summary>
    public int SiteCount { get; set; }

    /// <summary>启用中的站点数量</summary>
    public int EnabledSiteCount { get; set; }

    /// <summary>站点使用的监听端口摘要（如 80, 8080）</summary>
    public string Ports { get; set; } = "";

    /// <summary>安装时间文本（yyyy-MM-dd HH:mm）</summary>
    public string InstalledAt { get; set; } = "";

    /// <summary>安装来源显示文案</summary>
    public string Source { get; set; } = "";
}

/// <summary>站点类型（建站页面的横向分类）</summary>
public enum NginxSiteKind
{
    /// <summary>反向代理</summary>
    ReverseProxy,

    /// <summary>静态网站</summary>
    StaticWebsite
}

/// <summary>站点状态</summary>
public enum NginxSiteState
{
    /// <summary>启用</summary>
    Enabled,

    /// <summary>停用</summary>
    Disabled
}

/// <summary>站点使用 IP 还是域名作为访问入口</summary>
public enum NginxSiteBindMode
{
    /// <summary>IP（默认）</summary>
    Ip,

    /// <summary>域名（支持多个，可同步 hosts）</summary>
    Domain
}

/// <summary>反向代理协议类型</summary>
public enum NginxProxyType
{
    /// <summary>HTTP</summary>
    Http,

    /// <summary>WebSocket</summary>
    WebSocket
}

/// <summary>Location 类型</summary>
public enum NginxLocationType
{
    /// <summary>静态文件</summary>
    StaticFiles,

    /// <summary>反向代理</summary>
    ReverseProxy,

    /// <summary>重定向</summary>
    Redirect
}

/// <summary>Location 目录指向方式</summary>
public enum NginxRootMode
{
    /// <summary>无（不额外指定目录）</summary>
    None,

    /// <summary>root 指令</summary>
    Root,

    /// <summary>alias 指令</summary>
    Alias
}

/// <summary>Nginx 站点（每个站点对应一个独立的 .conf 文件）</summary>
public sealed class NginxSite
{
    /// <summary>站点唯一 ID（同时作为 conf 文件名）</summary>
    public string Id { get; set; } = "";

    /// <summary>站点类型：反向代理 / 静态网站</summary>
    public NginxSiteKind Kind { get; set; } = NginxSiteKind.ReverseProxy;

    /// <summary>访问入口：IP 或域名</summary>
    public NginxSiteBindMode BindMode { get; set; } = NginxSiteBindMode.Ip;

    /// <summary>IP 模式下的绑定地址（127.0.0.1 / 局域网 IP / 0.0.0.0）</summary>
    public string BindIp { get; set; } = NginxDefaults.DefaultBindIp;

    /// <summary>域名模式下的域名列表（支持多个，换行/逗号/空格分隔）</summary>
    public string Domains { get; set; } = "";

    /// <summary>域名模式下是否同步写入系统 hosts 文件</summary>
    public bool SyncHost { get; set; } = false;

    /// <summary>是否同时监听 IPv6</summary>
    public bool Ipv6 { get; set; } = false;

    /// <summary>监听端口</summary>
    public int Port { get; set; } = NginxDefaults.DefaultPort;

    /// <summary>
    /// 匹配路径：反向代理为 location 匹配路径；
    /// 静态网站为监听路径（URL 前缀）。
    /// </summary>
    public string MatchPath { get; set; } = NginxDefaults.DefaultMatchPath;

    /// <summary>反向代理转发地址</summary>
    public string ForwardUrl { get; set; } = "";

    /// <summary>反向代理类型（HTTP / WebSocket）</summary>
    public NginxProxyType ProxyType { get; set; } = NginxProxyType.Http;

    /// <summary>超时时间（秒）</summary>
    public int TimeoutSeconds { get; set; } = NginxDefaults.DefaultTimeoutSeconds;

    /// <summary>静态网站根目录</summary>
    public string RootDirectory { get; set; } = "";

    /// <summary>静态网站首页文件列表（空格分隔）</summary>
    public string IndexFiles { get; set; } = NginxDefaults.DefaultIndexFiles;

    /// <summary>备注</summary>
    public string Remarks { get; set; } = "";

    /// <summary>状态：启用 / 停用</summary>
    public NginxSiteState State { get; set; } = NginxSiteState.Enabled;

    /// <summary>静态网站的子 Location 列表</summary>
    public List<NginxLocation> Locations { get; set; } = new();

    /// <summary>显示用入口（域名列表或 IP）</summary>
    [JsonIgnore]
    public string DisplayHost => BindMode == NginxSiteBindMode.Domain
        ? NginxModelHelpers.FormatDomainDisplay(Domains)
        : BindIp;

    /// <summary>深拷贝（避免编辑弹窗直接改到列表中的数据）</summary>
    public NginxSite Clone() => new()
    {
        Id = Id,
        Kind = Kind,
        BindMode = BindMode,
        BindIp = BindIp,
        Domains = Domains,
        SyncHost = SyncHost,
        Ipv6 = Ipv6,
        Port = Port,
        MatchPath = MatchPath,
        ForwardUrl = ForwardUrl,
        ProxyType = ProxyType,
        TimeoutSeconds = TimeoutSeconds,
        RootDirectory = RootDirectory,
        IndexFiles = IndexFiles,
        Remarks = Remarks,
        State = State,
        Locations = Locations.Select(l => l.Clone()).ToList()
    };
}

/// <summary>静态网站下的一个 Location 配置</summary>
public sealed class NginxLocation
{
    /// <summary>Location 唯一 ID</summary>
    public string Id { get; set; } = "";

    /// <summary>是否自定义完整 location 配置（true 时忽略其他结构化字段）</summary>
    public bool IsCustom { get; set; } = false;

    /// <summary>匹配路径（如 /、/prod-api/）</summary>
    public string MatchPath { get; set; } = "/";

    /// <summary>类型：静态文件 / 反向代理 / 重定向</summary>
    public NginxLocationType Type { get; set; } = NginxLocationType.StaticFiles;

    /// <summary>目录指向：无 / root / alias</summary>
    public NginxRootMode RootMode { get; set; } = NginxRootMode.None;

    /// <summary>目录路径（RootMode 非 None 时使用）</summary>
    public string RootPath { get; set; } = "";

    /// <summary>try_files 内容</summary>
    public string TryFiles { get; set; } = "";

    /// <summary>反向代理转发地址</summary>
    public string ForwardUrl { get; set; } = "";

    /// <summary>重定向目标地址</summary>
    public string RedirectUrl { get; set; } = "";

    /// <summary>重定向状态码（301 / 302）</summary>
    public int RedirectCode { get; set; } = NginxDefaults.DefaultRedirectCode;

    /// <summary>自定义 location 完整配置文本</summary>
    public string CustomConfig { get; set; } = "";

    /// <summary>备注（仅用于界面展示，不写入配置）</summary>
    public string Remarks { get; set; } = "";

    public NginxLocation Clone() => new()
    {
        Id = Id,
        IsCustom = IsCustom,
        MatchPath = MatchPath,
        Type = Type,
        RootMode = RootMode,
        RootPath = RootPath,
        TryFiles = TryFiles,
        ForwardUrl = ForwardUrl,
        RedirectUrl = RedirectUrl,
        RedirectCode = RedirectCode,
        CustomConfig = CustomConfig,
        Remarks = Remarks
    };
}

/// <summary>某个 Nginx 实例的站点数据文件（conf\daen-env\sites.json）</summary>
public sealed class NginxSiteStore
{
    public List<NginxSite> Sites { get; set; } = new();
}

/// <summary>Nginx 模型辅助方法</summary>
public static class NginxModelHelpers
{
    /// <summary>把域名列表文本（换行/逗号/空格分隔）拆分为域名数组</summary>
    public static List<string> SplitDomains(string? raw)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return result;
        foreach (var token in raw.Split(
                     new[] { ',', '，', ';', '；', ' ', '\t', '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var value = token.Trim();
            if (value.Length == 0) continue;
            if (!result.Any(d => d.Equals(value, StringComparison.OrdinalIgnoreCase)))
                result.Add(value);
        }
        return result;
    }

    /// <summary>域名列表的紧凑显示文本</summary>
    public static string FormatDomainDisplay(string? raw)
    {
        var domains = SplitDomains(raw);
        return domains.Count == 0 ? "-" : string.Join(", ", domains);
    }
}

/// <summary>Nginx 模块默认值与约束（禁止业务代码散落硬编码）</summary>
public static class NginxDefaults
{
    public const int DefaultPort = 80;
    public const int MinPort = 1;
    public const int MaxPort = 65535;

    public const string DefaultBindIp = "127.0.0.1";
    public const string DefaultBindAll = "0.0.0.0";
    public const string DefaultMatchPath = "/";
    public const string DefaultIndexFiles = "index.html index.htm";
    public const int DefaultTimeoutSeconds = 60;
    public const int MinTimeoutSeconds = 0;
    public const int MaxTimeoutSeconds = 86400;
    public const string DefaultForwardUrl = "http://127.0.0.1:8080";

    public const int DefaultRedirectCode = 302;
    public const int RedirectCodeMovedPermanently = 301;
    public const int RedirectCodeFound = 302;

    public const string PresetSpaMatchPath = "/";
    public const string PresetSpaTryFiles = "$uri $uri/ /index.html";
    public const string PresetProxyMatchPath = "/prod-api/";
    public const string PresetProxyForwardUrl = "http://127.0.0.1:8080/";

    public const string ConfigFileName = "nginx.conf";
    public const string ExeName = "nginx.exe";
    public const string ManagedDirName = "daen-env";
    public const string SitesFileName = "sites.json";
    public const string SiteConfDirName = "sites";
    public const string IncludeFileName = "sites.inc";
    public const string OriginalConfigBackupName = "nginx.conf.daenenv.bak";
    public const string LogDirName = "logs";
    public const string LogFileName = "error.log";
    public const string HtmlDirName = "html";
    public const string WebsiteUrl = "https://nginx.org/";

    /// <summary>站点 conf 头部标记，用于识别本软件托管的配置</summary>
    public const string ManagedHeader = "# Managed by DaenEnv";

    /// <summary>hosts 同步行的标记前缀（后接 安装路径标识|站点ID）</summary>
    public const string HostsMarkerPrefix = "# DaenEnv-Nginx:";

    /// <summary>安装目录默认名</summary>
    public const string InstallDirName = "Nginx";
}
