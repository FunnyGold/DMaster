using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace DMaster.Core;

public sealed class HlsVariant
{
    public long Bandwidth { get; set; }
    public string Uri { get; set; } = "";

    /// <summary>视频高度（来自 RESOLUTION=1920x1080 的后半段），拿不到时为 0。</summary>
    public int Height { get; set; }

    /// <summary>"1920x1080" 这种原始分辨率文本，给界面显示用。</summary>
    public string Resolution { get; set; } = "";
}

public sealed class HlsSegment
{
    public string Uri { get; set; } = "";
    public long Sequence { get; set; }
    public string? KeyUri { get; set; }
    public byte[]? Iv { get; set; }
}

public sealed class HlsPlaylist
{
    public List<HlsSegment> Segments { get; } = new();
    public List<HlsVariant> Variants { get; } = new();
    public string? InitUri { get; set; }

    /// <summary>
    /// 播放列表里有没有 #EXT-X-ENDLIST。按规范点播必须有；
    /// 没有就说明是直播或还在增长的流，整份下载会得到截断文件。
    /// </summary>
    public bool HasEndList { get; set; }

    public bool IsMaster => Variants.Count > 0 && Segments.Count == 0;
}

public static class HlsParser
{
    public static HlsPlaylist Parse(string text, Uri baseUri)
    {
        var playlist = new HlsPlaylist();

        var lines = text.Split('\n');
        var pendingVariantBandwidth = -1L;
        var pendingVariantResolution = "";
        var pendingSegment = false;
        var sequence = 0L;

        string? keyUri = null;
        byte[]? keyIv = null;

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.OrdinalIgnoreCase))
            {
                if (long.TryParse(line["#EXT-X-MEDIA-SEQUENCE:".Length..].Trim(), out var seq))
                    sequence = seq;
                continue;
            }

            if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase))
            {
                pendingVariantBandwidth = ParseBandwidth(line);
                pendingVariantResolution = ParseAttribute(line, "RESOLUTION") ?? "";
                continue;
            }

            if (line.StartsWith("#EXT-X-ENDLIST", StringComparison.OrdinalIgnoreCase))
            {
                playlist.HasEndList = true;
                continue;
            }

            if (line.StartsWith("#EXT-X-KEY:", StringComparison.OrdinalIgnoreCase))
            {
                var (method, uri, iv) = ParseKey(line);
                if (method.Equals("AES-128", StringComparison.OrdinalIgnoreCase))
                {
                    // 声明了加密却没给密钥地址，没法解，不能硬下
                    if (uri is null)
                        throw new IOException("播放列表声明了 AES-128 加密，但没有给出密钥地址（EXT-X-KEY 缺 URI），无法解密");
                    keyUri = Resolve(baseUri, uri);
                    keyIv = iv;
                }
                else if (method.Length == 0 || method.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                {
                    keyUri = null;
                    keyIv = null;
                }
                else
                {
                    // SAMPLE-AES / SAMPLE-AES-CTR / DRM 之类：硬下只会得到无法播放的乱码，宁可提前中止
                    throw new IOException(
                        $"这个流用了不支持的加密方式：{method}。DMaster 只支持未加密和 AES-128 的 m3u8，" +
                        "继续下载只会得到一个打不开的文件，已中止。");
                }
                continue;
            }

            if (line.StartsWith("#EXT-X-MAP:", StringComparison.OrdinalIgnoreCase))
            {
                var uri = ParseAttribute(line, "URI");
                if (!string.IsNullOrWhiteSpace(uri))
                    playlist.InitUri = Resolve(baseUri, uri);
                continue;
            }

            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                pendingSegment = true;
                continue;
            }

            if (line.StartsWith("#")) continue;

            // 普通 URI 行
            var absolute = Resolve(baseUri, line);

            if (pendingVariantBandwidth >= 0)
            {
                playlist.Variants.Add(new HlsVariant
                {
                    Bandwidth = pendingVariantBandwidth,
                    Uri = absolute,
                    Resolution = pendingVariantResolution,
                    Height = ParseHeight(pendingVariantResolution)
                });
                pendingVariantBandwidth = -1;
                pendingVariantResolution = "";
                continue;
            }

            if (pendingSegment)
            {
                playlist.Segments.Add(new HlsSegment
                {
                    Uri = absolute,
                    Sequence = sequence + playlist.Segments.Count,
                    KeyUri = keyUri,
                    Iv = keyIv
                });
                pendingSegment = false;
            }
        }

        return playlist;
    }

    private static long ParseBandwidth(string line)
    {
        var value = ParseAttribute(line, "BANDWIDTH");
        return long.TryParse(value, out var bw) ? bw : 0;
    }

    /// <summary>把 RESOLUTION 的 "1920x1080" 取成高度 1080；格式不对就返回 0。</summary>
    private static int ParseHeight(string resolution)
    {
        if (string.IsNullOrWhiteSpace(resolution)) return 0;

        var x = resolution.IndexOfAny(new[] { 'x', 'X' });
        if (x <= 0 || x >= resolution.Length - 1) return 0;

        return int.TryParse(resolution[(x + 1)..].Trim(), out var h) && h > 0 ? h : 0;
    }

    private static (string Method, string? Uri, byte[]? Iv) ParseKey(string line)
    {
        var method = ParseAttribute(line, "METHOD") ?? "";
        var uri = ParseAttribute(line, "URI");
        var ivText = ParseAttribute(line, "IV");

        byte[]? iv = null;
        if (!string.IsNullOrWhiteSpace(ivText))
        {
            var hex = ivText.Trim();
            if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
            try { iv = Convert.FromHexString(hex); } catch { iv = null; }
        }

        return (method, uri, iv);
    }

    /// <summary>从 "KEY=value,KEY2="value2"" 形式里取一个属性。</summary>
    private static string? ParseAttribute(string line, string name)
    {
        var idx = line.IndexOf(name + "=", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;

        var rest = line[(idx + name.Length + 1)..];

        if (rest.StartsWith('"'))
        {
            var end = rest.IndexOf('"', 1);
            return end > 0 ? rest[1..end] : null;
        }

        var comma = rest.IndexOf(',');
        return (comma < 0 ? rest : rest[..comma]).Trim();
    }

    private static string Resolve(Uri baseUri, string uri)
    {
        try { return new Uri(baseUri, uri.Trim()).ToString(); }
        catch { return uri.Trim(); }
    }
}

/// <summary>
/// HLS(m3u8) 下载：主播放列表选最高码率 → 解析分段与密钥 → 分段并行拉取、按序写入 → 合并成 .ts/.mp4。
/// 支持 AES-128 加密与 fMP4 初始化段；不支持的加密方式直接报错，避免产出坏文件。
/// </summary>
public sealed class HlsDownloader
{
    private readonly HttpClient _http;

    /// <summary>
    /// 解密密钥缓存。一条播放列表里成百上千个分片通常共用同一个 key，
    /// 每个分片都去取一次既慢又容易被对方限流（实测 40 片取了 40 次）。
    /// </summary>
    private readonly ConcurrentDictionary<string, byte[]> _keyCache = new(StringComparer.Ordinal);

    public HlsDownloader(HttpClient http) => _http = http;

    /// <summary>同时下载几个分片，由设置决定（1–8），这里只兜底。</summary>
    private const int DefaultParallelSegments = 4;

    public static bool LooksLikeHls(string url)
    {
        try
        {
            var uri = new Uri(url);
            return uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// 从主播放列表里挑一路。HlsQuality 取 "auto"（最高）、"lowest"（最低）、
    /// 或 "1080"/"720"/"480"（优先不超过这个高度，没有合适的就退回最高）。
    /// </summary>
    private static HlsVariant PickVariant(IReadOnlyList<HlsVariant> variants, string? quality)
    {
        if (variants.Count == 1) return variants[0];

        var q = (quality ?? "auto").Trim().ToLowerInvariant();

        if (q is "lowest" or "min")
            return variants.OrderBy(v => v.Bandwidth).ThenBy(v => v.Height).First();

        var wantHeight = q switch
        {
            "1080" or "1080p" => 1080,
            "720" or "720p" => 720,
            "480" or "480p" => 480,
            _ => 0
        };

        if (wantHeight > 0)
        {
            // 先找高度不超过目标的最大一路；一个都没有（比如全是 360p）就用最低的
            var fit = variants
                .Where(v => v.Height > 0 && v.Height <= wantHeight)
                .OrderByDescending(v => v.Height)
                .ThenByDescending(v => v.Bandwidth)
                .FirstOrDefault();

            if (fit != null) return fit;

            var known = variants.Where(v => v.Height > 0).ToArray();
            if (known.Length > 0)
                return known.OrderBy(v => v.Height).ThenBy(v => v.Bandwidth).First();
        }

        return variants.OrderByDescending(v => v.Bandwidth).First();
    }

    public async Task RunAsync(DownloadTask task, AppSettings settings, RateLimiter limiter, CancellationToken ct)
    {
        var playlistUri = new Uri(task.Url);
        var text = await GetTextAsync(playlistUri, task, settings, ct);

        if (!text.Contains("#EXTM3U", StringComparison.OrdinalIgnoreCase))
            throw new IOException("这不是有效的 m3u8 播放列表（可能已失效或需要登录）");

        var playlist = HlsParser.Parse(text, playlistUri);

        var guard = 0;
        while (playlist.IsMaster && guard++ < 5)
        {
            var picked = PickVariant(playlist.Variants, settings.HlsQuality);
            playlistUri = new Uri(picked.Uri);
            text = await GetTextAsync(playlistUri, task, settings, ct);
            playlist = HlsParser.Parse(text, playlistUri);
        }

        if (playlist.Segments.Count == 0)
            throw new IOException("播放列表里没有分段，可能不是点播流（直播流暂不支持）");

        // 没有 ENDLIST 说明流还在增长（直播/时移），整份下完也只是个截断文件
        if (!playlist.HasEndList)
            throw new IOException(
                "这个 m3u8 没有结束标记（EXT-X-ENDLIST），通常是直播或还在更新的流。" +
                "现在下载只会得到一个不完整的文件，已中止。等它结束（或换成点播地址）再下。");

        var encrypted = playlist.Segments.Any(s => s.KeyUri != null);
        var targetExt = playlist.InitUri != null ? ".mp4" : ".ts";

        AdjustFileName(task, targetExt, settings);

        // "同名跳过"对 HLS 也生效：目标文件已经存在且这次不是续传，就直接收工
        if (FileNaming.ExistingAction == ExistingFileAction.Skip &&
            task.DownloadedBytes == 0 &&
            File.Exists(task.FilePath))
        {
            task.Skipped = true;
            task.TotalBytes = new FileInfo(task.FilePath).Length;
            task.DownloadedBytes = task.TotalBytes;
            task.ResumeNote = "同名文件已经存在，按设置跳过";
            return;
        }

        task.SupportsRange = false;
        task.TotalBytes = -1;
        task.ProgressTotal = playlist.Segments.Count + (playlist.InitUri != null ? 1 : 0);
        task.ProgressDone = 0;
        task.DownloadedBytes = 0;
        task.State = TaskState.Downloading;

        var part = FileNaming.PreparePart(task.FilePath);
        var dir = Path.GetDirectoryName(task.FilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);



        using (var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 1 << 16))
        {
            if (playlist.InitUri != null)
            {
                var init = await DownloadAsync(new Uri(playlist.InitUri), null, task, settings, limiter, ct);
                await stream.WriteAsync(init, ct);
                task.AddDownloaded(init.Length);
                task.ProgressDone = 1;
            }

            var parallel = Math.Clamp(settings.StreamParallelism > 0 ? settings.StreamParallelism : DefaultParallelSegments, 1, 8);
            using var gate = new SemaphoreSlim(parallel, parallel);

            // 只保留一小批"在飞"的分片。以前是把所有分片一次性建成 Task：
            // 只要第 0 片慢一点，其余分片下完后就全都以 byte[] 形式堆在内存里
            // 等着按序落盘——两小时的 1080p VOD（上千片、几 GB）会直接把内存吃干。
            // 实测 40 片、第 0 片延迟 4 秒时，40 片全部在它之前就下完了。
            var windowSize = parallel * 2;
            var queue = new Queue<Task<byte[]>>(windowSize);
            var next = 0;

            while (next < playlist.Segments.Count || queue.Count > 0)
            {
                while (queue.Count < windowSize && next < playlist.Segments.Count)
                    queue.Enqueue(FetchSegmentAsync(playlist.Segments[next++], gate, task, settings, limiter, ct));

                ct.ThrowIfCancellationRequested();

                var bytes = await queue.Dequeue();
                await stream.WriteAsync(bytes, ct);
                task.AddDownloaded(bytes.Length);
                task.ProgressDone = Math.Min(task.ProgressTotal, task.ProgressDone + 1);
            }
        }

        var finalSize = new FileInfo(part).Length;

        if (File.Exists(task.FilePath)) File.Delete(task.FilePath);
        FileNaming.MoveInto(part, task.FilePath, overwrite: true);

        // 和 DownloadEngine 一样：Move 到设备名会假装成功，必须实地确认
        FileNaming.VerifyLanded(task.FilePath, finalSize);

        try { File.Delete(FileNaming.MetaPath(task.FilePath)); } catch { }

        task.TotalBytes = task.DownloadedBytes;
        task.ProgressTotal = -1;
        task.ProgressDone = -1;

        if (settings.ConvertHlsToMp4 && task.FilePath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
            await TryConvertAsync(task, ct);

        _ = encrypted; // 仅用于说明：未加密时可省的判断已内联在分段解密里
    }

    /// <summary>
    /// 下完的 TS 如果能找到 ffmpeg，就无损转成 mp4（很多播放器不认 TS）。
    /// 转换失败或没有 ffmpeg 时保持 TS，不影响任务结果。
    /// </summary>
    private static async Task TryConvertAsync(DownloadTask task, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var ffmpeg = Ffmpeg.Locate();
        if (ffmpeg is null) return;

        var source = task.FilePath;
        var folder = Path.GetDirectoryName(source) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(source);
        var desired = Path.Combine(folder, stem + ".mp4");

        // “同名跳过”策略下正式目标已经存在：保持用户的 MP4 原样，也不转换，任务继续用已下好的 TS
        if (FileNaming.ExistingAction == ExistingFileAction.Skip && File.Exists(desired))
            return;

        string? temp = null;
        try
        {
            // ffmpeg -y 只能写本次任务独占的随机临时文件，绝不能直接写用户已存在的同名 MP4
            temp = Ffmpeg.CreateExclusiveTempFile(folder, ".mp4");

            var (ok, _) = await Ffmpeg.RemuxAsync(ffmpeg, source, temp, ct);
            if (!ok) return;

            ct.ThrowIfCancellationRequested();

            // 只有 ffmpeg 成功且输出有效（非空）后才落位正式目标
            if (!File.Exists(temp) || new FileInfo(temp).Length <= 0) return;

            var target = PlaceConvertedFile(temp, desired);
            if (target is null) return;

            // temp 已被移走，不再由 finally 处理
            temp = null;
            var size = new FileInfo(target).Length;

            // 正式 MP4 安全落位后再清理本次下载产生的 TS；删不掉就留着
            try { File.Delete(source); } catch { }

            FileNaming.Release(source);
            task.FilePath = target;
            task.TotalBytes = size;
            task.DownloadedBytes = size;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 转换/落位失败不影响已经下好的 TS（任务仍算完成，只是保持 TS）
        }
        finally
        {
            // 只删除本次任务独占创建的临时文件，绝不碰正式目标或用户原有文件
            if (temp != null)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
    }

    /// <summary>
    /// 把转换成功的临时 MP4 按当前同名策略落位，失败返回 null（保持 TS）。
    /// 临时文件与目标同目录，移动即原子改名；只有 ffmpeg 已成功时才可能替换正式目标。
    /// </summary>
    private static string? PlaceConvertedFile(string temp, string desired)
    {
        switch (FileNaming.ExistingAction)
        {
            case ExistingFileAction.Skip:
                if (File.Exists(desired)) return null;
                try
                {
                    File.Move(temp, desired, overwrite: false);
                    return desired;
                }
                catch (IOException) when (File.Exists(desired))
                {
                    // 检查与移动之间目标被占：Skip 策略不覆盖，保留 TS
                    return null;
                }

            case ExistingFileAction.Overwrite:
                // 同目录改名替换；只有走到这里（ffmpeg 已成功且输出有效）才会替换已有同名文件
                File.Move(temp, desired, overwrite: true);
                return desired;

            default:
                // Rename：找一个不存在的安全名字，并用 File.Move(overwrite:false) 独占落位
                for (var i = 0; i < 1000; i++)
                {
                    var candidate = FileNaming.Reserve(FileNaming.EnsureUnique(desired));
                    try
                    {
                        File.Move(temp, candidate, overwrite: false);
                        return candidate;
                    }
                    catch (IOException)
                    {
                        FileNaming.Release(candidate);
                        if (File.Exists(candidate)) continue; // 刚被别人占用，换下一个序号
                        throw;
                    }
                }

                return null;
        }
    }

    private async Task<byte[]> FetchSegmentAsync(
        HlsSegment seg, SemaphoreSlim gate,
        DownloadTask task, AppSettings settings, RateLimiter limiter, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await DownloadAsync(new Uri(seg.Uri), seg, task, settings, limiter, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<byte[]> DownloadAsync(
        Uri uri, HlsSegment? seg, DownloadTask task, AppSettings settings, RateLimiter limiter, CancellationToken ct)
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

                    // 404/410 这类分片，重试五次也是同一个答案，别白等几次退避；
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
                    var n = await stream.ReadAsync(buffer, ct).AsTask()
                        .WaitAsync(TimeSpan.FromSeconds(30), ct);
                    if (n <= 0) break;

                    await limiter.AcquireAsync(n, ct);
                    ms.Write(buffer, 0, n);
                }

                var data = ms.ToArray();

                if (seg?.KeyUri != null)
                {
                    var key = await GetKeyAsync(seg.KeyUri, task, settings, ct);
                    var iv = seg.Iv ?? BuildSequenceIv(seg.Sequence);
                    data = Decrypt(data, key, iv);
                }

                return data;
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

    private async Task<byte[]> GetKeyAsync(string keyUri, DownloadTask task, AppSettings settings, CancellationToken ct)
    {
        if (_keyCache.TryGetValue(keyUri, out var cached)) return cached;

        using var req = HttpUtil.BuildRequest(keyUri, settings, null, task.Context);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct)
            .WaitAsync(TimeSpan.FromSeconds(30), ct);

        if (!resp.IsSuccessStatusCode)
            throw new IOException($"获取解密密钥失败：HTTP {(int)resp.StatusCode}");

        var key = await resp.Content.ReadAsByteArrayAsync(ct);

        if (key.Length != 16)
            throw new IOException($"解密密钥长度异常（{key.Length} 字节），可能该流用了不支持的加密方式");

        _keyCache[keyUri] = key;
        return key;
    }

    private static byte[] BuildSequenceIv(long sequence)
    {
        var iv = new byte[16];
        for (var i = 0; i < 8; i++)
            iv[15 - i] = (byte)((sequence >> (8 * i)) & 0xFF);
        return iv;
    }

    private static byte[] Decrypt(byte[] data, byte[] key, byte[] iv)
    {
        if (data.Length == 0 || data.Length % 16 != 0)
            throw new CryptographicException("AES-128 密文长度不是 16 字节的整数倍，无法解密");

        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        try
        {
            using var dec = aes.CreateDecryptor();
            return dec.TransformFinalBlock(data, 0, data.Length);
        }
        catch (CryptographicException ex)
        {
            // 填充错误说明密钥不对或密文损坏：严格失败，交给分段重试/任务失败流程，
            // 不再退回 PaddingMode.None 把乱码当成成功结果。
            throw new CryptographicException("AES-128 分段解密失败（密钥不匹配或密文损坏）", ex);
        }
    }

    private async Task<string> GetTextAsync(Uri uri, DownloadTask task, AppSettings settings, CancellationToken ct)
    {
        using var req = HttpUtil.BuildRequest(uri.ToString(), settings, null, task.Context);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct)
            .WaitAsync(TimeSpan.FromSeconds(45), ct);

        if (!resp.IsSuccessStatusCode)
            throw new IOException($"获取播放列表失败：HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");

        return await resp.Content.ReadAsStringAsync(ct);
    }

    private static void AdjustFileName(DownloadTask task, string ext, AppSettings settings)
    {
        // 没指定目录时跟 HTTP 下载保持一致：用设置里的默认下载目录。
        // （以前这里回退到 %USERPROFILE%，视频会直接落在 C:\Users\<用户>\ 下）
        var folder = FolderRouter.Resolve(settings, task, fallbackCategory: "视频");

        if (string.IsNullOrWhiteSpace(task.FilePath))
        {
            var stem = FileNaming.StreamStem(task.Url);
            task.FilePath = FileNaming.Reserve(FileNaming.EnsureUnique(Path.Combine(folder, stem + ext)));
            return;
        }

        var current = task.FilePath;
        var wanted = Path.ChangeExtension(current, ext);

        if (string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase)) return;

        // 改扩展名等于换了一个落盘路径。旧路径是 RunCoreAsync 用 Reserve 占住的，
        // 不释放就会一直"被占用"，之后同名的任务只能拿到 (1)。
        var next = FileNaming.Reserve(FileNaming.EnsureUnique(wanted));
        FileNaming.Release(current);
        task.FilePath = next;
    }
}
