using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// GitHub 加速地址处理：
/// 当设置为“不使用代理”且勾选“使用 GitHub 加速”时，
/// 所有 github.com / raw.githubusercontent.com 开头的地址前统一加 https://gh-proxy.org/。
/// </summary>
public static class UrlService
{
    /// <summary>GitHub 加速前缀</summary>
    public const string GitHubProxyPrefix = "https://gh-proxy.org/";

    private static readonly string[] GitHubPrefixes =
    {
        "https://github.com/",
        "http://github.com/",
        "https://raw.githubusercontent.com/",
        "http://raw.githubusercontent.com/"
    };

    /// <summary>把原始地址解析为最终访问地址（应用 GitHub 加速规则）</summary>
    public static string Resolve(string originalUrl)
    {
        if (string.IsNullOrWhiteSpace(originalUrl)) return originalUrl;
        if (originalUrl.StartsWith(GitHubProxyPrefix, StringComparison.OrdinalIgnoreCase))
            return originalUrl;

        var settings = SettingsService.Instance.Settings;
        if (settings.ProxyMode != ProxyMode.None || !settings.UseGitHubAccelerator)
            return originalUrl;

        foreach (var prefix in GitHubPrefixes)
        {
            if (originalUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return GitHubProxyPrefix + originalUrl;
            }
        }
        return originalUrl;
    }
}
