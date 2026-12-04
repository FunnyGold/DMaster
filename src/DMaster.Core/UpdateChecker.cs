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

/// <summary>从静态清单检查更新、下载安装包并校验 SHA-256。清单由发布脚本生成。</summary>
public static class UpdateChecker
{
    private const string UserAgent = "DMaster-Updater";

    public static async Task<UpdateInfo?> CheckAsync(string feedUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(feedUrl)) return null;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);

        var json = await http.GetStringAsync(feedUrl.Trim(), ct);
        using var doc = JsonDocument.Parse(json);

        var root = doc.RootElement;
        var versionText = GetString(root, "version");

        if (versionText == null || !Version.TryParse(versionText, out var version)) return null;

        var url = GetString(root, "url");
        if (string.IsNullOrWhiteSpace(url)) return null;

        return new UpdateInfo
        {
            Version = version,
            Url = url!,
            Sha256 = GetString(root, "sha256") ?? "",
            Size = GetLong(root, "size"),
            Notes = GetString(root, "notes") ?? ""
        };
    }

    /// <summary>下载到 destPath；清单里给了 sha256 就必须一致，否则返回 false。</summary>
    public static async Task<bool> DownloadAsync(UpdateInfo info, string destPath, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);

        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var response = await http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? info.Size;

        await using (var output = File.Create(destPath))
        await using (var input = await response.Content.ReadAsStreamAsync(ct))
        {
            var buffer = new byte[81920];
            long received = 0;
            int read;

            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;

                if (total > 0) progress?.Report(Math.Clamp((double)received / total, 0, 1));
            }
        }

        if (string.IsNullOrWhiteSpace(info.Sha256)) return true;

        using var sha = System.Security.Cryptography.SHA256.Create();
        await using var file = File.OpenRead(destPath);
        var hash = Convert.ToHexString(await sha.ComputeHashAsync(file, ct));

        return string.Equals(hash, info.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long GetLong(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : 0;
}
