using System.Net;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// 统一网络代理服务：软件内所有联网请求都通过 CreateHttpClient 获取 HttpClient，
/// 这样代理模式（不使用/跟随系统/HTTP/SOCKS5，含账号密码认证）才能全局生效。
/// 配置变化后自动换新 SocketsHttpHandler，立即生效无需重启。
/// </summary>
public static class ProxyService
{
    /// <summary>代理连通性测试地址</summary>
    public const string ProxyTestUrl = "https://www.baidu.com/";

    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private static readonly object Lock = new();
    private static SocketsHttpHandler? _sharedHandler;
    private static string _handlerFingerprint = "";

    /// <summary>创建使用当前代理配置的 HttpClient</summary>
    public static HttpClient CreateHttpClient(TimeSpan? timeout = null)
    {
        lock (Lock)
        {
            var fingerprint = CurrentFingerprint();
            if (_sharedHandler == null || fingerprint != _handlerFingerprint)
            {
                var settings = SettingsService.Instance.Settings;
                _sharedHandler = BuildSocketsHandler(
                    settings.ProxyMode, settings.ProxyHost, settings.ProxyPort,
                    settings.ProxyUsername, settings.ProxyPassword);
                _handlerFingerprint = fingerprint;
            }
            return new HttpClient(_sharedHandler, disposeHandler: false)
            {
                Timeout = timeout ?? DefaultTimeout
            };
        }
    }

    /// <summary>测试代理连通性（使用界面上当前填写的值，不依赖已保存配置）</summary>
    public static async Task<(bool Ok, string Message)> TestProxyAsync(
        ProxyMode mode, string host, int port, string username, string password)
    {
        try
        {
            using var handler = BuildSocketsHandler(mode, host, port, username, password);
            using var client = new HttpClient(handler) { Timeout = TestTimeout };
            using var response = await client.GetAsync(ProxyTestUrl, HttpCompletionOption.ResponseHeadersRead);
            return response.IsSuccessStatusCode
                ? (true, "")
                : (false, $"HTTP {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.InnerException?.Message ?? ex.Message);
        }
    }

    private static string CurrentFingerprint()
    {
        var s = SettingsService.Instance.Settings;
        return $"{(int)s.ProxyMode}|{s.ProxyHost}|{s.ProxyPort}|{s.ProxyUsername}|{s.ProxyPassword}";
    }

    private static SocketsHttpHandler BuildSocketsHandler(
        ProxyMode mode, string host, int port, string username, string password)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        switch (mode)
        {
            case ProxyMode.None:
                handler.UseProxy = false;
                break;

            case ProxyMode.Http:
            case ProxyMode.Socks5:
            {
                if (string.IsNullOrWhiteSpace(host) || port < 1 || port > 65535)
                {
                    // 配置不完整回退系统代理，避免整个软件断网
                    break;
                }
                var scheme = mode == ProxyMode.Http ? "http" : "socks5";
                var proxy = new WebProxy($"{scheme}://{host.Trim()}:{port}");
                if (!string.IsNullOrEmpty(username))
                {
                    proxy.Credentials = new NetworkCredential(username, password);
                }
                handler.Proxy = proxy;
                break;
            }

            case ProxyMode.System:
            default:
                // UseProxy = true + Proxy = null 表示使用系统代理设置
                break;
        }

        return handler;
    }
}
