using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;

namespace DMaster.Core;

/// <summary>单个任务的实际下载逻辑：探测 → 分段 → 多线程拉取 → 合并落盘。</summary>
public sealed class DownloadEngine
{
    private readonly HttpClient _http;

    /// <summary>
    /// 原本有进度却没法接着下、只能从头来时触发，参数是任务和给人看的原因。
    /// 可能从后台线程调用，订阅方自己切线程。
    /// </summary>
    public Action<DownloadTask, string>? ResumeReset { get; set; }

    public DownloadEngine(HttpClient http) => _http = http;

    /// <summary>引擎的诊断出口，由 App 接到 data\diag.log。续传判定这类"看不见的决定"都往这里写。</summary>
    public static Action<string>? Log { get; set; }

    private static void Trace(string message)
    {
        try { Log?.Invoke(message); } catch { }
    }

    /// <summary>读响应体前一小段，用来认出"限流"这类带说明的错误；读不出来就算了。</summary>
    private static async Task<string?> ReadSmallBodyAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try { return await resp.Content.ReadAsStringAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct); }
        catch { return null; }
    }

    private static string Shorten(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length > 160 ? text[..160] + "…" : text;
    }

    public async Task RunAsync(DownloadTask task, AppSettings settings, RateLimiter limiter, CancellationToken ct)
    {
        // 有的服务器把头部的 Accept-Ranges 和实际行为对不上：探测时给 206，真下起来却整份回 200。
        // 那种情况下多分段会各自把文件从头传一遍（8 段就是 8 倍流量，而进度条看着完全正常）。
        // 只允许降级一次：改成单线程从头下，之后不再走这条路。
        var degraded = false;

        while (true)
        {
            try
            {
                await RunAttemptAsync(task, settings, limiter, ct);
                return;
            }
            catch (RangeIgnoredException) when (!degraded)
            {
                degraded = true;

                Trace($"[range] {task.FileName}: 服务器没有按 Range 返回，改为单线程从头下载");

                task.SupportsRange = false;
                task.Segments = BuildSegments(task.TotalBytes, 1, false, smart: false);
                task.DownloadedBytes = 0;
                task.ResumeNote = "服务器没有按请求的范围返回内容，已改为单线程从头下载。";
                try { ResumeReset?.Invoke(task, task.ResumeNote); } catch { }
            }
        }
    }

    private async Task RunAttemptAsync(DownloadTask task, AppSettings settings, RateLimiter limiter, CancellationToken ct)
    {
        if (LinkResolver.WouldRewrite(task.Url))
            Trace($"[link] {task.Url} → {LinkResolver.Resolve(task.Url)}");

        // 「同名文件已存在」策略是跳过：连网络都不碰，直接把任务标成完成。
        // 只对普通文件且还没开始过的任务生效——续传到一半的不能这么判。
        if (FileNaming.ExistingAction == ExistingFileAction.Skip
            && task.Mode == DownloadMode.Http
            && !HlsDownloader.LooksLikeHls(task.Url)
            && !DashDownloader.LooksLikeDash(task.Url)
            && task.Segments.Count == 0
            && !string.IsNullOrEmpty(task.FilePath)
            && File.Exists(task.FilePath))
        {
            task.TotalBytes = new FileInfo(task.FilePath).Length;
            task.DownloadedBytes = task.TotalBytes;
            task.Skipped = true;
            task.ResumeNote = "同名文件已经存在，按设置跳过";

            Trace($"[skip] {task.FileName}: 目标文件已存在，跳过下载");
            return;
        }

        // m3u8 走 HLS 流程：分段拉取 + 解密 + 合并
        if (task.Mode == DownloadMode.Hls || HlsDownloader.LooksLikeHls(task.Url))
        {
            task.Mode = DownloadMode.Hls;
            await new HlsDownloader(_http).RunAsync(task, settings, limiter, ct);
            return;
        }

        // mpd 走 DASH 流程：解析清单 → 分片拉取 → 拼成 fMP4
        if (task.Mode == DownloadMode.Dash || DashDownloader.LooksLikeDash(task.Url))
        {
            task.Mode = DownloadMode.Dash;
            await new DashDownloader(_http).RunAsync(task, settings, limiter, ct);
            return;
        }

        var part = string.IsNullOrEmpty(task.FilePath)
            ? ""
            : FileNaming.PreparePart(task.FilePath);

        // 光看 .part 的文件长度是没用的：下面 SetLength 会把它预先撑到完整大小，
        // 所以"长度 == TotalBytes"永远成立，哪怕只下了一成。真正要校验的是分段记录本身。
        var resumable = SegmentsAreSane(task, part);

        // .part.json 每 2 秒写一次，比 tasks.json（界面每 3 秒存）新。进程被强杀时它能补回
        // tasks.json 落后掉的那几秒；连分段记录都还没来得及存（崩在存档之前）时也靠它恢复。
        if (TaskMeta.TrySync(task, part))
        {
            Trace($"[resume] {task.FileName}: 用 .part.json 追回进度 → {DownloadTask.FormatBytes(task.DownloadedBytes)}");
            resumable = SegmentsAreSane(task, part);
        }

        string? resetReason = resumable ? null : "本地进度记录不完整";

        ProbeResult? info = null;

        if (resumable)
        {
            try
            {
                info = await HttpProbe.ProbeAsync(_http, settings, task.Url, ct, task.Context);
                if (info.Length > 0 && info.Length != task.TotalBytes)
                {
                    resumable = false;
                    resetReason = $"服务器上的文件大小变了（{DownloadTask.FormatBytes(task.TotalBytes)} → {DownloadTask.FormatBytes(info.Length)}）";
                }
                else if (!await VerifyResumeContentAsync(task, part, settings, ct))
                {
                    resumable = false;
                    resetReason = "已经下到本地的部分和服务器现在的内容对不上";
                }

                // ETag / Last-Modified 只留作诊断，不再当成"文件变没变"的证据：
                // 不少站点每次响应都现生成这两个头（尤其动态出文件的接口），
                // 拿它们判定会让正常的断点续传被误判成失效，几 GB 白下。
                Trace($"[resume] {task.FileName}: 判定={(resumable ? "保留进度" : "放弃进度")}；" +
                      $"ETag {task.ETag ?? "-"} → {info.ETag ?? "-"}；" +
                      $"Last-Modified {task.LastModified ?? "-"} → {info.LastModified ?? "-"}；" +
                      $"长度 {task.TotalBytes} → {info.Length}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                // 探测失败也可能只是暂时网络问题，但既然没法确认文件没变，只能当不能续传
                resumable = false;
                resetReason = "无法确认服务器上的文件是否还是原来那份（探测超时或失败）";
            }
        }

        if (!resumable)
        {
            // 本来已经下了一部分，现在要从头来：留个话说清楚，别让进度条无声归零
            var lost = task.DownloadedBytes > 0 ? task.DownloadedBytes : task.Segments.Sum(s => s.Done);
            if (lost > 0 && resetReason is not null)
            {
                task.ResumeNote = $"已放弃 {DownloadTask.FormatBytes(lost)} 的进度重新开始：{resetReason}";
                try { ResumeReset?.Invoke(task, task.ResumeNote); } catch { }
            }
            else
            {
                task.ResumeNote = null;
            }

            info ??= await HttpProbe.ProbeAsync(_http, settings, task.Url, ct, task.Context);

            task.TotalBytes = info.Length;
            task.ETag = info.ETag;
            task.LastModified = info.LastModified;
            task.SupportsRange = info.SupportsRange;

            if (string.IsNullOrWhiteSpace(task.FilePath))
                task.FilePath = FileNaming.Reserve(ResolveFilePath(task, info, settings));

            // 路径定下来之后再判一次「同名文件已存在」。自动命名的任务到这里才知道叫什么，
            // 前面那次检查只能覆盖"窗口里已经指定过文件名"的情况。
            if (FileNaming.ExistingAction == ExistingFileAction.Skip
                && task.Mode == DownloadMode.Http
                && File.Exists(task.FilePath))
            {
                task.TotalBytes = new FileInfo(task.FilePath).Length;
                task.DownloadedBytes = task.TotalBytes;
                task.Skipped = true;
                task.ResumeNote = "同名文件已经存在，按设置跳过";

                Trace($"[skip] {task.FileName}: 目标文件已存在，跳过下载");
                return;
            }

            task.Threads = Math.Clamp(task.Threads <= 0 ? settings.DefaultThreads : task.Threads, 1, 32);

            // 有的站点按 IP 限制同时打开的连接数（pixeldrain 就是），线程开太多会被直接拒绝
            var cap = LinkResolver.MaxConnections(task.Url);
            if (cap is > 0 && task.Threads > cap) task.Threads = cap.Value;

            task.Segments = BuildSegments(task.TotalBytes, task.Threads, task.SupportsRange, settings.SmartSegments);
            task.DownloadedBytes = 0;

            var dir = Path.GetDirectoryName(task.FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            part = FileNaming.PreparePart(task.FilePath);
            EnsureDiskSpace(part, task.FilePath, task.TotalBytes, settings);
        }
        else
        {
            task.DownloadedBytes = task.Segments.Sum(s => s.Done);
            var dir = Path.GetDirectoryName(task.FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }

        // 空文件直接完成
        if (task.TotalBytes == 0)
        {
            if (File.Exists(part)) File.Delete(part);
            File.WriteAllBytes(task.FilePath, Array.Empty<byte>());
            task.DownloadedBytes = 0;
            return;
        }

        using (var handle = File.OpenHandle(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            if (task.TotalBytes > 0)
            {
                var current = RandomAccess.GetLength(handle);
                if (current != task.TotalBytes) RandomAccess.SetLength(handle, task.TotalBytes);
            }

            task.State = TaskState.Downloading;

            Exception? firstError = null;
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var workers = task.Segments
                    .Select(seg => Task.Run(async () =>
                    {
                        try
                        {
                            await RunSegmentAsync(task, seg, handle, settings, limiter, linked.Token);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            // 被其它分段失败连带取消
                        }
                        catch (Exception ex)
                        {
                            Interlocked.CompareExchange(ref firstError, ex, null);
                            linked.Cancel();
                            throw;
                        }
                    }, linked.Token))
                    .ToArray();

                try { await Task.WhenAll(workers); }
                catch (OperationCanceledException) { }
            }

            ct.ThrowIfCancellationRequested();
            if (firstError != null) throw firstError;
        }

        // 所有分段完成 → 合并
        var missing = task.Segments.Any(s => s.Length > 0 && s.Done < s.Length);
        if (missing) throw new IOException("仍有分段未完成");

        FinalizeFile(task);
    }

    /// <summary>
    /// 判断这个任务还能不能接着上次的进度续传。
    ///
    /// 这里不看 .part 的文件长度——下面 SetLength 会把文件预先撑到完整大小，
    /// 所以"长度等于 TotalBytes"根本不说明数据齐不齐，哪怕只下了一成也成立。
    /// 真正该查的是分段记录自己有没有矛盾：
    ///   · 各段首尾相接、没有空洞也没有重叠
    ///   · 拼起来正好覆盖整个文件
    ///   · 每段的进度没越界
    /// 只要有一条对不上，就整份丢掉重下——在坏掉的进度上接着写，出来的是个字节错位的废文件。
    /// </summary>
    private static bool SegmentsAreSane(DownloadTask task, string part)
    {
        if (task.Segments.Count == 0) return false;
        if (task.TotalBytes <= 0) return false;
        if (string.IsNullOrEmpty(task.FilePath)) return false;
        if (!File.Exists(part)) return false;

        // 文件被人截断或改过就别硬接了，交给重新下载
        if (new FileInfo(part).Length != task.TotalBytes) return false;

        var ordered = task.Segments.OrderBy(s => s.Start).ToList();

        long cursor = 0;
        foreach (var seg in ordered)
        {
            if (seg.Start != cursor) return false;                    // 空洞或重叠
            if (seg.Length <= 0) return false;                        // 长度算不出来
            if (seg.Done < 0 || seg.Done > seg.Length) return false;  // 进度越界
            cursor = seg.End + 1;
        }

        if (cursor != task.TotalBytes) return false;                  // 没盖住整个文件

        // DownloadedBytes 必须和各段进度自洽，不然进度条会骗人
        var done = ordered.Sum(s => s.Done);
        if (task.DownloadedBytes != done) task.DownloadedBytes = done;

        return true;
    }

    /// <summary>
    /// 用几个小样本核对「盘上已经下好的字节」是不是服务器现在那份内容。
    ///
    /// 早先的做法是比 ETag / Last-Modified，但很多站点每次响应都现生成这两个头，
    /// 内容其实没变，续传却被判成失效，整份重下。内容对不对只有内容说了算：
    /// 在已完成的区间里挑几处各取 4 KB，跟服务器回的对应区间逐字节比对。
    /// 拿不到样本（不支持 Range、请求失败）时不拦着——那属于"无法判断"，
    /// 不该把几 GB 的进度当成脏数据扔掉。
    /// </summary>
    private async Task<bool> VerifyResumeContentAsync(
        DownloadTask task, string part, AppSettings settings, CancellationToken ct)
    {
        if (!task.SupportsRange || task.TotalBytes <= 0) return true;
        if (!File.Exists(part)) return true;

        var doneSegs = task.Segments.Where(s => s.Length > 0 && s.Done > 0).OrderBy(s => s.Start).ToList();
        if (doneSegs.Count == 0) return true;

        const int SampleSize = 4096;
        var offsets = new List<long>();

        var first = doneSegs[0];
        var last = doneSegs[^1];
        offsets.Add(first.Start);
        offsets.Add(first.Start + Math.Max(0, first.Done / 2));
        if (last != first) offsets.Add(last.Start + Math.Max(0, last.Done / 2));

        var local = new byte[SampleSize];
        var remote = new byte[SampleSize];

        using var handle = File.OpenHandle(part, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        foreach (var raw in offsets.Distinct())
        {
            var seg = task.Segments.FirstOrDefault(s => raw >= s.Start && raw <= s.End);
            if (seg is null || seg.Length <= 0) continue;

            // 只校验"已经写完"的那一段，别把还没下的空洞当成不一致
            var rel = raw - seg.Start;
            if (rel >= seg.Done) continue;

            var want = (int)Math.Min(SampleSize, Math.Min(seg.Done - rel, task.TotalBytes - raw));
            if (want <= 0) continue;

            int read;
            try { read = RandomAccess.Read(handle, local.AsSpan(0, want), raw); }
            catch { return true; }              // 读不出来就别下结论

            if (read <= 0) continue;

            try
            {
                using var req = HttpUtil.BuildRequest(task.Url, settings,
                    new RangeHeaderValue(raw, raw + read - 1), task.Context);

                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                    .WaitAsync(TimeSpan.FromSeconds(20), ct);

                // 服务器没按范围回，就无从比对；这种情况交给下面"不认 Range"的分支处理
                if (resp.StatusCode != HttpStatusCode.PartialContent) return true;

                await using var s = await resp.Content.ReadAsStreamAsync(ct);

                var got = 0;
                while (got < read)
                {
                    var n = await s.ReadAsync(remote.AsMemory(got, read - got), ct).AsTask()
                        .WaitAsync(TimeSpan.FromSeconds(20), ct);
                    if (n <= 0) break;
                    got += n;
                }

                if (got < read) return true;

                if (!local.AsSpan(0, read).SequenceEqual(remote.AsSpan(0, read)))
                {
                    Trace($"[resume] {task.FileName}: 偏移 {raw} 的样本对不上，判定内容已变");
                    return false;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { return true; }
        }

        return true;
    }

    private static string ResolveFilePath(DownloadTask task, ProbeResult info, AppSettings settings)
    {
        var folder = FolderRouter.Resolve(settings, task);

        var name = info.FileName;
        if (string.IsNullOrWhiteSpace(name)) name = FileNaming.FromUrl(task.Url);
        if (string.IsNullOrWhiteSpace(name)) name = $"download_{DateTime.Now:yyyyMMdd_HHmmss}";

        name = FileNaming.Sanitize(Path.GetFileName(name));
        if (!Path.HasExtension(name))
        {
            var ext = FileNaming.GuessExtension(info.ContentType);
            if (ext != null) name += ext;
        }

        return FileNaming.EnsureUnique(Path.Combine(folder, name));
    }

    private static List<Segment> BuildSegments(long total, int threads, bool supportsRange, bool smart)
    {
        var list = new List<Segment>();

        if (!supportsRange || total <= 0)
        {
            list.Add(new Segment { Index = 0, Start = 0, End = total > 0 ? total - 1 : -1 });
            return list;
        }

        var n = Math.Clamp(threads, 1, 32);

        // 文件比线程数还小（几个字节）时不能再按线程切：segLen 会变成 0，
        // 切出一堆 0 长度分段，每个都会退回"整份下载"，白白多发 N 次请求。
        if (total < n) n = (int)Math.Max(1, total);

        // smart 关掉就一直用设定的线程数：小文件被切成很多段反而更慢，
        // 默认保持"小文件少开几段"的智能策略。
        if (smart)
        {
            if (total < 512 * 1024) n = 1;
            else if (total < 4 * 1024 * 1024) n = Math.Min(n, 2);
            else if (total < 16 * 1024 * 1024) n = Math.Min(n, 4);
        }

        var segLen = total / n;
        for (var i = 0; i < n; i++)
        {
            var start = i * segLen;
            var end = i == n - 1 ? total - 1 : start + segLen - 1;
            list.Add(new Segment { Index = i, Start = start, End = end });
        }
        return list;
    }

    private async Task RunSegmentAsync(
        DownloadTask task, Segment seg, SafeFileHandle handle,
        AppSettings settings, RateLimiter limiter, CancellationToken ct)
    {
        var attempt = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var unknown = seg.End < 0;
            if (!unknown && seg.Done >= seg.Length) return;

            try
            {
                var pos = seg.Start + seg.Done;
                var useRange = task.SupportsRange && !unknown;
                var range = useRange ? new RangeHeaderValue(pos, seg.End) : null;

                using var req = HttpUtil.BuildRequest(task.Url, settings, range, task.Context);
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                    .WaitAsync(TimeSpan.FromSeconds(60), ct);

                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    // 服务器说请求起点越界，通常是文件变了或本地断点记录失效。
                    // 绝不能把它当成“这一段已经下完”，否则其余分段会被跳过，最后合出一个
                    // 零填充/损坏的假成品。抛出去交给重试/失败流程，正式文件不会被落位。
                    var requested = unknown ? "（未带 Range）" : $"{pos}-{seg.End}";
                    throw new IOException($"服务器返回 HTTP 416（请求范围 {requested} 超出服务器上的文件范围），无法继续下载该分段");
                }

                // 请求里带了 Range，服务器却整份回 200：它并不真的支持分段。
                // 这时每段都会"从 0 读起再丢掉已下的部分"，8 段就是 8 倍流量，
                // 而进度条完全正常——用户只觉得网速被吃了。交给上层降级成单线程重来。
                if (range != null && resp.StatusCode == HttpStatusCode.OK && (seg.Done > 0 || task.Segments.Count > 1))
                    throw new RangeIgnoredException();

                if (!resp.IsSuccessStatusCode)
                {
                    var code = (int)resp.StatusCode;

                    // 403 也可能是"限流"：文件站常用它表达"你同时开的连接太多"。
                    // 这种情况等几秒重试就能过，别当成没权限直接判死。
                    if (code is 403 or 429)
                    {
                        var hint = await ReadSmallBodyAsync(resp, ct);
                        if (DownloadErrors.IsThrottleBody(hint))
                            throw new RetryAfterException(TimeSpan.FromSeconds(4),
                                $"HTTP {code} {resp.ReasonPhrase}：服务器限流，等待后重试（{Shorten(hint)}）");
                    }

                    // 404 / 401 / 403 这类，重试五次也是同一个答案，别白等
                    if (!DownloadErrors.IsRetryable(resp.StatusCode))
                        throw new NonRetryableException($"HTTP {code} {resp.ReasonPhrase}");

                    // 429 / 503 明确让我们等一会儿，就听它的，别硬撞
                    if (DownloadErrors.ParseRetryAfter(resp) is { } wait)
                        throw new RetryAfterException(wait, $"HTTP {code} {resp.ReasonPhrase}");

                    throw new HttpRequestException($"HTTP {code} {resp.ReasonPhrase}");
                }

                // 206 必须真的对应我们请求的区间：起点、终点、总长和响应长度都要对得上。
                // 有的服务器/中间层会回一个错位的 206（甚至总长都变了），照单全收会把
                // 别的区间写进分段、或者拼出长度不对的成品，所以这里直接按协议错误处理。
                if (range != null && resp.StatusCode == HttpStatusCode.PartialContent)
                    ValidatePartialContent(resp, task, pos, seg.End);

                await using var stream = await resp.Content.ReadAsStreamAsync(ct);

                var buffer = ArrayPool<byte>.Shared.Rent(settings.BufferSize);
                try
                {
                    // 服务器不支持 Range 时：从头发请求，本地丢弃已下载的部分
                    var skip = useRange ? 0 : seg.Done;
                    while (skip > 0)
                    {
                        var want = (int)Math.Min(skip, buffer.Length);
                        var r0 = await stream.ReadAsync(buffer.AsMemory(0, want), ct)
                            .AsTask().WaitAsync(TimeSpan.FromSeconds(30), ct);
                        if (r0 <= 0) throw new IOException("连接提前结束");
                        skip -= r0;
                    }

                    while (true)
                    {
                        // 写入不能越过本分段的剩余量：哪怕服务器多给了字节，也只
                        // 读到 seg.End 为止，绝不让 seg.Done 超过 seg.Length。
                        var remaining = unknown ? long.MaxValue : seg.Length - seg.Done;
                        if (remaining <= 0) break;

                        var want = (int)Math.Min(buffer.Length, remaining);
                        var n = await stream.ReadAsync(buffer.AsMemory(0, want), ct)
                            .AsTask().WaitAsync(TimeSpan.FromSeconds(30), ct);
                        if (n <= 0) break;

                        await limiter.AcquireAsync(n, ct);
                        RandomAccess.Write(handle, buffer.AsSpan(0, n), pos);
                        pos += n;
                        seg.Done += n;
                        task.AddDownloaded(n);

                        if (!unknown && seg.Done >= seg.Length) break;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                if (unknown)
                {
                    seg.End = seg.Start + seg.Done - 1;
                    return;
                }

                if (seg.Done < seg.Length)
                    throw new IOException($"分段未下载完整（{seg.Done}/{seg.Length}）");

                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (NonRetryableException)
            {
                // 重试没有意义，直接往上抛让任务失败
                throw;
            }
            catch (RangeIgnoredException)
            {
                // 同上：重试也是同样的答案，交给引擎降级成单线程
                throw;
            }
            catch (Exception ex) when (DownloadErrors.IsDiskFull(ex))
            {
                // 磁盘满了再怎么重试也写不进去。抛给上层去暂停任务，等用户腾空间
                throw new DiskFullException(
                    "磁盘空间不足，下载已暂停。清理一些空间后点「继续」，会从断点接着下。", ex);
            }
            catch (Exception ex)
            {
                attempt++;
                if (attempt > settings.MaxRetries)
                    throw new IOException($"下载失败：{ex.Message}", ex);

                // 服务器给了 Retry-After 就听它的，否则指数退避；两者都带抖动
                var hint = ex is RetryAfterException ra ? ra.Delay : (TimeSpan?)null;
                await Task.Delay(DownloadErrors.NextDelay(attempt, hint), ct);
            }
        }
    }

    /// <summary>
    /// 校验 206 的 Content-Range：必须是 bytes 单位，起点/终点与请求区间一致，
    /// 总长与任务记录一致，Content-Length（若有）与区间长度一致。
    /// 不匹配时抛 IOException，由分段重试/失败流程处理。
    /// </summary>
    private static void ValidatePartialContent(
        HttpResponseMessage resp, DownloadTask task, long requestedStart, long requestedEnd)
    {
        var range = resp.Content.Headers.ContentRange;

        if (range is null || !range.HasRange
            || !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            || range.From is not { } from || range.To is not { } to)
        {
            throw new IOException(
                $"服务器返回 206，但 Content-Range 缺失或格式无效（{range?.ToString() ?? "无"}），无法确认返回的是请求的区间");
        }

        if (from != requestedStart || to != requestedEnd)
        {
            throw new IOException(
                $"服务器返回的 Content-Range（{from}-{to}）与请求的分段区间（{requestedStart}-{requestedEnd}）不一致");
        }

        if (task.TotalBytes > 0 && (range.Length is not { } total || total != task.TotalBytes))
        {
            var actual = range.Length?.ToString() ?? "未知";
            throw new IOException(
                $"服务器返回的 Content-Range 总长（{actual}）与任务记录的总长（{task.TotalBytes}）不一致");
        }

        if (resp.Content.Headers.ContentLength is { } length && length != to - from + 1)
        {
            throw new IOException(
                $"服务器返回的 Content-Length（{length}）与 Content-Range 区间长度（{to - from + 1}）不一致");
        }
    }

    private static void FinalizeFile(DownloadTask task)
    {
        var part = FileNaming.PartPath(task.FilePath);
        if (!File.Exists(part)) throw new IOException("临时文件已丢失，无法完成合并");

        // 先量一下 .part 的真实大小，Move 之后拿它跟成品比对
        var expected = new FileInfo(part).Length;

        if (File.Exists(task.FilePath)) File.Delete(task.FilePath);
        FileNaming.MoveInto(part, task.FilePath, overwrite: true);

        // Move 到设备名会"成功"但数据丢进 NUL，这里实地确认一次
        FileNaming.VerifyLanded(task.FilePath, expected);

        try { File.Delete(FileNaming.MetaPath(task.FilePath)); } catch { }

        task.DownloadedBytes = task.TotalBytes > 0 ? task.TotalBytes : expected;
    }

    /// <summary>
    /// 开始写盘之前先看看还剩多少。数据是先写到 .part 上的，所以要看临时文件所在的那个盘；
    /// 临时目录和成品不在同一个盘时，最后还要复制过去，目标盘也得留够位置。
    /// 不检查的话，一个几十 G 的文件会一路写到磁盘满才报错，那时盘已经被占死了。
    /// </summary>
    private static void EnsureDiskSpace(string partPath, string targetPath, long need, AppSettings settings)
    {
        if (need <= 0) return;
        if (settings.DiskCheckMode == DiskCheckMode.Off) return;

        CheckRoom(partPath, need, "临时文件", settings);

        // 同一个盘就不用查两次（默认的「跟成品放一起」走的就是这条路）
        try
        {
            var a = Path.GetPathRoot(Path.GetFullPath(partPath)) ?? "";
            var b = Path.GetPathRoot(Path.GetFullPath(targetPath)) ?? "";

            if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                CheckRoom(targetPath, need, "保存", settings);
        }
        catch
        {
            // 路径解析不出来就算了，写的时候自然会报
        }
    }

    private static void CheckRoom(string path, long need, string label, AppSettings settings)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return;

            var drive = new DriveInfo(root);
            if (!drive.IsReady) return;

            // 安全垫不再写死 256 MB：那对下个 1 MB 文档太苛刻（U 盘剩 300 MB 也会被拒），
            // 对 10 GB 的大文件又偏紧。改成按需求量取 5%，小额兜底 4 MB、大额封顶 512 MB。
            //   1 MB  → 4 MB      100 MB → 5 MB
            //   1 GB  → 51 MB     10 GB  → 512 MB
            // 固定余量模式按设置来；自动模式仍按需求量的 5%，夹在 4MB–512MB
            var margin = settings.DiskCheckMode == DiskCheckMode.Fixed
                ? Math.Max(0, settings.DiskMarginMB) * 1024L * 1024
                : Math.Clamp(need / 20, 4L * 1024 * 1024, 512L * 1024 * 1024);
            var free = drive.AvailableFreeSpace;

            if (free < need + margin)
            {
                // 用 DiskFullException 而不是普通 IOException：TaskManager 对它走的是
                // 「暂停、等用户腾空间」这条路，和下载中途写满磁盘保持一致。
                // 抛 IOException 的话会被判成"失败"，用户看到的是任务废了，得重新添加。
                throw new DiskFullException(
                    $"{label}磁盘空间不足：这个文件还需要 {DownloadTask.FormatBytes(need)}，" +
                    $"另外要给系统留 {DownloadTask.FormatBytes(margin)} 的余量，" +
                    $"{drive.Name} 现在只剩 {DownloadTask.FormatBytes(free)}。" +
                    "请换一个保存位置，或者清理一下磁盘再试。");
            }
        }
        catch (IOException) { throw; }
        catch
        {
            // 拿不到磁盘信息（网络盘、权限受限之类）就不拦着，交给写入时的真实错误
        }
    }
}

/// <summary>
/// 服务器对带 Range 的请求回了整份内容（200），说明它并不真的支持分段下载。
/// 引擎收到它会把任务降级成单线程，从头走一遍。
/// </summary>
internal sealed class RangeIgnoredException : Exception
{
    public RangeIgnoredException() : base("服务器没有按 Range 返回内容") { }
}
