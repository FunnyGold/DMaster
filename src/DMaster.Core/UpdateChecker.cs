using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace DMaster.Core;

/// <summary>更新清单（dmaster-update.json）。</summary>
public sealed class UpdateInfo
{
    public Version Version { get; init; } = new(0, 0);

    public string Url { get; init; } = "";

    public string Sha256 { get; init; } = "";

    public long Size { get; init; }

    public string Notes { get; init; } = "";
}

/// <summary>
/// 从静态清单检查更新、下载安装包并校验 SHA-256。清单由发布脚本生成。
/// 安全约定（fail-closed）：
/// 1. 清单地址、清单里的下载地址、每次重定向后的地址都必须是 HTTPS；
/// 2. sha256 必须是 64 位十六进制（0-9a-fA-F），缺失或格式不对直接拒绝；
/// 3. 下载完成后必须通过 SHA-256 校验；清单 size &gt; 0 时实际下载长度也必须与之一致。
/// 任何校验失败只记录诊断日志并返回 null/false，不改变现有调用方与更新窗口的行为。
/// </summary>
public static class UpdateChecker
{
    private const string UserAgent = "DMaster-Updater";
    private const int MaxRedirects = 5;

    public static async Task<UpdateInfo?> CheckAsync(string feedUrl, CancellationToken ct = default)
    {
        if (!TryGetHttpsUri(feedUrl, out var feedUri))
        {
            CoreLog.Note("[update] 拒绝更新清单：清单地址不是有效的 HTTPS URL");
            return null;
        }

        using var handler = CreateHandler();
        using var http = CreateClient(handler, TimeSpan.FromSeconds(20));

        try
        {
            using var response = await GetFollowingHttpsRedirectsAsync(
                http, feedUri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            return ParseManifest(doc.RootElement);
        }
        catch (UpdateRejectedException ex)
        {
            CoreLog.Note("[update] 拒绝更新清单：" + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// 下载到 destPath 并完成长度、哈希校验；任何一项不通过都返回 false 且不留下临时文件。
    /// 先写同目录临时文件，全部通过后才替换目标文件。
    /// </summary>
    public static async Task<bool> DownloadAsync(UpdateInfo info, string destPath, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (info is null)
        {
            CoreLog.Note("[update] 拒绝更新包：更新信息为空");
            return false;
        }

        if (!TryGetHttpsUri(info.Url, out var downloadUri))
        {
            CoreLog.Note("[update] 拒绝更新包：下载地址不是有效的 HTTPS URL");
            return false;
        }

        if (!IsValidSha256(info.Sha256))
        {
            CoreLog.Note("[update] 拒绝更新包：清单 sha256 缺失或不是 64 位十六进制");
            return false;
        }

        if (info.Size < 0)
        {
            CoreLog.Note("[update] 拒绝更新包：清单 size 为负数");
            return false;
        }

        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = destPath + "." + Guid.NewGuid().ToString("N") + ".part";

        try
        {
            using var handler = CreateHandler();
            using var http = CreateClient(handler, TimeSpan.FromMinutes(15));

            long received = 0;
            long? contentLength = null;

            using (var response = await GetFollowingHttpsRedirectsAsync(
                       http, downloadUri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();

                contentLength = response.Content.Headers.ContentLength;

                if (info.Size > 0 && contentLength.HasValue && contentLength.Value != info.Size)
                {
                    CoreLog.Note($"[update] 拒绝更新包：Content-Length {contentLength.Value} 与清单 size {info.Size} 不一致");
                    return false;
                }

                var total = info.Size > 0 ? info.Size : contentLength ?? 0;

                await using var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

                var buffer = new byte[81920];

                while (true)
                {
                    int read;
                    try
                    {
                        read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when ((ex is IOException or HttpRequestException)
                                               && (contentLength.HasValue || info.Size > 0))
                    {
                        // 响应体提前断开/被截断时底层流会直接抛 IO 异常：按长度校验失败处理，返回 false。
                        CoreLog.Note("[update] 拒绝更新包：下载中断，实际长度与清单/响应声明长度不一致（" + ex.Message + "）");
                        return false;
                    }

                    if (read <= 0) break;

                    received += read;

                    if ((info.Size > 0 && received > info.Size)
                        || (contentLength.HasValue && received > contentLength.Value))
                    {
                        CoreLog.Note("[update] 拒绝更新包：实际下载长度超过清单/响应声明长度");
                        return false;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

                    if (total > 0) progress?.Report(Math.Clamp((double)received / total, 0, 1));
                }

                await output.FlushAsync(ct).ConfigureAwait(false);
            }

            if (info.Size > 0 && received != info.Size)
            {
                CoreLog.Note($"[update] 拒绝更新包：实际下载 {received} 字节，与清单 size {info.Size} 不一致");
                return false;
            }

            if (contentLength.HasValue && received != contentLength.Value)
            {
                CoreLog.Note($"[update] 拒绝更新包：实际下载 {received} 字节，与 Content-Length {contentLength.Value} 不一致");
                return false;
            }

            string actualHash;
            using (var sha = SHA256.Create())
            await using (var file = File.OpenRead(tempPath))
            {
                actualHash = Convert.ToHexString(await sha.ComputeHashAsync(file, ct).ConfigureAwait(false));
            }

            if (!string.Equals(actualHash, info.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                CoreLog.Note("[update] 拒绝更新包：SHA-256 与清单不一致");
                return false;
            }

            File.Move(tempPath, destPath, overwrite: true);
            return true;
        }
        catch (UpdateRejectedException ex)
        {
            CoreLog.Note("[update] 拒绝更新包：" + ex.Message);
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // 清理临时文件失败不影响返回结果
            }
        }
    }

    private static UpdateInfo ParseManifest(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new UpdateRejectedException("清单不是 JSON 对象");

        var versionText = GetString(root, "version");
        if (versionText == null || !Version.TryParse(versionText, out var version))
            throw new UpdateRejectedException("清单 version 缺失或格式不对");

        var urlText = GetString(root, "url");
        if (!TryGetHttpsUri(urlText, out var downloadUri))
            throw new UpdateRejectedException("清单下载地址不是有效的 HTTPS URL");

        var sha256 = GetString(root, "sha256");
        if (!IsValidSha256(sha256))
            throw new UpdateRejectedException("清单 sha256 缺失或不是 64 位十六进制");

        var size = GetLong(root, "size");
        if (size < 0)
            throw new UpdateRejectedException("清单 size 为负数");

        return new UpdateInfo
        {
            Version = version,
            Url = downloadUri.AbsoluteUri,
            Sha256 = sha256!,
            Size = size,
            Notes = GetString(root, "notes") ?? ""
        };
    }

    private static HttpClientHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None
    };

    private static HttpClient CreateClient(HttpClientHandler handler, TimeSpan timeout)
    {
        var http = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return http;
    }

    /// <summary>
    /// 手动跟随重定向：每一跳都先验证为 HTTPS 才发起下一次请求（不会先走一遍 http 再检查），
    /// 并核对响应对应的最终请求地址仍为 HTTPS。
    /// </summary>
    private static async Task<HttpResponseMessage> GetFollowingHttpsRedirectsAsync(
        HttpClient http, Uri initialUri, HttpCompletionOption completionOption, CancellationToken ct)
    {
        var current = initialUri;
        if (!IsHttps(current)) throw new UpdateRejectedException("初始地址不是 HTTPS");

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            var response = await http.SendAsync(request, completionOption, ct).ConfigureAwait(false);

            var status = (int)response.StatusCode;
            var isRedirect = status is 301 or 302 or 303 or 307 or 308;

            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is null || !IsHttps(finalUri))
            {
                response.Dispose();
                throw new UpdateRejectedException("请求的最终地址不是 HTTPS");
            }

            if (!isRedirect) return response;

            var location = response.Headers.Location;
            if (location is null)
            {
                response.Dispose();
                throw new UpdateRejectedException("重定向缺少 Location");
            }

            Uri next;
            try
            {
                next = location.IsAbsoluteUri ? location : new Uri(current, location);
            }
            catch (UriFormatException)
            {
                response.Dispose();
                throw new UpdateRejectedException("重定向地址无效");
            }

            response.Dispose();

            if (!IsHttps(next)) throw new UpdateRejectedException("重定向目标不是 HTTPS");
            if (hop == MaxRedirects) throw new UpdateRejectedException("重定向次数过多");

            current = next;
        }

        throw new UpdateRejectedException("重定向次数过多");
    }

    private static bool TryGetHttpsUri(string? text, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var parsed)) return false;
        if (!IsHttps(parsed)) return false;

        uri = parsed;
        return true;
    }

    private static bool IsHttps(Uri uri)
        => uri.IsAbsoluteUri
           && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
           && !string.IsNullOrEmpty(uri.Host);

    /// <summary>严格的 SHA-256 十六进制格式：长度必须为 64，且只能出现 0-9 / a-f / A-F。</summary>
    private static bool IsValidSha256(string? value)
    {
        if (value is null || value.Length != 64) return false;

        foreach (var c in value)
        {
            if (c is >= '0' and <= '9') continue;
            if (c is >= 'a' and <= 'f') continue;
            if (c is >= 'A' and <= 'F') continue;
            return false;
        }

        return true;
    }

    private static string? GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long GetLong(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : 0;

    private sealed class UpdateRejectedException : Exception
    {
        public UpdateRejectedException(string message) : base(message) { }
    }
}
