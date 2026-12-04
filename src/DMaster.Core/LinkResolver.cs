namespace DMaster.Core;

/// <summary>
/// 把「分享页」地址换成真正的文件地址。
///
/// 这类站点的 /u/xxxx 打开是给人看的网页，直接下只会拿到几 KB 的 HTML，
/// 任务却显示"已完成"——用户看到的就是"下不了"。真正的文件在 API 端点后面。
/// 这里只认站点规则，不做页面解析：认不出来就原样返回，不会瞎猜。
///
/// 新增站点时只加一条规则，注意两点：
///   · 必须在解析出真正的文件地址之后，下载/续传/文件名才都正常；
///   · 规则要窄（精确的 host + 路径前缀），别把普通网页也改写掉。
/// </summary>
public static class LinkResolver
{
    /// <summary>返回真正要请求的地址；不需要改写时原样返回。</summary>
    public static string Resolve(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return url;

        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath;

        // pixeldrain: https://pixeldrain.com/u/<id> → https://pixeldrain.com/api/file/<id>
        // /l/<id> 是相册（一个页面里多个文件），这里不处理——它需要先列目录。
        if ((host is "pixeldrain.com" or "www.pixeldrain.com")
            && path.StartsWith("/u/", StringComparison.Ordinal))
        {
            var id = path[3..].Trim('/');
            if (id.Length > 0 && !id.Contains('/'))
                return $"https://pixeldrain.com/api/file/{id}";
        }

        return url;
    }

    /// <summary>
    /// 这个站点同时最多开几个下载连接；null 表示不限制（用任务的线程数）。
    ///
    /// pixeldrain 的免费/匿名账号按 IP 限制同时打开的下载连接数，超了直接
    /// 403 max_concurrent_downloads。8 线程实测会撞，降到 4 稳定。
    /// </summary>
    public static int? MaxConnections(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;

        return uri.Host.ToLowerInvariant() switch
        {
            "pixeldrain.com" or "www.pixeldrain.com" => 4,
            _ => null
        };
    }

    /// <summary>地址是否会被改写（界面上想给个提示时用）。</summary>
    public static bool WouldRewrite(string url) => !string.Equals(Resolve(url), url, StringComparison.Ordinal);
}
