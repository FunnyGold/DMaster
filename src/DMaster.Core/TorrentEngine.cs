using System.Net.Sockets;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Connections;
using MonoTorrent.Connections.Tracker;
using MonoTorrent.Trackers;

namespace DMaster.Core;

/// <summary>
/// 第二种下载引擎：BitTorrent。和 DownloadEngine 平行，由 TaskManager 按任务的 Kind 分派。
///
/// 设计上刻意保持"一个任务一个 TorrentManager"，暂停/继续的语义和 HTTP 任务一致：
/// TaskManager 取消 CancellationToken → 这里暂停并把 fast-resume 位图写盘 → 下次启动直接续上。
/// </summary>
public sealed class TorrentEngine : IDisposable
{
    private readonly object _gate = new();
    private ClientEngine? _engine;
    private readonly Dictionary<string, TorrentManager> _managers = new();
    private readonly List<SeederSession> _seeders = new();
    private bool _disposed;

    /// <summary>监听端口，由设置下发。</summary>
    public int ListenPort { get; set; } = 51413;

    /// <summary>下载中每秒轮询一次的间隔。</summary>
    private const int PollMs = 500;

    // ---------- 对外：种子信息 ----------

    /// <summary>读取 .torrent 的元信息，建任务时用来填名字/大小/infohash。</summary>
    public static TorrentInfo Inspect(string torrentPath)
    {
        var torrent = Torrent.Load(torrentPath);

        var problem = Validate(torrent);
        if (problem != null) throw new InvalidOperationException(problem);

        var files = torrent.Files
            .Select(f => new TorrentFileEntry(f.Path, f.Length))
            .ToList();

        return new TorrentInfo(torrent.Name, torrent.Size, torrent.InfoHashes.V1?.ToHex() ?? "", files);
    }

    // ---------- 对外：跑任务 ----------

    /// <summary>磁力链：只解析出 infohash，大小和名字要等元数据。</summary>
    public static string ParseMagnet(string magnet)
    {
        var link = MagnetLink.Parse(magnet);
        return link.InfoHashes.V1?.ToHex() ?? "";
    }

    /// <summary>把任务跑到完成；取消时暂停并保存断点，然后抛 OperationCanceledException 交给 TaskManager。</summary>
    public async Task RunAsync(DownloadTask task, AppSettings settings, CancellationToken ct)
    {
        var engine = EnsureEngine(settings);
        var saveDir = FolderRouter.Resolve(settings, task);
        Directory.CreateDirectory(saveDir);

        var torrentSettings = new TorrentSettingsBuilder
        {
            AllowDht = settings.TorrentDht && settings.BtProxyMode == TorrentProxyMode.None,
            AllowPeerExchange = settings.TorrentPex,
            MaximumConnections = 60,
            MaximumUploadRate = task.UploadLimitKB > 0
                ? task.UploadLimitKB * 1024
                : (settings.TorrentUploadLimitKB > 0 ? settings.TorrentUploadLimitKB * 1024 : 0)
        }.ToSettings();

        var useFile = !string.IsNullOrEmpty(task.TorrentPath) && File.Exists(task.TorrentPath);

        TorrentManager manager;
        Torrent torrent;
        var keepSeeding = false;

        if (useFile)
        {
            torrent = await Torrent.LoadAsync(task.TorrentPath!);
            var problem = Validate(torrent);
            if (problem != null) throw new InvalidOperationException(problem);

            manager = await engine.AddAsync(torrent, saveDir, torrentSettings);
            lock (_gate) _managers[task.Id] = manager;
            AttachHealthLoop(task, manager);

            await AppendTrackersAsync(manager, null, settings);

            if (task.SelectedFiles is { Count: > 0 }) await ApplySelectionAsync(task, torrent, manager);
        }
        else
        {
            // 磁力链：先只要元数据，拿到之后再做安全检查、才知道名字和大小
            var magnetText = !string.IsNullOrWhiteSpace(task.Magnet) ? task.Magnet! : task.Url;
            var magnet = MagnetLink.Parse(magnetText);
            task.InfoHash ??= magnet.InfoHashes.V1?.ToHex();

            manager = await engine.AddAsync(magnet, saveDir, torrentSettings);
            lock (_gate) _managers[task.Id] = manager;
            AttachHealthLoop(task, manager);

            await AppendTrackersAsync(manager, magnet, settings);

            task.State = TaskState.Probing;

            try
            {
                await manager.StartAsync();

                using var metaTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                metaTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TorrentMetadataTimeoutSeconds, 30, 3600)));

                try
                {
                    await manager.WaitForMetadataAsync(metaTimeout.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new InvalidOperationException("获取种子信息超时：没有找到做种的对等体（检查 DHT 或 tracker）。");
                }

                torrent = manager.Torrent ?? throw new InvalidOperationException("种子元数据不完整。");

                var problem = Validate(torrent);
                if (problem != null) throw new InvalidOperationException(problem);

                if (task.SelectedFiles is { Count: > 0 }) await ApplySelectionAsync(task, torrent, manager);

                // 元数据落到我们自己的目录：下一次启动直接按 .torrent 走，
                // 不用再去 DHT/tracker 里重新找一遍（找不到对等体时会干等 3 分钟）。
                task.TorrentFileCount = torrent.Files.Count;

                PersistMetadata(task, manager);

                // 元数据到手后先停一下，好让下面的"加载断点 → 启动"走同一条路
                await manager.StopAsync(TimeSpan.FromSeconds(2));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await PauseAndSaveAsync(manager, task);
                throw;
            }
        }

        try
        {
            // 名字和落点：单文件是文件本身，多文件是 <保存目录>/<种子名> 目录
            task.TorrentName = torrent.Name;
            task.FilePath = Path.Combine(saveDir, torrent.Name);

            // 有勾选就只算勾选部分的大小（别被下面这行覆盖回去）
            if (task.SelectedFiles is { Count: > 0 } pickedFiles)
            {
                var wantedFiles = new HashSet<string>(pickedFiles, StringComparer.OrdinalIgnoreCase);
                task.TotalBytes = torrent.Files.Where(f => wantedFiles.Contains(f.Path)).Sum(f => f.Length);
            }
            else
            {
                task.TotalBytes = torrent.Size;
            }

            // fast resume：有上次的位图就直接续，省掉几十分钟的全量重算
            var resumePath = ResumePath(task);
            if (File.Exists(resumePath) && FastResume.TryLoad(resumePath, out var fastResume))
            {
                try
                {
                    await manager.LoadFastResumeAsync(fastResume);
                }
                catch (ArgumentException)
                {
                    // hybrid 种子（v1+v2 双 hash）存下来的位图带的 hash 组合和当前种子对不上，
                    // 直接喂进去会判"不匹配"。位图本身是按片记的，只要片数一致，
                    // 用当前种子的 InfoHashes 重包一遍就能继续用，省掉全量重算。
                    var recovered = false;

                    if (fastResume.Bitfield.Length == torrent.PieceCount)
                    {
                        try
                        {
                            var rewrapped = new FastResume(torrent.InfoHashes, fastResume.Bitfield, fastResume.UnhashedPieces);
                            await manager.LoadFastResumeAsync(rewrapped);
                            recovered = true;
                        }
                        catch (ArgumentException)
                        {
                            // 位图本身对不上，只能重算
                        }
                    }

                    if (!recovered)
                        task.ResumeNote = "断点信息与种子不匹配，正在重新校验";
                }
            }

            task.State = TaskState.Downloading;
            await manager.StartAsync();

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    UpdateTask(task, manager);

                    if (manager.Complete)
                    {
                        task.DownloadedBytes = task.TotalBytes;

                        // 已经下完了，断点位图没用了；不删的话 data\torrent-resume 会一直攒
                        try { File.Delete(ResumePath(task)); } catch { }

                        if (settings.TorrentSeedMode != SeedMode.Off)
                        {
                            // 数据下完：任务照常报"完成"，做种在后台单独跑，不拖住通知和自动清理
                            keepSeeding = true;
                            StartSeeding(task, manager, settings, torrent.Size);
                        }
                        else
                        {
                            await manager.StopAsync();
                        }

                        return;
                    }

                    await Task.Delay(PollMs, ct);
                }
            }
            catch (OperationCanceledException)
            {
                await PauseAndSaveAsync(manager, task);
                throw;
            }
        }
        finally
        {
            lock (_gate) _managers.Remove(task.Id);

            // 做种中的 manager 交给后台会话管，这里不能停
            if (!keepSeeding)
            {
                try { await manager.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
                try { await engine.RemoveAsync(manager); } catch { }
            }
        }
    }

    /// <summary>删除任务时把断点位图一起清掉。</summary>
    public static void DeleteResumeData(DownloadTask task)
    {
        try
        {
            var path = ResumePath(task);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    /// <summary>删除我们自己存的磁力链元数据副本。</summary>
    public static void DeleteMetadataCopy(DownloadTask task)
    {
        try
        {
            var name = string.IsNullOrEmpty(task.InfoHash) ? task.Id : task.InfoHash!;
            var path = Path.Combine(DataPaths.Dir, "torrent-meta", name + ".torrent");
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    public static string ResumePath(DownloadTask task)
        => Path.Combine(DataPaths.Dir, "torrent-resume", task.Id + ".fresume");

    // ---------- 内部 ----------

    private static EngineSettings BuildSettings(AppSettings settings)
    {
        var builder = new EngineSettingsBuilder
        {
            AllowPortForwarding = false,
            AllowLocalPeerDiscovery = settings.TorrentLpd,
            DhtEndPoint = settings.TorrentDht && settings.BtProxyMode == TorrentProxyMode.None
                ? new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0)
                : null,
            AutoSaveLoadDhtCache = settings.TorrentDht && settings.BtProxyMode == TorrentProxyMode.None,
            AutoSaveLoadFastResume = false,
            CacheDirectory = Path.Combine(DataPaths.Dir, "torrent-cache"),
            MaximumConnections = 150,
            DiskCacheBytes = 32 * 1024 * 1024
        };

        var port = Math.Clamp(settings.TorrentPort, 1024, 65535);
        builder.ListenEndPoints["ipv4"] = new System.Net.IPEndPoint(System.Net.IPAddress.Any, port);
        builder.ReportedListenEndPoints.Clear();

        // 连接加密：默认「优先加密、允许明文兜底」；勾了「仅加密」就把 PlainText 去掉。
        builder.AllowedEncryption = settings.TorrentEncryptOnly
            ? new List<EncryptionType> { EncryptionType.RC4Header, EncryptionType.RC4Full }
            : new List<EncryptionType> { EncryptionType.RC4Header, EncryptionType.RC4Full, EncryptionType.PlainText };

        CoreLog.Note("[bt] 连接加密允许：" + string.Join(", ", builder.AllowedEncryption));

        return builder.ToSettings();
    }

    private ClientEngine EnsureEngine(AppSettings settings)
    {
        lock (_gate)
        {
            if (_engine != null) return _engine;

            try
            {
                _engine = new ClientEngine(BuildSettings(settings), BuildFactories(settings));
            }
            catch (Exception ex)
            {
                // 最常见的原因是端口被别的程序占了（或被防火墙拦），给一句能指导操作的提示
                throw new InvalidOperationException(
                    $"BT 引擎启动失败：端口 {Math.Clamp(settings.TorrentPort, 1024, 65535)} 可能已被占用，" +
                    $"请到「设置 → BitTorrent」换一个端口（{ex.Message}）", ex);
            }

            return _engine;
        }
    }

    /// <summary>
    /// 给新任务补 tracker：设置里配置的列表 +（可选）磁力链 URL 自带的 tr= 参数。
    /// 失败只忽略，不影响下载本身。
    /// </summary>
    private static async Task AppendTrackersAsync(TorrentManager manager, MagnetLink? magnet, AppSettings settings)
    {
        var wanted = new List<string>();

        if (settings.TorrentAutoUrlTrackers && magnet != null)
            wanted.AddRange(magnet.AnnounceUrls.Select(u => u.ToString()));

        var manualCount = 0;

        if (!string.IsNullOrWhiteSpace(settings.TorrentAutoTrackers))
        {
            var manual = settings.TorrentAutoTrackers
                .Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .ToList();

            manualCount = manual.Count;
            wanted.AddRange(manual);
        }

        var fromUrl = 0;

        if (!string.IsNullOrWhiteSpace(settings.TorrentTrackerListUrl))
        {
            var fetched = await TrackerListSource.GetAsync(settings.TorrentTrackerListUrl);
            fromUrl = fetched.Count;
            wanted.AddRange(fetched);
        }

        if (wanted.Count == 0) return;

        CoreLog.Note($"[bt] 附加 trackers：手动 {manualCount} 个，网址 {fromUrl} 个，合计候选 {wanted.Count} 个");

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (manager.Torrent != null)
                foreach (var url in manager.Torrent.AnnounceUrls)
                {
                    var text = url?.ToString();
                    if (!string.IsNullOrEmpty(text)) existing.Add(text);
                }
        }
        catch { }

        var added = 0;

        foreach (var raw in wanted.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (existing.Contains(raw)) continue;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) continue;
            if (uri.Scheme is not ("http" or "https" or "udp")) continue;

            try
            {
                await manager.TrackerManager.AddTrackerAsync(uri);
                added++;
            }
            catch (Exception ex)
            {
                CoreLog.Note($"[warn] 附加 tracker 失败 {uri}：{ex.Message}");
            }
        }

        CoreLog.Note($"[bt] 附加 trackers：候选 {wanted.Count}，实际加入 {added}");
    }

    /// <summary>一条连接（给「查看连接」窗口用）。</summary>
    public sealed record PeerSnapshot(
        string Address, int Port, string Client, string Direction, string Encryption,
        bool IsSeeder, bool IsChoking, bool AmInterested,
        double ProgressPercent, long DownloadSpeed, long UploadSpeed);

    /// <summary>取某个 BT 任务当前已连接的 peer 快照；任务不在跑就返回空。</summary>
    public async Task<IReadOnlyList<PeerSnapshot>> GetPeerSnapshotsAsync(string taskId)
    {
        if (!TryGetManager(taskId, out var manager)) return Array.Empty<PeerSnapshot>();

        try
        {
            var peers = await manager.GetPeersAsync();

            return peers
                .Where(p => p.IsConnected)
                .Select(p => new PeerSnapshot(
                    p.Uri.Host,
                    p.Uri.Port,
                    p.ClientApp.ToString(),
                    p.ConnectionDirection.ToString().Replace("Incoming", "入站").Replace("Outgoing", "出站"),
                    p.EncryptionType.ToString(),
                    p.IsSeeder,
                    p.IsChoking,
                    p.AmInterested,
                    p.BitField?.PercentComplete ?? 0,
                    p.Monitor?.DownloadRate ?? 0,
                    p.Monitor?.UploadRate ?? 0))
                .ToList();
        }
        catch
        {
            return Array.Empty<PeerSnapshot>();
        }
    }
    /// <summary>
    /// 给引擎装「BitTorrent 专用代理」：peer 的 TCP 连接走 CONNECT/SOCKS5，
    /// tracker / webseed 的 HTTP 走 HttpClient 的代理。没启用代理就用默认工厂。
    /// </summary>
    private static Factories BuildFactories(AppSettings settings)
    {
        if (settings.BtProxyMode == TorrentProxyMode.None) return Factories.Default;

        CoreLog.Note($"[proxy] 引擎装配代理：mode={settings.BtProxyMode} pac={settings.BtProxyPacUrl}");

        var resolver = new TorrentProxyResolver(settings.BtProxyMode, settings.BtProxyPacUrl);
        var webProxy = new TorrentProxyWebProxy(resolver);

        HttpClient CreateClient(AddressFamily family) => new(new SocketsHttpHandler
        {
            Proxy = webProxy,
            UseProxy = true,
            ConnectTimeout = TimeSpan.FromSeconds(20)
        });

        // tracker 的 HTTP 请求也要走代理：默认 tracker 工厂用的是 Default 实例的 HttpClient，
        // 不会继承 WithHttpClientCreator，所以这里显式重建 Tracker。
        return Factories.Default
            .WithSocketConnectorCreator(() => new ProxySocketConnector(resolver))
            .WithHttpClientCreator(CreateClient)
            .WithTrackerCreator("http", uri => new Tracker(
                new HttpTrackerConnection(uri, CreateClient, AddressFamily.InterNetwork)))
            .WithTrackerCreator("https", uri => new Tracker(
                new HttpTrackerConnection(uri, CreateClient, AddressFamily.InterNetwork)));
    }

    /// <summary>定期 scrape tracker，把做种数/下载者数写到任务行（健康度）。</summary>
    private void AttachHealthLoop(DownloadTask task, TorrentManager manager)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(40));

                while (true)
                {
                    if (!TryGetManager(task.Id, out var current) || !ReferenceEquals(current, manager)) return;
                    if (manager.State is TorrentState.Stopped or TorrentState.Paused) return;

                    var health = await ScrapeHealthAsync(manager);
                    if (health is { } value) task.UpdateHealth(value.Seeders, value.Leechers);

                    await Task.Delay(TimeSpan.FromMinutes(5));
                }
            }
            catch
            {
                // 健康度拿不到不影响下载
            }
        });
    }

    private static async Task<(int Seeders, int Leechers)?> ScrapeHealthAsync(TorrentManager manager)
    {
        var hash = manager.InfoHashes.V1 ?? manager.InfoHashes.V2;
        if (hash == null) return null;

        // 先用已有的 scrape 结果（引擎自己 announce 时偶尔会带上）
        foreach (var tier in manager.TrackerManager.Tiers)
        {
            if (tier.ScrapeInfo is { Count: > 0 } cached && cached.TryGetValue(hash, out var cachedInfo))
                return (cachedInfo.Complete, cachedInfo.Incomplete);
        }

        // 再挑几个 HTTP tracker 直接 scrape：逐个带 8 秒超时，
        // 不走 TrackerManager.ScrapeAsync（它会等全部 140 个 tracker，可能卡很久）。
        var tried = 0;

        foreach (var tier in manager.TrackerManager.Tiers)
        {
            foreach (var tracker in tier.Trackers)
            {
                if (++tried > 8) return null;

                if (!tracker.CanScrape) continue;
                if (tracker.Uri.Scheme is not ("http" or "https")) continue;

                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    var response = await tracker.ScrapeAsync(new ScrapeRequest(manager.InfoHashes), cts.Token);

                    if (response.ScrapeInfo.TryGetValue(hash, out var info))
                    {
                        CoreLog.Note($"[health] {tracker.Uri.Host}：{info.Complete}/{info.Incomplete}");
                        return (info.Complete, info.Incomplete);
                    }
                }
                catch
                {
                    // 这个 tracker 不行就换下一个
                }
            }
        }

        return null;
    }
    /// <summary>单独改某个任务的上传限速（KB/s，0 = 跟随全局）。</summary>
    public async Task SetUploadLimitAsync(DownloadTask task, int kb)
    {
        task.UploadLimitKB = Math.Max(0, kb);
        task.RefreshSubText();

        if (!TryGetManager(task.Id, out var manager)) return;

        var current = manager.Settings;

        var updated = new TorrentSettingsBuilder
        {
            AllowDht = current.AllowDht,
            AllowPeerExchange = current.AllowPeerExchange,
            AllowInitialSeeding = current.AllowInitialSeeding,
            CreateContainingDirectory = current.CreateContainingDirectory,
            MaximumConnections = current.MaximumConnections,
            MaximumDownloadRate = current.MaximumDownloadRate,
            MaximumUploadRate = kb > 0 ? kb * 1024 : 0,
            RequirePeerIdToMatch = current.RequirePeerIdToMatch,
            UploadSlots = current.UploadSlots
        }.ToSettings();

        await manager.UpdateSettingsAsync(updated);
    }

    private static async Task PauseAndSaveAsync(TorrentManager manager, DownloadTask task)
    {
        try
        {
            await manager.PauseAsync();

            var resume = await manager.SaveFastResumeAsync();
            var path = ResumePath(task);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, resume.Encode());
        }
        catch
        {
            // 保存断点失败不影响"暂停"这个动作本身
        }
    }

    /// <summary>正在跑的 manager（做种中的也算），改文件选择时要用。</summary>
    public bool TryGetManager(string taskId, out TorrentManager manager)
    {
        lock (_gate)
        {
            if (_managers.TryGetValue(taskId, out manager!)) return true;

            var seeder = _seeders.FirstOrDefault(s => s.TaskId == taskId);
            manager = seeder?.Manager!;
            return seeder != null;
        }
    }

    /// <summary>
    /// 多文件种子：按选择设置每个文件的优先级（勾上 → Normal，没勾 → 不下载），
    /// 并把任务总大小改成勾选部分的和。
    /// </summary>
    public static async Task ApplySelectionAsync(DownloadTask task, Torrent torrent, TorrentManager manager)
    {
        if (torrent.Files.Count <= 1) return;

        var selected = task.SelectedFiles;
        var wanted = selected is { Count: > 0 }
            ? new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase)
            : null;

        for (var i = 0; i < torrent.Files.Count && i < manager.Files.Count; i++)
        {
            var isWanted = wanted == null || wanted.Contains(torrent.Files[i].Path);
            await manager.SetFilePriorityAsync(manager.Files[i], isWanted ? Priority.Normal : Priority.DoNotDownload);
        }

        task.TotalBytes = wanted == null
            ? torrent.Size
            : torrent.Files.Where(f => wanted.Contains(f.Path)).Sum(f => f.Length);
    }

    private sealed class SeederSession
    {
        public required string TaskId { get; init; }
        public required TorrentManager Manager { get; init; }
        public required DateTime StartedAt { get; init; }
        public required long Size { get; init; }
        public CancellationTokenSource Cts { get; } = new();
    }

    /// <summary>当前有多少条任务在做种（Tick 用它决定要不要扫一遍任务列表）。</summary>
    public int SeederCount
    {
        get { lock (_gate) return _seeders.Count; }
    }

    /// <summary>这条任务是不是还在后台做种。</summary>
    public bool IsSeeding(string taskId)
    {
        lock (_gate) return _seeders.Any(s => s.TaskId == taskId);
    }

    /// <summary>做种中的上传速度 / 分享率，给界面用。</summary>
    public bool TryGetSeedInfo(string taskId, out long uploadRate, out double ratio)
    {
        lock (_gate)
        {
            var session = _seeders.FirstOrDefault(s => s.TaskId == taskId);
            if (session == null) { uploadRate = 0; ratio = 0; return false; }

            try
            {
                uploadRate = session.Manager.Monitor.UploadRate;
                var uploaded = session.Manager.Monitor.DataBytesSent;
                ratio = session.Size > 0 ? (double)uploaded / session.Size : 0;
            }
            catch
            {
                uploadRate = 0;
                ratio = 0;
            }

            return true;
        }
    }

    /// <summary>手动停止某条任务的做种（删除任务、或用户点暂停时调）。</summary>
    public async Task StopSeedingAsync(string taskId)
    {
        SeederSession? session;
        lock (_gate) session = _seeders.FirstOrDefault(s => s.TaskId == taskId);
        if (session == null) return;

        try { session.Cts.Cancel(); } catch { }

        // 给后台循环 3 秒收尾，超时也不阻塞调用方
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            lock (_gate) { if (!_seeders.Contains(session)) break; }
            await Task.Delay(100);
        }
    }

    /// <summary>设置改了之后尽量热更新：限速立即生效，端口/DHT 变动由引擎自己重绑。</summary>
    public async Task ApplySettingsAsync(AppSettings settings)
    {
        ListenPort = settings.TorrentPort;

        ClientEngine? engine;
        lock (_gate) engine = _engine;
        if (engine == null) return;

        try
        {
            await engine.UpdateSettingsAsync(BuildSettings(settings));
        }
        catch
        {
            // 热更新失败就等下次启动，不影响下载本身
        }
    }

    /// <summary>下载完成后按策略在后台做种；脱离任务生命周期，完成通知不受影响。</summary>
    private void StartSeeding(DownloadTask task, TorrentManager manager, AppSettings settings, long size)
    {
        var session = new SeederSession
        {
            TaskId = task.Id,
            Manager = manager,
            StartedAt = DateTime.Now,
            Size = size
        };

        lock (_gate) _seeders.Add(session);

        task.ResumeNote = settings.TorrentSeedMode == SeedMode.Ratio
            ? $"做种中（到分享率 {settings.TorrentSeedRatio:0.0} 停）"
            : $"做种中（{settings.TorrentSeedMinutes} 分钟后停）";

        _ = Task.Run(async () =>
        {
            try
            {
                while (!session.Cts.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), session.Cts.Token);

                    var uploaded = manager.Monitor.DataBytesSent;
                    var ratio = session.Size > 0 ? (double)uploaded / session.Size : 0;

                    var done = settings.TorrentSeedMode switch
                    {
                        SeedMode.Ratio => ratio >= settings.TorrentSeedRatio,
                        SeedMode.Time => (DateTime.Now - session.StartedAt).TotalMinutes >= settings.TorrentSeedMinutes,
                        _ => true
                    };

                    if (done) break;
                }
            }
            catch
            {
                // 取消或引擎已停，按结束处理
            }
            finally
            {
                try { await manager.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
                try { if (_engine != null) await _engine.RemoveAsync(manager); } catch { }
                lock (_gate) _seeders.Remove(session);
                try { task.ResumeNote = null; } catch { }
            }
        });
    }

    /// <summary>把磁力链换来的元数据存成 .torrent，并把任务改成"按文件"模式。</summary>
    private static void PersistMetadata(DownloadTask task, TorrentManager manager)
    {
        try
        {
            var source = manager.MetadataPath;
            if (string.IsNullOrEmpty(source) || !File.Exists(source)) return;

            var dir = Path.Combine(DataPaths.Dir, "torrent-meta");
            Directory.CreateDirectory(dir);

            var name = string.IsNullOrEmpty(task.InfoHash) ? task.Id : task.InfoHash!;
            var target = Path.Combine(dir, name + ".torrent");

            File.Copy(source, target, overwrite: true);
            task.TorrentPath = target;
        }
        catch
        {
            // 存不下就继续用磁力链跑，只是下次还要重新找元数据
        }
    }

    private static void UpdateTask(DownloadTask task, TorrentManager manager)
    {
        var total = (long)task.TotalBytes;
        if (total > 0)
        {
            var done = (long)(manager.Progress / 100.0 * total);
            if (done > task.DownloadedBytes) task.DownloadedBytes = done;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_gate)
        {
            foreach (var seeder in _seeders) { try { seeder.Cts.Cancel(); } catch { } }
            _seeders.Clear();
        }

        try { _engine?.Dispose(); } catch { }
        _engine = null;
    }

    // ---------- 安全闸门 ----------

    /// <summary>
    /// MonoTorrent 自己会拦 `..`、绝对路径和冒号，但**不拦 Windows 设备名**
    /// （CON.txt 会被当成控制台设备，写进去等于丢数据），所以这里补一层。
    /// </summary>
    public static string? Validate(Torrent torrent)
    {
        if (torrent.Files.Count == 0) return "种子不含任何文件";
        if (torrent.Files.Count > 5000) return $"文件数过多（{torrent.Files.Count}）";

        if (!SafeSegment(torrent.Name, out var nameError))
            return $"种子名不安全：{nameError}";

        foreach (var file in torrent.Files)
        {
            foreach (var segment in file.Path.Split('/', '\\'))
            {
                if (!SafeSegment(segment, out var error))
                    return $"文件路径不安全（{file.Path}）：{error}";
            }

            if (file.Length < 0) return $"文件长度非法（{file.Path}）";
        }

        return null;
    }

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static bool SafeSegment(string segment, out string error)
    {
        error = "";

        if (string.IsNullOrWhiteSpace(segment)) { error = "空路径段"; return false; }
        if (segment is "." or "..") { error = "包含 . 或 .."; return false; }
        if (segment.Length > 200) { error = "名字过长"; return false; }

        foreach (var c in segment)
        {
            if (c is ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                error = "含非法字符";
                return false;
            }
        }

        var stem = Path.GetFileNameWithoutExtension(segment);
        if (ReservedNames.Contains(stem)) { error = $"Windows 设备名（{stem}）"; return false; }

        return true;
    }
}

/// <summary>种子里的一个文件。</summary>
public sealed record TorrentFileEntry(string Path, long Size);

/// <summary>建任务时用到的种子元信息。</summary>
public sealed record TorrentInfo(string Name, long Size, string InfoHash, IReadOnlyList<TorrentFileEntry> Files);
