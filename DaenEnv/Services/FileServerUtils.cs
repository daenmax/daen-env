using System.Net.Sockets;

namespace DaenEnv.Services;

/// <summary>文件服务器（FTP / WebDAV）公共工具：用户目录校验、端口检测等</summary>
public static class FileServerUtils
{
    /// <summary>是否为受保护的内置管理员账号（默认 admin，禁止删除）</summary>
    public static bool IsProtectedAdmin(string? username) =>
        !string.IsNullOrWhiteSpace(username) &&
        username.Trim().Equals(Models.FileServerDefaults.DefaultUsername, StringComparison.OrdinalIgnoreCase);

    /// <summary>校验用户名：非空且不含空白/路径非法字符</summary>
    public static bool IsValidUsername(string? username, out string errorKey)
    {
        errorKey = "";
        var text = username?.Trim() ?? "";
        if (text.Length == 0)
        {
            errorKey = "FileServer.Users.UsernameRequired";
            return false;
        }
        var invalid = Path.GetInvalidFileNameChars();
        if (text.Any(char.IsWhiteSpace) || text.IndexOfAny(invalid) >= 0)
        {
            errorKey = "FileServer.Users.UsernameInvalid";
            return false;
        }
        return true;
    }

    /// <summary>规范化用户根目录（相对服务器根目录）：
    /// 空 / "/" / "\" 均视为根目录 "/"；统一为正斜杠前缀形式（如 "/public"）；
    /// 不允许 "."、".."、非法文件名字符。
    /// </summary>
    public static bool TryNormalizeUserRootDirectory(string? raw, out string normalized)
    {
        normalized = Models.FileServerDefaults.DefaultUserRootDirectory;
        if (string.IsNullOrWhiteSpace(raw)) return true;

        var text = raw.Trim().Replace('\\', '/');
        if (text is "/" or "") return true;

        var invalidChars = Path.GetInvalidFileNameChars();
        var segments = new List<string>();
        foreach (var segment in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..") return false;
            if (segment.IndexOfAny(invalidChars) >= 0) return false;
            if (segment.EndsWith('.') || segment.EndsWith(' ')) return false;
            segments.Add(segment);
        }
        normalized = segments.Count == 0 ? "/" : "/" + string.Join("/", segments);
        return true;
    }

    /// <summary>
    /// 把用户根目录解析为实际绝对路径，并保证结果位于服务器根目录内。
    /// 传入的 relativeRoot 应为 TryNormalizeUserRootDirectory 的返回值。
    /// </summary>
    public static string ResolveUserRootDirectory(string serverRoot, string? relativeRoot)
    {
        var baseFull = Path.GetFullPath(serverRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!TryNormalizeUserRootDirectory(relativeRoot, out var normalized) || normalized == "/")
            return baseFull;

        var combined = Path.GetFullPath(Path.Combine(
            baseFull,
            normalized.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
        if (!combined.Equals(baseFull, StringComparison.OrdinalIgnoreCase) &&
            !combined.StartsWith(baseFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("User root directory escapes server root.");
        }
        return combined;
    }

    /// <summary>校验新根目录路径并返回规范化绝对路径</summary>
    public static bool TryNormalizeRootDirectory(string? raw, out string normalized, out string error)
    {
        normalized = "";
        error = "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Root directory path is empty.";
            return false;
        }
        try
        {
            var text = raw.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(text))
            {
                error = "Root directory must be an absolute path.";
                return false;
            }
            normalized = Path.GetFullPath(text)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Directory.CreateDirectory(normalized);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>端口是否在合法范围</summary>
    public static bool IsValidPort(int port) =>
        port >= Models.FileServerDefaults.MinPort && port <= Models.FileServerDefaults.MaxPort;

    /// <summary>检测本机端口是否已被占用（尝试连接 127.0.0.1）</summary>
    public static bool IsPortOpen(int port)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync("127.0.0.1", port);
            if (!task.Wait(300)) return false;
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
