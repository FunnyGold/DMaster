namespace DMaster.Core;

public static class FileNaming
{
    /// <summary>
    /// 临时文件（.part / .part.json）放在哪个目录。空字符串表示「跟成品放一起」，也就是老行为。
    /// 由设置里的「临时文件目录」决定，AppServices 在加载和保存设置时同步过来。
    /// 只在切换的那一瞬间可能被两个线程同时读，写的是引用，读到的要么旧要么新，不会读到半截。
    /// </summary>
    public static string TempRoot { get; set; } = "";

    private static bool UseTempRoot => !string.IsNullOrWhiteSpace(TempRoot);

    public static string PartPath(string finalPath)
        => UseTempRoot
            ? Path.Combine(TempRoot, TempName(finalPath, ".part"))
            : finalPath + ".part";

    public static string MetaPath(string finalPath)
        => UseTempRoot
            ? Path.Combine(TempRoot, TempName(finalPath, ".part.json"))
            : finalPath + ".part.json";

    /// <summary>
    /// 取临时文件路径，并把临时目录建出来。只有真正要往里写的几处才用这个，
    /// 删除、判断存在这些只读场景用 PartPath 就行，别顺手建一堆空目录。
    /// </summary>
    public static string PreparePart(string finalPath)
    {
        var part = PartPath(finalPath);

        try
        {
            var dir = Path.GetDirectoryName(part);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }
        catch
        {
            // 建不出来就让后面开文件时报错，那里有更准确的错误信息
        }

        return part;
    }

    /// <summary>
    /// 临时文件名 = 目标路径的短哈希 + 原文件名。
    ///
    /// 为什么要哈希：临时目录是所有任务共用的一个平面目录，
    /// D:\a\电影.mp4 和 E:\b\电影.mp4 都叫「电影.mp4」，只按文件名存会互相覆盖。
    /// 哈希取自完整目标路径，同一个目标每次算出来都一样，所以断点续传不受影响。
    /// </summary>
    private static string TempName(string finalPath, string suffix)
    {
        var full = finalPath;
        try { full = Path.GetFullPath(finalPath); } catch { }

        return Stamp(full) + "_" + Path.GetFileName(finalPath) + suffix;
    }

    /// <summary>FNV-1a 64 位取低 32 位，8 位十六进制。只求稳定，不求防碰撞。</summary>
    private static string Stamp(string text)
    {
        unchecked
        {
            var hash = 14695981039346656037UL;

            foreach (var ch in text.ToLowerInvariant())
            {
                hash ^= ch;
                hash *= 1099511628211UL;
            }

            return (hash & 0xFFFFFFFFUL).ToString("x8");
        }
    }

    /// <summary>
    /// 把临时文件搬到成品位置。同一个盘上就是改名，瞬间完成；
    /// 临时目录设在别的盘时 File.Move 可能直接抛 IOException（不跨卷），
    /// 这里退化成复制 + 删除，成功后才删源文件。
    /// </summary>
    public static void MoveInto(string from, string to, bool overwrite)
    {
        try
        {
            File.Move(from, to, overwrite);
            return;
        }
        catch (IOException)
        {
            // 跨卷，或者目标已被占用——往下自己搬
        }

        if (overwrite) { try { File.Delete(to); } catch { } }

        File.Copy(from, to, overwrite: false);
        try { File.Delete(from); } catch { }
    }

    /// <summary>
    /// 这个名字是不是 Windows 设备名。
    /// 光靠一张列表容易漏，尤其是上标数字：COM¹/COM²/COM³ 和 LPT¹/LPT²/LPT³
    /// 在 Win32 里同样映射到 COM1-3 / LPT1-3，但用字符看起来完全不像。
    /// 所以按模式判断，而不是逐个列举。
    /// </summary>
    private static bool IsReservedName(string stem)
    {
        if (string.IsNullOrEmpty(stem)) return false;

        switch (stem.ToUpperInvariant())
        {
            case "CON":
            case "PRN":
            case "AUX":
            case "NUL":
            case "CONIN$":
            case "CONOUT$":
            case "CLOCK$":
                return true;
        }

        // COM1-9 / LPT1-9，含上标写法
        if (stem.Length == 4)
        {
            var head = stem[..3].ToUpperInvariant();
            if (head is "COM" or "LPT")
            {
                var tail = stem[3];
                return tail is >= '1' and <= '9' or '¹' or '²' or '³';
            }
        }

        return false;
    }

    public static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);

        var result = sb.ToString().Trim().TrimEnd('.', ' ');
        if (result.Length == 0) result = "download";

        // 限制长度，保留扩展名
        if (result.Length > 150)
        {
            var ext = Path.GetExtension(result);
            if (ext.Length > 20) ext = "";
            var stem = Path.GetFileNameWithoutExtension(result);
            result = stem[..Math.Min(stem.Length, 150 - ext.Length)] + ext;
        }

        // 放在长度裁剪之后：加前缀会让名字变长，得确认裁完再判断
        if (IsReservedName(Path.GetFileNameWithoutExtension(result)))
            result = "_" + result;

        return result;
    }

    /// <summary>从 URL 推断文件名（去掉查询串与锚点）。</summary>
    public static string FromUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            var last = uri.Segments.LastOrDefault();
            if (string.IsNullOrEmpty(last)) return "";
            var name = Uri.UnescapeDataString(last.Trim('/'));
            return name;
        }
        catch
        {
            return "";
        }
    }

    private static readonly string[] GenericStems =
    {
        "manifest", "index", "playlist", "master", "media", "stream",
        "video", "audio", "dash", "hls", "mpd", "m3u8"
    };

    /// <summary>
    /// 流媒体（m3u8/mpd）的文件名。这类地址的 stem 常常是 manifest、index、playlist 之类的通用词，
    /// 直接用会得到一堆 manifest.mp4，所以遇到通用词就往上一级目录找。
    /// </summary>
    public static string StreamStem(string url)
    {
        try
        {
            var uri = new Uri(url);
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

            for (var i = parts.Length - 1; i >= 0; i--)
            {
                var stem = Path.GetFileNameWithoutExtension(parts[i]);
                if (string.IsNullOrWhiteSpace(stem)) continue;
                if (GenericStems.Contains(stem, StringComparer.OrdinalIgnoreCase)) continue;

                return Sanitize(stem);
            }

            return "video";
        }
        catch
        {
            return "video";
        }
    }

    /// <summary>
    /// 确认文件真的落到磁盘上了，大小对不对。
    ///
    /// Move 到 Windows 设备名（CON、NUL、AUX…）时，File.Move 会"成功"返回，
    /// 数据却被丢进 NUL，文件根本不存在——而 File.Exists 对这种名字还返回 true。
    /// 只有比对大小才揭得穿。这是名字净化之外的最后一道防线：
    /// 万一以后有新的保留名漏网，至少别让任务假装下载成功。
    /// </summary>
    public static void VerifyLanded(string path, long expected)
    {
        long actual = -1;
        var exists = false;
        try
        {
            var info = new FileInfo(path);
            exists = info.Exists;
            if (exists) actual = info.Length;
        }
        catch
        {
            // 读不动就当没落盘
        }

        if (exists && actual == expected) return;

        var actualText = actual >= 0 ? DownloadTask.FormatBytes(actual) : "读不到";
        throw new IOException(
            $"文件没有正确落盘（应写入 {DownloadTask.FormatBytes(expected)}，实际 {actualText}）。" +
            $"目标路径：{path}。" +
            "常见原因是文件名和 Windows 设备重名（CON、NUL、AUX、PRN、COM1-9、LPT1-9），" +
            "或者目标文件被别的程序占用。换一个文件名或保存位置再试。");
    }

    /// <summary>
    /// 目标已存在时怎么办，由设置决定（AppServices 启动时同步过来）。
    /// Rename 加序号；Overwrite / Skip 都直接返回原名——覆盖在落盘时由 FinalizeFile 删除旧文件，
    /// 跳过则在引擎开始下载前就判定完成。
    /// </summary>
    public static ExistingFileAction ExistingAction { get; set; } = ExistingFileAction.Rename;

    /// <summary>若目标已存在，按当前策略处理：默认追加 (1)、(2)… 保证不覆盖。</summary>
    public static string EnsureUnique(string path)
    {
        if (!Occupied(path)) return path;

        if (ExistingAction != ExistingFileAction.Rename) return path;

        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!Occupied(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem} ({Guid.NewGuid():N}){ext}");
    }

    private static bool Occupied(string path)
        => File.Exists(path) || File.Exists(PartPath(path)) || IsReservedPath(path);

    // ---------- 目标路径占用 ----------

    /// <summary>
    /// 当前被任务占着的目标路径。
    ///
    /// 只看磁盘是不够的：`.part` 是任务真正开跑之后才建出来的。所以「同时建几个同名任务」
    /// 这种情形下，<see cref="EnsureUnique"/> 会把它们全判成不冲突，几个任务于是拿着同一个
    /// 路径一起往同一个 `.part` 里写。实测后果：一个成功、其余在合并阶段失败，
    /// 而那个"成功"的文件是多个写入方混出来的。
    /// </summary>
    private static readonly HashSet<string> ReservedPaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ReservedLock = new();

    private static string NormPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    private static bool IsReservedPath(string path)
    {
        lock (ReservedLock) return ReservedPaths.Contains(NormPath(path));
    }

    /// <summary>
    /// 占住一个目标路径；已经被别的任务占着时，自动换一个不冲突的新名字。
    /// 任务结束（完成 / 失败 / 暂停 / 取消）必须调 <see cref="Release"/>，否则路径会一直被占。
    /// </summary>
    public static string Reserve(string path)
    {
        var key = NormPath(path);

        lock (ReservedLock)
        {
            if (ReservedPaths.Add(key)) return path;

            var dir = Path.GetDirectoryName(path) ?? "";
            var stem = Path.GetFileNameWithoutExtension(path);
            var ext = Path.GetExtension(path);

            for (var i = 1; i < 1000; i++)
            {
                var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
                var candidateKey = NormPath(candidate);

                if (ReservedPaths.Contains(candidateKey)) continue;
                if (File.Exists(candidate) || File.Exists(PartPath(candidate))) continue;

                ReservedPaths.Add(candidateKey);
                return candidate;
            }

            var fallback = Path.Combine(dir, $"{stem} ({Guid.NewGuid():N}){ext}");
            ReservedPaths.Add(NormPath(fallback));
            return fallback;
        }
    }

    /// <summary>放开路径占用。任务结束或暂停时调用。</summary>
    public static void Release(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        lock (ReservedLock) ReservedPaths.Remove(NormPath(path));
    }

    public static bool IsHttpUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public static string? GuessExtension(string? contentType)
    {        if (string.IsNullOrWhiteSpace(contentType)) return null;
        var ct = contentType.Split(';')[0].Trim().ToLowerInvariant();
        return ct switch
        {
            "video/mp4" => ".mp4",
            "video/x-flv" => ".flv",
            "video/webm" => ".webm",
            "video/quicktime" => ".mov",
            "video/mp2t" => ".ts",
            "application/vnd.apple.mpegurl" or "application/x-mpegurl" or "audio/mpegurl" => ".m3u8",
            "application/dash+xml" => ".mpd",
            "audio/mpeg" => ".mp3",
            "audio/mp4" or "audio/x-m4a" => ".m4a",
            "audio/aac" => ".aac",
            "audio/ogg" => ".ogg",
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/gif" => ".gif",
            "application/pdf" => ".pdf",
            "application/zip" => ".zip",
            "application/x-rar-compressed" or "application/vnd.rar" => ".rar",
            "application/x-7z-compressed" => ".7z",
            "application/x-msdownload" or "application/octet-stream" => ".bin",
            "text/plain" => ".txt",
            "text/html" => ".html",
            "application/json" => ".json",
            _ => null
        };
    }

    // ---------------- 右键菜单「下载选定链接」用到的类型判断 ----------------

    private static string UrlPath(string url)
    {
        try
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url;
        }
        catch
        {
            return url;
        }
    }

    private static string ExtensionOf(string url)
        => Path.GetExtension(UrlPath(url)).TrimStart('.').ToLowerInvariant();

    /// <summary>地址的小写后缀（不带点），没有后缀返回空串。</summary>
    public static string Extension(string url) => ExtensionOf(url);

    /// <summary>按地址后缀给一个人话类型名，列表里显示「文件类型」用。</summary>
    public static string TypeText(string url) => ExtensionOf(url) switch
    {
        // 没有后缀的 HTTP 地址基本都是页面（/posts/123 这种），跟 SiteScanner 的判定保持一致
        "" => "网页",
        "html" or "htm" or "xhtml" or "shtml" or "php" or "asp" or "aspx" or "jsp" or "cgi" or "do" or "action" => "HTML 网页",
        "jpg" or "jpeg" or "png" or "gif" or "webp" or "bmp" or "svg" or "ico" or "tif" or "tiff" or "avif" => "图片",
        "mp4" or "webm" or "mkv" or "avi" or "mov" or "flv" or "wmv" or "m4v" or "ts" or "mpg" or "mpeg" or "3gp" => "视频",
        "mp3" or "m4a" or "aac" or "ogg" or "opus" or "wav" or "flac" or "wma" => "音频",
        "m3u8" => "HLS 流",
        "mpd" => "DASH 流",
        "zip" or "rar" or "7z" or "tar" or "gz" or "bz2" or "xz" or "iso" => "压缩包",
        "pdf" => "PDF 文档",
        "exe" or "msi" or "apk" or "dmg" or "pkg" or "deb" or "rpm" => "程序",
        "txt" or "log" or "csv" or "json" or "xml" => "文本",
        "doc" or "docx" or "rtf" or "odt" => "Word 文档",
        "xls" or "xlsx" or "ods" => "Excel 表格",
        "ppt" or "pptx" or "odp" => "PPT 演示",
        "ttf" or "otf" or "woff" or "woff2" => "字体",
        "css" or "js" or "map" => "网页资源",
        _ => "文件"
    };

    /// <summary>
    /// 是不是 HTML 网页（「隐藏 HTML 网页」用）。
    /// 没有后缀的地址也算——`/posts/123`、`/article/abc` 这类打开就是网页，
    /// 跟 <c>SiteScanner.GroupOf</c> 把空后缀归为 page 的规则保持一致。
    /// </summary>
    public static bool LooksLikeHtml(string url)
    {
        var ext = ExtensionOf(url);
        if (ext.Length == 0) return true;

        return ext is "html" or "htm" or "xhtml" or "shtml" or "php" or "asp" or "aspx" or "jsp" or "cgi" or "do" or "action";
    }

    /// <summary>是不是图片（「隐藏该网页上的图片」用）。</summary>
    public static bool LooksLikeImage(string url) => ExtensionOf(url) is
        "jpg" or "jpeg" or "png" or "gif" or "webp" or "bmp" or "svg" or "ico" or "tif" or "tiff" or "avif";
}
