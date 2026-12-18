using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DMaster.Core;

/// <summary>浏览器扩展请求新增下载时提交的内容。</summary>
public sealed class AddRequest
{
    public string? Url { get; set; }
    public string? Referer { get; set; }
    public string? Cookie { get; set; }
    public string? UserAgent { get; set; }
    public string? FileName { get; set; }
    /// <summary>已废弃：/add 出于安全考虑会忽略该字段，任务只落在默认下载目录。</summary>
    public string? Folder { get; set; }
    public int? Threads { get; set; }
    public bool? Start { get; set; }

    /// <summary>HTTP Basic 认证的用户名，需要账号密码的直链用。</summary>
    public string? Username { get; set; }

    /// <summary>HTTP Basic 认证的密码。</summary>
    public string? Password { get; set; }

    /// <summary>这个任务单独的限速（KB/s），0 或空表示跟随全局设置。</summary>
    public int? SpeedLimitKB { get; set; }

    /// <summary>扩展给的用户可读来源说明（例如页面标题）。</summary>
    public string? Source { get; set; }
}

/// <summary>右键「使用 DMaster 下载」：软件里弹一个确认窗，让用户改文件名和保存位置。</summary>
public sealed class PromptRequest
{
    public string? Url { get; set; }
    public string? Referer { get; set; }
    public string? Cookie { get; set; }
    public string? UserAgent { get; set; }

    /// <summary>建议的文件名（扩展给的链接文字之类），可为空。</summary>
    public string? FileName { get; set; }

    /// <summary>被点的那个链接在页面上实际显示的文字，比如「第一集 标题甲」。</summary>
    public string? LinkText { get; set; }

    /// <summary>链接所在页面的标题。</summary>
    public string? PageTitle { get; set; }

    /// <summary>链接所在页面的发布/更新日期（"YYYY-MM-DD"），扩展抓的，可为空。</summary>
    public string? PageDate { get; set; }

    /// <summary>链接文字或页面标题，作为窗口副标题（旧版扩展只有这个字段）。</summary>
    public string? Source { get; set; }
}

/// <summary>「下载选定链接」里的一行。</summary>
public sealed class PromptLinkItem
{
    public string Url { get; set; } = "";

    /// <summary>页面上这段链接的文字。</summary>
    public string? Text { get; set; }
}

/// <summary>右键「使用 DMaster 下载选定链接」：软件里弹一个列表窗，勾选后再下。</summary>
public sealed class PromptLinksRequest
{
    public string? PageUrl { get; set; }
    public string? Referer { get; set; }
    public string? Cookie { get; set; }
    public string? UserAgent { get; set; }
    public List<PromptLinkItem>? Items { get; set; }
}

/// <summary>右键「深度扫描此页」：扫这一页以及它链接到的子页面，把里面的媒体地址列出来。</summary>
public sealed class ScanRequest
{
    public string? Url { get; set; }
    public string? Referer { get; set; }
    public string? Cookie { get; set; }
    public string? UserAgent { get; set; }
}

/// <summary>扩展嗅探到的一个音视频资源。</summary>
public sealed class MediaItem
{
    public string Url { get; set; } = "";
    public string? PageUrl { get; set; }
    public string? ContentType { get; set; }
    public long? Size { get; set; }
    public string? Kind { get; set; }
    public string? Title { get; set; }
    public string? Referer { get; set; }
    public string? Cookie { get; set; }

    [JsonIgnore] public DateTime FoundAt { get; set; } = DateTime.Now;

    [JsonIgnore]
    public string KindText => Kind switch
    {
        "hls" => "HLS 流",
        "dash" => "DASH 流",
        "audio" => "音频",
        "video" => "视频",
        _ => "文件"
    };

    [JsonIgnore]
    public string SizeText => Size is > 0 ? DownloadTask.FormatBytes(Size.Value) : "未知大小";

    [JsonIgnore]
    public bool IsStream => Kind is "hls" or "dash";

    [JsonIgnore] public string FileNameHint => FileNaming.FromUrl(Url);

    public override string ToString() => FileNameHint is { Length: > 0 } name ? name : Url;
}

public sealed class MediaReport
{
    public string? PageUrl { get; set; }
    public string? Referer { get; set; }
    public string? Cookie { get; set; }
    public List<MediaItem>? Items { get; set; }
}

/// <summary>
/// 只监听 127.0.0.1 的本地 HTTP 接口，供浏览器扩展提交下载与嗅探结果。
/// 自己用 TcpListener 实现最小 HTTP/1.1（不依赖 HTTP.sys，免 urlacl），只回 Connection: close。
/// 拒绝来自普通网页和未授权扩展的跨域请求：有 Origin 时必须严格等于本扩展的固定 Origin，
/// 没有 Origin 时（本机程序直连）必须是本机 Host。
/// </summary>
public sealed class LocalApiServer : IDisposable
{
    /// <summary>
    /// 本扩展的固定 ID，由 browser-extension/manifest.json 里的 RSA 公钥（key）计算得出：
    /// SHA-256(SPKI DER) 的前 16 字节，每个半字节映射为 a-p。Chrome/Edge 等 Chromium 浏览器共用
    /// chrome-extension:// 前缀和同一个 ID；Firefox 的 moz-extension:// 使用另一套随机 UUID，不能共用该 ID。
    /// 修改公钥或此常量时必须同步更新扩展 manifest，否则扩展会被 403 拒绝。
    /// </summary>
    public const string AllowedExtensionId = "ppjglieahibafclegcolcmmdmhhpffop";

    /// <summary>唯一允许的浏览器扩展 Origin（严格相等，不带路径/斜杠，不做前缀匹配）。</summary>
    public const string AllowedExtensionOrigin = "chrome-extension://" + AllowedExtensionId;

    private readonly Func<AddRequest, (bool Ok, string Message, string? TaskId)> _onAdd;
    private readonly Func<MediaReport, int> _onMedia;
    private readonly Func<object?>? _onStatus;
    private readonly Action<PromptRequest>? _onPrompt;
    private readonly Action<PromptLinksRequest>? _onPromptLinks;
    private readonly Action<ScanRequest>? _onScan;
    private readonly string _version;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public LocalApiServer(
        Func<AddRequest, (bool, string, string?)> onAdd,
        Func<MediaReport, int> onMedia,
        string version,
        Func<object?>? onStatus = null,
        Action<PromptRequest>? onPrompt = null,
        Action<PromptLinksRequest>? onPromptLinks = null,
        Action<ScanRequest>? onScan = null)
    {
        _onAdd = onAdd;
        _onMedia = onMedia;
        _onStatus = onStatus;
        _onPrompt = onPrompt;
        _onPromptLinks = onPromptLinks;
        _onScan = onScan;
        _version = version;
    }

    public int Port { get; private set; }
    public bool Running { get; private set; }
    public string? LastError { get; private set; }

    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public bool Start(int preferredPort)
    {
        Stop();

        var start = Math.Clamp(preferredPort, 1024, 65535);

        for (var port = start; port < start + 30 && port <= 65535; port++)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();

                _listener = listener;
                Port = port;
                Running = true;
                LastError = null;

                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _ = Task.Run(() => AcceptLoopAsync(listener, token));
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        Running = false;
        return false;
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }

        _cts?.Dispose();
        _cts = null;
        _listener = null;
        Running = false;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch { break; }

            _ = Task.Run(() => HandleAsync(client), CancellationToken.None);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;

                using var stream = client.GetStream();
                stream.ReadTimeout = 15_000;
                stream.WriteTimeout = 15_000;

                var request = await ReadRequestAsync(stream).ConfigureAwait(false);
                if (request is null) return;

                var (method, path, headers, body) = request;

                var origin = Header(headers, "Origin") ?? "";
                var host = Header(headers, "Host") ?? "";

                if (!IsAllowed(origin, host, Port))
                {
                    // 拒绝响应不回显请求的 Origin，避免给未授权来源放行 CORS。
                    await JsonAsync(stream, 403, new { ok = false, error = "来源不被允许" }, "").ConfigureAwait(false);
                    return;
                }

                if (method == "OPTIONS")
                {
                    await RespondAsync(stream, 204, "text/plain", Array.Empty<byte>(), origin).ConfigureAwait(false);
                    return;
                }

                switch (path)
                {
                    case "/":
                        await RespondAsync(stream, 200, "text/html; charset=utf-8",
                            Encoding.UTF8.GetBytes(StatusPage()), origin).ConfigureAwait(false);
                        return;

                    case "/ping":
                        await JsonAsync(stream, 200, new
                        {
                            ok = true,
                            app = "DMaster",
                            version = _version,
                            port = Port,
                            sniff = true,
                            takeover = true
                        }, origin).ConfigureAwait(false);
                        return;

                    case "/add":
                        if (method != "POST")
                        {
                            await JsonAsync(stream, 405, new { ok = false, error = "只支持 POST" }, origin).ConfigureAwait(false);
                            return;
                        }
                        await HandleAddAsync(stream, body, origin).ConfigureAwait(false);
                        return;

                    case "/prompt":
                        if (method != "POST")
                        {
                            await JsonAsync(stream, 405, new { ok = false, error = "只支持 POST" }, origin).ConfigureAwait(false);
                            return;
                        }
                        await HandlePromptAsync(stream, body, origin).ConfigureAwait(false);
                        return;

                    case "/prompt-links":
                        if (method != "POST")
                        {
                            await JsonAsync(stream, 405, new { ok = false, error = "只支持 POST" }, origin).ConfigureAwait(false);
                            return;
                        }
                        await HandlePromptLinksAsync(stream, body, origin).ConfigureAwait(false);
                        return;

                    case "/scan":
                        if (method != "POST")
                        {
                            await JsonAsync(stream, 405, new { ok = false, error = "只支持 POST" }, origin).ConfigureAwait(false);
                            return;
                        }
                        await HandleScanAsync(stream, body, origin).ConfigureAwait(false);
                        return;

                    case "/status":
                        await JsonAsync(stream, 200, _onStatus?.Invoke() ?? new { ok = true }, origin).ConfigureAwait(false);
                        return;

                    case "/media":                        if (method != "POST")
                        {
                            await JsonAsync(stream, 405, new { ok = false, error = "只支持 POST" }, origin).ConfigureAwait(false);
                            return;
                        }
                        await HandleMediaAsync(stream, body, origin).ConfigureAwait(false);
                        return;

                    default:
                        await JsonAsync(stream, 404, new { ok = false, error = "未知接口" }, origin).ConfigureAwait(false);
                        return;
                }
            }
            catch
            {
                try { client.Close(); } catch { }
            }
        }
    }

    private async Task HandleAddAsync(NetworkStream stream, byte[] body, string origin)
    {
        var payload = TryParse<AddRequest>(body, out var error);

        if (payload == null)
        {
            await JsonAsync(stream, 400, new { ok = false, error = "JSON 解析失败：" + error }, origin).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(payload.Url))
        {
            await JsonAsync(stream, 400, new { ok = false, error = "缺少 url" }, origin).ConfigureAwait(false);
            return;
        }

        var (ok, message, taskId) = _onAdd(payload);
        await JsonAsync(stream, ok ? 200 : 400, new { ok, message, id = taskId }, origin).ConfigureAwait(false);
    }

    private async Task HandlePromptAsync(NetworkStream stream, byte[] body, string origin)
    {
        var payload = TryParse<PromptRequest>(body, out var error);

        if (payload == null)
        {
            await JsonAsync(stream, 400, new { ok = false, error = "JSON 解析失败：" + error }, origin).ConfigureAwait(false);
            return;
        }

        if (!FileNaming.IsHttpUrl(payload.Url))
        {
            await JsonAsync(stream, 400, new { ok = false, error = "不是有效的 http/https 链接" }, origin).ConfigureAwait(false);
            return;
        }

        if (_onPrompt == null)
        {
            await JsonAsync(stream, 400, new { ok = false, error = "界面还没准备好，请在 DMaster 里再试" }, origin).ConfigureAwait(false);
            return;
        }

        _onPrompt(payload);
        await JsonAsync(stream, 200, new { ok = true, shown = true }, origin).ConfigureAwait(false);
    }

    private async Task HandlePromptLinksAsync(NetworkStream stream, byte[] body, string origin)
    {
        var payload = TryParse<PromptLinksRequest>(body, out var error);

        if (payload == null)
        {
            await JsonAsync(stream, 400, new { ok = false, error = "JSON 解析失败：" + error }, origin).ConfigureAwait(false);
            return;
        }

        var items = payload.Items?.Where(i => FileNaming.IsHttpUrl(i.Url)).ToList() ?? new List<PromptLinkItem>();
        if (items.Count == 0)
        {
            await JsonAsync(stream, 400, new { ok = false, error = "没有可用的链接" }, origin).ConfigureAwait(false);
            return;
        }

        if (_onPromptLinks == null)
        {
            await JsonAsync(stream, 400, new { ok = false, error = "界面还没准备好，请在 DMaster 里再试" }, origin).ConfigureAwait(false);
            return;
        }

        payload.Items = items;
        _onPromptLinks(payload);
        await JsonAsync(stream, 200, new { ok = true, shown = true, count = items.Count }, origin).ConfigureAwait(false);
    }

    private async Task HandleScanAsync(NetworkStream stream, byte[] body, string origin)
    {
        var payload = TryParse<ScanRequest>(body, out var error);

        if (payload == null)
        {
            await JsonAsync(stream, 400, new { ok = false, error = "JSON 解析失败：" + error }, origin).ConfigureAwait(false);
            return;
        }

        if (!FileNaming.IsHttpUrl(payload.Url))
        {
            await JsonAsync(stream, 400, new { ok = false, error = "不是有效的 http/https 链接" }, origin).ConfigureAwait(false);
            return;
        }

        if (_onScan == null)
        {
            await JsonAsync(stream, 400, new { ok = false, error = "界面还没准备好，请在 DMaster 里再试" }, origin).ConfigureAwait(false);
            return;
        }

        _onScan(payload);
        await JsonAsync(stream, 200, new { ok = true, shown = true }, origin).ConfigureAwait(false);
    }

    private async Task HandleMediaAsync(NetworkStream stream, byte[] body, string origin)
    {
        var report = TryParse<MediaReport>(body, out var error);

        if (report == null)
        {
            await JsonAsync(stream, 400, new { ok = false, error = "JSON 解析失败：" + error }, origin).ConfigureAwait(false);
            return;
        }

        var count = _onMedia(report);
        await JsonAsync(stream, 200, new { ok = true, count }, origin).ConfigureAwait(false);
    }

    private static T? TryParse<T>(byte[] body, out string error) where T : class
    {
        error = "";

        if (body.Length == 0) return null;

        try
        {
            return JsonSerializer.Deserialize<T>(body, Json.Options);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static bool IsAllowed(string origin, string host, int port)
    {
        if (origin.Length > 0)
            return IsAllowedExtensionOrigin(origin);

        // 没有 Origin（本机程序直接调用）时，Host 必须是真正的回环地址。
        // 以前这里用 StartsWith："localhost.evil.com"、"127.0.0.1.example.com"
        // 都能过——虽然浏览器发起的跨域请求必带 Origin 会被上面拦下，但这属于
        // 白送的一层纵深防御，不该留。
        return IsLoopbackHost(host, port);
    }

    /// <summary>
    /// 只接受本扩展的固定 Origin。不能用 StartsWith：任意其它扩展的
    /// chrome-extension://&lt;别的ID&gt; 都曾能借此调用本地 API（/add 写任意目录、读嗅探状态等）。
    /// </summary>
    private static bool IsAllowedExtensionOrigin(string origin)
        => string.Equals(origin, AllowedExtensionOrigin, StringComparison.Ordinal);

    /// <summary>严格的回环 Host 判断：只认 127.0.0.1 / localhost / [::1]，端口给了就得对得上。</summary>
    private static bool IsLoopbackHost(string host, int port)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;

        var text = host.Trim();
        string name;
        string? portText = null;

        if (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close < 0) return false;

            name = text[1..close];
            if (close + 1 < text.Length)
            {
                if (text[close + 1] != ':') return false;
                portText = text[(close + 2)..];
            }
        }
        else
        {
            var colon = text.LastIndexOf(':');
            if (colon > 0)
            {
                name = text[..colon];
                portText = text[(colon + 1)..];
            }
            else
            {
                name = text;
            }
        }

        if (portText is not null)
        {
            if (!int.TryParse(portText, out var parsed)) return false;
            if (port > 0 && parsed != port) return false;
        }

        return name.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || name.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || name.Equals("::1", StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- 极简 HTTP ----------------

    private sealed record Request(
        string Method, string Path, Dictionary<string, string> Headers, byte[] Body);

    private static async Task<Request?> ReadRequestAsync(NetworkStream stream)
    {
        var buffer = new List<byte>(1024);
        var one = new byte[1];

        while (buffer.Count < 64 * 1024)
        {
            var read = await stream.ReadAsync(one).ConfigureAwait(false);
            if (read == 0) return null;

            buffer.Add(one[0]);
            var n = buffer.Count;

            if (n >= 4 && buffer[n - 4] == (byte)'\r' && buffer[n - 3] == (byte)'\n'
                && buffer[n - 2] == (byte)'\r' && buffer[n - 1] == (byte)'\n')
                break;
        }

        var head = Encoding.ASCII.GetString(buffer.ToArray());
        var lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < lines.Length; i++)
        {
            var idx = lines[i].IndexOf(':');
            if (idx <= 0) continue;
            headers[lines[i][..idx].Trim()] = lines[i][(idx + 1)..].Trim();
        }

        var bodyLength = 0;
        if (headers.TryGetValue("Content-Length", out var lengthText))
        {
            if (!int.TryParse(lengthText, out bodyLength) || bodyLength < 0) return null;
            if (bodyLength > 512 * 1024) return null;
        }

        var body = new byte[bodyLength];
        var offset = 0;

        while (offset < bodyLength)
        {
            var read = await stream.ReadAsync(body.AsMemory(offset, bodyLength - offset)).ConfigureAwait(false);
            if (read == 0) break;
            offset += read;
        }

        if (offset < bodyLength) return null;

        var path = parts[1];
        var q = path.IndexOf('?');
        if (q >= 0) path = path[..q];
        if (path.Length > 1) path = path.TrimEnd('/');
        if (path.Length == 0) path = "/";

        return new Request(parts[0].ToUpperInvariant(), path, headers, body);
    }

    private static string? Header(Dictionary<string, string> headers, string name)
        => headers.TryGetValue(name, out var value) ? value : null;

    private static async Task JsonAsync(NetworkStream stream, int status, object payload, string origin)
    {
        var json = JsonSerializer.Serialize(payload, Json.Options);
        await RespondAsync(stream, status, "application/json; charset=utf-8",
            Encoding.UTF8.GetBytes(json), origin).ConfigureAwait(false);
    }

    private static async Task RespondAsync(
        NetworkStream stream, int status, string contentType, byte[] body, string origin)
    {
        var head = new StringBuilder();
        head.Append("HTTP/1.1 ").Append(status).Append(' ').Append(Reason(status)).Append("\r\n");
        head.Append("Content-Type: ").Append(contentType).Append("\r\n");
        head.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        head.Append("Cache-Control: no-store\r\n");
        head.Append("Connection: close\r\n");

        if (IsAllowedExtensionOrigin(origin))
        {
            head.Append("Access-Control-Allow-Origin: ").Append(AllowedExtensionOrigin).Append("\r\n");
            head.Append("Vary: Origin\r\n");
            head.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
            head.Append("Access-Control-Allow-Headers: Content-Type\r\n");
            head.Append("Access-Control-Max-Age: 600\r\n");
        }
        head.Append("\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(head.ToString());
        await stream.WriteAsync(headerBytes).ConfigureAwait(false);

        if (body.Length > 0)
            await stream.WriteAsync(body).ConfigureAwait(false);

        await stream.FlushAsync().ConfigureAwait(false);
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        413 => "Payload Too Large",
        _ => "Internal Server Error"
    };

    private string StatusPage()
    {
        return $$"""
        <!doctype html>
        <html lang="zh-CN">
        <head><meta charset="utf-8"><title>DMaster 接管服务</title>
        <style>
          body{font-family:"Segoe UI","Microsoft YaHei",sans-serif;background:#f4f6fa;color:#1f2937;
               display:flex;align-items:center;justify-content:center;height:100vh;margin:0}
          .card{background:#fff;border-radius:14px;padding:32px 40px;box-shadow:0 12px 40px rgba(31,41,55,.10)}
          h1{font-size:20px;margin:0 0 12px}
          .ok{color:#1f9d6b;font-weight:600}
          code{background:#f1f4f9;border-radius:6px;padding:2px 6px}
          p{margin:8px 0;color:#4b5563;font-size:13px}
        </style></head>
        <body><div class="card">
          <h1>DMaster 正在接管下载</h1>
          <p class="ok">● 服务运行中 · 端口 {{Port}}</p>
          <p>接口：<code>POST /add</code> 添加下载，<code>POST /media</code> 上报嗅探结果</p>
          <p>Version {{_version}}</p>
        </div></body></html>
        """;
    }

    public void Dispose() => Stop();
}
