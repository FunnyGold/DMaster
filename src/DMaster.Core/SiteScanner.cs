using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DMaster.Core;

/// <summary>扫描引擎找到的一条资源。</summary>
public sealed class ScanHit
{
    public string Url { get; init; } = "";
    public string SourcePage { get; init; } = "";
    /// <summary>video / audio / stream / image / file</summary>
    public string Group { get; init; } = "file";
    public string TypeText { get; init; } = "文件";

    /// <summary>链接上的文字（只有从 &lt;a&gt; 里抓到的才有），可以拿来做下载描述。</summary>
    public string Text { get; init; } = "";

    /// <summary>这页上写着的发布日期（yyyy-MM-dd），页面上找不到就是空。</summary>
    public string UploadDate { get; init; } = "";
}

public sealed class ScanOptions
{
    /// <summary>最多抓多少个页面（含起始页）。</summary>
    public int MaxPages { get; set; } = 30;

    /// <summary>是否进入列表页里的链接再找一层。</summary>
    public bool FollowLinks { get; set; } = true;

    /// <summary>只跟同域名的链接。</summary>
    public bool SameHostOnly { get; set; } = true;

    /// <summary>
    /// 只跟「起始地址这一层目录下」的链接。
    /// 从 /u/abc 开始扫就只进 /u/abc/ 里的页面，挡掉首页推荐、别人的主页、分类页这些噪音。
    /// 起始地址是根目录（/）时这条不生效。
    /// </summary>
    public bool ScopeToStartPath { get; set; } = true;

    /// <summary>并发抓取的页面数。</summary>
    public int Concurrency { get; set; } = 3;

    public bool WantVideo { get; set; } = true;
    public bool WantAudio { get; set; } = true;
    public bool WantImage { get; set; } = true;

    /// <summary>要不要把 zip / pdf / exe 这类也收进来。</summary>
    public bool WantFile { get; set; }

    /// <summary>只跟地址里包含这些词的链接，逗号分隔；空表示全跟。</summary>
    public string? LinkKeyword { get; set; }

    /// <summary>
    /// 只抓这些后缀（逗号分隔，例如 <c>mp4,mkv,zip</c>，可写 <c>.mp4</c> 或 <c>*.mp4</c>）。
    /// 填了以后就忽略 <see cref="WantVideo"/> 等分类开关；留空才按分类走。
    /// </summary>
    public string? ExtensionFilter { get; set; }

    /// <summary>
    /// 不抓这些后缀（逗号分隔，例如 <c>gif,svg,js</c>）。
    /// 跟白名单相反，命中的地址一律不收，优先级最高——先排除，再看分类和后缀白名单。
    /// </summary>
    public string? ExcludeExtensions { get; set; }

    /// <summary>结果总数上限，防止一页几万张图把内存撑爆。</summary>
    public int MaxHits { get; set; } = 3000;
}

public sealed class ScanProgress
{
    public int PagesDone { get; set; }
    public int PagesTotal { get; set; }
    public int Hits { get; set; }
    public int Failed { get; set; }
    public string Current { get; set; } = "";
}

public sealed class ScanOutcome
{
    public List<ScanHit> Hits { get; } = new();
    public int PagesScanned { get; set; }
    public int PagesFailed { get; set; }
    public int PagesQueued { get; set; }
    /// <summary>链接比 MaxPages 多，后面的没扫。</summary>
    public bool Truncated { get; set; }
    public int Candidates { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// 「深度扫描」：抓一个页面，把里面的媒体地址挑出来；再进它链接到的子页面各抓一遍，
/// 把子页面里的媒体也捞回来。纯 HTTP，不执行 JS——所以要登录、要 JS 渲染才出结果的站点抓不到，
/// 那种得退回媒体嗅探。
/// </summary>
public static class SiteScanner
{
    /// <summary>单页最多读这么多字符，够解析，也防止误抓大文件。</summary>
    private const int MaxHtmlChars = 700 * 1024;

    /// <summary>
    /// .NET Core 默认只有 UTF-8/UTF-16 等少数编码，GBK/GB2312 这类中文页面
    /// 不注册就会 GetEncoding 失败、退回 UTF-8——URL 还能解析，但页面标题和
    /// 链接文字会变成乱码。注册一次，全进程生效。
    /// </summary>
    static SiteScanner()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
    }

    private static readonly Regex AnchorRx = new(
        @"<a\b[^>]*?\bhref\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>整个 &lt;a&gt;标题&lt;/a&gt;，用来取锚文本（只认纯文本锚，内嵌标签的不管）。</summary>
    private static readonly Regex AnchorTextRx = new(
        @"<a\b(?<attrs>[^>]*)>(?<text>[^<]{1,300})</a\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex MediaSrcRx = new(
        @"<(?:video|audio|source|embed|img|image)\b[^>]*?\b(?:src|data-src|data-url|data-video)\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>任意标签上的懒加载属性，播放器经常把真实地址挂在这里。</summary>
    private static readonly Regex LazyAttrRx = new(
        @"\b(?:data-src|data-url|data-video|data-file|data-href|data-original)\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex InlineUrlRx = new(
        @"(?<v>https?://[^\s""'<>()\\]+?\.(?:m3u8|mpd|mp4|webm|mov|mkv|flv|mp3|m4a|aac|ogg|opus|wav|flac|jpe?g|png|gif|webp|avif|zip|rar|7z|pdf)(?:\?[^\s""'<>()\\]*)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>页面自带的标题，详情页自己的媒体没有锚文本时拿它当描述。</summary>
    private static readonly Regex TitleRx = new(
        @"<title[^>]*>(?<t>[^<]{1,300})</title\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    // ---- 发布日期：同一个页面上有好几种常见写法，按可靠性从高到低找 ----

    /// <summary>JSON-LD / 内嵌数据里的日期字段。</summary>
    private static readonly Regex JsonLdDateRx = new(
        @"""(?:datePublished|uploadDate|dateCreated|dateModified)""\s*:\s*""(?<d>[^""]{4,40})""",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>OpenGraph / itemprop 形式的 meta 日期。</summary>
    private static readonly Regex MetaDateRx = new(
        @"<meta[^>]+(?:property|name|itemprop)\s*=\s*[""'](?:article:published_time|article:modified_time|og:updated_time|datePublished|uploadDate|pubdate)[""'][^>]*content\s*=\s*[""'](?<d>[^""']{4,40})[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TimeTagDateRx = new(
        @"<time[^>]+datetime\s*=\s*[""'](?<d>[^""']{4,40})[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>页面上裸写的 2026-01-13 / 2026/1/5 / 2026年1月5日。</summary>
    private static readonly Regex LooseDateRx = new(
        @"(?<d>\b20\d{2}\s*[-/.年]\s*\d{1,2}\s*[-/.月]\s*\d{1,2}\s*日?)",
        RegexOptions.Compiled);

    public static async Task<ScanOutcome> ScanAsync(
        string startUrl,
        ScanOptions options,
        string? cookie,
        string? userAgent,
        IProgress<ScanProgress>? progress,
        CancellationToken token,
        Func<string, CancellationToken, Task<string?>>? pageFetcher = null,
        AppSettings? network = null)
    {
        var outcome = new ScanOutcome();

        if (!FileNaming.IsHttpUrl(startUrl))
        {
            outcome.Error = "不是有效的 http/https 链接";
            return outcome;
        }

        var opts = options ?? new ScanOptions();
        var startUri = new Uri(startUrl);

        var hits = new List<ScanHit>();
        var seenHit = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPage = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { startUrl };
        var candidates = new List<string>();

        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false
        };

        if (network != null) NetProxy.Apply(handler, network);

        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            string.IsNullOrWhiteSpace(userAgent)
                ? "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36"
                : userAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");

        if (!string.IsNullOrEmpty(cookie))
            client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookie);

        // 动态模式（浏览器真实渲染）时用外部喂进来的 HTML，静态模式走 HttpClient
        async Task<(bool Ok, string Body)> FetchPageAsync(string url, string referer)
        {
            if (pageFetcher != null)
            {
                try
                {
                    var html = await pageFetcher(url, token).ConfigureAwait(false);
                    return (html != null, html ?? "");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    return (false, "");
                }
            }

            return await FetchAsync(client, url, referer, token).ConfigureAwait(false);
        }

        // ---- 第一页 ----
        var first = await FetchPageAsync(startUrl, startUrl).ConfigureAwait(false);
        outcome.PagesScanned = 1;

        // 子页面 URL → 它在父页上的链接文字，打开子页面时用来给里面的媒体当描述
        var pageTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (first.Ok)
            ParsePage(first.Body, startUrl, startUri, opts, hits, seenHit, candidates, seenPage, pageTitles);
        else
            outcome.PagesFailed = 1;

        outcome.Candidates = candidates.Count;
        Report(progress, 1, Math.Min(candidates.Count, Math.Max(0, opts.MaxPages - 1)) + 1,
               hits.Count, outcome.PagesFailed, startUrl);

        // ---- 子页面（不递归，只下一层）----
        if (opts.FollowLinks && candidates.Count > 0 && hits.Count < opts.MaxHits)
        {
            var take = candidates.Take(Math.Max(0, opts.MaxPages - 1)).ToList();
            outcome.Truncated = candidates.Count > take.Count;
            outcome.PagesQueued = take.Count;

            if (take.Count > 0)
            {
                using var gate = new SemaphoreSlim(Math.Clamp(opts.Concurrency, 1, 8));
                var done = 1;
                var failed = outcome.PagesFailed;
                var total = take.Count + 1;

                var tasks = take.Select(async pageUrl =>
                {
                    await gate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        token.ThrowIfCancellationRequested();

                        var page = await FetchPageAsync(pageUrl, startUrl).ConfigureAwait(false);
                        if (!page.Ok)
                        {
                            Interlocked.Increment(ref failed);
                            return;
                        }

                        // 子页面只在本地解析，然后一次性并入共享结果，避免锁粒度太细
                        var localHits = new List<ScanHit>();
                        var localSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        pageTitles.TryGetValue(pageUrl, out var pageTitle);
                        ParsePage(page.Body, pageUrl, startUri, opts, localHits, localSeen,
                                  null, null, null, pageTitle);

                        lock (hits)
                        {
                            foreach (var hit in localHits)
                            {
                                if (hits.Count >= opts.MaxHits) break;
                                if (seenHit.Add(hit.Url)) hits.Add(hit);
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        Interlocked.Increment(ref failed);
                    }
                    finally
                    {
                        var finished = Interlocked.Increment(ref done);
                        Report(progress, finished, total, hits.Count, failed, pageUrl);
                        gate.Release();
                    }
                }).ToList();

                await Task.WhenAll(tasks).ConfigureAwait(false);

                outcome.PagesScanned = done;
                outcome.PagesFailed = failed;
            }
        }

        outcome.Hits.AddRange(hits);
        return outcome;
    }

    private static void Report(IProgress<ScanProgress>? progress, int done, int total, int hits, int failed, string current)
    {
        progress?.Report(new ScanProgress
        {
            PagesDone = done,
            PagesTotal = Math.Max(total, done),
            Hits = hits,
            Failed = failed,
            Current = current
        });
    }

    /// <summary>解析一页 HTML：把媒体地址塞进 hits，把可能是详情页的链接塞进 candidates。</summary>
    private static void ParsePage(
        string html, string pageUrl, Uri startUri, ScanOptions opts,
        List<ScanHit> hits, HashSet<string> seenHit,
        List<string>? candidates, HashSet<string>? seenPage,
        Dictionary<string, string>? pageTitles = null,
        string? pageTitle = null)
    {
        if (string.IsNullOrEmpty(html)) return;

        // 这一页自己的「名字」：父页上那个链接的文字优先，没有就用它自己的 <title>。
        // 详情页里的 <video src> 本身没有锚文本，就靠这个让用户下载前知道是哪个视频。
        var fallback = ResolvePageTitle(html, pageTitle);

        // 这一页上写着的发布日期，跟着它下面的媒体一起带走
        var pageDate = ResolvePageDate(html);

        void Add(string url, string? text = null)
            => AddHit(url, pageUrl, opts, hits, seenHit,
                      string.IsNullOrWhiteSpace(text) ? fallback : text, pageDate);

        // 1) <video src> / <audio src> / <source src> / <img src>
        foreach (Match m in MediaSrcRx.Matches(html))
            Add(WebUtility.HtmlDecode(m.Groups["v"].Value));

        // 2) 懒加载属性（播放器把真实地址挂 data-src 之类）
        foreach (Match m in LazyAttrRx.Matches(html))
            Add(WebUtility.HtmlDecode(m.Groups["v"].Value));

        // 3) 正文里内嵌的绝对媒体地址（JSON、JS 字符串里都常见）
        foreach (Match m in InlineUrlRx.Matches(html))
            Add(m.Groups["v"].Value);

        // 4) <a href>：是媒体就收，是页面就排队（子页面只收媒体，不再往下排队）
        var linkTexts = CollectAnchorTexts(html, pageUrl);

        foreach (Match m in AnchorRx.Matches(html))
        {
            var raw = WebUtility.HtmlDecode(m.Groups["v"].Value).Trim();
            if (raw.Length == 0) continue;
            if (!TryAbsolute(raw, pageUrl, out var abs)) continue;

            linkTexts.TryGetValue(abs, out var text);

            var group = GroupOf(abs);

            if (group is "video" or "audio" or "stream" or "image" or "file")
            {
                Add(abs, text);
                continue;
            }

            // 白名单里点名要 html 之类时，网页本身也当结果收（这样「隐藏 HTML 网页」才有东西可藏）
            if (group == "page" && ExplicitlyWanted(abs, opts))
            {
                Add(abs, text);
                continue;
            }

            if (group != "page") continue;                  // css/js 之类直接跳过
            if (candidates == null || seenPage == null) continue;
            if (!Wanted(abs, startUri, opts)) continue;
            if (!seenPage.Add(abs)) continue;

            candidates.Add(abs);

            // 记住这个子页面在父页上叫什么，等会儿打开它时带给里面的媒体
            if (pageTitles != null && !string.IsNullOrWhiteSpace(text))
                pageTitles[abs] = text;
        }
    }

    /// <summary>取这一页的描述文字：父页链接文字 &gt; &lt;title&gt; &gt; 空。</summary>
    private static string? ResolvePageTitle(string html, string? fromParent)
    {
        if (!string.IsNullOrWhiteSpace(fromParent)) return CleanAnchorText(fromParent);

        var m = TitleRx.Match(html);
        if (!m.Success) return null;

        return CleanAnchorText(WebUtility.HtmlDecode(m.Groups["t"].Value));
    }

    /// <summary>
    /// 找这一页的发布日期。按可靠性从高到低：内嵌 JSON 数据 → meta → &lt;time&gt; → 正文里的裸日期。
    /// 找不到就返回 null，不猜。
    /// </summary>
    private static string? ResolvePageDate(string html)
    {
        foreach (var rx in new[] { JsonLdDateRx, MetaDateRx, TimeTagDateRx })
        {
            var m = rx.Match(html);
            if (m.Success && NormalizeDate(m.Groups["d"].Value) is { } date) return date;
        }

        var loose = LooseDateRx.Match(html);
        return loose.Success ? NormalizeDate(loose.Groups["d"].Value) : null;
    }

    /// <summary>把各种写法的日期收成 yyyy-MM-dd；认不出来就原样留着（宁可显示原文，也不瞎改）。</summary>
    private static string? NormalizeDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var s = raw.Trim();
        if (s.Length is < 4 or > 40) return null;

        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dt))
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        return s.Length <= 10 ? s : null;
    }

    /// <summary>把「链接地址 → 锚文本」先摊平出来，收 hit 的时候顺手带上。</summary>
    private static Dictionary<string, string> CollectAnchorTexts(string html, string pageUrl)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!html.Contains("<a", StringComparison.OrdinalIgnoreCase)) return map;

        foreach (Match m in AnchorTextRx.Matches(html))
        {
            var text = CleanAnchorText(m.Groups["text"].Value);
            if (text.Length == 0) continue;

            var href = AnchorRx.Match("<a" + m.Groups["attrs"].Value + ">");
            if (!href.Success) continue;

            var raw = WebUtility.HtmlDecode(href.Groups["v"].Value).Trim();
            if (raw.Length == 0) continue;
            if (!TryAbsolute(raw, pageUrl, out var abs)) continue;

            map.TryAdd(abs, text);
        }

        return map;
    }

    private static string CleanAnchorText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var flat = string.Join(' ', WebUtility.HtmlDecode(text)
            .Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)).Trim();

        return flat.Length > 80 ? flat[..80] + "…" : flat;
    }

    private static void AddHit(string rawUrl, string pageUrl, ScanOptions opts,
                               List<ScanHit> hits, HashSet<string> seenHit,
                               string? text = null, string? uploadDate = null)
    {
        var url = (rawUrl ?? "").Trim();
        if (url.Length == 0) return;
        if (!TryAbsolute(url, pageUrl, out var abs)) return;

        var group = GroupOf(abs);
        if (!WantedHit(abs, group, opts)) return;
        if (hits.Count >= opts.MaxHits) return;
        if (!seenHit.Add(abs)) return;

        hits.Add(new ScanHit
        {
            Url = abs,
            SourcePage = pageUrl,
            Group = group,
            TypeText = FileNaming.TypeText(abs),
            Text = text ?? "",
            UploadDate = uploadDate ?? ""
        });
    }

    /// <summary>这条地址要不要收：填了后缀白名单就按后缀，否则按分类开关。</summary>
    private static bool WantedHit(string url, string group, ScanOptions opts)
    {
        if (group == "asset") return false;

        // 黑名单优先：用户明确说了不要的后缀，不管分类勾没勾都排除
        var banned = SplitExtensions(opts.ExcludeExtensions);
        if (banned.Length > 0
            && banned.Contains(FileNaming.Extension(url), StringComparer.OrdinalIgnoreCase))
            return false;

        var exts = SplitExtensions(opts.ExtensionFilter);

        if (exts.Length > 0)
            return exts.Contains(FileNaming.Extension(url), StringComparer.OrdinalIgnoreCase);

        // 没填白名单时网页不进结果（扫描是用来找音视频/图片/附件的）
        if (group == "page") return false;

        return GroupEnabled(group, opts);
    }

    /// <summary>后缀白名单里是不是明确点了这个后缀（用来判断「用户真的想要网页」）。</summary>
    private static bool ExplicitlyWanted(string url, ScanOptions opts)
    {
        var exts = SplitExtensions(opts.ExtensionFilter);

        return exts.Length > 0
               && exts.Contains(FileNaming.Extension(url), StringComparer.OrdinalIgnoreCase);
    }

    private static string[] SplitExtensions(string? filter) => (filter ?? "")
        .Split(new[] { ',', '，', ';', '；', ' ', '\t' },
               StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(e => e.TrimStart('*', '.').ToLowerInvariant())
        .Where(e => e.Length > 0)
        .Distinct()
        .ToArray();

    private static bool GroupEnabled(string group, ScanOptions opts) => group switch    {
        "video" => opts.WantVideo,
        "audio" => opts.WantAudio,
        "stream" => opts.WantVideo || opts.WantAudio,
        "image" => opts.WantImage,
        "file" => opts.WantFile,
        _ => false
    };

    private static bool Wanted(string url, Uri startUri, ScanOptions opts)
    {
        if (!FileNaming.IsHttpUrl(url)) return false;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;

        if (opts.SameHostOnly
            && !string.Equals(uri.Host, startUri.Host, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (opts.ScopeToStartPath && !InStartScope(uri, startUri)) return false;

        var keywords = (opts.LinkKeyword ?? "")
            .Split(new[] { ',', '，', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (keywords.Length == 0) return true;

        return keywords.Any(k => url.Contains(k, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 候选页面是不是还在起始地址那一层目录下。
    /// 起始路径像目录（/u/abc）就取整段做前缀，像文件（/index.html）就退到它所在目录；
    /// 落在根目录时不做限制。
    /// </summary>
    private static bool InStartScope(Uri candidate, Uri start)
    {
        var path = start.AbsolutePath;

        if (string.IsNullOrEmpty(path) || path == "/") return true;

        var lastSegment = path[(path.LastIndexOf('/') + 1)..];
        var looksLikeFile = lastSegment.Contains('.');

        var dir = looksLikeFile
            ? path[..(path.LastIndexOf('/') + 1)]
            : (path.EndsWith('/') ? path : path + "/");

        if (dir.Length <= 1) return true;   // 根目录，不限制

        return candidate.AbsolutePath.StartsWith(dir, StringComparison.OrdinalIgnoreCase)
               || candidate.AbsolutePath.Equals(dir.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryAbsolute(string raw, string baseUrl, out string absolute)
    {
        absolute = "";

        if (raw.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (raw.StartsWith("#")) return false;

        try
        {
            if (Uri.TryCreate(raw, UriKind.Absolute, out var direct)
                && (direct.Scheme == Uri.UriSchemeHttp || direct.Scheme == Uri.UriSchemeHttps))
            {
                absolute = direct.ToString();
                return true;
            }

            if (Uri.TryCreate(new Uri(baseUrl), raw, out var combined)
                && (combined.Scheme == Uri.UriSchemeHttp || combined.Scheme == Uri.UriSchemeHttps))
            {
                absolute = combined.ToString();
                return true;
            }
        }
        catch
        {
            // 相对路径乱七八糟时直接放弃这一条
        }

        return false;
    }

    /// <summary>按后缀把地址分个类：page 是候选详情页，asset 是 css/js 这类不关心的。</summary>
    private static string GroupOf(string url) => FileNaming.Extension(url) switch
    {
        "" => "page",
        "html" or "htm" or "xhtml" or "shtml" or "php" or "asp" or "aspx" or "jsp" or "cgi" or "do" or "action" => "page",
        "mp4" or "webm" or "mkv" or "avi" or "mov" or "flv" or "wmv" or "m4v" or "ts" or "mpg" or "mpeg" or "3gp" => "video",
        "mp3" or "m4a" or "aac" or "ogg" or "opus" or "wav" or "flac" or "wma" => "audio",
        "m3u8" or "mpd" => "stream",
        "jpg" or "jpeg" or "png" or "gif" or "webp" or "bmp" or "svg" or "ico" or "tif" or "tiff" or "avif" => "image",
        "css" or "js" or "map" or "json" or "xml" or "woff" or "woff2" or "ttf" or "otf" or "eot" => "asset",
        _ => "file"
    };

    private static async Task<(bool Ok, string Body)> FetchAsync(
        HttpClient client, string url, string referer, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Referer", referer);

            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode) return (false, "");

            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (mediaType.Length > 0
                && !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)
                && !mediaType.Contains("text", StringComparison.OrdinalIgnoreCase)
                && !mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);

            var encoding = Encoding.UTF8;
            var charset = response.Content.Headers.ContentType?.CharSet;
            if (!string.IsNullOrWhiteSpace(charset))
            {
                try { encoding = Encoding.GetEncoding(charset.Trim('"', ' ')); }
                catch { encoding = Encoding.UTF8; }
            }

            using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);

            var buffer = new char[MaxHtmlChars];
            var read = await reader.ReadBlockAsync(buffer.AsMemory(), token).ConfigureAwait(false);

            return (true, new string(buffer, 0, read));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (false, "");
        }
    }
}
