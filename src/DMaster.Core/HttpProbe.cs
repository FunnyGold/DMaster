using System.Net;
using System.Net.Http.Headers;

namespace DMaster.Core;

public sealed class ProbeResult
{
    public long Length { get; init; } = -1;
    public bool SupportsRange { get; init; }
    public string? FileName { get; init; }
    public string? ContentType { get; init; }
    public string? ETag { get; init; }
    public string? LastModified { get; init; }
    public string? FinalUrl { get; init; }
}

/// <summary>单个任务携带的请求上下文（浏览器接管/视频嗅探时用得上）。</summary>
public sealed record RequestContext(
    string? Referer = null,
    string? Cookie = null,
    string? UserAgent = null,
    string? Username = null,
    string? Password = null)
{
    public static readonly RequestContext Empty = new();

    public bool IsEmpty =>
        string.IsNullOrEmpty(Referer) && string.IsNullOrEmpty(Cookie) &&
        string.IsNullOrEmpty(UserAgent) && string.IsNullOrEmpty(Username);
}

public static class HttpUtil
{
    public static HttpRequestMessage BuildRequest(
        string url, AppSettings settings, RangeHeaderValue? range, RequestContext? ctx = null)
    {
        // 分享页（pixeldrain 的 /u/xxx 之类）在这里统一换成真正的文件地址：
        // 引擎、探测、续传都走这个入口，改一处就全覆盖，任务里仍保留用户看到的原始链接。
        var req = new HttpRequestMessage(HttpMethod.Get, LinkResolver.Resolve(url));

        var ua = string.IsNullOrWhiteSpace(ctx?.UserAgent) ? settings.UserAgent : ctx!.UserAgent!;
        req.Headers.TryAddWithoutValidation("User-Agent", ua);
        ApplyBrowserHeaders(req);

        if (!string.IsNullOrWhiteSpace(ctx?.Referer))
            req.Headers.TryAddWithoutValidation("Referer", ctx!.Referer);

        if (!string.IsNullOrWhiteSpace(ctx?.Cookie))
            req.Headers.TryAddWithoutValidation("Cookie", ctx!.Cookie);

        // 需要账号密码的直链：401 + WWW-Authenticate: Basic 那种
        if (!string.IsNullOrEmpty(ctx?.Username))
        {
            var raw = $"{ctx.Username}:{ctx.Password}";
            req.Headers.TryAddWithoutValidation("Authorization",
                "Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(raw)));
        }

        if (range != null) req.Headers.Range = range;
        return req;
    }

    /// <summary>
    /// 补齐真实浏览器会发的那一套头。
    /// 有些站（DDoS-Guard 这类）不看并发数，只看"这个请求像不像浏览器发起的"：
    /// 只带 User-Agent、Accept 写成 */*、没有 Accept-Language 和 Sec-Fetch-*，
    /// 一眼就能看出是下载工具。IDM 之所以能过，就是它的浏览器集成会把这些头原样复制过去。
    /// </summary>
    internal static void ApplyBrowserHeaders(HttpRequestMessage req)
    {
        // 用 identity：下载器不需要服务端压缩，省得再解一遍
        req.Headers.TryAddWithoutValidation("Accept",
            "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8");
        req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        req.Headers.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-User", "?1");
    }
}

/// <summary>用一个 0 字节的 Range 请求探测长度、是否支持断点、文件名等信息。</summary>
public static class HttpProbe
{
    public static async Task<ProbeResult> ProbeAsync(
        HttpClient http, AppSettings settings, string url, CancellationToken ct, RequestContext? ctx = null)
    {
        Exception? error = null;

        try { return await ProbeWithRangeAsync(http, settings, url, ct, ctx); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }

        // 404 / 401 / 403 换成 HEAD 也是同一个答案，再试一次纯属浪费
        catch (NonRetryableException) { throw; }

        // 服务器明确让我们等一会儿（429/503），这时候换个方法再撞一次只会更糟
        catch (RetryAfterException) { throw; }

        catch (Exception ex) { error = ex; }

        try { return await ProbeWithHeadAsync(http, settings, url, ct, ctx); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (NonRetryableException) { throw; }
        catch (RetryAfterException) { throw; }
        catch (Exception ex) { error = ex; }

        throw new IOException($"无法获取文件信息：{error?.Message ?? "未知错误"}");
    }

    private static async Task<ProbeResult> ProbeWithRangeAsync(
        HttpClient http, AppSettings settings, string url, CancellationToken ct, RequestContext? ctx)
    {
        using var req = HttpUtil.BuildRequest(url, settings, new RangeHeaderValue(0, 0), ctx);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
            .WaitAsync(TimeSpan.FromSeconds(45), ct);

        var encoded = HasNonIdentityEncoding(resp);

        if (resp.StatusCode == HttpStatusCode.PartialContent)
        {
            var total = resp.Content.Headers.ContentRange?.Length ?? -1;

            // 读掉这 1 个字节，让连接正常结束
            try
            {
                using var s = await resp.Content.ReadAsStreamAsync(ct);
                var buf = new byte[16];
                _ = await s.ReadAsync(buf, ct);
            }
            catch { }

            return Build(resp, total, !encoded, url);
        }

        if (resp.StatusCode == HttpStatusCode.OK)
        {
            var len = resp.Content.Headers.ContentLength ?? -1;
            return Build(resp, len, false, url);
        }

        throw Classify(resp, await ReadFailureDetailAsync(resp, ct));
    }

    /// <summary>
    /// 非 2xx 时把响应体前 400 字带上——像 DDoS-Guard 那种会直接写「每秒最多 1 个请求、
    /// 最多 5 个并发」，用户看到就知道怎么改了，比光秃秃一个 403 有用得多。
    /// </summary>
    private static async Task<string> ReadFailureDetailAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        string? hint = null;

        try
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!string.IsNullOrWhiteSpace(text))
            {
                text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
                while (text.Contains("  ")) text = text.Replace("  ", " ");
                if (text.Length > 400) text = text[..400] + "…";
                hint = text;
            }
        }
        catch { }

        var code = $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}";

        foreach (var h in resp.Headers)
        {
            // 反爬层通常会把自个儿名字写在 Server 里，带上便于判断
            if (h.Key.Equals("Server", StringComparison.OrdinalIgnoreCase))
            {
                var server = string.Join(",", h.Value);
                if (!string.IsNullOrWhiteSpace(server)) code += $"（Server: {server}）";
                break;
            }
        }

        return hint is null ? code : $"{code}\n{hint}";
    }

    /// <summary>把非 2xx 响应变成一个带「还值不值得再试」含义的异常。</summary>
    private static Exception Classify(HttpResponseMessage resp, string detail)
    {
        // 403 带"限流"说明的（文件站常见）属于等一下就能过，不算没权限
        if (DownloadErrors.IsThrottleBody(detail))
            return new RetryAfterException(TimeSpan.FromSeconds(4), detail);

        if (!DownloadErrors.IsRetryable(resp.StatusCode))
            return new NonRetryableException(detail);

        if (DownloadErrors.ParseRetryAfter(resp) is { } wait)
            return new RetryAfterException(wait, $"{detail}\n服务器要求 {wait.TotalSeconds:0} 秒后再试。");

        return new HttpRequestException(detail);
    }

    private static async Task<ProbeResult> ProbeWithHeadAsync(
        HttpClient http, AppSettings settings, string url, CancellationToken ct, RequestContext? ctx)
    {
        using var req = new HttpRequestMessage(HttpMethod.Head, LinkResolver.Resolve(url));
        req.Headers.TryAddWithoutValidation("User-Agent",
            string.IsNullOrWhiteSpace(ctx?.UserAgent) ? settings.UserAgent : ctx!.UserAgent!);
        HttpUtil.ApplyBrowserHeaders(req);

        if (!string.IsNullOrWhiteSpace(ctx?.Referer))
            req.Headers.TryAddWithoutValidation("Referer", ctx!.Referer);

        if (!string.IsNullOrWhiteSpace(ctx?.Cookie))
            req.Headers.TryAddWithoutValidation("Cookie", ctx!.Cookie);

        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
            .WaitAsync(TimeSpan.FromSeconds(30), ct);

        if (!resp.IsSuccessStatusCode)
            throw Classify(resp, await ReadFailureDetailAsync(resp, ct));

        var len = resp.Content.Headers.ContentLength ?? -1;
        var acceptRanges = resp.Headers.AcceptRanges.Any(v => v.Equals("bytes", StringComparison.OrdinalIgnoreCase));
        return Build(resp, len, acceptRanges && len >= 0 && !HasNonIdentityEncoding(resp), url);
    }

    private static bool HasNonIdentityEncoding(HttpResponseMessage resp)
    {
        foreach (var enc in resp.Content.Headers.ContentEncoding)
        {
            if (!enc.Equals("identity", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static ProbeResult Build(HttpResponseMessage resp, long length, bool supportsRange, string url)
    {
        var finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? url;
        return new ProbeResult
        {
            Length = length,
            SupportsRange = supportsRange,
            FileName = ExtractFileName(resp),
            ContentType = resp.Content.Headers.ContentType?.MediaType,
            ETag = resp.Headers.ETag?.Tag,
            LastModified = resp.Content.Headers.LastModified?.ToString("R"),
            FinalUrl = finalUrl
        };
    }

    private static string? ExtractFileName(HttpResponseMessage resp)
    {
        var cd = resp.Content.Headers.ContentDisposition;
        if (cd != null)
        {
            var name = cd.FileNameStar ?? cd.FileName;
            if (!string.IsNullOrWhiteSpace(name))
            {
                name = name.Trim().Trim('"');
                if (name.Contains('%'))
                {
                    try { name = Uri.UnescapeDataString(name); } catch { }
                }
                name = Path.GetFileName(name);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
        }
        return null;
    }
}
