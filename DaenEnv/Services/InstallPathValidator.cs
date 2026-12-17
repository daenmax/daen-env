namespace DaenEnv.Services;

/// <summary>
/// 数据库安装目录校验：
/// MySQL 的 my.ini 会把 # ; 等字符当作注释/特殊分隔，包含这些符号的目录容易导致
/// 配置被截断或服务启动异常，因此在设置界面和安装前统一校验。
/// 后续 PostgreSQL / Redis 等数据库模块可复用本校验。
/// </summary>
public static class InstallPathValidator
{
    /// <summary>不允许出现在安装目录中的特殊字符（引号、注释符号、通配符等）</summary>
    public const string InvalidSymbols = "#;%'\"<>|?*";

    /// <summary>
    /// 校验数据库安装目录是否可用。
    /// 失败时返回本地化 key（Settings.Data.DirInvalidChars / Settings.Data.DirInvalidPath）。
    /// </summary>
    public static bool IsValid(string? path, out string errorKey)
    {
        errorKey = "";
        if (string.IsNullOrWhiteSpace(path)) return false;

        var trimmed = path.Trim();
        if (trimmed.Any(c => c < 32 || InvalidSymbols.Contains(c)))
        {
            errorKey = "Settings.Data.DirInvalidChars";
            return false;
        }

        // 冒号只允许作为盘符冒号（如 D:\...）
        for (var i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] == ':' && i != 1)
            {
                errorKey = "Settings.Data.DirInvalidChars";
                return false;
            }
        }

        // Windows 路径各段不能以空格或点结尾
        try
        {
            var root = Path.GetPathRoot(trimmed) ?? "";
            var rest = trimmed[root.Length..];
            foreach (var segment in rest.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment.EndsWith(' ') || segment.EndsWith('.'))
                {
                    errorKey = "Settings.Data.DirInvalidPath";
                    return false;
                }
            }
        }
        catch
        {
            errorKey = "Settings.Data.DirInvalidPath";
            return false;
        }

        try
        {
            if (!Path.IsPathFullyQualified(trimmed))
            {
                errorKey = "Settings.Data.DirInvalidPath";
                return false;
            }
            var full = Path.GetFullPath(trimmed);
            if (full.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                errorKey = "Settings.Data.DirInvalidChars";
                return false;
            }
        }
        catch
        {
            errorKey = "Settings.Data.DirInvalidPath";
            return false;
        }

        return true;
    }
}
