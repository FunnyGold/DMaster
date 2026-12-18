using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DMaster.Core;

public sealed class DashSegment
{
    public required string Url { get; init; }
}

/// <summary>一条轨道（视频或音频），包含初始化段与全部分段。</summary>
public sealed class DashTrack
{
    public List<DashSegment> Segments { get; } = new();
    public string? InitUrl { get; set; }

    /// <summary>MPD 里 Representation 的 id，用来在多个清晰度之间做选择。</summary>
    public string Id { get; set; } = "";

    public bool IsAudio { get; set; }
    public long Bandwidth { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public override string ToString()
        => $"{(IsAudio ? "audio" : "video")} {Bandwidth / 1000} kbps · {Segments.Count} 段";
}

public sealed class DashManifest
{
    public List<DashTrack> Tracks { get; } = new();
    public bool IsLive { get; set; }
}

/// <summary>清单里的一个视频清晰度，给界面的下拉框用。</summary>
public sealed class DashVariant
{
    public string Id { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public long Bandwidth { get; set; }

    public string Label
    {
        get
        {
            var size = Height > 0
                ? Width > 0 ? $"{Width}×{Height}" : $"{Height}p"
                : "未知分辨率";

            return $"{size} · {Bandwidth / 1000} kbps";
        }
    }

    public override string ToString() => Label;
}

/// <summary>
/// 极简 MPD 解析：只处理点播（static）清单里的 SegmentTemplate / SegmentList / 单文件（SegmentBase）。
/// 目标是把「最高码率的视频轨 + 单独的音频轨」拆成分段列表，够用即可。
/// </summary>
public static class DashParser
{
    private static readonly Regex NumberToken = new(@"\$Number(?:%0(\d+)d)?\$", RegexOptions.Compiled);
    private static readonly Regex TimeToken = new(@"\$Time(?:%0(\d+)d)?\$", RegexOptions.Compiled);

    private const int MaxSegments = 200_000;

    public static DashManifest Parse(string xml, Uri mpdUri)
    {
        var doc = XDocument.Parse(xml);
        var mpd = doc.Root ?? throw new FormatException("MPD 内容为空");

        var manifest = new DashManifest
        {
            IsLive = string.Equals((string?)mpd.Attribute("type"), "dynamic", StringComparison.OrdinalIgnoreCase)
        };

        var presentation = ParseDuration((string?)mpd.Attribute("mediaPresentationDuration"));
        var mpdBase = Chain(mpdUri, Child(mpd, "BaseURL"));

        foreach (var period in Children(mpd, "Period"))
        {
            var periodBase = Chain(mpdBase, Child(period, "BaseURL"));
            var periodDuration = ParseDuration((string?)period.Attribute("duration")) ?? presentation;

            foreach (var set in Children(period, "AdaptationSet"))
            {
                var setBase = Chain(periodBase, Child(set, "BaseURL"));
                var setMime = (string?)set.Attribute("mimeType")
                              ?? (string?)set.Attribute("contentType") ?? "";

                foreach (var rep in Children(set, "Representation"))
                {
                    var mime = (string?)rep.Attribute("mimeType") ?? setMime;

                    if (mime.StartsWith("image", StringComparison.OrdinalIgnoreCase)) continue;
                    if (mime.StartsWith("text", StringComparison.OrdinalIgnoreCase)) continue;

                    var track = new DashTrack
                    {
                        Id = (string?)rep.Attribute("id") ?? "",
                        IsAudio = mime.Contains("audio", StringComparison.OrdinalIgnoreCase),
                        Bandwidth = ParseLong((string?)rep.Attribute("bandwidth")) ?? 0,
                        Width = (int)(ParseLong((string?)rep.Attribute("width")) ?? 0),
                        Height = (int)(ParseLong((string?)rep.Attribute("height")) ?? 0)
                    };

                    var repBase = Chain(setBase, Child(rep, "BaseURL"));
                    var hasOwnBase = Child(rep, "BaseURL") != null || Child(set, "BaseURL") != null;
                    var repId = (string?)rep.Attribute("id") ?? "";

                    ReadTrack(rep, set, repBase, hasOwnBase, repId, track, periodDuration);

                    if (track.Segments.Count > 0)
                        manifest.Tracks.Add(track);
                }
            }
        }

        return manifest;
    }

    private static void ReadTrack(
        XElement rep, XElement set, Uri baseUri, bool hasOwnBase,
        string repId, DashTrack track, TimeSpan? periodDuration)
    {
        var repTemplate = Child(rep, "SegmentTemplate");
        var setTemplate = Child(set, "SegmentTemplate");
        var repList = Child(rep, "SegmentList");
        var setList = Child(set, "SegmentList");

        // ---- SegmentTemplate（$Number$ 或 $Time$） ----
        if (repTemplate != null || setTemplate != null)
        {
            var media = Attr(repTemplate, setTemplate, "media");
            var initialization = Attr(repTemplate, setTemplate, "initialization");

            if (!string.IsNullOrEmpty(initialization))
                track.InitUrl = Resolve(baseUri, Expand(initialization, repId, track.Bandwidth, null, null));

            if (string.IsNullOrEmpty(media)) return;

            var startNumber = ParseLong(Attr(repTemplate, setTemplate, "startNumber")) ?? 1;
            var timescale = Math.Max(1, ParseLong(Attr(repTemplate, setTemplate, "timescale")) ?? 1);
            var duration = ParseLong(Attr(repTemplate, setTemplate, "duration")) ?? 0;
            var offset = ParseLong(Attr(repTemplate, setTemplate, "presentationTimeOffset")) ?? 0;

            var timeline = Child(repTemplate, "SegmentTimeline") ?? Child(setTemplate, "SegmentTimeline");

            if (timeline != null)
            {
                var times = ExpandTimeline(timeline, offset, periodDuration, timescale);

                for (var i = 0; i < times.Count; i++)
                {
                    var url = Expand(media, repId, track.Bandwidth, startNumber + i, times[i]);
                    track.Segments.Add(new DashSegment { Url = Resolve(baseUri, url) });
                }

                return;
            }

            if (duration <= 0 || periodDuration is not { TotalSeconds: > 0 } span) return;

            var count = (int)Math.Ceiling(span.TotalSeconds * timescale / duration);
            if (count <= 0 || count > MaxSegments) return;

            for (var i = 0; i < count; i++)
            {
                var url = Expand(media, repId, track.Bandwidth, startNumber + i, null);
                track.Segments.Add(new DashSegment { Url = Resolve(baseUri, url) });
            }

            return;
        }

        // ---- SegmentList ----
        if (repList != null || setList != null)
        {
            var init = Child(repList, "Initialization") ?? Child(setList, "Initialization");
            var initUrl = (string?)init?.Attribute("sourceURL");

            if (!string.IsNullOrEmpty(initUrl))
                track.InitUrl = Resolve(baseUri, initUrl);

            foreach (var url in Children(repList, "SegmentURL").Concat(Children(setList, "SegmentURL")))
            {
                var media = (string?)url.Attribute("media");
                if (!string.IsNullOrEmpty(media))
                    track.Segments.Add(new DashSegment { Url = Resolve(baseUri, media) });
            }

            return;
        }

        // ---- SegmentBase：整文件下载（没有分片信息时只能这样） ----
        if (hasOwnBase && (Child(rep, "SegmentBase") != null || Child(set, "SegmentBase") != null))
            track.Segments.Add(new DashSegment { Url = baseUri.ToString() });
    }

    private static List<long> ExpandTimeline(XElement timeline, long offset, TimeSpan? periodDuration, long timescale)
    {
        var result = new List<long>();
        long current = 0;

        foreach (var s in Children(timeline, "S"))
        {
            var t = ParseLong((string?)s.Attribute("t"));
            if (t.HasValue) current = t.Value - offset;

            var d = ParseLong((string?)s.Attribute("d")) ?? 0;
            var r = ParseLong((string?)s.Attribute("r")) ?? 0;
            if (d <= 0) continue;

            if (r >= 0)
            {
                for (var i = 0; i <= r && result.Count < MaxSegments; i++)
                {
                    result.Add(current);
                    current += d;
                }
            }
            else
            {
                // r = -1：一直重复到声明的时间结束
                var end = periodDuration is { TotalSeconds: > 0 } span
                    ? (long)Math.Round(span.TotalSeconds * timescale)
                    : current + d;

                while (current < end && result.Count < MaxSegments)
                {
                    result.Add(current);
                    current += d;
                }
            }
        }

        return result;
    }

    private static string Expand(string template, string repId, long bandwidth, long? number, long? time)
    {
        var text = template.Replace("$$", "\u0001");

        text = text.Replace("$RepresentationID$", repId);
        text = text.Replace("$Bandwidth$", bandwidth.ToString(CultureInfo.InvariantCulture));

        if (number is { } n)
        {
            text = NumberToken.Replace(text, m => m.Groups[1].Success
                ? n.ToString("D" + m.Groups[1].Value, CultureInfo.InvariantCulture)
                : n.ToString(CultureInfo.InvariantCulture));
        }

        if (time is { } t)
        {
            text = TimeToken.Replace(text, m => m.Groups[1].Success
                ? t.ToString("D" + m.Groups[1].Value, CultureInfo.InvariantCulture)
                : t.ToString(CultureInfo.InvariantCulture));
        }

        return text.Replace("\u0001", "$");
    }

    private static string? Attr(XElement? primary, XElement? fallback, string name)
        => (string?)primary?.Attribute(name) ?? (string?)fallback?.Attribute(name);

    private static IEnumerable<XElement> Children(XElement? parent, string localName)
        => parent is null
            ? Enumerable.Empty<XElement>()
            : parent.Elements().Where(e => e.Name.LocalName == localName);

    private static XElement? Child(XElement? parent, string localName)
        => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    private static Uri Chain(Uri baseUri, XElement? baseUrlElement)
    {
        var text = baseUrlElement?.Value?.Trim();
        if (string.IsNullOrEmpty(text)) return baseUri;

        try { return new Uri(baseUri, text); }
        catch { return baseUri; }
    }

    private static string Resolve(Uri baseUri, string relative)
    {
        try { return new Uri(baseUri, relative.Trim()).ToString(); }
        catch { return relative.Trim(); }
    }

    private static TimeSpan? ParseDuration(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        try { return System.Xml.XmlConvert.ToTimeSpan(text.Trim()); }
        catch { return null; }
    }

    private static long? ParseLong(string? text)
        => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}

/// <summary>
/// DASH(mpd) 下载：选最高码率的视频轨（有单独音频轨时一并下载），
/// 分片并行抓取、按顺序拼接成 fMP4。视频/音频是分开的文件，需要合并时用 ffmpeg。
/// </summary>
public sealed class DashDownloader
{
    private readonly HttpClient _http;

    public DashDownloader(HttpClient http) => _http = http;

    /// <summary>同时下载几个分片，由设置决定（1–8），这里只兜底。</summary>
    private const int DefaultParallelSegments = 4;

    public static bool LooksLikeDash(string url)
    {
        try
        {
            return new Uri(url).AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>给界面用：列出清单里的视频清晰度（按码率从高到低）。</summary>
    public static List<DashVariant> ListVariants(string xml, Uri mpdUri)
        => DashParser.Parse(xml, mpdUri)
            .Tracks
            .Where(t => !t.IsAudio)
            .OrderByDescending(t => t.Bandwidth)
            .Select(t => new DashVariant
            {
                Id = t.Id,
                Width = t.Width,
                Height = t.Height,
                Bandwidth = t.Bandwidth
            })
            .ToList();

    public async Task RunAsync(DownloadTask task, AppSettings settings, RateLimiter limiter, CancellationToken ct)    {
        var mpdUri = new Uri(task.Url);
        var xml = await GetTextAsync(mpdUri, task, settings, ct);

        if (!xml.Contains("<MPD", StringComparison.OrdinalIgnoreCase))
            throw new IOException("这不是有效的 DASH 清单（mpd），可能已失效或需要登录");

        var manifest = DashParser.Parse(xml, mpdUri);

        if (manifest.IsLive)
            throw new IOException("这是直播流（dynamic MPD），暂不支持");

        var videos = manifest.Tracks.Where(t => !t.IsAudio).OrderByDescending(t => t.Bandwidth).ToList();

        // 用户在界面上指定了清晰度就按 id 取，找不到（清单变了）就退回最高码率
        var video = string.IsNullOrEmpty(task.Quality)
            ? videos.FirstOrDefault()
            : videos.FirstOrDefault(t => t.Id == task.Quality) ?? videos.FirstOrDefault();

        var audio = manifest.Tracks.Where(t => t.IsAudio).OrderByDescending(t => t.Bandwidth).FirstOrDefault();

        var primary = video ?? audio;
        if (primary is null) throw new IOException("清单里没有可下载的音视频轨");

        var separateAudio = video != null && audio != null;

        var videoPath = video != null ? AdjustPath(task, ".mp4", settings) : AdjustPath(task, ".m4a", settings);

        // 同样支持"同名跳过"
        if (FileNaming.ExistingAction == ExistingFileAction.Skip &&
            task.DownloadedBytes == 0 &&
            File.Exists(videoPath))
        {
            task.Skipped = true;
            task.TotalBytes = new FileInfo(videoPath).Length;
            task.DownloadedBytes = task.TotalBytes;
            task.ResumeNote = "同名文件已经存在，按设置跳过";
            return;
        }
        var audioPath = separateAudio ? AudioPath(videoPath) : videoPath;

        task.SupportsRange = false;
        task.TotalBytes = -1;
        task.DownloadedBytes = 0;
        task.ProgressTotal = CountSegments(primary) + (separateAudio ? CountSegments(audio!) : 0);
        task.ProgressDone = 0;
        task.State = TaskState.Downloading;
        task.FilePath = videoPath;

        await DownloadTrackAsync(primary, videoPath, task, settings, limiter, ct);

        if (separateAudio)
            await DownloadTrackAsync(audio!, audioPath, task, settings, limiter, ct);

        if (separateAudio && settings.MergeAudioVideo)
            await TryMergeTracksAsync(videoPath, audioPath, task, ct);

        task.TotalBytes = task.DownloadedBytes;
        task.ProgressTotal = -1;
        task.ProgressDone = -1;
    }

    /// <summary>
    /// 音视频分轨时，如果机器上能找到 ffmpeg，就无损合并成一个 mp4 并删掉分轨。
    /// 找不到或者合并失败就保持两个文件（README 里有手动命令），不打断任务。
    /// </summary>
    private static async Task TryMergeTracksAsync(string videoPath, string audioPath, DownloadTask task, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var ffmpeg = Ffmpeg.Locate();
        if (ffmpeg is null) return;

        var folder = Path.GetDirectoryName(videoPath) ?? ".";
        string? temp = null;

        try
        {
            // 用本次任务独占的随机临时文件，绝不使用固定的 <video>.merged.mp4，
            // 也不会碰目录里用户原有的同名文件（无论合并成功还是失败）
            temp = Ffmpeg.CreateExclusiveTempFile(folder, Path.GetExtension(videoPath));

            var (ok, _) = await Ffmpeg.MergeAsync(ffmpeg, videoPath, audioPath, temp, ct);
            if (!ok) return;

            ct.ThrowIfCancellationRequested();

            if (!File.Exists(temp) || new FileInfo(temp).Length <= 0) return;

            var size = new FileInfo(temp).Length;

            // temp 与 videoPath 同目录，改名即原子替换本任务刚刚下载的视频轨
            File.Move(temp, videoPath, overwrite: true);
            temp = null;

            // 合并结果已经落位，再清理本次下载出来的音频分轨；删不掉就留着
            try { File.Delete(audioPath); } catch { }

            task.FilePath = videoPath;
            task.TotalBytes = size;
            task.DownloadedBytes = size;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 合并/落位失败保持两个分轨文件，不打断任务
        }
        finally
        {
            // 只删除本次任务独占创建的临时文件；正式分轨和用户原有文件都不碰
            if (temp != null)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
    }

    private static int CountSegments(DashTrack track)
        => track.Segments.Count + (track.InitUrl != null ? 1 : 0);

    private async Task DownloadTrackAsync(
        DashTrack track, string targetPath, DownloadTask task,
        AppSettings settings, RateLimiter limiter, CancellationToken ct)
    {
        var part = FileNaming.PreparePart(targetPath);
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using (var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 1 << 16))
        {
            if (track.InitUrl != null)
            {
                var init = await FetchAsync(new Uri(track.InitUrl), null, task, settings, limiter, ct);
                await stream.WriteAsync(init, ct);
                task.AddDownloaded(init.Length);
                task.ProgressDone = Math.Min(task.ProgressTotal, task.ProgressDone + 1);
            }

            var parallel = Math.Clamp(settings.StreamParallelism > 0 ? settings.StreamParallelism : DefaultParallelSegments, 1, 8);
            using var gate = new SemaphoreSlim(parallel, parallel);

            // 和 HLS 一样：只保留一小批在飞的分片，别把整条轨道的分片一次性建成 Task
            //（否则先下完的分片全堆在内存里等按序写盘，长视频会吃爆内存）。
            var windowSize = parallel * 2;
            var queue = new Queue<Task<byte[]>>(windowSize);
            var next = 0;

            while (next < track.Segments.Count || queue.Count > 0)
            {
                while (queue.Count < windowSize && next < track.Segments.Count)
                    queue.Enqueue(FetchAsync(new Uri(track.Segments[next++].Url), gate, task, settings, limiter, ct));

                ct.ThrowIfCancellationRequested();

                var bytes = await queue.Dequeue();
                await stream.WriteAsync(bytes, ct);
                task.AddDownloaded(bytes.Length);
                task.ProgressDone = Math.Min(task.ProgressTotal, task.ProgressDone + 1);
            }
        }

        var finalSize = new FileInfo(part).Length;

        if (File.Exists(targetPath)) File.Delete(targetPath);
        FileNaming.MoveInto(part, targetPath, overwrite: true);

        // 和 DownloadEngine 一样：Move 到设备名会假装成功，必须实地确认
        FileNaming.VerifyLanded(targetPath, finalSize);

        try { File.Delete(FileNaming.MetaPath(targetPath)); } catch { }
    }

    private async Task<byte[]> FetchAsync(
        Uri uri, SemaphoreSlim? gate, DownloadTask task,
        AppSettings settings, RateLimiter limiter, CancellationToken ct)
    {
        if (gate != null) await gate.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            var attempt = 0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                try
                {
                    using var req = HttpUtil.BuildRequest(uri.ToString(), settings, null, task.Context);
                    using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                        .WaitAsync(TimeSpan.FromSeconds(60), ct);

                    if (!resp.IsSuccessStatusCode)
                    {
                        var code = (int)resp.StatusCode;

                        // 404/410 这类分片，重试五次也是同一个答案，别白等；
                        // 403 例外——文件站常用它表达"限流"，等一会儿能过。
                        if (!DownloadErrors.IsRetryable(resp.StatusCode) && code is not (403 or 429))
                            throw new NonRetryableException($"HTTP {code} {resp.ReasonPhrase}");

                        throw new HttpRequestException($"HTTP {code} {resp.ReasonPhrase}");
                    }

                    await using var stream = await resp.Content.ReadAsStreamAsync(ct);

                    using var ms = new MemoryStream();
                    var buffer = new byte[Math.Min(settings.BufferSize, 64 * 1024)];

                    while (true)
                    {
                        var read = await stream.ReadAsync(buffer, ct).AsTask()
                            .WaitAsync(TimeSpan.FromSeconds(30), ct);
                        if (read <= 0) break;

                        await limiter.AcquireAsync(read, ct);
                        ms.Write(buffer, 0, read);
                    }

                    return ms.ToArray();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (NonRetryableException)
                {
                    // 重试没意义，直接让任务失败
                    throw;
                }
                catch (Exception ex)
                {
                    attempt++;
                    if (attempt > Math.Max(1, settings.MaxRetries))
                        throw new IOException($"分段下载失败：{ex.Message}", ex);

                    await Task.Delay(Math.Min(4000, 400 * (int)Math.Pow(2, Math.Min(attempt, 4))), ct);
                }
            }
        }
        finally
        {
            gate?.Release();
        }
    }

    private async Task<string> GetTextAsync(Uri uri, DownloadTask task, AppSettings settings, CancellationToken ct)
    {
        using var req = HttpUtil.BuildRequest(uri.ToString(), settings, null, task.Context);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct)
            .WaitAsync(TimeSpan.FromSeconds(45), ct);

        if (!resp.IsSuccessStatusCode)
            throw new IOException($"获取 DASH 清单失败：HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");

        return await resp.Content.ReadAsStringAsync(ct);
    }

    internal static string AdjustPath(DownloadTask task, string ext, AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(task.FilePath))
        {
            var current = task.FilePath;
            var wanted = Path.ChangeExtension(current, ext);

            if (string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase)) return current;

            // 换扩展名等于换落盘路径：旧路径是 RunCoreAsync 用 Reserve 占住的，
            // 不释放会一直"被占用"，之后同名的任务只能拿到 (1)。
            var next = FileNaming.Reserve(FileNaming.EnsureUnique(wanted));
            FileNaming.Release(current);
            return next;
        }

        // 没指定目录时跟 HTTP 下载一致：用设置里的默认下载目录（以前会落到 %USERPROFILE%）
        var folder = FolderRouter.Resolve(settings, task, fallbackCategory: "视频");
        var stem = FileNaming.StreamStem(task.Url);
        return FileNaming.Reserve(FileNaming.EnsureUnique(Path.Combine(folder, stem + ext)));
    }

    private static string AudioPath(string videoPath)
    {
        var dir = Path.GetDirectoryName(videoPath) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(videoPath);

        return FileNaming.EnsureUnique(Path.Combine(dir, stem + ".audio.m4a"));
    }
}
