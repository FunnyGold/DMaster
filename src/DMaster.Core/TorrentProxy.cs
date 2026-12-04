using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using MonoTorrent.Connections;
using ReusableTasks;

namespace DMaster.Core;

/// <summary>
/// BitTorrent 自己的代理（和「设置 → 网络代理」互不影响）。
/// 只支持两件事：走系统/指定的代理连 peer（TCP CONNECT / SOCKS5），以及让 tracker/webseed 的 HTTP 走代理。
/// UDP（DHT、UDP tracker）没法走 HTTP 代理，所以启用代理时引擎会强制关掉 DHT。
/// </summary>
public enum TorrentProxyMode
{
    None,
    System,
    Pac
}

/// <summary>一条代理连接目标。</summary>
internal sealed record ProxyEndpoint(ProxyProtocol Protocol, string Host, int Port)
{
    public override string ToString() => $"{Protocol}://{Host}:{Port}";
}

internal enum ProxyProtocol
{
    HttpConnect,
    Socks5
}

/// <summary>
/// 把 BitTorrent 的 TCP 连接包一层代理：先连代理，再 CONNECT / SOCKS5 握手到目标；没有代理时直接连。
/// </summary>
internal sealed class ProxySocketConnector : ISocketConnector
{
    private readonly TorrentProxyResolver _resolver;

    public ProxySocketConnector(TorrentProxyResolver resolver) => _resolver = resolver;

    public ReusableTask<Socket> ConnectAsync(Uri uri, CancellationToken token)
    {
        var tcs = new ReusableTaskCompletionSource<Socket>();

        _ = Task.Run(async () =>
        {
            try
            {
                var socket = await ConnectCoreAsync(uri, token).ConfigureAwait(false);
                tcs.SetResult(socket);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }, CancellationToken.None);

        return tcs.Task;
    }

    private async Task<Socket> ConnectCoreAsync(Uri uri, CancellationToken token)
    {
        var host = uri.Host;
        var port = uri.Port;

        if (!IPAddress.TryParse(host, out var address))
        {
            var addresses = await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false);
            address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                      ?? addresses.FirstOrDefault()
                      ?? throw new SocketException((int)SocketError.HostNotFound);
        }

        var proxy = _resolver.Resolve(host, port);

        if (proxy == null)
            return await ConnectDirectAsync(address, port, token).ConfigureAwait(false);

        var socket = await ConnectDirectAsync(ResolveProxyAddress(proxy), proxy.Port, token).ConfigureAwait(false);

        try
        {
            if (proxy.Protocol == ProxyProtocol.HttpConnect)
                await HttpConnectAsync(socket, host, port, token).ConfigureAwait(false);
            else
                await Socks5ConnectAsync(socket, host, port, token).ConfigureAwait(false);

            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<Socket> ConnectDirectAsync(IPAddress address, int port, CancellationToken token)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };

        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), token).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static IPAddress ResolveProxyAddress(ProxyEndpoint proxy)
    {
        if (IPAddress.TryParse(proxy.Host, out var parsed)) return parsed;

        try
        {
            var addresses = Dns.GetHostAddresses(proxy.Host);
            return addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                   ?? addresses.FirstOrDefault()
                   ?? IPAddress.Loopback;
        }
        catch
        {
            return IPAddress.Loopback;
        }
    }

    private static async Task HttpConnectAsync(Socket socket, string host, int port, CancellationToken token)
    {
        var request = Encoding.ASCII.GetBytes(
            $"CONNECT {host}:{port} HTTP/1.1\r\nHost: {host}:{port}\r\nProxy-Connection: keep-alive\r\n\r\n");

        await socket.SendAsync(request, SocketFlags.None, token).ConfigureAwait(false);

        var buffer = new byte[512];
        var received = new List<byte>(512);

        while (true)
        {
            var read = await socket.ReceiveAsync(buffer, SocketFlags.None, token).ConfigureAwait(false);
            if (read <= 0) throw new IOException("代理在 CONNECT 阶段关闭了连接。");

            for (var i = 0; i < read; i++) received.Add(buffer[i]);

            // 收到完整响应头就停
            if (received.Count >= 4)
            {
                var tail = received.Skip(received.Count - 4).ToArray();
                if (tail[0] == (byte)'\r' && tail[1] == (byte)'\n' && tail[2] == (byte)'\r' && tail[3] == (byte)'\n')
                    break;
            }

            if (received.Count > 8192) throw new IOException("代理返回的响应头过长。");
        }

        var header = Encoding.ASCII.GetString(received.ToArray());
        var statusLine = header.Split("\r\n", 2, StringSplitOptions.None)[0];

        // "HTTP/1.1 200 Connection established"
        if (!statusLine.Contains(" 200", StringComparison.Ordinal))
            throw new IOException("代理拒绝 CONNECT：" + statusLine.Trim());
    }

    private static async Task Socks5ConnectAsync(Socket socket, string host, int port, CancellationToken token)
    {
        // 只支持无认证的 SOCKS5
        await socket.SendAsync(new byte[] { 0x05, 0x01, 0x00 }, SocketFlags.None, token).ConfigureAwait(false);

        var reply = new byte[2];
        await ReadExactlyAsync(socket, reply, token).ConfigureAwait(false);

        if (reply[0] != 0x05 || reply[1] != 0x00)
            throw new IOException("SOCKS5 代理要求认证或协议不支持。");

        var hostBytes = Encoding.UTF8.GetBytes(host);
        var request = new byte[7 + hostBytes.Length];
        request[0] = 0x05;
        request[1] = 0x01;
        request[2] = 0x00;
        request[3] = 0x03; // 域名
        request[4] = (byte)hostBytes.Length;
        hostBytes.CopyTo(request, 5);
        request[5 + hostBytes.Length] = (byte)(port >> 8);
        request[6 + hostBytes.Length] = (byte)(port & 0xFF);

        await socket.SendAsync(request, SocketFlags.None, token).ConfigureAwait(false);

        var head = new byte[4];
        await ReadExactlyAsync(socket, head, token).ConfigureAwait(false);

        if (head[0] != 0x05 || head[1] != 0x00)
            throw new IOException($"SOCKS5 连接失败（代码 {head[1]}）。");

        // 吃掉绑定地址
        switch (head[3])
        {
            case 0x01: await ReadExactlyAsync(socket, new byte[4 + 2], token).ConfigureAwait(false); break;
            case 0x04: await ReadExactlyAsync(socket, new byte[16 + 2], token).ConfigureAwait(false); break;
            case 0x03:
                var length = new byte[1];
                await ReadExactlyAsync(socket, length, token).ConfigureAwait(false);
                await ReadExactlyAsync(socket, new byte[length[0] + 2], token).ConfigureAwait(false);
                break;
            default: throw new IOException("SOCKS5 返回了无法识别的地址类型。");
        }
    }

    private static async Task ReadExactlyAsync(Socket socket, byte[] buffer, CancellationToken token)
    {
        var offset = 0;

        while (offset < buffer.Length)
        {
            var read = await socket.ReceiveAsync(buffer.AsMemory(offset), SocketFlags.None, token).ConfigureAwait(false);
            if (read <= 0) throw new IOException("代理连接提前关闭。");
            offset += read;
        }
    }
}

/// <summary>
/// 按「不使用 / 系统代理 / PAC」解析出某个目标的代理。系统与 PAC 都交给 WinHTTP 判断，
/// 这样 Windows 里的规则（含 PAC 脚本）都能直接用上。
/// </summary>
internal sealed class TorrentProxyResolver
{
    private readonly TorrentProxyMode _mode;
    private readonly string _pacUrl;
    private readonly ConcurrentDictionary<string, ProxyEndpoint?> _cache = new();

    public TorrentProxyResolver(TorrentProxyMode mode, string pacUrl)
    {
        _mode = mode;
        _pacUrl = pacUrl ?? "";
    }

    public bool Enabled => _mode != TorrentProxyMode.None;

    public ProxyEndpoint? Resolve(string host, int port)
    {
        if (!Enabled) return null;

        return _cache.GetOrAdd($"{host}:{port}", _ => ResolveCore(host, port));
    }

    private ProxyEndpoint? ResolveCore(string host, int port)
    {
        try
        {
            var url = $"http://{host}:{port}/";

            if (_mode == TorrentProxyMode.Pac)
            {
                if (string.IsNullOrWhiteSpace(_pacUrl)) return null;
                return QueryWithPac(url, _pacUrl);
            }

            // 系统代理：优先用 IE/系统里配置的固定代理，其次是 PAC/自动检测
            var ie = WinHttpProxy.GetIeProxyConfig();

            if (!string.IsNullOrWhiteSpace(ie.Proxy) && Parse(ie.Proxy) is { } fixedProxy)
                return fixedProxy;

            if (!string.IsNullOrWhiteSpace(ie.AutoConfigUrl))
                return QueryWithPac(url, ie.AutoConfigUrl);

            return WinHttpProxy.QueryAutoDetect(url) is { } auto ? Parse(auto) : null;
        }
        catch
        {
            return null;
        }
    }

    private static ProxyEndpoint? QueryWithPac(string url, string pacUrl)
        => WinHttpProxy.QueryWithPac(url, pacUrl) is { } result ? Parse(result) : null;

    /// <summary>
    /// 解析 WinHTTP 返回的代理串，如 "PROXY 127.0.0.1:7890" / "SOCKS 127.0.0.1:1080; DIRECT"。
    /// </summary>
    private static ProxyEndpoint? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        foreach (var raw in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Equals("DIRECT", StringComparison.OrdinalIgnoreCase)) return null;

            var protocol = ProxyProtocol.HttpConnect;
            var rest = raw;

            if (raw.StartsWith("PROXY ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("HTTP ", StringComparison.OrdinalIgnoreCase))
            {
                rest = raw[(raw.IndexOf(' ') + 1)..].Trim();
            }
            else if (raw.StartsWith("SOCKS5 ", StringComparison.OrdinalIgnoreCase) ||
                     raw.StartsWith("SOCKS ", StringComparison.OrdinalIgnoreCase))
            {
                protocol = ProxyProtocol.Socks5;
                rest = raw[(raw.IndexOf(' ') + 1)..].Trim();
            }
            else if (raw.Contains('='))
            {
                // 形如 "socks=127.0.0.1:1080"
                var parts = raw.Split('=', 2);
                if (!parts[0].Trim().Equals("socks", StringComparison.OrdinalIgnoreCase)) continue;
                protocol = ProxyProtocol.Socks5;
                rest = parts[1].Trim();
            }

            var colon = rest.LastIndexOf(':');
            if (colon <= 0) continue;

            var proxyHost = rest[..colon].Trim('[', ']');
            if (!int.TryParse(rest[(colon + 1)..], out var proxyPort)) continue;

            return new ProxyEndpoint(protocol, proxyHost, proxyPort);
        }

        return null;
    }
}

/// <summary>WinHTTP 的最小封装，只用来问「这个地址该走哪个代理」。</summary>
internal static class WinHttpProxy
{
    public sealed record IeConfig(string? Proxy, string? AutoConfigUrl, bool AutoDetect);

    [StructLayout(LayoutKind.Sequential)]
    private struct IeProxyConfig
    {
        public int AutoDetect;
        public IntPtr AutoConfigUrl;
        public IntPtr Proxy;
        public IntPtr ProxyBypass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AutoProxyOptions
    {
        public int Flags;
        public int AutoDetectFlags;
        public IntPtr AutoConfigUrl;
        public IntPtr Reserved;
        public int AutoLogonIfChallenged;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProxyInfo
    {
        public int AccessType;
        public IntPtr Proxy;
        public IntPtr ProxyBypass;
    }

    private const int AutoproxyAutoDetect = 0x00000001;
    private const int AutoproxyConfigUrl = 0x00000002;
    private const int AutodetectTypeDhcp = 0x1;
    private const int AutodetectTypeDnsA = 0x2;
    private const int ProxyTypeDirect = 1;

    [DllImport("winhttp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr WinHttpOpen(string name, int flags, IntPtr proxy, IntPtr bypass, int accessType);

    [DllImport("winhttp.dll", SetLastError = true)]
    private static extern bool WinHttpCloseHandle(IntPtr handle);

    [DllImport("winhttp.dll", SetLastError = true)]
    private static extern bool WinHttpGetIEProxyConfigForCurrentUser(ref IeProxyConfig config);

    [DllImport("winhttp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WinHttpGetProxyForUrl(IntPtr session, string url, ref AutoProxyOptions options, out ProxyInfo info);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr pointer);

    public static IeConfig GetIeProxyConfig()
    {
        var config = new IeProxyConfig();

        if (!WinHttpGetIEProxyConfigForCurrentUser(ref config))
            return new IeConfig(null, null, false);

        try
        {
            return new IeConfig(
                ReadString(config.Proxy),
                ReadString(config.AutoConfigUrl),
                config.AutoDetect != 0);
        }
        finally
        {
            if (config.Proxy != IntPtr.Zero) GlobalFree(config.Proxy);
            if (config.AutoConfigUrl != IntPtr.Zero) GlobalFree(config.AutoConfigUrl);
            if (config.ProxyBypass != IntPtr.Zero) GlobalFree(config.ProxyBypass);
        }
    }

    public static string? QueryWithPac(string url, string pacUrl)
    {
        var session = OpenSession();
        if (session == IntPtr.Zero) return null;

        try
        {
            var options = new AutoProxyOptions
            {
                Flags = AutoproxyConfigUrl,
                AutoConfigUrl = Marshal.StringToHGlobalUni(pacUrl)
            };

            try
            {
                return Query(session, url, ref options);
            }
            finally
            {
                if (options.AutoConfigUrl != IntPtr.Zero) Marshal.FreeHGlobal(options.AutoConfigUrl);
            }
        }
        finally
        {
            WinHttpCloseHandle(session);
        }
    }

    public static string? QueryAutoDetect(string url)
    {
        var session = OpenSession();
        if (session == IntPtr.Zero) return null;

        try
        {
            var options = new AutoProxyOptions
            {
                Flags = AutoproxyAutoDetect,
                AutoDetectFlags = AutodetectTypeDhcp | AutodetectTypeDnsA
            };

            return Query(session, url, ref options);
        }
        finally
        {
            WinHttpCloseHandle(session);
        }
    }

    private static IntPtr OpenSession()
        => WinHttpOpen("DMaster", 1 /* WINHTTP_ACCESS_TYPE_NO_PROXY */, IntPtr.Zero, IntPtr.Zero, 0);

    private static string? Query(IntPtr session, string url, ref AutoProxyOptions options)
    {
        if (!WinHttpGetProxyForUrl(session, url, ref options, out var info))
            return null;

        try
        {
            if (info.AccessType == ProxyTypeDirect) return null;
            return ReadString(info.Proxy);
        }
        finally
        {
            if (info.Proxy != IntPtr.Zero) GlobalFree(info.Proxy);
            if (info.ProxyBypass != IntPtr.Zero) GlobalFree(info.ProxyBypass);
        }
    }

    private static string? ReadString(IntPtr pointer)
        => pointer == IntPtr.Zero ? null : Marshal.PtrToStringUni(pointer);
}

/// <summary>把解析结果喂给 HttpClient（tracker / webseed 的 HTTP 请求）。</summary>
internal sealed class TorrentProxyWebProxy : IWebProxy
{
    private readonly TorrentProxyResolver _resolver;

    public TorrentProxyWebProxy(TorrentProxyResolver resolver) => _resolver = resolver;

    public ICredentials? Credentials { get; set; }

    public bool IsBypassed(Uri host) => _resolver.Resolve(host.Host, host.Port < 0 ? 80 : host.Port) == null;

    public Uri? GetProxy(Uri destination)
    {
        var proxy = _resolver.Resolve(destination.Host, destination.Port < 0 ? 80 : destination.Port);
        if (proxy == null) return null;

        var scheme = proxy.Protocol == ProxyProtocol.Socks5 ? "socks5" : "http";
        return new Uri($"{scheme}://{proxy.Host}:{proxy.Port}");
    }
}

/// <summary>「测试」按钮用：按当前代理设置解析一次，告诉用户会走哪个代理。</summary>
public static class TorrentProxyProbe
{
    public static Task<string> TestAsync(TorrentProxyMode mode, string pacUrl)
        => Task.Run(() =>
        {
            if (mode == TorrentProxyMode.None)
                return "不使用代理：直连。";

            if (mode == TorrentProxyMode.Pac && string.IsNullOrWhiteSpace(pacUrl))
                return "PAC 地址为空。";

            var resolver = new TorrentProxyResolver(mode, pacUrl);
            var endpoint = resolver.Resolve("example.com", 80);

            if (endpoint == null)
                return mode == TorrentProxyMode.Pac
                    ? "没解析出代理：检查 PAC 地址能否打开、脚本是否返回 DIRECT。"
                    : "系统没有配置代理（直连）。";

            var kind = endpoint.Protocol == ProxyProtocol.HttpConnect ? "HTTP CONNECT" : "SOCKS5";
            return $"走代理：{endpoint.Host}:{endpoint.Port}（{kind}）";
        });
}