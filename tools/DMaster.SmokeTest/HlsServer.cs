using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace DMaster.SmokeTest;

/// <summary>本地 HLS 服务：主播放列表（两个码率）+ 媒体播放列表 + 分段，可选 AES-128 加密。</summary>
internal sealed class HlsServer : IDisposable
{
    private const int SegmentCount = 6;

    private static readonly byte[] Key =
        { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF, 0x00 };

    private static readonly byte[] Iv =
        { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F };

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly byte[] _payload;
    private readonly bool _encrypt;
    private readonly Task _loop;

    public int Port { get; }
    public string MasterUrl => $"http://127.0.0.1:{Port}/master.m3u8";

    public HlsServer(byte[] payload, bool encrypt)
    {
        _payload = payload;
        _encrypt = encrypt;

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        _loop = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }

            _ = Task.Run(() => Handle(client));
        }
    }

    private void Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                var head = ReadHead(stream);
                if (head == null) return;

                var path = head.Split(' ')[1];
                var q = path.IndexOf('?');
                if (q >= 0) path = path[..q];

                var (contentType, body) = Route(path);
                Write(stream, contentType, body);
            }
            catch
            {
                try { client.Close(); } catch { }
            }
        }
    }

    private (string ContentType, byte[] Body) Route(string path)
    {
        if (path == "/master.m3u8")
        {
            return ("application/vnd.apple.mpegurl", Encoding.UTF8.GetBytes(
                "#EXTM3U\n#EXT-X-VERSION:3\n" +
                "#EXT-X-STREAM-INF:BANDWIDTH=640000,RESOLUTION=640x360\nlow.m3u8\n" +
                "#EXT-X-STREAM-INF:BANDWIDTH=1280000,RESOLUTION=1280x720\nmedia.m3u8\n"));
        }

        if (path == "/low.m3u8")
        {
            // 低码率只给 1 个空分段：没选最高码率的话，校验必然失败
            return ("application/vnd.apple.mpegurl", Encoding.UTF8.GetBytes(
                "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n#EXTINF:4.0,\nlow0.ts\n#EXT-X-ENDLIST\n"));
        }

        if (path == "/media.m3u8")
        {
            var sb = new StringBuilder();
            sb.Append("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n#EXT-X-MEDIA-SEQUENCE:0\n");

            if (_encrypt)
                sb.Append("#EXT-X-KEY:METHOD=AES-128,URI=\"key.bin\",IV=0x000102030405060708090A0B0C0D0E0F\n");

            for (var i = 0; i < SegmentCount; i++)
                sb.Append($"#EXTINF:4.0,\nsegment{i}.ts\n");

            sb.Append("#EXT-X-ENDLIST\n");

            return ("application/vnd.apple.mpegurl", Encoding.UTF8.GetBytes(sb.ToString()));
        }

        if (path == "/key.bin")
            return ("application/octet-stream", Key);

        if (path == "/low0.ts")
            return ("video/mp2t", Array.Empty<byte>());

        if (path.StartsWith("/segment") && path.EndsWith(".ts"))
        {
            var name = Path.GetFileNameWithoutExtension(path)["segment".Length..];

            if (!int.TryParse(name, out var index) || index < 0 || index >= SegmentCount)
                return ("text/plain", Array.Empty<byte>());

            var bytes = SegmentData(index);
            if (_encrypt) bytes = Encrypt(bytes);

            return ("video/mp2t", bytes);
        }

        return ("text/plain", Encoding.UTF8.GetBytes("not found"));
    }

    private byte[] SegmentData(int index)
    {
        var per = _payload.Length / SegmentCount;
        var start = index * per;
        var end = index == SegmentCount - 1 ? _payload.Length : start + per;
        return _payload[start..end];
    }

    private static byte[] Encrypt(byte[] plain)
    {
        using var aes = Aes.Create();
        aes.Key = Key;
        aes.IV = Iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var enc = aes.CreateEncryptor();
        return enc.TransformFinalBlock(plain, 0, plain.Length);
    }

    private static string? ReadHead(NetworkStream stream)
    {
        var buffer = new List<byte>(512);
        var one = new byte[1];

        while (buffer.Count < 16 * 1024)
        {
            if (stream.Read(one, 0, 1) == 0) return null;
            buffer.Add(one[0]);

            var n = buffer.Count;
            if (n >= 4 && buffer[n - 4] == (byte)'\r' && buffer[n - 3] == (byte)'\n'
                && buffer[n - 2] == (byte)'\r' && buffer[n - 1] == (byte)'\n')
                break;
        }

        return Encoding.ASCII.GetString(buffer.ToArray());
    }

    private static void Write(NetworkStream stream, string contentType, byte[] body)
    {
        var head = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\n" +
                   "Connection: close\r\n\r\n";

        var headBytes = Encoding.ASCII.GetBytes(head);
        stream.Write(headBytes, 0, headBytes.Length);

        if (body.Length > 0) stream.Write(body, 0, body.Length);
        stream.Flush();
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}
