using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;

namespace DMaster.Core;

/// <summary>任务队列与调度：并发上限、暂停/继续、定时刷新速度、断点信息落盘。</summary>
public sealed class TaskManager : IDisposable
{
    public ObservableCollection<DownloadTask> Tasks { get; } = new();
    public AppSettings Settings { get; }
    public RateLimiter Limiter { get; } = new();

    public double TotalSpeed { get; private set; }

    /// <summary>在后台线程触发，订阅方需自行切回 UI 线程。</summary>
    public event Action<DownloadTask>? TaskCompleted;
    public event Action<DownloadTask>? TaskFailed;

    /// <summary>原本有进度却只能从头下时触发（任务、原因）。从后台线程发出。</summary>
    public event Action<DownloadTask, string>? ResumeReset;

    private readonly HttpClient _http;
    private readonly DownloadEngine _engine;
    private readonly TorrentEngine _torrent;

    /// <summary>给「查看连接」窗口用。</summary>
    public TorrentEngine TorrentEngine => _torrent;
    private readonly object _gate = new();
    private readonly Dictionary<string, Runner> _running = new();
    private readonly List<DownloadTask> _pending = new();
    private readonly System.Threading.Timer _ticker;
    private int _tickCount;

    private sealed class Runner
    {
        public required DownloadTask Task { get; init; }
        public CancellationTokenSource Cts { get; } = new();
        public Task? Job { get; set; }

        /// <summary>后台线程还在收尾时用户点了"继续"，等它退出后立刻重新排队。</summary>
        public bool Restart { get; set; }
    }

    public TaskManager(AppSettings settings)
    {
        Settings = settings;

        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            MaxConnectionsPerServer = 128,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = true
        };

        NetProxy.Apply(handler, settings);

        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _engine = new DownloadEngine(_http)
        {
            ResumeReset = (task, reason) => { try { ResumeReset?.Invoke(task, reason); } catch { } }
        };

        _torrent = new TorrentEngine { ListenPort = settings.TorrentPort };

        Limiter.BytesPerSecond = Settings.EffectiveSpeedLimit();
        _ticker = new System.Threading.Timer(_ => Tick(), null, 500, 500);
    }

    public void ApplySettings()
    {
        Limiter.BytesPerSecond = Settings.EffectiveSpeedLimit();
        _torrent.ListenPort = Settings.TorrentPort;
        _ = _torrent.ApplySettingsAsync(Settings);
        Pump();
    }

    public void Start(DownloadTask task)
    {
        if (task.State == TaskState.Completed) return;

        lock (_gate)
        {
            if (_running.TryGetValue(task.Id, out var running))
            {
                // 正在收尾：记下来，等它退出后立即重新开始，避免"点继续没反应"
                running.Restart = true;
                task.Error = null;
                return;
            }

            if (_pending.Contains(task)) return;

            task.Error = null;
            task.State = TaskState.Queued;
            _pending.Add(task);
        }

        Pump();
    }

    public void Pause(DownloadTask task)
    {
        if (task.State == TaskState.Seeding)
        {
            // 做种任务不在 _running 里，得单独停
            task.State = TaskState.Completed;
            task.UploadSpeed = 0;
            _ = _torrent.StopSeedingAsync(task.Id);
            TaskMeta.Save(task);
            return;
        }

        lock (_gate)
        {
            if (_pending.Remove(task))
            {
                task.State = TaskState.Paused;
                task.Speed = 0;
                TaskMeta.Save(task);
                return;
            }

            if (_running.TryGetValue(task.Id, out var runner))
                runner.Cts.Cancel();
        }
    }

    public void PauseAll()
    {
        lock (_gate)
        {
            foreach (var task in _pending)
            {
                task.State = TaskState.Paused;
                task.Speed = 0;
                TaskMeta.Save(task);
            }
            _pending.Clear();
            foreach (var runner in _running.Values)
                runner.Cts.Cancel();
        }

        foreach (var task in Tasks.ToArray())
        {
            if (task.State == TaskState.Seeding) Pause(task);
        }
    }

    public void StartAll()
    {
        foreach (var task in Tasks.ToArray())
        {
            // Held 也要算进来：「加入队列」攒下的任务，点「全部开始」就是让它们跑起来
            if (task.State is TaskState.Held or TaskState.Paused or TaskState.Failed or TaskState.Queued)
                Start(task);
        }
    }

    public bool IsRunning(DownloadTask task)
    {
        lock (_gate) return _running.ContainsKey(task.Id);
    }

    /// <summary>
    /// 给还没探测过大小的排队任务补一次探测（只发 Range 0-0 / HEAD，不下正文）。
    /// 队列预估要靠文件大小才算得出"还要多久"，不然状态栏只能显示个数量。
    /// </summary>
    public async Task ProbeQueuedSizesAsync(CancellationToken ct = default)
    {
        // 只补 Held：那是用户主动攒着、"Pump" 不会去碰的任务，不探就永远不知道多大。
        // Queued 是调度器马上要挑走的，RunCoreAsync 自己会探一次——这里再探就是白跑一趟。
        var todo = Tasks
            .Where(t => t.State == TaskState.Held && t.TotalBytes <= 0)
            .ToList();

        foreach (var task in todo)
        {
            if (ct.IsCancellationRequested) return;
            if (task.State != TaskState.Held) continue;

            try
            {
                var info = await HttpProbe.ProbeAsync(_http, Settings, task.Url, ct, task.Context);

                if (info.Length > 0)
                {
                    task.TotalBytes = info.Length;
                    TaskMeta.Save(task);
                }
            }
            catch
            {
                // 探测失败不影响排队，真正开始时引擎自己还会再探一次
            }

            try { await Task.Delay(150, ct); } catch { return; }
        }
    }

    /// <summary>
    /// 改多文件种子的选择：任务正在跑就立即改优先级，没跑就存下来等下次开始。
    /// 返回 true 表示已经在跑、改动立即生效。
    /// </summary>
    public async Task<bool> UpdateTorrentSelectionAsync(DownloadTask task, List<string>? selected)
    {
        task.SelectedFiles = selected is { Count: > 0 } ? selected : null;
        TaskMeta.Save(task);

        if (!_torrent.TryGetManager(task.Id, out var manager)) return false;

        var torrent = manager.Torrent;
        if (torrent == null) return false;

        await TorrentEngine.ApplySelectionAsync(task, torrent, manager);
        return true;
    }

    /// <summary>移除任务；deleteFiles 为 true 时同时删除 .part、断点信息和成品文件。</summary>
    public async Task RemoveAsync(DownloadTask task, bool deleteFiles)
    {
        Pause(task);

        if (task.Kind == TaskKind.Torrent)
            await _torrent.StopSeedingAsync(task.Id);

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 8000 && IsRunning(task))
            await Task.Delay(50);

        try { Tasks.Remove(task); } catch { }

        if (deleteFiles) DeleteFiles(task);
    }

    public static void DeleteFiles(DownloadTask task)
    {
        if (task.Kind == TaskKind.Torrent)
        {
            TorrentEngine.DeleteResumeData(task);
            TorrentEngine.DeleteMetadataCopy(task);
            DeleteTorrentData(task);
            return;
        }

        if (string.IsNullOrEmpty(task.FilePath)) return;

        TryDelete(FileNaming.PartPath(task.FilePath));
        TryDelete(FileNaming.MetaPath(task.FilePath));
        TryDelete(task.FilePath);
    }

    /// <summary>删掉 BT 任务的落点（文件或整个种子目录），限定在目标目录内。</summary>
    private static void DeleteTorrentData(DownloadTask task)
    {
        var path = task.FilePath;
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            var root = Path.GetFullPath(task.TargetFolder);
            var full = Path.GetFullPath(path);

            // 只肯删自己保存目录里的东西，防止种子名做手脚把别处删了
            if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                                 StringComparison.OrdinalIgnoreCase))
                return;

            if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
            else if (File.Exists(full)) File.Delete(full);
        }
        catch
        {
            // 文件被占用就留着，下次再删
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public void Shutdown()
    {
        List<Runner> runners;
        lock (_gate)
        {
            foreach (var task in _pending)
            {
                task.State = TaskState.Paused;
                TaskMeta.Save(task);
            }
            _pending.Clear();
            runners = _running.Values.ToList();
            foreach (var runner in runners)
                runner.Cts.Cancel();
        }

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5000 && runners.Any(r => r.Job is { IsCompleted: false }))
            Thread.Sleep(50);

        foreach (var runner in runners)
            TaskMeta.Save(runner.Task);
    }

    private void Pump()
    {
        // 兜底：Tasks 是 ObservableCollection，UI 线程随时可能动它，而这里可能在后台线程跑。
        // 上面拷快照已经堵掉了已知的那种竞态，但没法保证堵干净。
        // 一旦这里抛出去，异常会顺着 RunCoreAsync 的 finally 逃掉，之后没人再调 Pump——
        // 队列就永久停摆，而界面上每个任务都显示得很正常，极难排查。
        // 所以宁可这一轮不启动，也不能让调度器瘫掉：下一个任务结束时还会再调一次。
        try
        {
            lock (_gate)
            {
                var limit = Math.Max(1, Settings.MaxConcurrentTasks);
                if (_running.Count >= limit || _pending.Count == 0) return;

                // 按任务列表里的显示顺序取，而不是加入顺序——
                // 这样用户在界面上把某个任务上移/置顶之后，下一个开始的就是它。
                //
                // 拷一次快照再用，既避免读写 Count/索引之间的中间态，又省掉 O(n²) 的 IndexOf。
                DownloadTask[] snapshot;
                try { snapshot = Tasks.ToArray(); }
                catch { snapshot = _pending.ToArray(); }

                var order = new Dictionary<DownloadTask, int>(snapshot.Length);
                for (var i = 0; i < snapshot.Length; i++) order.TryAdd(snapshot[i], i);

                while (_running.Count < limit && _pending.Count > 0)
                {
                    // IndexOf 可能撞上 UI 线程正在 Move 的中间态返回 -1，那种排到最后别抢跑。
                    var task = _pending
                        .OrderBy(t => order.TryGetValue(t, out var i) ? i : int.MaxValue)
                        .First();
                    _pending.Remove(task);

                    var runner = new Runner { Task = task };
                    _running[task.Id] = runner;
                    runner.Job = RunCoreAsync(task, runner);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[Pump] " + ex);
        }
    }

    private async Task RunCoreAsync(DownloadTask task, Runner runner)
    {
        var ct = runner.Cts.Token;

        try
        {
            task.State = TaskState.Probing;

            // 任务自己设了限速就给它单独一个桶，跟别的任务互不影响；否则共用全局桶
            var limiter = task.SpeedLimitKB > 0
                ? new RateLimiter { BytesPerSecond = task.SpeedLimitKB * 1024L }
                : Limiter;

            // 占住目标路径。同一时刻两个任务用同一个 .part 会互相写坏：
            // EnsureUnique 只看磁盘，而 .part 是开跑之后才建的，批量建任务时全都会拿到同一个名字。
            if (!string.IsNullOrEmpty(task.FilePath))
                task.FilePath = FileNaming.Reserve(task.FilePath);

            if (task.Kind == TaskKind.Torrent)
                await _torrent.RunAsync(task, Settings, ct);
            else
                await _engine.RunAsync(task, Settings, limiter, ct);

            // 做种是后台跑的：数据已经下完，但任务保持"做种中"，用户能看到上传速度和分享率
            task.Speed = 0;
            task.CompletedAt = DateTime.Now;
            task.State = task.Kind == TaskKind.Torrent && _torrent.IsSeeding(task.Id)
                ? TaskState.Seeding
                : TaskState.Completed;
            TaskMeta.Save(task);

            try { TaskCompleted?.Invoke(task); } catch { }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            task.State = TaskState.Paused;
            task.Speed = 0;
            TaskMeta.Save(task);
        }
        catch (DiskFullException ex)
        {
            // 磁盘写满不是"下载失败"：.part 还完整躺着，用户腾出空间点继续就能接着下。
            // 判成失败会让人以为文件废了，得从头再来。
            task.State = TaskState.Paused;
            task.Speed = 0;
            task.Error = ex.Message;
            TaskMeta.Save(task);

            try { TaskFailed?.Invoke(task); } catch { }
        }
        catch (Exception ex)
        {
            task.State = TaskState.Failed;
            task.Speed = 0;
            task.Error = ex.Message;
            TaskMeta.Save(task);

            try { TaskFailed?.Invoke(task); } catch { }
        }
        finally
        {
            // 这个 finally 跑在后台线程，抛出去就是一个没人观察的 faulted Task：
            // 任务已经不在 _running 里了，但队列也不会再前进，而且没有任何提示。
            // 整段包住，收尾本身绝不能失败。
            try
            {
                var restart = false;

                // 路径占用必须在这里放开，否则下一次下载会被迫改名
                FileNaming.Release(task.FilePath);

                lock (_gate)
                {
                    _running.Remove(task.Id);
                    if (runner.Restart)
                    {
                        runner.Restart = false;
                        restart = true;
                    }
                }

                Pump();

                if (restart) Start(task);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[RunCoreAsync.finally] " + ex);
            }
        }
    }

    private void Tick()
    {
        try
        {
            List<Runner> runners;
            lock (_gate) runners = _running.Values.ToList();

            double total = 0;
            foreach (var runner in runners)
            {
                runner.Task.Tick(0.5);
                if (runner.Task.State == TaskState.Downloading)
                    total += runner.Task.Speed;
            }

            // 做种不在 _running 里，单独扫一遍（没有做种任务时连拷贝都不做）
            foreach (var task in _torrent.SeederCount > 0 ? Tasks.ToArray() : Array.Empty<DownloadTask>())
            {
                if (task.State != TaskState.Seeding) continue;

                if (_torrent.TryGetSeedInfo(task.Id, out var uploadRate, out var ratio))
                {
                    task.UploadSpeed = uploadRate;
                    task.SeedRatio = ratio;
                }
                else
                {
                    // 策略到期或用户停了：回到已完成
                    task.UploadSpeed = 0;
                    task.State = TaskState.Completed;
                }
            }

            TotalSpeed = total;
            _tickCount++;

            // 限速时段：每分钟对一次，跨进/跨出时段时自动切换限额
            if (_tickCount % 120 == 0)
            {
                var limit = Settings.EffectiveSpeedLimit();
                if (Math.Abs(Limiter.BytesPerSecond - limit) > 1)
                    Limiter.BytesPerSecond = limit;
            }

            if (_tickCount % 4 == 0)
            {
                foreach (var runner in runners)
                {
                    if (runner.Task.State == TaskState.Downloading)
                        TaskMeta.Save(runner.Task);
                }
            }
        }
        catch
        {
            // 定时器线程上的异常不能外抛
        }
    }

    /// <summary>
    /// 还有任务在排队、探测或下载中。
    /// 手动暂存（Held）和用户自己按的暂停不算——那说明当前没打算让它跑。
    /// </summary>
    public bool HasActiveDownload()
    {
        // 同样要防 UI 线程同时增删：这里可能在关机的回调里被后台线程调到
        try
        {
            return Tasks.Any(t => t.State is TaskState.Queued or TaskState.Probing or TaskState.Downloading);
        }
        catch
        {
            // 读不出来就当还有活跃任务，宁可别关机也别误关
            return true;
        }
    }

    /// <summary>恢复上次的任务列表时整理状态。</summary>
    public static void Normalize(DownloadTask task)
    {
        if (task.Kind == TaskKind.Torrent)
        {
            // 做种是进程内的后台会话，重启后已经不存在了，直接算完成
            if (task.State == TaskState.Seeding)
                task.State = TaskState.Completed;

            // BT 的进度来自位图，存档里的 DownloadedBytes 就是上次暂停时的值
            if (task.State is TaskState.Downloading or TaskState.Probing or TaskState.Queued)
                task.State = TaskState.Paused;

            if (task.State == TaskState.Completed &&
                !string.IsNullOrEmpty(task.FilePath) &&
                !File.Exists(task.FilePath) &&
                !Directory.Exists(task.FilePath))
            {
                task.State = TaskState.Failed;
                task.Error = "文件已被移动或删除";
            }

            return;
        }

        // HLS/DASH 没有分段记录，已下载字节数直接沿用存档里的值
        if (task.Mode == DownloadMode.Http || task.Segments.Count > 0)
            task.DownloadedBytes = task.Segments.Sum(s => s.Done);

        if (task.Segments.Count > 0 && task.Segments.All(s => s.Length > 0 && s.Done >= s.Length) && task.TotalBytes > 0)
            task.DownloadedBytes = task.TotalBytes;

        if (task.State == TaskState.Completed && task.TotalBytes > 0)
            task.DownloadedBytes = task.TotalBytes;

        if (task.State is TaskState.Downloading or TaskState.Probing or TaskState.Queued)
            task.State = TaskState.Paused;

        if (task.State == TaskState.Completed && !File.Exists(task.FilePath))
        {
            task.State = TaskState.Failed;
            task.Error = "文件已被移动或删除";
        }
    }

    public void Dispose()
    {
        try { _ticker.Dispose(); } catch { }
        try { _http.Dispose(); } catch { }
        try { _torrent.Dispose(); } catch { }
    }
}
