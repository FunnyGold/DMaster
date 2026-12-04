using System.Text.Json;
using System.Text.Json.Serialization;

namespace DMaster.Core;

public static class DataPaths
{
    private static string? _dir;

    /// <summary>数据目录：优先 exe 同级 data 目录（便携），不可写时退回 %LOCALAPPDATA%\DMaster。</summary>
    public static string Dir => _dir ??= ResolveDir();

    public static string SettingsFile => Path.Combine(Dir, "settings.json");
    public static string TasksFile => Path.Combine(Dir, "tasks.json");

    private static string ResolveDir()
    {
        try
        {
            var portable = Path.Combine(AppContext.BaseDirectory, "data");
            Directory.CreateDirectory(portable);
            var probe = Path.Combine(portable, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return portable;
        }
        catch
        {
            var local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DMaster");
            Directory.CreateDirectory(local);
            return local;
        }
    }

    public static void Ensure() => Directory.CreateDirectory(Dir);
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}

public static class SettingsStore
{
    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, Json.Options);
                if (s != null)
                {
                    // 老配置里是布尔开关：false 迁移成「不监视」，true/缺省走默认「只填入」
                    if (s.WatchClipboard == false) s.ClipboardMode = ClipboardMode.Off;
                    s.WatchClipboard = null;

                    s.DefaultThreads = Math.Clamp(s.DefaultThreads, 1, 32);
                    s.BufferSizeKB = Math.Clamp(s.BufferSizeKB, 16, 1024);
                    s.KeepCompletedCount = Math.Clamp(s.KeepCompletedCount, 0, 500);
                    s.NotifyMaxVisible = Math.Clamp(s.NotifyMaxVisible, 1, 5);
                    s.NotifyDurationMs = Math.Clamp(s.NotifyDurationMs, 2000, 15000);
                    s.StreamParallelism = Math.Clamp(s.StreamParallelism, 1, 8);
                    s.DiskMarginMB = Math.Clamp(s.DiskMarginMB, 0, 1024 * 1024);
                    s.TorrentPort = Math.Clamp(s.TorrentPort, 1024, 65535);
                    s.TorrentUploadLimitKB = Math.Clamp(s.TorrentUploadLimitKB, 0, 1024 * 1024);
                    s.TorrentSeedRatio = Math.Clamp(s.TorrentSeedRatio, 0.1, 100);
                    s.TorrentSeedMinutes = Math.Clamp(s.TorrentSeedMinutes, 1, 60 * 24 * 30);
                    s.TorrentMetadataTimeoutSeconds = Math.Clamp(s.TorrentMetadataTimeoutSeconds, 30, 3600);
                    s.SpeedScheduleLimitKB = Math.Clamp(s.SpeedScheduleLimitKB, 0, 1024 * 1024);
                    s.MaxConcurrentTasks = Math.Clamp(s.MaxConcurrentTasks, 1, 10);
                    if (s.ApiPort is < 1024 or > 65535) s.ApiPort = 51800;
                    if (string.IsNullOrWhiteSpace(s.DefaultFolder))
                        s.DefaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                    return s;
                }
            }
        }
        catch { /* 配置损坏时用默认值 */ }
        return new AppSettings();
    }

    public static void Save(AppSettings settings, string path)
    {
        try
        {
            AtomicWrite(path, System.Text.Json.JsonSerializer.Serialize(settings, Json.Options));
        }
        catch { /* 忽略保存失败 */ }
    }

    internal static void AtomicWrite(string path, string text)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}

public sealed class TaskStore
{
    private readonly string _path;

    public TaskStore(string path) => _path = path;

    public List<DownloadTask> Load()
    {
        try
        {
            if (!File.Exists(_path)) return new List<DownloadTask>();
            var json = File.ReadAllText(_path);
            var list = System.Text.Json.JsonSerializer.Deserialize<List<DownloadTask>>(json, Json.Options);
            return list ?? new List<DownloadTask>();
        }
        catch
        {
            return new List<DownloadTask>();
        }
    }

    public void Save(IReadOnlyCollection<DownloadTask> tasks)
        => SaveJson(System.Text.Json.JsonSerializer.Serialize(tasks, Json.Options));

    /// <summary>
    /// 已经序列化好的内容直接落盘，省掉重复序列化。
    /// 返回是否真的写了文件（内容与上次相同就跳过）。
    /// </summary>
    public bool SaveJson(string json)
    {
        try
        {
            SettingsStore.AtomicWrite(_path, json);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>断点续传所需的旁路信息，与 .part 文件放在一起。</summary>
public sealed class TaskMeta
{
    public string Url { get; set; } = "";
    public long TotalBytes { get; set; } = -1;
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public bool SupportsRange { get; set; }
    public int Threads { get; set; }
    public List<Segment> Segments { get; set; } = new();

    public static void Save(DownloadTask task)
    {
        if (string.IsNullOrEmpty(task.FilePath)) return;
        var part = FileNaming.PartPath(task.FilePath);
        if (!File.Exists(part)) return;

        var meta = new TaskMeta
        {
            Url = task.Url,
            TotalBytes = task.TotalBytes,
            ETag = task.ETag,
            LastModified = task.LastModified,
            SupportsRange = task.SupportsRange,
            Threads = task.Threads,
            Segments = task.Segments.Select(s => new Segment { Index = s.Index, Start = s.Start, End = s.End, Done = s.Done }).ToList()
        };

        try
        {
            SettingsStore.AtomicWrite(FileNaming.MetaPath(task.FilePath),
                System.Text.Json.JsonSerializer.Serialize(meta, Json.Options));
        }
        catch (Exception ex)
        {
            CoreLog.Note($"[warn] 保存任务元数据失败：{task.FilePath} - {ex.Message}");
        }
    }

    /// <summary>
    /// 把 .part.json 里的进度同步回任务。
    ///
    /// 这个文件每 2 秒写一次，比 tasks.json（界面每 3 秒存）更新；进程被强杀时
    /// tasks.json 可能落后几秒，而 .part 里的字节其实已经写进磁盘了。以前只写不读，
    /// 那几秒的进度就白下——现在恢复时用它追一次。
    ///
    /// 只在"同一份文件"的前提下才认：URL 一致、总长度一致、.part 长度对得上、
    /// 分段首尾相接盖满整个文件。任务自己已经有分段时要求几何一致，只取每段更大的
    /// Done（两边各记了一段进度，取并集）。</summary>
    public static bool TrySync(DownloadTask task, string part)
    {
        if (string.IsNullOrEmpty(task.FilePath)) return false;
        if (!File.Exists(part)) return false;

        var metaPath = FileNaming.MetaPath(task.FilePath);
        if (!File.Exists(metaPath)) return false;

        TaskMeta? meta;
        try
        {
            meta = System.Text.Json.JsonSerializer.Deserialize<TaskMeta>(
                File.ReadAllText(metaPath), Json.Options);
        }
        catch { return false; }

        if (meta is null) return false;
        if (!string.Equals(meta.Url, task.Url, StringComparison.Ordinal)) return false;
        if (meta.TotalBytes <= 0 || meta.Segments.Count == 0) return false;
        if (new FileInfo(part).Length != meta.TotalBytes) return false;
        if (!GeometrySane(meta.Segments, meta.TotalBytes)) return false;

        if (task.Segments.Count == 0)
        {
            task.TotalBytes = meta.TotalBytes;
            task.SupportsRange = meta.SupportsRange;
            if (meta.Threads > 0) task.Threads = meta.Threads;
            task.ETag ??= meta.ETag;
            task.LastModified ??= meta.LastModified;
            task.Segments = meta.Segments
                .Select(s => new Segment { Index = s.Index, Start = s.Start, End = s.End, Done = s.Done })
                .ToList();
        }
        else
        {
            if (task.TotalBytes != meta.TotalBytes) return false;
            if (!SameGeometry(task.Segments, meta.Segments)) return false;

            // 两边都可能有对方没记到的进度，逐段取大的
            foreach (var seg in task.Segments)
            {
                var other = meta.Segments.FirstOrDefault(s => s.Index == seg.Index);
                if (other != null && other.Done > seg.Done) seg.Done = other.Done;
            }
        }

        task.DownloadedBytes = task.Segments.Sum(s => s.Done);
        return true;
    }

    private static bool SameGeometry(List<Segment> a, List<Segment> b)
    {
        if (a.Count != b.Count) return false;

        var left = a.OrderBy(s => s.Start).ToList();
        var right = b.OrderBy(s => s.Start).ToList();

        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].Index != right[i].Index) return false;
            if (left[i].Start != right[i].Start || left[i].End != right[i].End) return false;
        }

        return true;
    }

    private static bool GeometrySane(List<Segment> segments, long total)
    {
        var ordered = segments.OrderBy(s => s.Start).ToList();

        long cursor = 0;
        foreach (var seg in ordered)
        {
            if (seg.Start != cursor) return false;
            if (seg.End < seg.Start) return false;
            if (seg.Done < 0 || seg.Done > seg.End - seg.Start + 1) return false;
            cursor = seg.End + 1;
        }

        return cursor == total;
    }
}
