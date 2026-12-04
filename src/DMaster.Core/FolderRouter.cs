using System.Text;

namespace DMaster.Core;

/// <summary>
/// 按站点 / 类型自动分子目录。只在"用户没有另外指定目录"时生效——
/// 也就是说 TargetFolder 还是默认目录的时候才动手，手动选过目录的一律尊重用户。
/// </summary>
public static class FolderRouter
{
    public static string Resolve(AppSettings settings, DownloadTask task, string? fallbackCategory = null)
    {
        var current = string.IsNullOrWhiteSpace(task.TargetFolder) ? settings.DefaultFolder : task.TargetFolder;

        if (settings.FolderSort == FolderSortMode.Off) return current;
        if (!IsDefault(settings, current)) return current;

        var parts = new List<string>();

        if (settings.FolderSort is FolderSortMode.BySite or FolderSortMode.BySiteAndType)
        {
            var host = HostOf(task.Url);
            if (!string.IsNullOrEmpty(host)) parts.Add(host);
        }

        if (settings.FolderSort is FolderSortMode.ByType or FolderSortMode.BySiteAndType)
            parts.Add(CategoryOf(task, fallbackCategory));

        if (parts.Count == 0) return current;

        try
        {
            var dir = Path.Combine(new[] { settings.DefaultFolder }.Concat(parts).ToArray());
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch
        {
            // 建不出来就算了，落在默认目录里也比丢任务强
            return settings.DefaultFolder;
        }
    }

    private static bool IsDefault(AppSettings settings, string folder)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(settings.DefaultFolder).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>取域名当目录名：去 www.、只保留 host。</summary>
    public static string? HostOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https")) return null;

        var host = uri.Host.Trim().ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];

        var sb = new StringBuilder(host.Length);
        foreach (var c in host)
            sb.Append(char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_');

        return sb.Length == 0 ? null : sb.ToString();
    }

    /// <summary>按扩展名归类。</summary>
    public static string CategoryOf(DownloadTask task, string? fallback)
    {
        var name = string.IsNullOrWhiteSpace(task.FileName) ? FileNaming.FromUrl(task.Url) : task.FileName;
        var ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();

        if (ext.Length == 0) return fallback ?? "其他";

        return ext switch
        {
            "mp4" or "mkv" or "avi" or "mov" or "wmv" or "flv" or "webm" or "ts" or "m4v" or "mpg" or "mpeg" or "rmvb" => "视频",
            "mp3" or "flac" or "wav" or "aac" or "m4a" or "ogg" or "wma" or "ape" => "音频",
            "jpg" or "jpeg" or "png" or "gif" or "webp" or "bmp" or "svg" or "heic" => "图片",
            "pdf" or "doc" or "docx" or "xls" or "xlsx" or "ppt" or "pptx" or "txt" or "epub" or "mobi" or "azw3" => "文档",
            "zip" or "rar" or "7z" or "tar" or "gz" or "bz2" or "xz" or "iso" => "压缩包",
            "exe" or "msi" or "apk" or "dmg" or "pkg" => "程序",
            _ => "其他"
        };
    }
}
