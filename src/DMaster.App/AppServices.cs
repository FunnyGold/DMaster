using System.IO;
using System.Windows;
using DMaster.Core;

namespace DMaster.App;

public static class AppServices
{
    public static AppSettings Settings { get; private set; } = null!;
    public static TaskStore Store { get; private set; } = null!;
    public static TaskManager Manager { get; private set; } = null!;

    public static bool Initialized { get; private set; }

    /// <summary>启动时若默认目录不可写，会回退到其它目录并在这里给出提示。</summary>
    public static string? StartupNotice { get; private set; }

    public static void Init()
    {
        if (Initialized) return;

        DataPaths.Ensure();

        // 先接上诊断出口：后面加载/备份损坏的设置与任务列表时，warn 才能写进 diag.log。
        DownloadEngine.Log = Diag.Log;

        Store = new TaskStore(DataPaths.TasksFile);
        Settings = SettingsStore.Load(DataPaths.SettingsFile);

        if (!EnsureWritableFolder(Settings.DefaultFolder, out var fallback))
        {
            StartupNotice = $"默认下载目录不可写：{Settings.DefaultFolder}，已改用：{fallback}";
            Settings.DefaultFolder = fallback;
            try { SettingsStore.Save(Settings, DataPaths.SettingsFile); }
        catch (Exception ex) { Diag.Log($"[warn] 保存回退后的设置失败：{ex.Message}"); }
        }

        // 临时目录不可写就直接退回老行为（跟成品放一起），否则每个任务都会失败
        var temp = (Settings.TempFolder ?? "").Trim();
        if (temp.Length > 0 && !CanWrite(temp))
        {
            Settings.TempFolder = "";
            StartupNotice = JoinNotice(StartupNotice,
                $"临时文件目录不可写：{temp}，已改回「和下载文件放一起」。");
            try { SettingsStore.Save(Settings, DataPaths.SettingsFile); }
        catch (Exception ex) { Diag.Log($"[warn] 保存回退后的设置失败：{ex.Message}"); }
        }

        ApplyTempRoot(Settings);
        ApplyDownloadOptions(Settings);

        Manager = new TaskManager(Settings);

        // 移除任务（包括超时后由 runner 收尾移除）完成后立刻落盘，避免列表已删但 tasks.json 还留着。
        Manager.TaskRemoved += _ =>
        {
            try { SaveTasks(); } catch { }
        };

        foreach (var task in Store.Load())
        {
            TaskManager.Normalize(task);
            Manager.Tasks.Add(task);
        }

        if (Settings.AutoResumeOnStartup)
        {
            foreach (var task in Manager.Tasks.ToArray())
            {
                if (task.State == TaskState.Paused)
                    Manager.Start(task);
            }
        }

        Initialized = true;
    }

    /// <summary>上一次真正落盘的任务列表内容，用来跳过没变化的重复写入。</summary>
    private static string? _lastTasksJson;
    private static readonly object SaveTasksGate = new();

    /// <summary>
    /// 保存任务列表。内容跟上次一样就直接返回——主界面每 3 秒调一次，
    /// 挂机一晚上就是上万次，全都写盘没有意义，还白耗 SSD。
    /// </summary>
    public static void SaveTasks()
    {
        if (Store == null || Manager == null) return;

        string json;
        try
        {
            json = System.Text.Json.JsonSerializer.Serialize(Manager.Tasks.ToArray(), Json.Options);
        }
        catch (Exception ex)
        {
            Diag.Log($"[warn] 序列化任务列表失败：{ex.GetType().Name}");
            return;
        }

        lock (SaveTasksGate)
        {
            if (string.Equals(json, _lastTasksJson, StringComparison.Ordinal)) return;

            if (Store.SaveJson(json))
            {
                _lastTasksJson = json;
            }
            else
            {
                // 只有真正写盘成功才更新缓存：失败时保持旧值，下次调用会重试同样的内容。
                Diag.Log($"[warn] 保存任务列表失败（{json.Length} 字节），下次继续重试");
            }
        }
    }

    public static void SaveSettings()
    {
        if (Settings != null)
            SettingsStore.Save(Settings, DataPaths.SettingsFile);

        ApplyTempRoot(Settings);
        ApplyDownloadOptions(Settings);
    }

    /// <summary>把"同名文件怎么办"和通知显示参数同步给核心/界面组件。</summary>
    private static void ApplyDownloadOptions(AppSettings? settings)
    {
        if (settings == null) return;

        FileNaming.ExistingAction = settings.ExistingFile;
        NotificationHost.MaxVisible = Math.Clamp(settings.NotifyMaxVisible, 1, 5);
        NotificationWindow.DurationMs = Math.Clamp(settings.NotifyDurationMs, 2000, 15000);
    }

    /// <summary>把设置里的临时目录同步给 FileNaming，空表示跟成品放一起。</summary>
    private static void ApplyTempRoot(AppSettings? settings)
    {
        var temp = (settings?.TempFolder ?? "").Trim();

        try { FileNaming.TempRoot = temp.Length == 0 ? "" : Path.GetFullPath(temp); }
        catch { FileNaming.TempRoot = ""; }
    }

    private static string JoinNotice(string? existing, string extra)
        => string.IsNullOrEmpty(existing) ? extra : existing + "\n" + extra;

    public static void ShowError(string message, Exception? ex = null)
    {
        var text = ex == null ? message : $"{message}\n\n{ex.Message}";
        MessageWindow.Show(text, "DMaster", warning: true);
    }

    /// <summary>
    /// 兜底异常只写日志，不弹 MessageBox——下载失败本来就会在右下角弹通知，
    /// 再糊一个系统提示框纯属吓人。用户想看细节时去 data\diag.log。
    /// </summary>
    public static void LogUnhandled(Exception? ex)
    {
        if (ex == null) return;

        try
        {
            Diag.Log($"未处理异常：{ex.GetType().Name}: {ex.Message}");
            Diag.Log(ex.StackTrace ?? "(无堆栈)");
        }
        catch
        {
            // 连日志都写不进去就算了，绝不再弹窗
        }
    }

    /// <summary>
    /// 检查目录是否真的可写（创建 + 写探针文件 + 删除）。
    /// 返回 false 时 fallback 是一个可用的替代目录；全部不可写时返回 true，留给具体任务报错。
    /// </summary>
    public static bool EnsureWritableFolder(string folder, out string fallback)
    {
        fallback = folder;
        if (CanWrite(folder)) return true;

        foreach (var candidate in FallbackFolders())
        {
            if (!CanWrite(candidate)) continue;
            fallback = candidate;
            return false;
        }

        return true;
    }

    public static bool IsFolderWritable(string folder) => CanWrite(folder);

    private static IEnumerable<string> FallbackFolders()
    {
        // 便携模式：exe 同级的 downloads 目录
        yield return Path.Combine(AppContext.BaseDirectory, "downloads");

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
            yield return Path.Combine(local, "DMaster", "downloads");
    }

    private static bool CanWrite(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return false;

        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".dmaster_write_test_{Environment.ProcessId}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
