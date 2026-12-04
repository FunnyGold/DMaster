using System.Net;

namespace DMaster.Core;

/// <summary>代理的使用方式。</summary>
public enum ProxyMode
{
    /// <summary>直连，不走代理。</summary>
    None,

    /// <summary>跟随系统设置（控制面板 / IE 里的代理）。</summary>
    System,

    /// <summary>自动配置脚本（PAC）。Windows 上同样由系统解析。</summary>
    AutoConfig,

    /// <summary>手动填写 HTTP / SOCKS5 代理。</summary>
    Manual
}

/// <summary>
/// 把设置里的代理配置变成可用的 <see cref="IWebProxy"/>，并统一装到各个 HttpClient 上。
/// 直连时返回 null，调用方会把 handler 的 UseProxy 关掉。
/// </summary>
public static class NetProxy
{
    public static ProxyMode ParseMode(string? raw) => raw?.Trim() switch
    {
        "None" => ProxyMode.None,
        "AutoConfig" => ProxyMode.AutoConfig,
        "Manual" => ProxyMode.Manual,
        _ => ProxyMode.System
    };

    public static string ModeText(ProxyMode mode) => mode switch
    {
        ProxyMode.None => "None",
        ProxyMode.AutoConfig => "AutoConfig",
        ProxyMode.Manual => "Manual",
        _ => "System"
    };

    /// <summary>当前设置对应的代理；返回 null 表示直连。</summary>
    public static IWebProxy? Create(AppSettings settings)
    {
        switch (ParseMode(settings.ProxyMode))
        {
            case ProxyMode.None:
                return null;

            case ProxyMode.Manual:
                return CreateManual(settings);

            // System 和 AutoConfig 都交给系统：.NET 自己不解析 PAC，但 Windows 上的
            // GetSystemWebProxy() 底层走 WinINet，系统里配的自动配置脚本本来就会生效
            default:
                try
                {
                    var system = WebRequest.GetSystemWebProxy();
                    system.Credentials = CredentialCache.DefaultCredentials;
                    return system;
                }
                catch
                {
                    return null;
                }
        }
    }

    private static IWebProxy? CreateManual(AppSettings settings)
    {
        var host = (settings.ProxyHost ?? "").Trim();
        if (host.Length == 0) return null;

        var port = settings.ProxyPort is > 0 and < 65536 ? settings.ProxyPort : 8080;

        var scheme = string.Equals(settings.ProxyType, "SOCKS5", StringComparison.OrdinalIgnoreCase)
            ? "socks5"
            : "http";

        var proxy = new WebProxy($"{scheme}://{host}:{port}");

        if (!string.IsNullOrWhiteSpace(settings.ProxyUsername))
            proxy.Credentials = new NetworkCredential(settings.ProxyUsername.Trim(), settings.ProxyPassword ?? "");

        return proxy;
    }

    public static void Apply(HttpClientHandler handler, AppSettings settings)
    {
        var proxy = Create(settings);

        if (proxy == null)
        {
            handler.UseProxy = false;
            return;
        }

        handler.UseProxy = true;
        handler.Proxy = proxy;

        if (UsesCredentials(settings))
            handler.Credentials = new NetworkCredential(settings.ProxyUsername.Trim(), settings.ProxyPassword ?? "");
    }

    public static void Apply(SocketsHttpHandler handler, AppSettings settings)
    {
        var proxy = Create(settings);

        if (proxy == null)
        {
            handler.UseProxy = false;
            return;
        }

        handler.UseProxy = true;
        handler.Proxy = proxy;

        if (UsesCredentials(settings))
            handler.Credentials = new NetworkCredential(settings.ProxyUsername.Trim(), settings.ProxyPassword ?? "");
    }

    private static bool UsesCredentials(AppSettings settings)
        => ParseMode(settings.ProxyMode) == ProxyMode.Manual && !string.IsNullOrWhiteSpace(settings.ProxyUsername);
}
