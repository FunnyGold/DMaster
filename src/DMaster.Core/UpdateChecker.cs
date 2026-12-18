using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace DMaster.Core;

/// <summary>更新清单（dmaster-update.json）。</summary>
public sealed class UpdateInfo
{
    public Version Version { get; init; } = new(0, 0);

    /// <summary>已安装版使用的安装包地址（setup exe）。</summary>
    public string Url { get; init; } = "";

    public string Sha256 { get; init; } = "";

    public long Size { get; init; }

    public string Notes { get; init; } = "";

    /// <summary>便携版使用的便携包（zip）地址；清单中可选，但三个便携字段必须同时存在。</summary>
    public string PortableUrl { get; init; } = "";

    public string PortableSha256 { get; init; } = "";

    public long PortableSize { get; init; }

    /// <summary>清单是否带了完整的便携包信息（便携版更新前必须检查）。</summary>
    public bool HasPortablePackage
        => !string.IsNullOrWhiteSpace(PortableUrl) && !string.IsNullOrWhiteSpace(PortableSha256);
}

/// <summary>下载/校验失败的结构化原因。只有 <see cref="HashMismatch"/> 才代表 SHA-256 不一致。</summary>
public enum DownloadFailureReason
{
    None,
    /// <summary>更新信息为空、哈希格式错误、size 为负等清单问题。</summary>
    InvalidRequest,
    /// <summary>下载地址本身不是有效的 HTTPS 地址。</summary>
    UrlRejected,
    /// <summary>重定向目标/最终地址不安全、重定向缺少 Location 或次数过多。</summary>
    RedirectRejected,
    /// <summary>服务器返回非成功状态码或网络请求失败。</summary>
    HttpError,
    Timeout,
    /// <summary>Content-Length、实际下载长度与清单 size 不一致（下载不完整或超长）。</summary>
    LengthMismatch,
    /// <summary>响应体传输中途断开。</summary>
    Interrupted,
    /// <summary>文件已完整下载，但实际 SHA-256 与清单不一致。</summary>
    HashMismatch,
    Cancelled,
    IoError,
    Unknown
}

/// <summary>一次下载/校验的完整结果，供界面区分下载失败与校验失败并记录诊断。</summary>
public sealed class DownloadResult
{
    public bool Success { get; init; }
    public DownloadFailureReason Reason { get; init; }
    /// <summary>可直接展示给用户的中文短消息。</summary>
    public string Message { get; init; } = "";
    /// <summary>用于 diag.log 的详细诊断信息。</summary>
    public string? Detail { get; init; }
    public long ExpectedSize { get; init; }
    public long ActualSize { get; init; }
    public long? ContentLength { get; init; }
    /// <summary>是否真正执行过 SHA-256 比较；下载失败/取消时为 false。</summary>
    public bool HashCompared { get; init; }
    public string? ExpectedSha256 { get; init; }
    public string? ActualSha256 { get; init; }
}

/// <summary>
/// 从静态清单检查更新、下载安装包并校验 SHA-256。清单由发布脚本生成。
/// 安全约定（fail-closed）：
/// 1. 清单地址、清单里的下载地址、每次重定向后的地址都必须是 HTTPS；
/// 2. sha256 必须是 64 位十六进制（0-9a-fA-F），缺失或格式不对直接拒绝；
/// 3. 下载完成后必须通过 SHA-256 校验；清单 size &gt; 0 时实际下载长度也必须与之一致；
/// 4. 便携字段 portableUrl / portableSha256 / portableSize 可选，但只要出现任意一个就必须全部合法。
/// 任何校验失败只记录诊断日志并返回结构化结果，不改变现有调用方与更新窗口的行为。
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
    /// 旧接口兼容：下载安装包并完成长度、哈希校验，返回是否成功。
    /// 新代码应使用 <see cref="DownloadWithResultAsync"/> 获取失败原因。
    /// </summary>
    public static async Task<bool> DownloadAsync(UpdateInfo info, string destPath, IProgress<double>? progress = null, CancellationToken ct = default)
        => (await DownloadWithResultAsync(info, destPath, progress, ct).ConfigureAwait(false)).Success;

    /// <summary>下载已安装版安装包（使用 url/sha256/size）并返回结构化结果。</summary>
    public static Task<DownloadResult> DownloadWithResultAsync(UpdateInfo info, string destPath, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (info is null)
        {
            const string detail = "更新信息为空";
            CoreLog.Note("[update] 拒绝更新包：" + detail);
            return Task.FromResult(Fail(DownloadFailureReason.InvalidRequest,
                "更新信息为空，无法下载更新包。", detail, 0, 0, null, false, null, null));
        }

        return DownloadCoreAsync(info.Url, info.Sha256, info.Size, "安装包", destPath, progress, ct);
    }

    /// <summary>下载便携版 zip（使用 portableUrl/portableSha256/portableSize）并返回结构化结果。</summary>
    public static Task<DownloadResult> DownloadPortableWithResultAsync(UpdateInfo info, string destPath, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (info is null)
        {
            const string detail = "更新信息为空";
            CoreLog.Note("[update] 拒绝便携包：" + detail);
            return Task.FromResult(Fail(DownloadFailureReason.InvalidRequest,
                "更新信息为空，无法下载便携更新包。", detail, 0, 0, null, false, null, null));
        }

        if (!TryGetHttpsUri(info.PortableUrl, out _)
            || !IsValidSha256(info.PortableSha256)
            || info.PortableSize < 0)
        {
            const string detail = "清单缺少有效的便携包信息（portableUrl / portableSha256 / portableSize）";
            CoreLog.Note("[update] 拒绝便携包：" + detail);
            return Task.FromResult(Fail(DownloadFailureReason.InvalidRequest,
                "当前是便携版，但更新清单缺少有效的便携包信息，已中止更新。", detail,
                info.PortableSize, 0, null, false, info.PortableSha256, null));
        }

        return DownloadCoreAsync(info.PortableUrl, info.PortableSha256, info.PortableSize, "便携包", destPath, progress, ct);
    }

    /// <summary>
    /// 下载到 destPath 并完成长度、哈希校验；失败不留下临时文件（先写 .part，全部通过后才替换目标文件）。
    /// 返回值明确区分 URL 拒绝、重定向拒绝、HTTP 错误、超时、中断、长度不符、哈希不符与取消。
    /// </summary>
    private static async Task<DownloadResult> DownloadCoreAsync(
        string? urlText, string? expectedSha256, long expectedSize, string label,
        string destPath, IProgress<double>? progress, CancellationToken ct)
    {
        if (!TryGetHttpsUri(urlText, out var downloadUri))
        {
            const string detail = "下载地址不是有效的 HTTPS URL";
            CoreLog.Note($"[update] 拒绝{label}：{detail}");
            return Fail(DownloadFailureReason.UrlRejected,
                "下载地址被拒绝：只允许有效的 HTTPS 地址，已停止下载。", detail,
                expectedSize, 0, null, false, expectedSha256, null);
        }

        if (!IsValidSha256(expectedSha256))
        {
            const string detail = "清单 sha256 缺失或不是 64 位十六进制";
            CoreLog.Note($"[update] 拒绝{label}：{detail}");
            return Fail(DownloadFailureReason.InvalidRequest,
                "更新清单中的 SHA-256 缺失或格式不正确，已停止下载。", detail,
                expectedSize, 0, null, false, expectedSha256, null);
        }

        if (expectedSize < 0)
        {
            const string detail = "清单 size 为负数";
            CoreLog.Note($"[update] 拒绝{label}：{detail}");
            return Fail(DownloadFailureReason.InvalidRequest,
                "更新清单中的文件大小无效，已停止下载。", detail,
                expectedSize, 0, null, false, expectedSha256, null);
        }

        if (string.IsNullOrWhiteSpace(destPath))
        {
            const string detail = "下载目标路径为空";
            CoreLog.Note($"[update] 拒绝{label}：{detail}");
            return Fail(DownloadFailureReason.IoError, "下载目标路径无效，已停止下载。", detail,
                expectedSize, 0, null, false, expectedSha256, null);
        }

        if (ct.IsCancellationRequested)
        {
            var detail = $"下载{label}开始前已取消";
            CoreLog.Note("[update] " + detail);
            return Fail(DownloadFailureReason.Cancelled, "已取消下载。", detail,
                expectedSize, 0, null, false, expectedSha256, null);
        }

        var dir = Path.GetDirectoryName(destPath);
        try
        {
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            var detail = $"创建下载目录失败：{ex.Message}";
            CoreLog.Note($"[update] 下载{label}失败：{detail}");
            return Fail(DownloadFailureReason.IoError, "无法创建下载目录：" + ex.Message, detail,
                expectedSize, 0, null, false, expectedSha256, null);
        }

        var tempPath = destPath + "." + Guid.NewGuid().ToString("N") + ".part";
        long received = 0;
        long? contentLength = null;

        try
        {
            using var handler = CreateHandler();
            using var http = CreateClient(handler, TimeSpan.FromMinutes(15));

            using (var response = await GetFollowingHttpsRedirectsAsync(
                       http, downloadUri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                {
                    var status = (int)response.StatusCode;
                    var detail = $"HTTP {status} {response.ReasonPhrase}".Trim();
                    CoreLog.Note($"[update] 下载{label}失败：{detail}");
                    return Fail(DownloadFailureReason.HttpError,
                        $"下载服务器返回错误（HTTP {status}），请稍后重试。", detail,
                        expectedSize, 0, null, false, expectedSha256, null);
                }

                contentLength = response.Content.Headers.ContentLength;

                if (expectedSize > 0 && contentLength.HasValue && contentLength.Value != expectedSize)
                {
                    var detail = $"Content-Length {contentLength.Value} 与清单 size {expectedSize} 不一致";
                    CoreLog.Note($"[update] 下载{label}失败：{detail}");
                    return Fail(DownloadFailureReason.LengthMismatch,
                        $"下载文件大小与清单不一致（期望 {expectedSize} 字节，服务器声明 {contentLength.Value} 字节），已停止下载，请重试。",
                        detail, expectedSize, 0, contentLength, false, expectedSha256, null);
                }

                var total = expectedSize > 0 ? expectedSize : contentLength ?? 0;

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
                    catch (Exception ex) when (ex is IOException or HttpRequestException)
                    {
                        var detail = $"下载中断：已接收 {received} 字节，连接异常（{ex.Message}）";
                        CoreLog.Note($"[update] 下载{label}失败：{detail}");
                        return Fail(DownloadFailureReason.Interrupted,
                            "下载中途中断，未获取完整文件，请检查网络后重试。", detail,
                            expectedSize, received, contentLength, false, expectedSha256, null);
                    }

                    if (read <= 0) break;

                    received += read;

                    if ((expectedSize > 0 && received > expectedSize)
                        || (contentLength.HasValue && received > contentLength.Value))
                    {
                        var detail = $"实际下载 {received} 字节，超过声明长度（清单 size {expectedSize}，Content-Length {contentLength?.ToString() ?? "未知"}）";
                        CoreLog.Note($"[update] 下载{label}失败：{detail}");
                        return Fail(DownloadFailureReason.LengthMismatch,
                            "下载文件大小超过清单声明，已中止并删除临时文件。", detail,
                            expectedSize, received, contentLength, false, expectedSha256, null);
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

                    if (total > 0) progress?.Report(Math.Clamp((double)received / total, 0, 1));
                }

                await output.FlushAsync(ct).ConfigureAwait(false);
            }

            if (expectedSize > 0 && received != expectedSize)
            {
                var detail = $"实际下载 {received} 字节，与清单 size {expectedSize} 不一致";
                CoreLog.Note($"[update] 下载{label}失败：{detail}");
                return Fail(DownloadFailureReason.LengthMismatch,
                    $"下载不完整：期望 {expectedSize} 字节，实际收到 {received} 字节，请重试。", detail,
                    expectedSize, received, contentLength, false, expectedSha256, null);
            }

            if (contentLength.HasValue && received != contentLength.Value)
            {
                var detail = $"实际下载 {received} 字节，与 Content-Length {contentLength.Value} 不一致";
                CoreLog.Note($"[update] 下载{label}失败：{detail}");
                return Fail(DownloadFailureReason.LengthMismatch,
                    $"下载不完整：服务器声明 {contentLength.Value} 字节，实际收到 {received} 字节，请重试。", detail,
                    expectedSize, received, contentLength, false, expectedSha256, null);
            }

            string actualHash;
            using (var sha = SHA256.Create())
            await using (var file = File.OpenRead(tempPath))
            {
                actualHash = Convert.ToHexString(await sha.ComputeHashAsync(file, ct).ConfigureAwait(false));
            }

            if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                var detail = $"SHA-256 与清单不一致（期望 {expectedSha256!.ToLowerInvariant()}，实际 {actualHash.ToLowerInvariant()}，大小 {received} 字节）";
                CoreLog.Note($"[update] 校验{label}失败：{detail}");
                return Fail(DownloadFailureReason.HashMismatch,
                    "下载文件的 SHA-256 校验未通过，文件可能损坏或被篡改，已删除临时文件，请重试。", detail,
                    expectedSize, received, contentLength, true, expectedSha256, actualHash);
            }

            File.Move(tempPath, destPath, overwrite: true);

            var okDetail = $"下载并校验{label}成功：{destPath}（{received} 字节，SHA-256 {actualHash.ToLowerInvariant()}）";
            CoreLog.Note("[update] " + okDetail);
            return new DownloadResult
            {
                Success = true,
                Reason = DownloadFailureReason.None,
                Message = "下载并校验完成。",
                Detail = okDetail,
                ExpectedSize = expectedSize,
                ActualSize = received,
                ContentLength = contentLength,
                HashCompared = true,
                ExpectedSha256 = expectedSha256,
                ActualSha256 = actualHash
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var detail = $"下载{label}已取消：已接收 {received} 字节，临时文件由 finally 清理";
            CoreLog.Note("[update] " + detail);
            return Fail(DownloadFailureReason.Cancelled, "已取消下载。", detail,
                expectedSize, received, contentLength, false, expectedSha256, null);
        }
        catch (OperationCanceledException ex)
        {
            var detail = $"下载{label}超时：{ex.Message}";
            CoreLog.Note("[update] " + detail);
            return Fail(DownloadFailureReason.Timeout, "下载超时，请检查网络后重试。", detail,
                expectedSize, received, contentLength, false, expectedSha256, null);
        }
        catch (UpdateRejectedException ex)
        {
            CoreLog.Note($"[update] 拒绝{label}：{ex.Message}");
            var reason = ex.FailureReason == DownloadFailureReason.None
                ? DownloadFailureReason.RedirectRejected
                : ex.FailureReason;
            var message = reason == DownloadFailureReason.UrlRejected
                ? "下载地址被拒绝：只允许有效的 HTTPS 地址，已停止下载。"
                : "下载地址被重定向到不安全的地址或重定向无效，已停止下载。";
            return Fail(reason, message, ex.Message,
                expectedSize, received, contentLength, false, expectedSha256, null);
        }
        catch (HttpRequestException ex)
        {
            var detail = $"下载{label}失败（网络错误）：{ex.Message}";
            CoreLog.Note("[update] " + detail);
            return Fail(DownloadFailureReason.HttpError, "网络请求失败：" + ex.Message, detail,
                expectedSize, received, contentLength, false, expectedSha256, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var detail = $"读写下载{label}失败：{ex.Message}";
            CoreLog.Note("[update] " + detail);
            return Fail(DownloadFailureReason.IoError, "保存下载文件失败：" + ex.Message, detail,
                expectedSize, received, contentLength, false, expectedSha256, null);
        }
        catch (Exception ex)
        {
            var detail = $"下载{label}出现异常：{ex}";
            CoreLog.Note("[update] " + detail);
            return Fail(DownloadFailureReason.Unknown, "下载失败：" + ex.Message, detail,
                expectedSize, received, contentLength, false, expectedSha256, null);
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

    private static DownloadResult Fail(
        DownloadFailureReason reason, string message, string? detail,
        long expectedSize, long actualSize, long? contentLength, bool hashCompared,
        string? expectedSha256, string? actualSha256)
        => new()
        {
            Success = false,
            Reason = reason,
            Message = message,
            Detail = detail,
            ExpectedSize = expectedSize,
            ActualSize = actualSize,
            ContentLength = contentLength,
            HashCompared = hashCompared,
            ExpectedSha256 = expectedSha256,
            ActualSha256 = actualSha256
        };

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

        var portable = ParsePortableManifest(root);

        return new UpdateInfo
        {
            Version = version,
            Url = downloadUri.AbsoluteUri,
            Sha256 = sha256!,
            Size = size,
            Notes = GetString(root, "notes") ?? "",
            PortableUrl = portable.Url,
            PortableSha256 = portable.Sha256,
            PortableSize = portable.Size
        };
    }

    /// <summary>
    /// 便携字段是可选扩展：三个字段全缺时返回空；只要出现任意一个，就要求三个字段齐全且合法。
    /// </summary>
    private static (string Url, string Sha256, long Size) ParsePortableManifest(JsonElement root)
    {
        var hasUrl = root.TryGetProperty("portableUrl", out var urlElement);
        var hasSha = root.TryGetProperty("portableSha256", out var shaElement);
        var hasSize = root.TryGetProperty("portableSize", out var sizeElement);

        if (!hasUrl && !hasSha && !hasSize)
            return ("", "", 0);

        var urlText = hasUrl && urlElement.ValueKind == JsonValueKind.String ? urlElement.GetString() : null;
        if (!TryGetHttpsUri(urlText, out var portableUri))
            throw new UpdateRejectedException("清单 portableUrl 缺失或不是有效的 HTTPS URL");

        var sha256 = hasSha && shaElement.ValueKind == JsonValueKind.String ? shaElement.GetString() : null;
        if (!IsValidSha256(sha256))
            throw new UpdateRejectedException("清单 portableSha256 缺失或不是 64 位十六进制");

        if (!hasSize || sizeElement.ValueKind != JsonValueKind.Number
            || !sizeElement.TryGetInt64(out var size) || size < 0)
            throw new UpdateRejectedException("清单 portableSize 缺失或不是非负整数");

        return (portableUri.AbsoluteUri, sha256!, size);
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
        if (!IsHttps(current))
            throw new UpdateRejectedException("初始地址不是 HTTPS", DownloadFailureReason.UrlRejected);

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
                throw new UpdateRejectedException("请求的最终地址不是 HTTPS", DownloadFailureReason.RedirectRejected);
            }

            if (!isRedirect) return response;

            var location = response.Headers.Location;
            if (location is null)
            {
                response.Dispose();
                throw new UpdateRejectedException("重定向缺少 Location", DownloadFailureReason.RedirectRejected);
            }

            Uri next;
            try
            {
                next = location.IsAbsoluteUri ? location : new Uri(current, location);
            }
            catch (UriFormatException)
            {
                response.Dispose();
                throw new UpdateRejectedException("重定向地址无效", DownloadFailureReason.RedirectRejected);
            }

            response.Dispose();

            if (!IsHttps(next))
                throw new UpdateRejectedException("重定向目标不是 HTTPS", DownloadFailureReason.RedirectRejected);
            if (hop == MaxRedirects)
                throw new UpdateRejectedException("重定向次数过多", DownloadFailureReason.RedirectRejected);

            current = next;
        }

        throw new UpdateRejectedException("重定向次数过多", DownloadFailureReason.RedirectRejected);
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
        public DownloadFailureReason FailureReason { get; }

        public UpdateRejectedException(string message, DownloadFailureReason reason = DownloadFailureReason.None)
            : base(message)
        {
            FailureReason = reason;
        }
    }
}
