using System.Net;

namespace DMaster.Core;

/// <summary>
/// 不该重试的错误：404、401、403 这些，重试五次还是同一个答案，
/// 白白拖长失败时间，还会让对方以为我们在刷它。
/// </summary>
public sealed class NonRetryableException : IOException
{
    public NonRetryableException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// 磁盘写满 / 配额耗尽。这不算"下载失败"——文件还在，空间腾出来就能接着下，
/// 所以上层应该暂停任务而不是打个红叉。
/// </summary>
public sealed class DiskFullException : IOException
{
    public DiskFullException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>服务器明确要求我们等一会儿再来（429 / 503 带 Retry-After）。</summary>
public sealed class RetryAfterException : IOException
{
    public TimeSpan Delay { get; }

    public RetryAfterException(TimeSpan delay, string message, Exception? inner = null) : base(message, inner)
        => Delay = delay;
}

public static class DownloadErrors
{
    /// <summary>这个状态码还值不值得再试一次。</summary>
    public static bool IsRetryable(HttpStatusCode code) => code switch
    {
        HttpStatusCode.RequestTimeout => true,        // 408 客户端超时，可以再来
        (HttpStatusCode)429 => true,                  // 429 太频繁，等一下还能过
        HttpStatusCode.InternalServerError => true,   // 500
        HttpStatusCode.BadGateway => true,            // 502
        HttpStatusCode.ServiceUnavailable => true,    // 503
        HttpStatusCode.GatewayTimeout => true,        // 504
        _ => (int)code >= 500
    };

    /// <summary>
    /// 认出"磁盘满了"。Windows 把这些码放在 HResult 的低 16 位，
    /// 所以不能只看 HResult 是否等于 0x80070070。
    /// </summary>
    public static bool IsDiskFull(Exception? ex)
    {
        const int ErrorDiskFull = 112;
        const int ErrorHandleDiskFull = 39;
        const int ErrorDiskQuotaExceeded = 111;

        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is not IOException io) continue;

            var code = io.HResult & 0xFFFF;
            if (code is ErrorDiskFull or ErrorHandleDiskFull or ErrorDiskQuotaExceeded)
                return true;

            // .NET 有时不填 HResult，只能靠消息兜底
            if (io.Message.Contains("disk", StringComparison.OrdinalIgnoreCase) &&
                (io.Message.Contains("full", StringComparison.OrdinalIgnoreCase) ||
                 io.Message.Contains("space", StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }

    /// <summary>
    /// 403 不一定是"没权限"：文件站常用 403 + JSON 说明"同时打开的连接太多"
    /// （pixeldrain 的 max_concurrent_downloads 就是这样）。认出这类标记就按
    /// "等一会儿再来"处理——直接判死会让一次能下完的文件永远失败。
    /// </summary>
    public static bool IsThrottleBody(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        return text.Contains("max_concurrent_downloads", StringComparison.OrdinalIgnoreCase)
            || text.Contains("too many simultaneous", StringComparison.OrdinalIgnoreCase)
            || text.Contains("too many requests", StringComparison.OrdinalIgnoreCase)
            || text.Contains("rate limit", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Retry-After 可能是秒数，也可能是一个 HTTP 日期。</summary>
    public static TimeSpan? ParseRetryAfter(HttpResponseMessage resp)
    {
        var header = resp.Headers.RetryAfter;
        if (header is null) return null;

        if (header.Delta is { } delta)
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;

        if (header.Date is { } date)
        {
            var span = date - DateTimeOffset.UtcNow;
            return span > TimeSpan.Zero ? span : TimeSpan.Zero;
        }

        return null;
    }

    /// <summary>下一次重试该等多久：优先听服务器给的，否则指数退避，再叠一点抖动。</summary>
    public static TimeSpan NextDelay(int attempt, TimeSpan? serverHint)
    {
        // 服务器说等多久就等多久，但封顶 30 秒——真让它等五分钟用户会以为程序死了
        var baseMs = serverHint is { } hint
            ? Math.Min(hint.TotalMilliseconds, 30_000)
            : Math.Min(400 * Math.Pow(2, Math.Min(attempt, 5)), 8_000);

        // ±20% 抖动：多个分段同时失败时别让它们排着队撞同一时刻
        var jitter = 0.8 + Random.Shared.NextDouble() * 0.4;
        return TimeSpan.FromMilliseconds(baseMs * jitter);
    }
}
