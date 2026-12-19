using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// Nginx 配置生成与校验：
/// - 站点配置渲染（反向代理 / 静态网站，每个站点独立 server 块）；
/// - 静态网站 Location 渲染（静态文件 / 反向代理 / 重定向 / 自定义）；
/// - 输入校验（路径、域名、IP、转发地址、目录等）。
/// </summary>
public static class NginxConfigBuilder
{
    private static readonly Regex DomainRegex = new(
        @"^(?=.{1,253}$)(\*\.)?([a-zA-Z0-9]([a-zA-Z0-9\-]{0,61}[a-zA-Z0-9])?\.)*[a-zA-Z0-9]([a-zA-Z0-9\-]{0,61}[a-zA-Z0-9])?$",
        RegexOptions.Compiled);

    private static readonly char[] DomainSeparators = { ',', '，', ';', '；', ' ', '\t', '\r', '\n' };

    #region 校验与规范化

    /// <summary>规范化 location 匹配路径（默认 /，禁止空白、分号、花括号与 ..）</summary>
    public static bool TryNormalizePath(string? raw, out string normalized)
    {
        normalized = "";
        var text = (raw ?? "").Trim();
        if (text.Length == 0) text = NginxDefaults.DefaultMatchPath;

        // 支持显式修饰符：= /path、^~ /path、~ 正则、~* 正则
        string modifier = "";
        foreach (var prefix in new[] { "~*", "~", "^~", "=" })
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                modifier = prefix;
                text = text[prefix.Length..].Trim();
                break;
            }
        }

        if (text.Length == 0) return false;
        if (text.Any(c => char.IsWhiteSpace(c) || c == ';' || c == '{' || c == '}' || c == '"' || c == '\''))
            return false;
        if (text.Contains("..", StringComparison.Ordinal)) return false;

        if (modifier == "~" || modifier == "~*")
        {
            normalized = $"{modifier} {text}";
            return true;
        }

        if (!text.StartsWith('/')) text = "/" + text;
        normalized = modifier.Length > 0 ? $"{modifier} {text}" : text;
        return true;
    }

    /// <summary>校验并拆分域名列表</summary>
    public static bool TryNormalizeDomains(string? raw, out List<string> domains)
    {
        domains = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return false;

        foreach (var token in raw.Split(DomainSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var domain = token.Trim();
            if (domain.Length == 0) continue;
            if (!DomainRegex.IsMatch(domain)) return false;
            if (!domains.Any(d => d.Equals(domain, StringComparison.OrdinalIgnoreCase)))
                domains.Add(domain);
        }
        return domains.Count > 0;
    }

    /// <summary>校验 IPv4 绑定地址</summary>
    public static bool TryNormalizeIpv4(string? raw, out string normalized)
    {
        normalized = "";
        var text = (raw ?? "").Trim();
        if (!IPAddress.TryParse(text, out var address) ||
            address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        normalized = address.ToString();
        return true;
    }

    /// <summary>校验并规范化端口</summary>
    public static bool IsValidPort(int port) =>
        port >= NginxDefaults.MinPort && port <= NginxDefaults.MaxPort;

    /// <summary>校验并规范化转发地址（允许 http/https；ws/wss 自动映射为 http/https）</summary>
    public static bool TryNormalizeForwardUrl(string? raw, out string normalized)
    {
        normalized = "";
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return false;
        if (text.Any(c => char.IsWhiteSpace(c) || c == ';' || c == '{' || c == '}' || c == '"' || c == '\''))
            return false;

        if (text.StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
            text = "http://" + text[5..];
        else if (text.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            text = "https://" + text[6..];

        if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!Uri.TryCreate(text, UriKind.Absolute, out _)) return false;

        normalized = text;
        return true;
    }

    /// <summary>校验根目录（必须是绝对路径）</summary>
    public static bool TryNormalizeDirectory(string? raw, out string normalized)
    {
        normalized = "";
        var text = (raw ?? "").Trim().Trim('"');
        if (text.Length == 0) return false;
        if (text.Any(c => c == '\r' || c == '\n' || c == ';' || c == '{' || c == '}' || c == '"'))
            return false;
        if (!Path.IsPathFullyQualified(text)) return false;
        try
        {
            normalized = Path.GetFullPath(text)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (normalized.Length == 0) normalized = text;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>校验首页文件列表（空格分隔，默认 index.html index.htm）</summary>
    public static bool TryNormalizeIndexFiles(string? raw, out string normalized)
    {
        normalized = NginxDefaults.DefaultIndexFiles;
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return true;
        if (text.Any(c => c == '\r' || c == '\n' || c == ';' || c == '{' || c == '}' || c == '"' || c == '\''))
            return false;
        var files = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (files.Length == 0) return true;
        if (files.Any(f => f.Contains('/') || f.Contains('\\') || f.Contains("..", StringComparison.Ordinal)))
            return false;
        normalized = string.Join(" ", files);
        return true;
    }

    /// <summary>校验 try_files 内容</summary>
    public static bool TryNormalizeTryFiles(string? raw, out string normalized)
    {
        normalized = (raw ?? "").Trim();
        if (normalized.Length == 0) return true;
        if (normalized.Any(c => c == '\r' || c == '\n' || c == ';' || c == '{' || c == '}' || c == '"' || c == '\''))
            return false;
        normalized = string.Join(" ", normalized.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length > 0;
    }

    /// <summary>校验重定向地址（支持 http/https 或 / 开头的站内路径）</summary>
    public static bool TryNormalizeRedirectUrl(string? raw, out string normalized)
    {
        normalized = "";
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return false;
        if (text.Any(c => char.IsWhiteSpace(c) || c == ';' || c == '{' || c == '}' || c == '"' || c == '\''))
            return false;
        if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !text.StartsWith('/'))
            return false;
        normalized = text;
        return true;
    }

    /// <summary>校验自定义 location 配置</summary>
    public static bool IsValidCustomLocation(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return false;
        if (!text.Contains("location", StringComparison.OrdinalIgnoreCase)) return false;
        var opens = text.Count(c => c == '{');
        var closes = text.Count(c => c == '}');
        return opens > 0 && opens == closes;
    }

    #endregion

    #region 站点配置渲染

    /// <summary>渲染站点独立 conf 文件内容</summary>
    public static string RenderSiteConfig(NginxSite site)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{NginxDefaults.ManagedHeader} - site {site.Id}");
        sb.AppendLine(site.Kind == NginxSiteKind.ReverseProxy ? "# Reverse Proxy" : "# Static Website");
        sb.AppendLine("server {");

        // ===== listen =====
        foreach (var listen in BuildListenDirectives(site))
            sb.AppendLine($"    listen {listen};");

        // ===== server_name =====
        sb.AppendLine($"    server_name {BuildServerNames(site)};");

        if (site.Kind == NginxSiteKind.ReverseProxy)
        {
            RenderReverseProxySite(sb, site);
        }
        else
        {
            RenderStaticSite(sb, site);
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>生成 listen 指令列表（IPv4 + 可选 IPv6）</summary>
    private static List<string> BuildListenDirectives(NginxSite site)
    {
        var result = new List<string>();
        var ipv4 = site.BindMode == NginxSiteBindMode.Domain
            ? NginxDefaults.DefaultBindAll
            : (string.IsNullOrWhiteSpace(site.BindIp) ? NginxDefaults.DefaultBindIp : site.BindIp.Trim());

        result.Add($"{ipv4}:{site.Port}");

        if (site.Ipv6)
        {
            var ipv6 = ipv4 == NginxDefaults.DefaultBindAll || ipv4 == NginxDefaults.DefaultBindIp
                ? ipv4 == NginxDefaults.DefaultBindIp ? "::1" : "::"
                : "::";
            result.Add($"[{ipv6}]:{site.Port}");
        }
        return result;
    }

    private static string BuildServerNames(NginxSite site)
    {
        if (site.BindMode == NginxSiteBindMode.Domain)
        {
            var domains = NginxModelHelpers.SplitDomains(site.Domains);
            return domains.Count > 0 ? string.Join(" ", domains) : "_";
        }
        var ip = string.IsNullOrWhiteSpace(site.BindIp) ? NginxDefaults.DefaultBindIp : site.BindIp.Trim();
        return ip == NginxDefaults.DefaultBindAll ? "_" : ip;
    }

    private static void RenderReverseProxySite(StringBuilder sb, NginxSite site)
    {
        var path = TryNormalizePath(site.MatchPath, out var normalizedPath)
            ? normalizedPath
            : NginxDefaults.DefaultMatchPath;
        var forwardUrl = TryNormalizeForwardUrl(site.ForwardUrl, out var normalizedUrl)
            ? normalizedUrl
            : site.ForwardUrl.Trim();
        var timeout = Math.Max(site.TimeoutSeconds, 0);

        sb.AppendLine($"    location {path} {{");
        sb.AppendLine($"        proxy_pass {forwardUrl};");
        AppendProxyHeaders(sb, "        ", site.ProxyType == NginxProxyType.WebSocket);
        if (timeout > 0)
        {
            sb.AppendLine($"        proxy_connect_timeout {timeout}s;");
            sb.AppendLine($"        proxy_send_timeout {timeout}s;");
            sb.AppendLine($"        proxy_read_timeout {timeout}s;");
        }
        sb.AppendLine("    }");
    }

    private static void RenderStaticSite(StringBuilder sb, NginxSite site)
    {
        var root = site.RootDirectory.Trim();
        var indexFiles = TryNormalizeIndexFiles(site.IndexFiles, out var normalizedIndex)
            ? normalizedIndex
            : NginxDefaults.DefaultIndexFiles;
        var listenPath = TryNormalizePath(site.MatchPath, out var normalizedPath)
            ? normalizedPath
            : NginxDefaults.DefaultMatchPath;
        var timeout = Math.Max(site.TimeoutSeconds, 0);

        sb.AppendLine($"    root {QuotePath(root)};");
        sb.AppendLine($"    index {indexFiles};");
        if (timeout > 0)
        {
            sb.AppendLine($"    send_timeout {timeout}s;");
            sb.AppendLine($"    keepalive_timeout {timeout}s;");
        }

        if (listenPath != NginxDefaults.DefaultMatchPath)
        {
            sb.AppendLine($"    location {listenPath} {{");
            sb.AppendLine($"        alias {QuoteDirectoryPath(root)};");
            sb.AppendLine($"        index {indexFiles};");
            sb.AppendLine("    }");
        }

        foreach (var location in site.Locations)
        {
            if (location.IsCustom) RenderCustomLocation(sb, location, 1);
            else RenderStructuredLocation(sb, location, 1);
        }
    }

    /// <summary>渲染结构化 Location（静态文件 / 反向代理 / 重定向）</summary>
    private static void RenderStructuredLocation(StringBuilder sb, NginxLocation location, int indentLevel)
    {
        var indent = new string(' ', indentLevel * 4);
        var childIndent = indent + "    ";
        var path = TryNormalizePath(location.MatchPath, out var normalizedPath)
            ? normalizedPath
            : NginxDefaults.DefaultMatchPath;

        sb.AppendLine($"{indent}location {path} {{");
        switch (location.Type)
        {
            case NginxLocationType.StaticFiles:
            {
                if (location.RootMode == NginxRootMode.Root &&
                    TryNormalizeDirectory(location.RootPath, out var rootDir))
                {
                    sb.AppendLine($"{childIndent}root {QuotePath(rootDir)};");
                }
                else if (location.RootMode == NginxRootMode.Alias &&
                         TryNormalizeDirectory(location.RootPath, out var aliasDir))
                {
                    sb.AppendLine($"{childIndent}alias {QuoteDirectoryPath(aliasDir)};");
                }

                if (TryNormalizeTryFiles(location.TryFiles, out var tryFiles) && tryFiles.Length > 0)
                    sb.AppendLine($"{childIndent}try_files {tryFiles};");
                break;
            }
            case NginxLocationType.ReverseProxy:
            {
                var forward = TryNormalizeForwardUrl(location.ForwardUrl, out var normalizedUrl)
                    ? normalizedUrl
                    : location.ForwardUrl.Trim();
                sb.AppendLine($"{childIndent}proxy_pass {forward};");
                AppendProxyHeaders(sb, childIndent, false);
                break;
            }
            case NginxLocationType.Redirect:
            {
                var code = location.RedirectCode is NginxDefaults.RedirectCodeMovedPermanently or NginxDefaults.RedirectCodeFound
                    ? location.RedirectCode
                    : NginxDefaults.DefaultRedirectCode;
                sb.AppendLine($"{childIndent}return {code} {location.RedirectUrl.Trim()};");
                break;
            }
        }
        sb.AppendLine($"{indent}}}");
    }

    /// <summary>渲染用户自定义的完整 location 配置（按层级缩进）</summary>
    private static void RenderCustomLocation(StringBuilder sb, NginxLocation location, int indentLevel)
    {
        var indent = new string(' ', indentLevel * 4);
        var lines = location.CustomConfig.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var line in lines)
        {
            var trimmedEnd = line.TrimEnd();
            sb.AppendLine(trimmedEnd.Length == 0 ? "" : indent + trimmedEnd);
        }
    }

    /// <summary>追加反向代理通用请求头与 WebSocket 升级配置</summary>
    private static void AppendProxyHeaders(StringBuilder sb, string indent, bool websocket)
    {
        sb.AppendLine($"{indent}proxy_http_version 1.1;");
        sb.AppendLine($"{indent}proxy_set_header Host $http_host;");
        sb.AppendLine($"{indent}proxy_redirect off;");
        sb.AppendLine($"{indent}proxy_set_header X-Real-IP $remote_addr;");
        sb.AppendLine($"{indent}proxy_set_header REMOTE-HOST $remote_addr;");
        sb.AppendLine($"{indent}proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;");
        sb.AppendLine($"{indent}proxy_set_header X-Forwarded-Proto $scheme;");
        if (websocket)
        {
            sb.AppendLine($"{indent}proxy_set_header Upgrade $http_upgrade;");
            sb.AppendLine($"{indent}proxy_set_header Connection \"upgrade\";");
        }
        else
        {
            sb.AppendLine($"{indent}proxy_set_header Connection \"\";");
        }
    }

    /// <summary>路径转 Nginx 双引号字符串（反斜杠转正斜杠）</summary>
    public static string QuotePath(string path)
    {
        var normalized = path.Trim().Replace('\\', '/').Replace("\"", "\\\"");
        return $"\"{normalized}\"";
    }

    /// <summary>目录路径转 Nginx 双引号字符串并确保以 / 结尾（用于 alias）</summary>
    public static string QuoteDirectoryPath(string path)
    {
        var normalized = path.Trim().Replace('\\', '/').Replace("\"", "\\\"");
        if (!normalized.EndsWith('/')) normalized += "/";
        return $"\"{normalized}\"";
    }

    #endregion

    #region 托管主配置

    /// <summary>本软件生成的默认 nginx.conf（安装时写入）</summary>
    public static string BuildBaseMainConfig()
    {
        return string.Join("\n", new[]
        {
            NginxDefaults.ManagedHeader,
            "worker_processes  1;",
            "error_log  logs/error.log info;",
            "pid        logs/nginx.pid;",
            "",
            "events {",
            "    worker_connections  1024;",
            "}",
            "",
            "http {",
            "    include       mime.types;",
            "    default_type  application/octet-stream;",
            "    sendfile      on;",
            "    keepalive_timeout  65;",
            "    server_tokens off;",
            "",
            "    include daen-env/sites.inc;",
            "}",
            ""
        });
    }

    /// <summary>生成 sites.inc 内容：仅包含启用状态的站点 conf</summary>
    public static string RenderSitesInclude(IEnumerable<NginxSite> sites)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Managed by DaenEnv - enabled sites");
        foreach (var site in sites)
        {
            if (site.State != NginxSiteState.Enabled) continue;
            if (string.IsNullOrWhiteSpace(site.Id)) continue;
            sb.AppendLine($"include daen-env/sites/{site.Id}.conf;");
        }
        return sb.ToString();
    }

    #endregion
}
