using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using DMaster.Core;

namespace DMaster.App;

/// <summary>
/// 把本地 HTTP 接口、任务管理和媒体嗅探列表接在一起。
/// 扩展提交的请求都切回 UI 线程处理，保证 ObservableCollection 只在 UI 线程被改动。
/// </summary>
public sealed class BrowserBridge : IDisposable
{
    private readonly TaskManager _manager;
    private readonly AppSettings _settings;
    private readonly Dispatcher _dispatcher;

    private LocalApiServer? _api;

    /// <summary>攒起来待确认的下载请求（一次点击可能触发好几个）。</summary>
    private readonly List<PromptRequest> _pendingPrompts = new();

    private DispatcherTimer? _promptTimer;
    private bool _promptDialogOpen;

    public ObservableCollection<MediaItem> Media { get; } = new();

    /// <summary>嗅探列表有新增时触发（UI 线程）。</summary>
    public event Action? MediaChanged;

    public BrowserBridge(TaskManager manager, AppSettings settings, Dispatcher dispatcher)
    {
        _manager = manager;
        _settings = settings;
        _dispatcher = dispatcher;

        _api = new LocalApiServer(HandleAdd, HandleMedia, AppInfo.Version, StatusSnapshot,
            HandlePrompt, HandlePromptLinks, HandleScan);
    }

    /// <summary>
    /// 给扩展的 /status 快照。UI 线程正忙（比如大任务收尾）时不能把扩展的请求一起挂死，
    /// 所以最多等 2 秒，超时先返回一个"忙"的空快照。
    /// </summary>
    private object StatusSnapshot()
    {
        try
        {
            var work = _dispatcher.InvokeAsync(SnapshotCore);

            if (!work.Task.Wait(TimeSpan.FromSeconds(2)))
                return BusySnapshot();

            return work.Result;
        }
        catch
        {
            return BusySnapshot();
        }
    }

    private object SnapshotCore()
    {
        var tasks = _manager.Tasks.Select(t => new
        {
            id = t.Id,
            file = t.FileName,
            state = t.StateText,
            progress = Math.Round(t.Progress * 100, 1),
            bytes = t.DownloadedBytes,
            total = t.TotalBytes,
            mode = t.Mode.ToString(),
            description = t.Description,
            folder = t.TargetFolder
        }).ToList();

        return (object)new
        {
            ok = true,
            app = "DMaster",
            version = AppInfo.Version,
            port = _api?.Port ?? 0,
            media = Media.Count,
            tasks
        };
    }

    private object BusySnapshot() => new
    {
        ok = true,
        app = "DMaster",
        version = AppInfo.Version,
        port = _api?.Port ?? 0,
        media = 0,
        busy = true,
        tasks = Array.Empty<object>()
    };

    public bool Running => _api?.Running == true;
    public int Port => _api?.Port ?? 0;
    public string? LastError => _api?.LastError;
    public string BaseUrl => _api?.BaseUrl ?? "";

    public bool Start()
    {
        if (!_settings.BrowserTakeover)
        {
            _api?.Stop();
            return false;
        }

        _api ??= new LocalApiServer(HandleAdd, HandleMedia, AppInfo.Version, StatusSnapshot,
            HandlePrompt, HandlePromptLinks, HandleScan);
        return _api.Start(_settings.ApiPort);
    }

    public void Restart()
    {
        _api?.Stop();
        Start();
    }

    public void Stop() => _api?.Stop();

    // ---------- 扩展 -> 新任务 ----------

    private (bool Ok, string Message, string? TaskId) HandleAdd(AddRequest req)
    {
        if (!FileNaming.IsHttpUrl(req.Url))
            return (false, "不是有效的 http/https 链接", null);

        return _dispatcher.Invoke(() =>
        {
            // 同一个地址已经在跑就别再建一个：浏览器可能因为重试、连点或页面重复触发
            // 发来两次请求，两个任务会各下一份，第二个还被迫改名成 " (1)"。
            // 返回 ok=true，让扩展把它自己那份浏览器下载取消掉。
            var duplicate = _manager.Tasks.FirstOrDefault(t =>
                string.Equals(t.Url, req.Url!.Trim(), StringComparison.OrdinalIgnoreCase)
                && t.State is not TaskState.Completed and not TaskState.Failed);

            if (duplicate != null)
                return (true, "这个链接已经在下载列表里了", (string?)duplicate.Id);

            // 安全：/add 不接受扩展提交的任意目录（忽略 req.Folder，避免恶意扩展把文件写到任意位置）。
            // 目标只允许是用户在 DMaster 里设置的默认下载目录；默认目录不可写时沿用下面的应用兜底目录。
            var folder = _settings.DefaultFolder;

            try { Directory.CreateDirectory(folder); }
            catch
            {
                if (!AppServices.EnsureWritableFolder(folder, out var fallback))
                    folder = fallback;
            }

            var task = new DownloadTask
            {
                Source = "浏览器扩展",
                Url = req.Url!.Trim(),
                TargetFolder = folder,
                Threads = Math.Clamp(req.Threads ?? _settings.DefaultThreads, 1, 32),
                Referer = string.IsNullOrWhiteSpace(req.Referer) ? null : req.Referer,
                Cookie = string.IsNullOrWhiteSpace(req.Cookie) ? null : req.Cookie,
                UserAgent = string.IsNullOrWhiteSpace(req.UserAgent) ? null : req.UserAgent,
                Username = string.IsNullOrWhiteSpace(req.Username) ? null : req.Username,
                Password = string.IsNullOrWhiteSpace(req.Username) ? null : req.Password,
                SpeedLimitKB = Math.Max(0, req.SpeedLimitKB ?? 0)
            };

            if (!string.IsNullOrWhiteSpace(req.FileName))
            {
                var name = FileNaming.Sanitize(Path.GetFileName(req.FileName!));
                if (!string.IsNullOrEmpty(name))
                    task.FilePath = FileNaming.EnsureUnique(Path.Combine(folder, name));
            }

            _manager.Tasks.Add(task);
            if (req.Start != false) _manager.Start(task);

            return (true, "已加入下载列表", task.Id);
        });
    }

    // ---------- 扩展 -> 右键菜单的确认窗 ----------

    private void HandlePrompt(PromptRequest req)
        => _dispatcher.BeginInvoke(new Action(() => QueuePrompt(req)));

    /// <summary>
    /// 一次点击常常会连着触发好几个下载（图集、附件列表）。以前每个都弹一个确认窗，
    /// 得点 N 次；这里攒一小会儿（450ms）再决定：只有一条就走单条确认窗，
    /// 多条就合成一个列表窗，勾一下、选个目录、点一次。
    /// </summary>
    private void QueuePrompt(PromptRequest req)
    {
        _pendingPrompts.Add(req);
        PumpPromptDialog();
    }

    private void PumpPromptDialog()
    {
        // 窗口开着的时候先攒着，关掉之后再处理下一批（避免模态窗套模态窗）
        if (_promptDialogOpen) return;
        if (_promptTimer != null)
        {
            // 已经在等这一批了；如果攒得太多，就别再等那 450ms，立刻弹
            if (_pendingPrompts.Count >= 10)
                _promptTimer.Interval = TimeSpan.FromMilliseconds(1);

            return;
        }

        var interval = _pendingPrompts.Count >= 10
            ? TimeSpan.FromMilliseconds(1)
            : TimeSpan.FromMilliseconds(450);

        _promptTimer = new DispatcherTimer { Interval = interval };
        _promptTimer.Tick += (_, _) =>
        {
            try
            {
                _promptTimer?.Stop();
                _promptTimer = null;

                var batch = _pendingPrompts.ToList();
                _pendingPrompts.Clear();
                if (batch.Count == 0) return;

                _promptDialogOpen = true;
                ShowPrompts(batch);
            }
            finally
            {
                _promptDialogOpen = false;
                if (_pendingPrompts.Count > 0) PumpPromptDialog();
            }
        };

        _promptTimer.Start();
    }

    private void ShowPrompts(List<PromptRequest> batch)
    {
        var fresh = batch
            .Where(r => FileNaming.IsHttpUrl(r.Url))
            .GroupBy(r => r.Url!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        if (fresh.Count == 0) return;

        if (fresh.Count == 1)
        {
            ShowDownloadPrompt(fresh[0]);
            return;
        }

        var candidates = fresh.Where(r => !HasActiveTask(r.Url!)).ToList();

        if (candidates.Count == 0)
        {
            AppServices.ShowError("这些链接都已经在下载列表里了，不用再加一次。");
            return;
        }

        if (candidates.Count == 1)
        {
            ShowDownloadPrompt(candidates[0]);
            return;
        }

        var picks = DownloadPrompt.Ask(candidates, _settings.DefaultFolder);
        if (picks is null) return;

        var added = 0;

        foreach (var pick in picks)
        {
            if (HasActiveTask(pick.Url)) continue;

            var src = candidates.FirstOrDefault(r =>
                string.Equals(r.Url!.Trim(), pick.Url, StringComparison.OrdinalIgnoreCase));

            var task = new DownloadTask
            {
                Source = "浏览器扩展",
                Url = pick.Url,
                TargetFolder = pick.Folder,
                Threads = Math.Clamp(_settings.DefaultThreads, 1, 32),
                Referer = string.IsNullOrWhiteSpace(src?.Referer) ? null : src!.Referer,
                Cookie = string.IsNullOrWhiteSpace(src?.Cookie) ? null : src!.Cookie,
                UserAgent = string.IsNullOrWhiteSpace(src?.UserAgent) ? null : src!.UserAgent
            };

            // 名字带扩展名才预设路径；没有就交给引擎按服务器返回的名字来
            if (!string.IsNullOrWhiteSpace(pick.FileName) && Path.HasExtension(pick.FileName))
                task.FilePath = FileNaming.EnsureUnique(Path.Combine(pick.Folder, pick.FileName));

            _manager.Tasks.Add(task);
            _manager.Start(task);
            added++;
        }

        if (added > 0) AppServices.SaveTasks();
    }

    /// <summary>这个地址是不是已经有一条还没结束的任务。</summary>
    private bool HasActiveTask(string url)
        => _manager.Tasks.Any(t => string.Equals(t.Url, url, StringComparison.OrdinalIgnoreCase)
                                   && t.State is not TaskState.Completed and not TaskState.Failed);

    private void ShowDownloadPrompt(PromptRequest req)
    {
        var url = (req.Url ?? "").Trim();

        // 浮动按钮一直挂在播放器上，很容易隔一会儿又点一次。
        // 已经在列表里（还没结束）的就别再建一个：两个任务抢同一个 .part 会互相写坏。
        if (_manager.Tasks.Any(t => string.Equals(t.Url, url, StringComparison.OrdinalIgnoreCase)
                                    && t.State is not TaskState.Completed and not TaskState.Failed))
        {
            AppServices.ShowError($"这个链接已经在下载列表里了，不用再加一次：\n{url}");
            return;
        }

        var win = new PromptDownloadWindow(req, _settings.DefaultFolder);
        AttachOwner(win);

        if (win.ShowDialog() != true) return;

        var task = new DownloadTask
        {
            Source = "浏览器扩展",
            Url = url,
            TargetFolder = win.Folder,
            Threads = Math.Clamp(_settings.DefaultThreads, 1, 32),
            Referer = string.IsNullOrWhiteSpace(req.Referer) ? null : req.Referer,
            Cookie = string.IsNullOrWhiteSpace(req.Cookie) ? null : req.Cookie,
            UserAgent = string.IsNullOrWhiteSpace(req.UserAgent) ? null : req.UserAgent,
            Description = win.Description
        };

        // 文件名留空时不预设路径，让引擎探到 Content-Disposition 再定
        if (!string.IsNullOrWhiteSpace(win.FileName))
            task.FilePath = FileNaming.EnsureUnique(Path.Combine(win.Folder, win.FileName));

        _manager.Tasks.Add(task);
        _manager.Start(task);
        AppServices.SaveTasks();
    }

    private void HandlePromptLinks(PromptLinksRequest req)
        => _dispatcher.BeginInvoke(new Action(() => ShowLinksPrompt(req)));

    private void ShowLinksPrompt(PromptLinksRequest req)
    {
        var folder = _settings.DefaultFolder;

        try { Directory.CreateDirectory(folder); }
        catch
        {
            if (!AppServices.EnsureWritableFolder(folder, out var fallback))
                folder = fallback;
        }

        var existing = _manager.Tasks.Select(t => t.Url).ToList();
        var win = new PromptLinksWindow(req, folder, existing);
        AttachOwner(win);

        if (win.ShowDialog() != true) return;

        var added = 0;

        foreach (var pick in win.Picked)
        {
            if (_manager.Tasks.Any(t => t.Url == pick.Url
                                        && t.State is not TaskState.Completed and not TaskState.Failed))
                continue;

            var task = new DownloadTask
            {
                Source = "浏览器扩展",
                Url = pick.Url,
                TargetFolder = win.Folder,
                Threads = Math.Clamp(_settings.DefaultThreads, 1, 32),
                Referer = string.IsNullOrWhiteSpace(req.Referer) ? null : req.Referer,
                Cookie = string.IsNullOrWhiteSpace(req.Cookie) ? null : req.Cookie,
                UserAgent = string.IsNullOrWhiteSpace(req.UserAgent) ? null : req.UserAgent,
                Description = pick.Description
            };

            if (!string.IsNullOrWhiteSpace(pick.FileName))
                task.FilePath = FileNaming.EnsureUnique(Path.Combine(win.Folder, pick.FileName!));

            _manager.Tasks.Add(task);

            if (pick.Held)
            {
                task.State = TaskState.Held;
            }
            else
            {
                _manager.Start(task);
                added++;
            }
        }

        if (win.Picked.Count > 0)
        {
            AppServices.SaveTasks();

            // 同 ShowScan：只「加入队列」时不抢焦点
            if (added > 0) BringMainToFront();
        }
        else
        {
            AppServices.ShowError("没有勾选任何链接。");
        }
    }

    // ---------- 扩展 -> 深度扫描 ----------

    private void HandleScan(ScanRequest req)
        => _dispatcher.BeginInvoke(new Action(() => ShowScan(req)));

    private void ShowScan(ScanRequest req)
    {
        var folder = _settings.DefaultFolder;

        try { Directory.CreateDirectory(folder); }
        catch
        {
            if (!AppServices.EnsureWritableFolder(folder, out var fallback))
                folder = fallback;
        }

        var win = new ScanWindow(
            (req.Url ?? "").Trim(),
            req.Referer,
            req.Cookie,
            req.UserAgent,
            _manager.Tasks.Select(t => t.Url).ToList());

        AttachOwner(win);

        if (win.ShowDialog() != true) return;

        Diag.Log($"ShowScan: picked={win.Picked.Count} existing={_manager.Tasks.Count}");

        var added = 0;

        foreach (var pick in win.Picked)
        {
            var url = pick.Url;

            if (_manager.Tasks.Any(t => t.Url == url
                                        && t.State is not TaskState.Completed and not TaskState.Failed))
                continue;

            var task = new DownloadTask
            {
                Source = "浏览器扩展",
                Url = url,
                TargetFolder = folder,
                Threads = Math.Clamp(_settings.DefaultThreads, 1, 32),
                Referer = string.IsNullOrWhiteSpace(req.Referer) ? null : req.Referer,
                Cookie = string.IsNullOrWhiteSpace(req.Cookie) ? null : req.Cookie,
                UserAgent = string.IsNullOrWhiteSpace(req.UserAgent) ? null : req.UserAgent,
                Description = pick.Description
            };

            // 扫描页把「[日期] 名字」算好了，这里照它落盘（同名会自己加 (2)）
            if (!string.IsNullOrWhiteSpace(pick.FileName))
                task.FilePath = FileNaming.EnsureUnique(Path.Combine(folder, pick.FileName!));

            _manager.Tasks.Add(task);

            if (pick.Held)
            {
                // 「加入队列」：先攒着，等用户回主界面的「待下载」里自己点开始
                task.State = TaskState.Held;
            }
            else
            {
                _manager.Start(task);
                added++;
            }
        }

        if (win.Picked.Count > 0)
        {
            AppServices.SaveTasks();

            // 全是「加入队列」的时候别抢焦点：用户要的就是攒着不打扰，
            // 这时候把主窗端到前面，看着就像"又弹了一个下载器窗口"。
            if (added > 0) BringMainToFront();
        }
        else
        {
            AppServices.ShowError("没有选中任何资源。");
        }
    }

    private static void BringMainToFront()
    {
        if (Application.Current?.MainWindow is not { } main) return;

        try
        {
            if (!main.IsVisible) main.Show();
            if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;

            main.Activate();
            main.Topmost = true;
            main.Topmost = false;
        }
        catch
        {
            // 抢前台失败不影响下载，忽略
        }
    }

    /// <summary>
    /// 主窗口可见就做它的模态子窗；软件缩在托盘时就单独弹。
    /// 无论哪种，都先抢到最前——主窗被浏览器压住时，普通子窗只会老老实实藏在后面，
    /// 用户还得自己切过去。抢到焦点后立刻把 Topmost 松掉，免得一直压在别的程序上面。
    /// </summary>
    private static void AttachOwner(Window win) => DownloadPrompt.AttachOwner(win);

    // ---------- 扩展 -> 媒体嗅探 ----------

    private int HandleMedia(MediaReport report)
    {
        if (!_settings.MediaSniff) return 0;

        var items = report.Items;
        if (items == null || items.Count == 0) return 0;

        return _dispatcher.Invoke(() =>
        {
            var added = 0;

            foreach (var item in items)
            {
                if (!FileNaming.IsHttpUrl(item.Url)) continue;
                if (Media.Any(m => m.Url == item.Url)) continue;

                item.PageUrl ??= report.PageUrl;
                item.Referer ??= report.Referer ?? report.PageUrl;
                item.Cookie ??= report.Cookie;
                item.FoundAt = DateTime.Now;

                Media.Insert(0, item);
                added++;
            }

            while (Media.Count > 300) Media.RemoveAt(Media.Count - 1);

            if (added > 0) MediaChanged?.Invoke();
            return added;
        });
    }

    // ---------- 媒体 -> 下载任务 ----------

    /// <summary>给确认窗用的建议文件名（媒体条目）。</summary>
    public static string SuggestNameFor(MediaItem item)
    {
        var isDash = item.Kind == "dash" || DashDownloader.LooksLikeDash(item.Url);
        var isHls = !isDash && (item.Kind == "hls" || HlsDownloader.LooksLikeHls(item.Url));

        return isDash
            ? BuildStreamFileName(item, ".mp4")
            : isHls
                ? BuildStreamFileName(item, ".ts")
                : BuildMediaFileName(item);
    }

    /// <summary>把嗅探到的媒体加成下载任务。fileName 为空时按条目自己推断。</summary>
    public DownloadTask? AddMediaDownload(
        MediaItem item, string folder, int threads, string? quality = null, string? fileName = null)
    {
        var isDash = item.Kind == "dash" || DashDownloader.LooksLikeDash(item.Url);
        var isHls = !isDash && (item.Kind == "hls" || HlsDownloader.LooksLikeHls(item.Url));

        var suggested = SuggestNameFor(item);

        var name = string.IsNullOrWhiteSpace(fileName) ? suggested : FileNaming.Sanitize(fileName.Trim());

        // 用户在窗里把名字改得没有扩展名了，就把建议名的扩展名补回去
        if (!Path.HasExtension(name))
        {
            var ext = Path.GetExtension(suggested);
            if (ext.Length > 0) name += ext;
        }

        var task = new DownloadTask
        {
            Source = "浏览器扩展",
            Url = item.Url,
            TargetFolder = folder,
            Threads = threads,
            Referer = item.Referer ?? item.PageUrl,
            Cookie = item.Cookie,
            Mode = isDash ? DownloadMode.Dash : isHls ? DownloadMode.Hls : DownloadMode.Http,
            Quality = quality,
            FilePath = FileNaming.EnsureUnique(Path.Combine(folder, name))
        };

        _manager.Tasks.Add(task);
        _manager.Start(task);
        return task;
    }

    /// <summary>流媒体（HLS/DASH）的文件名：优先用页面标题，扩展名先占位，下载时按实际封装再改。</summary>
    private static string BuildStreamFileName(MediaItem item, string extension)
    {
        var baseName = "";

        if (!string.IsNullOrWhiteSpace(item.Title))
            baseName = FileNaming.Sanitize(item.Title);

        if (string.IsNullOrEmpty(baseName) || baseName == "download")
        {
            var fromUrl = FileNaming.FromUrl(item.Url);
            baseName = string.IsNullOrEmpty(fromUrl) ? "video" : Path.GetFileNameWithoutExtension(fromUrl);
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "video";
        }

        return Path.ChangeExtension(baseName, extension);
    }

    private static string BuildMediaFileName(MediaItem item)
    {
        var ext = Path.GetExtension(item.FileNameHint);
        var baseName = "";

        if (!string.IsNullOrWhiteSpace(item.Title))
            baseName = FileNaming.Sanitize(item.Title);

        if (string.IsNullOrEmpty(baseName) || baseName == "download")
        {
            var fromUrl = FileNaming.FromUrl(item.Url);
            baseName = string.IsNullOrEmpty(fromUrl) ? "video" : FileNaming.Sanitize(fromUrl);
        }

        if (!Path.HasExtension(baseName))
        {
            var guess = FileNaming.GuessExtension(item.ContentType);
            if (guess == null && ext.Length is > 1 and < 6) guess = ext;
            baseName += guess ?? ".mp4";
        }

        return baseName;
    }

    public void ClearMedia() => Media.Clear();

    public void Dispose()
    {
        _api?.Dispose();
        _api = null;
    }
}
