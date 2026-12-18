using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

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
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(ConfigureProtectedFields);

        return new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = resolver
        };
    }

    /// <summary>
    /// 兜底给敏感字段挂上 DPAPI 转换器（Models 里的属性也标了 JsonConverter；
    /// AppSettings.ProxyPassword 由这里先接管，不依赖 AppSettings.cs 是否已加特性）。
    /// </summary>
    private static void ConfigureProtectedFields(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object) return;

        if (typeInfo.Type == typeof(AppSettings))
        {
            foreach (var property in typeInfo.Properties)
            {
                if (property.Name == nameof(AppSettings.ProxyPassword) && property.CustomConverter is null)
                    property.CustomConverter = ProtectedStringJsonConverter.Instance;
            }
        }
        else if (typeInfo.Type == typeof(DownloadTask))
        {
            foreach (var property in typeInfo.Properties)
            {
                if ((property.Name is nameof(DownloadTask.Cookie) or nameof(DownloadTask.Username) or nameof(DownloadTask.Password))
                    && property.CustomConverter is null)
                    property.CustomConverter = ProtectedStringJsonConverter.Instance;
            }
        }
    }
}

public static class SettingsStore
{
    public static AppSettings Load(string path)
    {
        Exception? error = null;
        try
        {
            if (!File.Exists(path)) return new AppSettings();

            var json = File.ReadAllText(path);
            var s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, Json.Options);
            if (s != null)
            {
                Normalize(s);
                return s;
            }

            error = new JsonException("设置文件内容为 null");
        }
        catch (Exception ex)
        {
            error = ex;
        }

        // 损坏的设置先改名保留，再尝试读取上次成功保存的 .bak，绝不直接覆盖原文件。
        var preserved = TryQuarantine(path, out var corruptPath);
        CoreLog.Note(preserved
            ? $"[warn] 设置文件读取失败（{error?.GetType().Name}），已备份为 {Path.GetFileName(corruptPath)}，尝试读取备份"
            : $"[warn] 设置文件读取失败（{error?.GetType().Name}），且无法备份原文件，使用默认设置");

        if (preserved && TryReadBackup<AppSettings>(path, out var backup) && backup != null)
        {
            CoreLog.Note("[warn] 已从设置备份恢复");
            Normalize(backup);
            try { AtomicWrite(path, System.Text.Json.JsonSerializer.Serialize(backup, Json.Options)); } catch { }
            return backup;
        }

        return new AppSettings();
    }

    private static void Normalize(AppSettings s)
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
    }

    public static void Save(AppSettings settings, string path)
    {
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(settings, Json.Options);
            AtomicWrite(path, json);
            try { AtomicWrite(BackupPathFor(path), json); } catch { /* 备份失败不影响主文件保存 */ }
        }
        catch { /* 忽略保存失败 */ }
    }

    internal static string BackupPathFor(string path) => path + ".bak";

    private static bool TryReadBackup<T>(string path, out T? value)
    {
        value = default;
        var backup = BackupPathFor(path);
        try
        {
            if (!File.Exists(backup)) return false;
            value = System.Text.Json.JsonSerializer.Deserialize<T>(File.ReadAllText(backup), Json.Options);
            return value != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 把损坏文件改名成 .corrupt-时间戳 保留下来；改名失败再尝试复制一份，
    /// 仍失败时返回 false（调用方据此禁止覆盖写入）。
    /// </summary>
    internal static bool TryQuarantine(string path, out string? backupFile)
    {
        backupFile = null;
        try
        {
            if (!File.Exists(path)) return true;

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            var candidate = $"{path}.corrupt-{stamp}";
            for (var i = 1; File.Exists(candidate); i++)
                candidate = $"{path}.corrupt-{stamp}-{i}";

            try
            {
                File.Move(path, candidate);
                backupFile = candidate;
                return true;
            }
            catch
            {
                // 原文件被占用时改名会失败，至少先复制出一份，避免后续保存覆盖唯一副本。
                File.Copy(path, candidate, overwrite: false);
                backupFile = candidate;
                CoreLog.Note($"[warn] 损坏文件改名失败，已复制备份为 {Path.GetFileName(candidate)}");
                return true;
            }
        }
        catch (Exception ex)
        {
            CoreLog.Note($"[warn] 备份损坏文件失败 {Path.GetFileName(path)}：{ex.GetType().Name}");
            return false;
        }
    }

    private static readonly ConcurrentDictionary<string, object> WriteGates =
        new(StringComparer.OrdinalIgnoreCase);

    internal static void AtomicWrite(string path, string text)
    {
        var fullPath = Path.GetFullPath(path);
        var gate = WriteGates.GetOrAdd(fullPath, static _ => new object());

        lock (gate)
        {
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // 每次写都用同目录下的唯一临时文件：并发写不会互相截断，也不会把半写文件挪成正式文件。
            var tmp = $"{fullPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(tmp, fullPath, overwrite: true);
            }
            catch
            {
                // 失败时清掉本次临时文件，正式文件保持原样（File.Move 失败不会破坏目标文件）。
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }
    }
}

public sealed class TaskStore
{
    private readonly string _path;
    private bool _saveBlocked;

    public TaskStore(string path) => _path = path;

    public List<DownloadTask> Load()
    {
        Exception? error = null;
        try
        {
            if (!File.Exists(_path))
            {
                _saveBlocked = false;
                return new List<DownloadTask>();
            }

            var json = File.ReadAllText(_path);
            var list = System.Text.Json.JsonSerializer.Deserialize<List<DownloadTask>>(json, Json.Options);
            if (list != null)
            {
                _saveBlocked = false;
                return list;
            }

            error = new JsonException("任务列表内容为 null");
        }
        catch (Exception ex)
        {
            error = ex;
        }

        // 任务列表损坏：先改名保留原文件，再尝试 .bak，绝不静默当空列表后覆盖。
        var preserved = SettingsStore.TryQuarantine(_path, out var corruptPath);
        _saveBlocked = !preserved;

        CoreLog.Note(preserved
            ? $"[warn] 任务列表读取失败（{error?.GetType().Name}），已备份为 {Path.GetFileName(corruptPath)}，尝试读取备份"
            : $"[warn] 任务列表读取失败（{error?.GetType().Name}），且无法备份原文件，已暂停覆盖写入");

        if (!preserved) return new List<DownloadTask>();

        try
        {
            var backup = SettingsStore.BackupPathFor(_path);
            if (File.Exists(backup))
            {
                var backupJson = File.ReadAllText(backup);
                var list = System.Text.Json.JsonSerializer.Deserialize<List<DownloadTask>>(backupJson, Json.Options);
                if (list != null)
                {
                    CoreLog.Note($"[warn] 已从任务列表备份恢复 {list.Count} 条任务");
                    // 把备份写回正式文件；失败也没关系，备份本身仍在。
                    try { SettingsStore.AtomicWrite(_path, backupJson); } catch { }
                    return list;
                }

                CoreLog.Note("[warn] 任务列表备份内容无效，按空列表启动");
            }
            else
            {
                CoreLog.Note("[warn] 没有可用的任务列表备份，按空列表启动");
            }
        }
        catch (Exception ex)
        {
            CoreLog.Note($"[warn] 读取任务列表备份失败（{ex.GetType().Name}），按空列表启动");
        }

        return new List<DownloadTask>();
    }

    public void Save(IReadOnlyCollection<DownloadTask> tasks)
        => SaveJson(System.Text.Json.JsonSerializer.Serialize(tasks, Json.Options));

    /// <summary>
    /// 已经序列化好的内容直接落盘，省掉重复序列化。
    /// 返回是否真的写了文件（内容与上次相同就跳过）。
    /// </summary>
    public bool SaveJson(string json)
    {
        if (_saveBlocked)
        {
            CoreLog.Note("[warn] 任务列表原文件未能备份，已跳过覆盖保存");
            return false;
        }

        try
        {
            SettingsStore.AtomicWrite(_path, json);
        }
        catch (Exception ex)
        {
            CoreLog.Note($"[warn] 保存任务列表失败：{ex.GetType().Name}");
            return false;
        }

        // 成功保存后同步刷新 .bak，下次正式文件损坏时可用最新有效内容恢复。
        try
        {
            SettingsStore.AtomicWrite(SettingsStore.BackupPathFor(_path), json);
        }
        catch (Exception ex)
        {
            CoreLog.Note($"[warn] 保存任务列表备份失败：{ex.GetType().Name}");
        }

        return true;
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
        // 已请求移除的任务由 TaskManager 统一收尾，后台定时器/收尾线程不能再写回 .part.json。
        if (task.RemovalRequested) return;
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
