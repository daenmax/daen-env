namespace DaenEnv.Models;

/// <summary>网络代理模式（设置-常规-代理）</summary>
public enum ProxyMode
{
    /// <summary>不使用代理（直连）</summary>
    None,

    /// <summary>使用系统代理设置（默认）</summary>
    System,

    /// <summary>使用 HTTP 代理（支持账号密码认证）</summary>
    Http,

    /// <summary>使用 SOCKS5 代理（支持账号密码认证）</summary>
    Socks5
}

/// <summary>应用更新渠道</summary>
public enum UpdateChannel
{
    /// <summary>GitHub 原始地址</summary>
    GitHubRaw,

    /// <summary>GitHub 代理（gh-proxy.org，默认）</summary>
    GitHubProxy
}

/// <summary>窗口材质</summary>
public enum BackdropKind
{
    /// <summary>亚克力</summary>
    Acrylic,

    /// <summary>云母</summary>
    Mica
}

/// <summary>应用主题</summary>
public enum ThemeMode
{
    /// <summary>跟随系统</summary>
    System,

    /// <summary>浅色</summary>
    Light,

    /// <summary>深色</summary>
    Dark
}

/// <summary>
/// 用户设置，序列化保存到 &lt;数据目录&gt;\config\settings.json。
/// 所有默认值集中在这里定义，禁止在业务代码里散落硬编码。
/// </summary>
public sealed class AppSettings
{
    // ===== 常规 =====

    /// <summary>界面语言显示名（"简体中文" / "English"；空 = 首次启动按系统语言判断）</summary>
    public string Language { get; set; } = "";

    /// <summary>代理模式（默认不使用代理由 GitHub 加速直连）</summary>
    public ProxyMode ProxyMode { get; set; } = ProxyMode.None;

    /// <summary>代理服务器地址（HTTP / SOCKS5 模式）</summary>
    public string ProxyHost { get; set; } = "";

    /// <summary>代理服务器端口（0 = 未设置）</summary>
    public int ProxyPort { get; set; } = 0;

    /// <summary>代理用户名（可选）</summary>
    public string ProxyUsername { get; set; } = "";

    /// <summary>代理密码（可选，明文保存在本机 settings.json）</summary>
    public string ProxyPassword { get; set; } = "";

    /// <summary>不使用代理时是否使用 GitHub 加速（默认勾选）</summary>
    public bool UseGitHubAccelerator { get; set; } = true;

    /// <summary>启动时自动检查更新</summary>
    public bool AutoCheckUpdate { get; set; } = true;

    /// <summary>发现新版本后自动下载（默认不勾选）</summary>
    public bool AutoDownloadUpdate { get; set; } = false;

    /// <summary>更新渠道（默认 GitHub 代理）</summary>
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.GitHubProxy;

    /// <summary>下载管理器最大同时下载数（默认 3，范围 1~10）</summary>
    public int MaxConcurrentDownloads { get; set; } = DefaultMaxConcurrentDownloads;

    /// <summary>退出软件时是否保留正在运行的服务（如 MySQL），默认保留</summary>
    public bool KeepServicesRunningOnExit { get; set; } = true;

    /// <summary>下载完成后自动执行安装（Java / MySQL / PostgreSQL / Redis），默认开启</summary>
    public bool AutoInstallAfterDownload { get; set; } = true;

    public const int DefaultMaxConcurrentDownloads = 3;
    public const int MinConcurrentDownloads = 1;
    public const int MaxConcurrentDownloadsLimit = 10;

    // ===== 外观 =====

    /// <summary>应用主题</summary>
    public ThemeMode Theme { get; set; } = ThemeMode.System;

    /// <summary>窗口材质</summary>
    public BackdropKind Backdrop { get; set; } = BackdropKind.Acrylic;

    /// <summary>自定义软件标题（留空使用默认 DaenEnv）</summary>
    public string CustomTitle { get; set; } = "";

    // ===== Java =====

    /// <summary>JDK 安装目录（OpenJDK / Oracle JDK / Azul Zulu 共用）</summary>
    public string JavaInstallDir { get; set; } = @"C:\Program Files\Java";

    // ===== MySQL =====

    /// <summary>
    /// MySQL 安装根目录（留空 = 默认 exe 同级目录下的 Extensions\MySQL，
    /// 由 MySqlService.ResolveInstallRoot 动态解析）
    /// </summary>
    public string MySqlInstallDir { get; set; } = "";

    /// <summary>PostgreSQL 安装根目录（留空 = 默认 exe 同级 Extensions\PostgreSQL）</summary>
    public string PostgreSqlInstallDir { get; set; } = "";

    /// <summary>Redis 安装根目录（留空 = 默认 exe 同级 Extensions\Redis）</summary>
    public string RedisInstallDir { get; set; } = "";

    /// <summary>Nginx 安装根目录（留空 = 默认 exe 同级 Extensions\Nginx）</summary>
    public string NginxInstallDir { get; set; } = "";

    /// <summary>MinIO 安装根目录（留空 = 默认 exe 同级 Extensions\MinIO）</summary>
    public string MinioInstallDir { get; set; } = "";

    // ===== 窗口状态 =====

    public double WindowWidth { get; set; } = DefaultWindowWidth;
    public double WindowHeight { get; set; } = DefaultWindowHeight;
    public int WindowX { get; set; } = NotSetPosition;
    public int WindowY { get; set; } = NotSetPosition;
    public double SettingsWindowWidth { get; set; } = DefaultSettingsWindowWidth;
    public double SettingsWindowHeight { get; set; } = DefaultSettingsWindowHeight;

    public const double DefaultWindowWidth = 1060;
    public const double DefaultWindowHeight = 720;
    public const double MinWindowWidth = 800;
    public const double MinWindowHeight = 560;
    public const double DefaultSettingsWindowWidth = 860;
    public const double DefaultSettingsWindowHeight = 640;
    public const int NotSetPosition = -1;
}
