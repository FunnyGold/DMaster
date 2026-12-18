using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace DMaster.SmokeTest;

/// <summary>
/// 本地 AES-128 HLS 服务：只提供一个加密分段，但密文解密后的 PKCS7 填充块最后字节为 0x00，
/// 填充必定非法。用来验证客户端严格失败，而不是退回 PaddingMode.None 把乱码当成功。
/// </summary>
internal sealed class BadPaddingHlsServer : IDisposable
{
    private static readonly byte[] Key =
        { 0x10, 0x21, 0x32, 0x43, 0x54, 0x65, 0x76, 0x87, 0x98, 0xA9, 0xBA, 0xCB, 0xDC, 0xED, 0xFE, 0x0F };

    private static readonly byte[] Iv =
        { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F };

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly byte[] _cipher;
    private readonly Task _loop;

    public int Port { get; }
    public string MediaUrl => $"http://127.0.0.1:{Port}/media.m3u8";

    public BadPaddingHlsServer()
    {
        // 用一个末尾字节为 0x00 的 16 字节明文直接做 AES-CBC（NoPadding）加密。
        // 客户端按 PKCS7 解密时会看到非法填充（0x00 不在 1..16 范围），必定抛 CryptographicException。
        var plain = new byte[16];
        Array.Fill(plain, (byte)0x41);
        plain[^1] = 0x00;

        using (var aes = Aes.Create())
        {
            aes.Key = Key;
            aes.IV = Iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.None;
            using var enc = aes.CreateEncryptor();
            _cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
        }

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

                var parts = head.Split(' ');
                if (parts.Length < 2) return;
                var path = parts[1];
                var q = path.IndexOf('?');
                if (q >= 0) path = path[..q];

                string contentType;
                byte[] body;
                switch (path)
                {
                    case "/media.m3u8":
                        contentType = "application/vnd.apple.mpegurl";
                        body = Encoding.UTF8.GetBytes(
                            "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n#EXT-X-MEDIA-SEQUENCE:0\n" +
                            "#EXT-X-KEY:METHOD=AES-128,URI=\"key.bin\",IV=0x000102030405060708090A0B0C0D0E0F\n" +
                            "#EXTINF:4.0,\nsegment0.ts\n#EXT-X-ENDLIST\n");
                        break;
                    case "/key.bin":
                        contentType = "application/octet-stream";
                        body = Key;
                        break;
                    case "/segment0.ts":
                        contentType = "video/mp2t";
                        body = _cipher;
                        break;
                    default:
                        contentType = "text/plain";
                        body = Array.Empty<byte>();
                        break;
                }

                var header = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\n" +
                             "Connection: close\r\n\r\n";
                var headerBytes = Encoding.ASCII.GetBytes(header);
                stream.Write(headerBytes, 0, headerBytes.Length);
                if (body.Length > 0) stream.Write(body, 0, body.Length);
                stream.Flush();
            }
            catch
            {
                try { client.Close(); } catch { }
            }
        }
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

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}
