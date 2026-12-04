using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DMaster.SmokeTest;

/// <summary>本地 DASH 服务器：一份 mpd + 若干假的分片文件，用来验证解析与拼接顺序。</summary>
internal sealed class DashServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly byte[] _mpd;
    private readonly Task _loop;

    public int Port { get; }
    public string ManifestUrl => $"http://127.0.0.1:{Port}/manifest.mpd";

    public byte[] ExpectedVideo { get; }
    public byte[] ExpectedVideoLow { get; set; } = Array.Empty<byte>();
    public byte[] ExpectedAudio { get; } = Array.Empty<byte>();
    public bool HasAudio { get; }

    private DashServer(byte[] mpd, Dictionary<string, byte[]> files, byte[] expectedVideo, byte[]? expectedAudio)
    {
        _mpd = mpd;
        _files = files;
        ExpectedVideo = expectedVideo;
        ExpectedAudio = expectedAudio ?? Array.Empty<byte>();
        HasAudio = expectedAudio != null;

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>SegmentTemplate + $Number$，视频两档码率 + 独立音频轨。</summary>
    public static DashServer CreateNumberTemplate()
    {
        const string mpd = """
<?xml version="1.0" encoding="utf-8"?>
<MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="static"
     mediaPresentationDuration="PT12S" minBufferTime="PT1S">
  <Period id="1" duration="PT12S">
    <AdaptationSet mimeType="video/mp4" segmentAlignment="true">
      <SegmentTemplate timescale="1000" duration="2000" startNumber="1"
                       initialization="init-v-$RepresentationID$.mp4"
                       media="seg-v-$RepresentationID$-$Number%05d$.m4s"/>
      <Representation id="v1" bandwidth="800000" width="640" height="360"/>
      <Representation id="v2" bandwidth="2400000" width="1280" height="720"/>
    </AdaptationSet>
    <AdaptationSet mimeType="audio/mp4">
      <SegmentTemplate timescale="1000" duration="3000" startNumber="1"
                       initialization="init-a.mp4" media="seg-a-$Number$.m4s"/>
      <Representation id="a1" bandwidth="128000"/>
    </AdaptationSet>
  </Period>
</MPD>
""";

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var random = new Random(9001);
        var video = new List<byte[]>();
        var videoLow = new List<byte[]>();
        var audio = new List<byte[]>();

        foreach (var rep in new[] { "v1", "v2" })
        {
            var init = Bytes(random, 1200);
            files[$"init-v-{rep}.mp4"] = init;
            var track = new List<byte[]> { init };

            for (var i = 1; i <= 6; i++)
            {
                var seg = Bytes(random, 180_000 + i * 311);
                files[$"seg-v-{rep}-{i:D5}.m4s"] = seg;
                track.Add(seg);
            }

            if (rep == "v2") video = track;
            else videoLow = track;
        }

        var audioInit = Bytes(random, 900);
        files["init-a.mp4"] = audioInit;
        audio.Add(audioInit);

        for (var i = 1; i <= 4; i++)
        {
            var seg = Bytes(random, 64_000 + i * 97);
            files[$"seg-a-{i}.m4s"] = seg;
            audio.Add(seg);
        }

        var server = new DashServer(Encoding.UTF8.GetBytes(mpd), files, Concat(video), Concat(audio))
        {
            ExpectedVideoLow = Concat(videoLow)
        };

        return server;
    }

    /// <summary>SegmentTimeline + $Time$，单视频轨。</summary>
    public static DashServer CreateTimeline()
    {
        const string mpd = """
<?xml version="1.0" encoding="utf-8"?>
<MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="static"
     mediaPresentationDuration="PT9S" minBufferTime="PT1S">
  <Period id="1">
    <AdaptationSet mimeType="video/mp4">
      <SegmentTemplate timescale="1000" initialization="init-v.mp4" media="seg-t-$Time$.m4s">
        <SegmentTimeline>
          <S t="0" d="2000" r="2"/>
          <S d="1500" r="1"/>
        </SegmentTimeline>
      </SegmentTemplate>
      <Representation id="v1" bandwidth="1200000" width="1280" height="720"/>
    </AdaptationSet>
  </Period>
</MPD>
""";

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var random = new Random(9002);

        var init = Bytes(random, 1024);
        files["init-v.mp4"] = init;

        var track = new List<byte[]> { init };
        // 第一组 S t=0 d=2000 r=2 → 0/2000/4000；第二组没写 t，接在 6000 继续两段
        foreach (var time in new[] { 0, 2000, 4000, 6000, 7500 })
        {
            var seg = Bytes(random, 150_000 + time);
            files[$"seg-t-{time}.m4s"] = seg;
            track.Add(seg);
        }

        return new DashServer(Encoding.UTF8.GetBytes(mpd), files, Concat(track), null);
    }

    private static byte[] Bytes(Random random, int length)
    {
        var data = new byte[length];
        random.NextBytes(data);
        return data;
    }

    private static byte[] Concat(IEnumerable<byte[]> parts)
    {
        using var ms = new MemoryStream();
        foreach (var part in parts) ms.Write(part);
        return ms.ToArray();
    }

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
                var path = lines[0].Split(' ')[1];
                var query = path.IndexOf('?');
                if (query >= 0) path = path[..query];

                var name = path.TrimStart('/');
                byte[] body;
                string contentType;

                if (name == "manifest.mpd")
                {
                    body = _mpd;
                    contentType = "application/dash+xml";
                }
                else if (_files.TryGetValue(name, out var file))
                {
                    body = file;
                    contentType = "application/octet-stream";
                }
                else
                {
                    var notFound = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(notFound, _cts.Token);
                    return;
                }

                var head = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    $"Content-Type: {contentType}\r\n" +
                    $"Content-Length: {body.Length}\r\n" +
                    "Connection: close\r\n\r\n");

                await stream.WriteAsync(head, _cts.Token);
                await stream.WriteAsync(body, _cts.Token);
                await stream.FlushAsync(_cts.Token);
            }
            catch
            {
                // 客户端提前断开属正常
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

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}
