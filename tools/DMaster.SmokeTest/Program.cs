using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using DMaster.Core;

namespace DMaster.SmokeTest;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        try
        {
            if (args.Length >= 2 && args[0] == "--probe")
                return await ProbeUrl(args[1]);

            if (args.Length > 0 && FileNaming.IsHttpUrl(args[0]))
                return await DownloadSingle(args[0], args.Length > 1 ? args[1] : Directory.GetCurrentDirectory());

            return await RunSelfTest();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL: {ex}");
            return 1;
        }
    }

    // ---------------------------------------------------------------- 自测

    private static async Task<int> RunSelfTest()
    {
        const int size = 24 * 1024 * 1024;
        var data = new byte[size];
        new Random(20261102).NextBytes(data);
        var expectedHash = Convert.ToHexString(SHA256.HashData(data));

        var root = Path.Combine(AppContext.BaseDirectory, "selftest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        Console.WriteLine($"测试目录: {root}");

        var failed = 0;

        await using (var server = new RangeServer(data, supportRange: true))
        {
            failed += await TestMultiThread(server, root, expectedHash);
            failed += await TestPauseResume(server, root, expectedHash);
        }

        await using (var server = new RangeServer(data, supportRange: false))
        {
            failed += await TestSingleStream(server, root, expectedHash);
        }

        // HLS：明文 + AES-128 加密各测一次
        var hlsData = new byte[1024 * 1024 + 12345];
        new Random(7001).NextBytes(hlsData);
        var hlsHash = Convert.ToHexString(SHA256.HashData(hlsData));

        using (var hls = new HlsServer(hlsData, encrypt: false))
            failed += await TestHls(hls, root, hlsHash, "4", encrypt: false);

        using (var hls = new HlsServer(hlsData, encrypt: true))
            failed += await TestHls(hls, root, hlsHash, "5", encrypt: true);

        // DASH：$Number$ 双轨；$Time$ 时间线
        using (var dash = DashServer.CreateNumberTemplate())
            failed += await TestDash(dash, root, "6", "双轨 + $Number$ 模板");

        using (var dash = DashServer.CreateTimeline())
            failed += await TestDash(dash, root, "7", "$Time$ + SegmentTimeline");

        using (var dash = DashServer.CreateNumberTemplate())
            failed += await TestDashMerge(dash, root, "8");

        using (var hls = new HlsServer(hlsData, encrypt: false))
            failed += await TestHlsConvert(hls, root, hlsHash, "9");

        using (var dash = DashServer.CreateNumberTemplate())
            failed += await TestDashQuality(dash, root, "10");

        try { Directory.Delete(root, true); } catch { }

        Console.WriteLine(failed == 0 ? "全部测试通过 ✔" : $"有 {failed} 项测试失败 ✘");
        return failed == 0 ? 0 : 1;
    }

    private static async Task<int> TestMultiThread(RangeServer server, string root, string expectedHash)
    {
        Console.WriteLine("\n[1] 多线程分段下载 …");
        var dir = Path.Combine(root, "multi");
        var (manager, _) = CreateManager(dir);
        var task = NewTask(server.Url("/file.bin"), dir, 8);
        manager.Tasks.Add(task);

        manager.Start(task);
        await WaitAsync(() => task.State is TaskState.Completed or TaskState.Failed, 180_000);

        if (task.State != TaskState.Completed)
        {
            Console.WriteLine($"  失败：{task.State} {task.Error}");
            manager.Dispose();
            return 1;
        }

        var ok = VerifyFile(task.FilePath, expectedHash);
        var segments = task.Segments.Count;
        Console.WriteLine($"  完成：{task.FilePath}");
        Console.WriteLine($"  分段数 {segments}，线程 {task.Threads}，文件 {DownloadTask.FormatBytes(new FileInfo(task.FilePath).Length)}");
        Console.WriteLine(ok ? "  ✔ 内容校验一致" : "  ✘ 内容校验不一致");

        manager.Dispose();
        return ok && segments > 1 ? 0 : 1;
    }

    private static async Task<int> TestPauseResume(RangeServer server, string root, string expectedHash)
    {
        Console.WriteLine("\n[2] 暂停 → 断点续传 …");
        var dir = Path.Combine(root, "resume");
        var (manager, settings) = CreateManager(dir);
        settings.SpeedLimitKB = 4096;           // 4 MB/s，方便中途暂停
        manager.ApplySettings();

        var task = NewTask(server.Url("/file.bin"), dir, 8);
        manager.Tasks.Add(task);
        manager.Start(task);

        await WaitAsync(() => task.DownloadedBytes > 1024 * 1024, 60_000);
        manager.Pause(task);
        await WaitAsync(() => task.State == TaskState.Paused, 30_000);

        var part = FileNaming.PartPath(task.FilePath);
        var partSize = File.Exists(part) ? new FileInfo(part).Length : -1;
        var doneBefore = task.DownloadedBytes;
        Console.WriteLine($"  已暂停：进度 {doneBefore:N0} 字节，临时文件 {DownloadTask.FormatBytes(partSize)}，状态 {task.StateText}");

        settings.SpeedLimitKB = 0;
        manager.ApplySettings();
        manager.Start(task);

        await WaitAsync(() => task.State is TaskState.Downloading or TaskState.Completed or TaskState.Failed, 30_000);
        var resumedDone = task.Segments.Sum(s => s.Done);
        var resumedProperly = resumedDone >= doneBefore * 0.9;
        if (!resumedProperly)
            Console.WriteLine($"  ✘ 续传没有生效：续传时进度 {resumedDone:N0}，暂停时进度 {doneBefore:N0}");

        await WaitAsync(() => task.State is TaskState.Completed or TaskState.Failed, 180_000);

        var resumedFromZero = doneBefore < 1024 * 1024;
        if (task.State != TaskState.Completed)
        {
            Console.WriteLine($"  续传失败：{task.State} {task.Error}");
            manager.Dispose();
            return 1;
        }

        var ok = VerifyFile(task.FilePath, expectedHash) && resumedProperly;
        Console.WriteLine($"  续传完成：{task.FilePath}");
        Console.WriteLine(ok ? "  ✔ 内容校验一致" : "  ✘ 内容校验不一致");
        if (resumedFromZero) Console.WriteLine("  ⚠ 暂停前进度太少，未充分验证续传");

        manager.Dispose();
        return ok ? 0 : 1;
    }

    private static async Task<int> TestSingleStream(RangeServer server, string root, string expectedHash)
    {
        Console.WriteLine("\n[3] 服务器不支持 Range 时的单线程下载 …");
        var dir = Path.Combine(root, "single");
        var (manager, _) = CreateManager(dir);
        var task = NewTask(server.Url("/file.bin"), dir, 8);
        manager.Tasks.Add(task);
        manager.Start(task);

        await WaitAsync(() => task.State is TaskState.Completed or TaskState.Failed, 180_000);

        if (task.State != TaskState.Completed)
        {
            Console.WriteLine($"  失败：{task.State} {task.Error}");
            manager.Dispose();
            return 1;
        }

        var ok = VerifyFile(task.FilePath, expectedHash) && task.Segments.Count == 1;
        Console.WriteLine($"  完成：{task.FilePath}，分段数 {task.Segments.Count}");
        Console.WriteLine(ok ? "  ✔ 内容校验一致（单流）" : "  ✘ 校验失败");
        manager.Dispose();
        return ok ? 0 : 1;
    }

    private static async Task<int> TestHls(HlsServer server, string root, string expectedHash, string label, bool encrypt)
    {
        Console.WriteLine($"\n[{label}] HLS{(encrypt ? "（AES-128 加密）" : "")} 分段下载 …");
        var dir = Path.Combine(root, "hls" + label);
        var (manager, _) = CreateManager(dir);
        var task = NewTask(server.MasterUrl, dir, 8);
        manager.Tasks.Add(task);
        manager.Start(task);

        await WaitAsync(() => task.State is TaskState.Completed or TaskState.Failed, 120_000);

        if (task.State != TaskState.Completed)
        {
            Console.WriteLine($"  失败：{task.State} {task.Error}");
            manager.Dispose();
            return 1;
        }

        var ok = VerifyFile(task.FilePath, expectedHash);
        Console.WriteLine($"  完成：{task.FilePath}，{DownloadTask.FormatBytes(task.DownloadedBytes)}");
        Console.WriteLine(ok ? "  ✔ 内容校验一致" : "  ✘ 内容校验不一致");

        manager.Dispose();
        return ok ? 0 : 1;
    }

    // [9] TS → mp4：用假 ffmpeg 验证转封装后的路径、清理与内容
    private static async Task<int> TestHlsConvert(HlsServer server, string root, string expectedHash, string label)
    {
        Console.WriteLine($"\n[{label}] HLS 完成后自动转 mp4 …");

        var fake = FindFakeFfmpeg();

        if (fake is null)
        {
            Console.WriteLine("  跳过：没找到自测用的 ffmpeg.exe");
            return 0;
        }

        var dir = Path.Combine(root, "hlsconvert");
        var (manager, _) = CreateManager(dir, convert: true);
        var previous = Environment.GetEnvironmentVariable("DMASTER_FFMPEG");
        Environment.SetEnvironmentVariable("DMASTER_FFMPEG", fake);

        try
        {
            var task = NewTask(server.MasterUrl, dir, 8);
            manager.Tasks.Add(task);
            manager.Start(task);

            await WaitAsync(() => task.State is TaskState.Completed or TaskState.Failed, 120_000);

            if (task.State != TaskState.Completed)
            {
                Console.WriteLine($"  失败：{task.State} {task.Error}");
                return 1;
            }

            var files = Directory.GetFiles(dir).Select(Path.GetFileName).ToArray();
            var isMp4 = task.FilePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
            var contentOk = VerifyFile(task.FilePath, expectedHash);
            var cleaned = files.Length == 1 && files[0]!.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);

            Console.WriteLine($"  输出：{Path.GetFileName(task.FilePath)}，{DownloadTask.FormatBytes(task.DownloadedBytes)}");
            Console.WriteLine($"  目录：{string.Join(", ", files)}");
            Console.WriteLine(cleaned ? "  ✔ 只剩 mp4，TS 已清理" : "  ✘ 文件残留");
            Console.WriteLine(contentOk ? "  ✔ 内容校验一致" : "  ✘ 内容校验不一致");

            return isMp4 && contentOk && cleaned ? 0 : 1;
        }
        finally
        {
            Environment.SetEnvironmentVariable("DMASTER_FFMPEG", previous);
            manager.Dispose();
        }
    }

    // [10] 指定清晰度：清单里有两档码率，任务指定低码率，验证下载的确实是那一档
    private static async Task<int> TestDashQuality(DashServer server, string root, string label)
    {
        Console.WriteLine($"\n[{label}] DASH 指定清晰度 …");

        var dir = Path.Combine(root, "dashquality");
        var (manager, _) = CreateManager(dir);

        var task = NewTask(server.ManifestUrl, dir, 8);
        task.Quality = "v1";
        manager.Tasks.Add(task);
        manager.Start(task);

        await WaitAsync(() => task.State is TaskState.Completed or TaskState.Failed, 120_000);

        if (task.State != TaskState.Completed)
        {
            Console.WriteLine($"  失败：{task.State} {task.Error}");
            manager.Dispose();
            return 1;
        }

        var lowOk = VerifyBytes(task.FilePath, server.ExpectedVideoLow);
        var isNotHigh = !VerifyBytes(task.FilePath, server.ExpectedVideo);

        Console.WriteLine($"  输出：{Path.GetFileName(task.FilePath)}，{DownloadTask.FormatBytes(task.DownloadedBytes)}");
        Console.WriteLine(lowOk ? "  ✔ 下的是指定的低码率" : "  ✘ 不是指定的那一档");
        Console.WriteLine(isNotHigh ? "  ✔ 未误用最高码率" : "  ✘ 仍然拿了最高码率");

        manager.Dispose();
        return lowOk && isNotHigh ? 0 : 1;
    }

    private static async Task<int> TestDash(DashServer server, string root, string label, string note)
    {
        Console.WriteLine($"\n[{label}] DASH（{note}）…");
        var dir = Path.Combine(root, "dash" + label);
        var (manager, _) = CreateManager(dir);
        var task = NewTask(server.ManifestUrl, dir, 8);
        manager.Tasks.Add(task);
        manager.Start(task);

        await WaitAsync(() => task.State is TaskState.Completed or TaskState.Failed, 120_000);

        if (task.State != TaskState.Completed)
        {
            Console.WriteLine($"  失败：{task.State} {task.Error}");
            manager.Dispose();
            return 1;
        }

        var videoOk = VerifyBytes(task.FilePath, server.ExpectedVideo);
        Console.WriteLine($"  视频：{Path.GetFileName(task.FilePath)}，{DownloadTask.FormatBytes(task.DownloadedBytes)}");

        var ok = videoOk;

        if (server.HasAudio)
        {
            var audioPath = Path.Combine(
                Path.GetDirectoryName(task.FilePath)!,
                Path.GetFileNameWithoutExtension(task.FilePath) + ".audio.m4a");

            var audioOk = VerifyBytes(audioPath, server.ExpectedAudio);
            Console.WriteLine($"  音频：{Path.GetFileName(audioPath)}");
            ok &= audioOk;
        }

        Console.WriteLine(ok ? "  ✔ 内容校验一致" : "  ✘ 内容校验不一致");

        manager.Dispose();
        return ok ? 0 : 1;
    }

    // [8] 分轨合并：用假 ffmpeg 验证「调用 → 删除分轨 → 改回正式文件名」这条链路
    private static async Task<int> TestDashMerge(DashServer server, string root, string label)
    {
        Console.WriteLine($"\n[{label}] DASH 分轨自动合并 …");

        var fake = FindFakeFfmpeg();

        if (fake is null)
        {
            Console.WriteLine("  跳过：没找到自测用的 ffmpeg.exe（tools\\FakeFfmpeg 未构建）");
            return 0;
        }

        var dir = Path.Combine(root, "dashmerge");
        var (manager, _) = CreateManager(dir, merge: true);
        var previous = Environment.GetEnvironmentVariable("DMASTER_FFMPEG");
        Environment.SetEnvironmentVariable("DMASTER_FFMPEG", fake);

        try
        {
            var task = NewTask(server.ManifestUrl, dir, 8);
            manager.Tasks.Add(task);
            manager.Start(task);

            await WaitAsync(() => task.State is TaskState.Completed or TaskState.Failed, 120_000);

            if (task.State != TaskState.Completed)
            {
                Console.WriteLine($"  失败：{task.State} {task.Error}");
                return 1;
            }

            var files = Directory.GetFiles(dir).Select(Path.GetFileName).ToArray();

            var expected = new List<byte>(server.ExpectedVideo);
            expected.AddRange(server.ExpectedAudio);

            var contentOk = VerifyBytes(task.FilePath, expected.ToArray());
            var cleaned = files.Length == 1;

            Console.WriteLine($"  输出：{Path.GetFileName(task.FilePath)}，{DownloadTask.FormatBytes(DownloadedBytes(task))}");
            Console.WriteLine($"  目录：{string.Join(", ", files)}");
            Console.WriteLine(cleaned ? "  ✔ 分轨已清理，只剩合并后的文件" : "  ✘ 分轨或临时文件残留");
            Console.WriteLine(contentOk ? "  ✔ 内容校验一致" : "  ✘ 内容校验不一致");

            return contentOk && cleaned ? 0 : 1;
        }
        finally
        {
            Environment.SetEnvironmentVariable("DMASTER_FFMPEG", previous);
            manager.Dispose();
        }
    }

    private static long DownloadedBytes(DownloadTask task)
        => File.Exists(task.FilePath) ? new FileInfo(task.FilePath).Length : task.DownloadedBytes;

    // 从输出目录往上找 tools\FakeFfmpeg\bin\<配置>\net10.0\ffmpeg.exe
    private static string? FindFakeFfmpeg()
    {
        foreach (var configuration in new[] { "Release", "Debug" })
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);

            while (dir != null)
            {
                foreach (var candidate in new[]
                         {
                             Path.Combine(dir.FullName, "FakeFfmpeg", "bin", configuration, "net10.0", "ffmpeg.exe"),
                             Path.Combine(dir.FullName, "tools", "FakeFfmpeg", "bin", configuration, "net10.0", "ffmpeg.exe")
                         })
                {
                    if (File.Exists(candidate)) return candidate;
                }

                dir = dir.Parent;
            }
        }

        return null;
    }

    private static bool VerifyBytes(string path, byte[] expected)
    {
        if (!File.Exists(path)) return false;

        var actual = File.ReadAllBytes(path);
        if (actual.Length != expected.Length) return false;

        return SHA256.HashData(actual).AsSpan().SequenceEqual(SHA256.HashData(expected));
    }

    // ---------------------------------------------------------------- 工具
    private static (TaskManager, AppSettings) CreateManager(string dir, bool merge = false, bool convert = false)
    {
        var settings = new AppSettings
        {
            DefaultFolder = dir,
            MaxConcurrentTasks = 2,
            MaxRetries = 3,
            SpeedLimitKB = 0,
            MergeAudioVideo = merge,
            ConvertHlsToMp4 = convert
        };
        return (new TaskManager(settings), settings);
    }

    private static DownloadTask NewTask(string url, string dir, int threads) => new()
    {
        Url = url,
        TargetFolder = dir,
        Threads = threads
    };

    private static bool VerifyFile(string path, string expectedHash)
    {
        if (!File.Exists(path)) return false;
        using var fs = File.OpenRead(path);
        var hash = Convert.ToHexString(SHA256.HashData(fs));
        return hash == expectedHash;
    }

    private static async Task WaitAsync(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException("等待超时");
            await Task.Delay(100);
        }
    }

    private static async Task<int> ProbeUrl(string url)
    {
        var settings = new AppSettings();
        using var http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20)
        })
        { Timeout = Timeout.InfiniteTimeSpan };

        var info = await HttpProbe.ProbeAsync(http, settings, url, CancellationToken.None);
        Console.WriteLine($"URL        : {url}");
        Console.WriteLine($"长度       : {info.Length:N0} 字节");
        Console.WriteLine($"支持Range  : {info.SupportsRange}");
        Console.WriteLine($"文件名     : {info.FileName ?? "(无)"}");
        Console.WriteLine($"类型       : {info.ContentType ?? "(无)"}");
        Console.WriteLine($"ETag       : {info.ETag ?? "(无)"}");
        Console.WriteLine($"LastModified: {info.LastModified ?? "(无)"}");
        return 0;
    }

    private static async Task<int> DownloadSingle(string url, string dir)
    {
        Directory.CreateDirectory(dir);
        Console.WriteLine($"下载 {url} → {dir}");

        var settings = new AppSettings { DefaultFolder = dir, MaxConcurrentTasks = 1 };
        using var manager = new TaskManager(settings);
        var task = NewTask(url, dir, settings.DefaultThreads);
        manager.Tasks.Add(task);
        manager.Start(task);

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var sw = Stopwatch.StartNew();
        while (task.State is not (TaskState.Completed or TaskState.Failed) && !cts.IsCancellationRequested)
        {
            await Task.Delay(200);
            Console.Write($"\r  进度 {task.PercentText,-8} 速度 {task.SpeedText,-12} 剩余 {task.EtaText,-12}");
        }

        Console.WriteLine();
        if (task.State == TaskState.Completed)
        {
            Console.WriteLine($"完成：{task.FilePath}（{sw.Elapsed.TotalSeconds:0.0}s，{task.Segments.Count} 段）");
            return 0;
        }

        Console.WriteLine($"失败：{task.Error}");
        return 1;
    }
}

/// <summary>极简 HTTP 服务器，支持 Range，用于本地验证。</summary>
internal sealed class RangeServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly byte[] _data;
    private readonly bool _supportRange;
    private readonly Task _loop;

    public int Port { get; }

    public RangeServer(byte[] data, bool supportRange)
    {
        _data = data;
        _supportRange = supportRange;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptLoopAsync);
    }

    public string Url(string path) => $"http://127.0.0.1:{Port}{path}";

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                await using var stream = client.GetStream();
                var header = await ReadHeaderAsync(stream);
                if (string.IsNullOrEmpty(header)) return;

                var lines = header.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                var requestLine = lines[0].Split(' ');
                var method = requestLine[0].ToUpperInvariant();

                long start = 0;
                long end = _data.Length - 1;
                var hasRange = false;

                foreach (var line in lines.Skip(1))
                {
                    var idx = line.IndexOf(':');
                    if (idx <= 0) continue;
                    if (!line[..idx].Trim().Equals("Range", StringComparison.OrdinalIgnoreCase)) continue;

                    hasRange = true;
                    var spec = line[(idx + 1)..].Trim();
                    if (spec.StartsWith("bytes=")) spec = spec[6..];
                    var parts = spec.Split('-');
                    start = parts.Length > 0 && parts[0].Length > 0 ? long.Parse(parts[0]) : 0;
                    end = parts.Length > 1 && parts[1].Length > 0 ? long.Parse(parts[1]) : _data.Length - 1;
                }

                var useRange = _supportRange && hasRange && start < _data.Length;
                if (useRange && end >= _data.Length) end = _data.Length - 1;
                if (!useRange) { start = 0; end = _data.Length - 1; }

                var length = end - start + 1;
                var sb = new StringBuilder();
                sb.Append(useRange ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                sb.Append("Content-Type: application/octet-stream\r\n");
                sb.Append($"Content-Length: {length}\r\n");
                sb.Append("Accept-Ranges: bytes\r\n");
                sb.Append("ETag: \"smoke-etag\"\r\n");
                sb.Append("Connection: close\r\n");
                if (useRange)
                    sb.Append($"Content-Range: bytes {start}-{end}/{_data.Length}\r\n");
                sb.Append("\r\n");

                var head = Encoding.ASCII.GetBytes(sb.ToString());
                await stream.WriteAsync(head, _cts.Token);

                if (method == "HEAD") return;

                await stream.WriteAsync(_data.AsMemory((int)start, (int)length), _cts.Token);
                await stream.FlushAsync(_cts.Token);
            }
            catch
            {
                // 客户端提前断开（暂停/取消）属正常情况
            }
        }
    }

    private static async Task<string?> ReadHeaderAsync(NetworkStream stream)
    {
        var buffer = new List<byte>(1024);
        var one = new byte[1];
        while (buffer.Count < 64 * 1024)
        {
            var read = await stream.ReadAsync(one);
            if (read == 0) return null;
            buffer.Add(one[0]);

            var n = buffer.Count;
            if (n >= 4 && buffer[n - 1] == (byte)'\n' && buffer[n - 2] == (byte)'\r'
                && buffer[n - 3] == (byte)'\n' && buffer[n - 4] == (byte)'\r')
                break;
        }
        return Encoding.ASCII.GetString(buffer.ToArray());
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { await _loop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}
