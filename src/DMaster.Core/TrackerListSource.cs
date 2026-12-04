using System.Collections.Concurrent;

namespace DMaster.Core;

/// <summary>
/// 从网址拉一份 tracker 列表（例如 https://cf.trackerslist.com/all.txt）。
/// 结果是每行一个 / 逗号分隔的 tracker 地址；带 6 小时缓存，失败就返回空，不影响下载。
/// </summary>
public static class TrackerListSource
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private static readonly ConcurrentDictionary<string, (IReadOnlyList<string> Trackers, DateTime At)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan Ttl = TimeSpan.FromHours(6);

    private const int MaxTrackers = 400;

    public static async Task<IReadOnlyList<string>> GetAsync(string url)
    {
        var trimmed = (url ?? "").Trim();

        if (trimmed.Length == 0) return Array.Empty<string>();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return Array.Empty<string>();
        if (uri.Scheme is not ("http" or "https")) return Array.Empty<string>();

        if (Cache.TryGetValue(trimmed, out var cached) && DateTime.UtcNow - cached.At < Ttl)
            return cached.Trackers;

        try
        {
            var text = await Http.GetStringAsync(uri).ConfigureAwait(false);
            var list = Parse(text);

            Cache[trimmed] = (list, DateTime.UtcNow);
            return list;
        }
        catch (Exception ex)
        {
            CoreLog.Note($"[warn] 获取 tracker 列表失败 {trimmed}：{ex.Message}");
            return Array.Empty<string>();
        }
    }

    /// <summary>把文本切成 tracker 地址：支持每行一个、逗号/分号分隔，跳过注释和无效项。</summary>
    public static IReadOnlyList<string> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();

        var result = new List<string>();

        foreach (var raw in text.Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.StartsWith('#')) continue;

            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) continue;
            if (uri.Scheme is not ("http" or "https" or "udp")) continue;

            result.Add(raw);

            if (result.Count >= MaxTrackers) break;
        }

        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>清掉缓存（测试按钮用）。</summary>
    public static void Invalidate(string url) => Cache.TryRemove((url ?? "").Trim(), out _);
}
