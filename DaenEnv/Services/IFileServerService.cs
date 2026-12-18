using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// 进程内文件服务器（FTP / WebDAV）公共接口：
/// 页面与通用子窗口（用户管理、根目录管理、配置文件、日志）通过该接口操作具体服务。
/// </summary>
public interface IFileServerService
{
    /// <summary>协议显示名（"FTP" / "WebDAV"）</summary>
    string ProtocolName { get; }

    /// <summary>嵌入资源图标名</summary>
    string IconResource { get; }

    /// <summary>配置文件路径</summary>
    string ConfigPath { get; }

    /// <summary>日志文件路径</summary>
    string LogPath { get; }

    /// <summary>默认根目录（绝对路径）</summary>
    string DefaultRootDirectory { get; }

    /// <summary>当前生效的根目录（绝对路径）</summary>
    string RootDirectory { get; }

    /// <summary>监听地址</summary>
    string BindAddress { get; }

    /// <summary>是否同时监听 IPv6</summary>
    bool BindIpv6 { get; }

    /// <summary>监听端口</summary>
    int Port { get; }

    /// <summary>服务是否正在运行</summary>
    bool IsRunning { get; }

    /// <summary>当前活动连接数（不支持时返回 0）</summary>
    int ActiveConnections { get; }

    /// <summary>用户数量</summary>
    int UserCount { get; }

    /// <summary>是否允许匿名只读访问（仅 WebDAV）</summary>
    bool AllowAnonymousReadOnly { get; }

    /// <summary>服务启停状态变化</summary>
    event Action? StateChanged;

    /// <summary>配置/用户/根目录变化</summary>
    event Action? ConfigChanged;

    Task StartAsync();
    Task StopAsync();

    /// <summary>获取用户列表快照</summary>
    IReadOnlyList<FileServerUser> GetUsers();

    void AddUser(FileServerUser user);

    /// <summary>更新用户（originalUsername 为原用户名，用于支持改名）</summary>
    void UpdateUser(string originalUsername, FileServerUser user);

    void RemoveUser(string username);

    /// <summary>设置根目录（自动创建目录；空字符串/默认目录则恢复默认）</summary>
    void SetRootDirectory(string path);

    /// <summary>读取原始 JSON 配置文本</summary>
    string GetRawConfigText();

    /// <summary>校验并保存原始 JSON 配置文本（不会自动重启服务）</summary>
    void SaveRawConfigText(string content);

    string ReadLogTail(int maxChars);

    void ClearLog();

    /// <summary>对外连接 URL（如 ftp://127.0.0.1:21/ 或 http://127.0.0.1:8080/）</summary>
    string GetConnectionUrl();

    /// <summary>对外连接主机名（监听 0.0.0.0 时返回 127.0.0.1）</summary>
    string GetConnectionHost();
}
