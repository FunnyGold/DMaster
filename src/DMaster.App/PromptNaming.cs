using System.IO;
using System.Text.RegularExpressions;

namespace DMaster.App;

/// <summary>确认窗（单选 / 批量）共用的"默认文件名"推断。</summary>
internal static class PromptNaming
{
    /// <summary>
    /// 猜一个默认文件名。浏览器接管时传进来的 hint 是浏览器按 Content-Disposition
    /// 解析出的真名，带扩展名就以它为准；右键菜单传的是链接文字，通常没有扩展名，
    /// 会自然退回地址推导。
    ///
    /// GitHub Release 这类下载会 302 到 release-assets.githubusercontent.com/.../{GUID}，
    /// 文件名在查询串的 response-content-disposition 里，地址最后一段是 GUID，
    /// 所以这里要排除 GUID/纯 hash 并把查询串里的文件名捞出来。
    /// </summary>
    public static string Suggest(string? url, string? fileNameHint)
    {
        var hintRaw = (fileNameHint ?? "").Trim();
        var hint = hintRaw.Length > 0 ? DMaster.Core.FileNaming.Sanitize(Path.GetFileName(hintRaw)) : "";

        if (IsUsable(hint)) return hint;

        var fromUrl = DMaster.Core.FileNaming.FromUrl(url ?? "");
        var urlName = string.IsNullOrWhiteSpace(fromUrl) ? "" : DMaster.Core.FileNaming.Sanitize(fromUrl);

        if (IsUsable(urlName)) return urlName;

        var fromQuery = FromQuery(url);
        if (IsUsable(fromQuery)) return fromQuery;

        if (urlName.Length > 0) return urlName;
        if (hint.Length > 0) return hint;

        return "download";
    }

    /// <summary>有扩展名，而且主体不是 GUID / 纯 hash / 长数字。</summary>
    private static bool IsUsable(string name)
    {
        if (name.Length == 0 || !Path.HasExtension(name)) return false;

        var stem = Path.GetFileNameWithoutExtension(name);
        return stem.Length > 0 && !IsOpaque(stem);
    }

    private static bool IsOpaque(string stem)
        => Regex.IsMatch(stem, @"^[0-9a-f]{32,}$", RegexOptions.IgnoreCase)
           || Regex.IsMatch(stem, @"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.IgnoreCase)
           || Regex.IsMatch(stem, @"^\d{10,}$");

    /// <summary>从查询串里找文件名：?filename=、?file=、?name=、response-content-disposition=。</summary>
    private static string FromQuery(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";

        try
        {
            var query = new Uri(url).Query.TrimStart('?');

            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var index = pair.IndexOf('=');
                if (index <= 0) continue;

                var key = Uri.UnescapeDataString(pair[..index]).ToLowerInvariant();
                var value = Uri.UnescapeDataString(pair[(index + 1)..]);

                if (key is "filename" or "file" or "name" or "download")
                {
                    var name = Path.GetFileName(value);
                    if (name.Length > 0) return DMaster.Core.FileNaming.Sanitize(name);
                }

                if (key is "response-content-disposition" or "content-disposition")
                {
                    var match = Regex.Match(value, @"filename\*?=(?:UTF-8'')?""?([^"";]+)", RegexOptions.IgnoreCase);

                    if (match.Success)
                    {
                        var name = Path.GetFileName(Uri.UnescapeDataString(match.Groups[1].Value.Trim().Trim('"')));
                        if (name.Length > 0) return DMaster.Core.FileNaming.Sanitize(name);
                    }
                }
            }
        }
        catch
        {
            // URL 不合法就返回空，让调用方走兜底
        }

        return "";
    }
}
