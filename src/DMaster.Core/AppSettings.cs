using System.Text.Json.Serialization;

namespace DMaster.Core;

public sealed class AppSettings
{
    public string DefaultFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>每个任务的默认线程数（1-32）。</summary>
    public int DefaultThreads { get; set; } = 8;

    /// <summary>同时进行的任务数。</summary>
    public int MaxConcurrentTasks { get; set; } = 3;

    /// <summary>全局限速，单位 KB/s，0 表示不限速。</summary>
    public int SpeedLimitKB { get; set; } = 0;

    /// <summary>单个分段失败后的最大重试次数。</summary>
    public int MaxRetries { get; set; } = 5;

    public int BufferSizeKB { get; set; } = 128;

    /// <summary>旧版布尔开关，只用于把老配置迁移到 <see cref="ClipboardMode"/>。</summary>
    public bool? WatchClipboard { get; set; }

    /// <summary>复制到剪贴板里的链接怎么处理：不监视 / 只填入输入框 / 直接开始下载。</summary>
    public ClipboardMode ClipboardMode { get; set; } = ClipboardMode.Fill;

    /// <summary>目标文件已存在时怎么办：自动加序号 / 覆盖 / 跳过。</summary>
    public ExistingFileAction ExistingFile { get; set; } = ExistingFileAction.Rename;

    /// <summary>下载完成后自动把任务从列表里清掉（文件不动）。</summary>
    public bool AutoClearCompleted { get; set; } = false;

    /// <summary>自动清理时保留最近几条已完成的任务；0 表示完成即移除。</summary>
    public int KeepCompletedCount { get; set; } = 20;

    /// <summary>右下角通知最多同时显示几条（1–5）。</summary>
    public int NotifyMaxVisible { get; set; } = 3;

    /// <summary>右下角通知停留多久（毫秒，2000–15000）。</summary>
    public int NotifyDurationMs { get; set; } = 4500;

    /// <summary>小文件自动减少分段（关掉就一直用设定的线程数）。</summary>
    public bool SmartSegments { get; set; } = true;

    /// <summary>HLS/DASH 同时下载几个分片（1–8）。</summary>
    public int StreamParallelism { get; set; } = 4;

    /// <summary>开始前的磁盘空间检查：自动 / 固定余量 / 不检查。</summary>
    public DiskCheckMode DiskCheckMode { get; set; } = DiskCheckMode.Auto;

    /// <summary>固定余量模式下给系统留多少 MB。</summary>
    public int DiskMarginMB { get; set; } = 256;

    /// <summary>BT 监听端口。</summary>
    public int TorrentPort { get; set; } = 51413;

    /// <summary>是否允许 DHT（关掉就只能靠 tracker 发现对等体）。</summary>
    public bool TorrentDht { get; set; } = true;

    /// <summary>BT 上传限速（KB/s），0 表示不限。</summary>
    public int TorrentUploadLimitKB { get; set; } = 0;

    /// <summary>下完之后的做种策略。</summary>
    public SeedMode TorrentSeedMode { get; set; } = SeedMode.Off;

    /// <summary>做到这个分享率就停（SeedMode.Ratio 生效）。</summary>
    public double TorrentSeedRatio { get; set; } = 1.0;

    /// <summary>做种多少分钟后停（SeedMode.Time 生效）。</summary>
    public int TorrentSeedMinutes { get; set; } = 60;

    /// <summary>磁力链等元数据的最长等待秒数。</summary>
    public int TorrentMetadataTimeoutSeconds { get; set; } = 180;

    /// <summary>是否启用 PeX（对等体交换）。</summary>
    public bool TorrentPex { get; set; } = true;

    /// <summary>是否启用本地对等体发现（LPD，同一局域网内互相发现）。</summary>
    public bool TorrentLpd { get; set; } = true;

    /// <summary>BitTorrent 用哪种代理（与「网络代理」隔离）。</summary>
    public TorrentProxyMode BtProxyMode { get; set; } = TorrentProxyMode.None;

    /// <summary>「自动配置脚本」模式下的 PAC 地址。</summary>
    public string BtProxyPacUrl { get; set; } = "";

    /// <summary>自动附加到新下载的 tracker 列表（每行一个）。</summary>
    public string TorrentAutoTrackers { get; set; } = "";

    /// <summary>仅允许加密连接：去掉明文，只留 RC4Header/RC4Full。</summary>
    public bool TorrentEncryptOnly { get; set; }

    /// <summary>是否把磁力链 URL 里带的 tracker（tr= 参数）也附加到新下载。</summary>
    public bool TorrentAutoUrlTrackers { get; set; } = true;

    /// <summary>从这个网址拉一份 tracker 列表，附加到新下载（例如 trackerslist 的 all.txt）。</summary>
    public string TorrentTrackerListUrl { get; set; } = "";

    /// <summary>是否处理 ED2K 链接。关掉后 DMaster 完全不碰 ED2K（不启动任何程序）。</summary>
    public bool Ed2kEnabled { get; set; } = true;

    /// <summary>
    /// ED2K 链接用哪个程序打开：空 = 每次询问；"shell" = 系统关联；
    /// 其它值 = 具体 exe 的完整路径。
    /// </summary>
    public string Ed2kHandler { get; set; } = "";

    /// <summary>按站点 / 类型自动分子目录（只对落在默认目录里的任务生效）。</summary>
    public FolderSortMode FolderSort { get; set; } = FolderSortMode.Off;

    /// <summary>是否启用"限速时段"。</summary>
    public bool SpeedScheduleEnabled { get; set; }

    /// <summary>限速时段开始（HH:mm）。</summary>
    public string SpeedScheduleStart { get; set; } = "23:00";

    /// <summary>限速时段结束（HH:mm），可以跨零点。</summary>
    public string SpeedScheduleEnd { get; set; } = "07:00";

    /// <summary>时段内的限速（KB/s）。</summary>
    public int SpeedScheduleLimitKB { get; set; } = 512;

    /// <summary>当前应该生效的限速（字节/秒）：命中时段就用时段值，否则用全局值。</summary>
    public long EffectiveSpeedLimit()
    {
        if (!SpeedScheduleEnabled) return SpeedLimitBytesPerSec;
        return InSpeedWindow(DateTime.Now) ? Math.Max(0, SpeedScheduleLimitKB) * 1024L : SpeedLimitBytesPerSec;
    }

    private bool InSpeedWindow(DateTime now)
    {
        if (!TryParseClock(SpeedScheduleStart, out var start) || !TryParseClock(SpeedScheduleEnd, out var end))
            return false;

        var t = now.TimeOfDay;

        // 跨零点（23:00 → 07:00）时区间要拆成两段判断
        return start <= end
            ? t >= start && t < end
            : t >= start || t < end;
    }

    private static bool TryParseClock(string? text, out TimeSpan value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return TimeSpan.TryParseExact(text.Trim(), @"hh\:mm", null, out value)
               || TimeSpan.TryParse(text.Trim(), out value);
    }

    /// <summary>
    /// 快速添加框（粘贴/输入链接后回车）先弹确认窗。
    /// 默认关：这一步是用户自己敲进去的，再问一次反而多余。
    /// </summary>
    public bool ConfirmQuickAdd { get; set; } = false;

    /// <summary>
    /// 拖放、媒体嗅探列表、命令行带下来的链接先弹确认窗。默认开。
    /// 浏览器接管那条路由扩展自己的开关控制，不在这里管。
    /// </summary>
    public bool ConfirmBulkAdd { get; set; } = true;

    /// <summary>软件启动时自动继续上次未完成的任务。</summary>
    public bool AutoResumeOnStartup { get; set; } = false;

    /// <summary>
    /// 下载过程中产生的临时文件（.part）放在哪个目录。
    /// 空字符串表示「跟成品放一起」，这是默认行为；设成别的目录后，
    /// 没下完的残留不再出现在下载目录里，也可以把临时文件放到空间更大的盘上。
    /// </summary>
    public string TempFolder { get; set; } = "";

    /// <summary>
    /// 开机自启动后直接缩到托盘，不弹主窗口。
    /// 只对「带 --tray 参数启动」生效——手动双击 exe 仍然是正常打开界面。
    /// </summary>
    public bool StartMinimized { get; set; } = false;

    /// <summary>任务完成时在右下角弹出通知卡片。</summary>
    public bool NotifyOnComplete { get; set; } = true;

    /// <summary>
    /// 任务完成时播放提示音。和 <see cref="NotifyOnComplete"/> 分开，
    /// 可以只要声音不要弹窗（比如人在电脑前，弹窗反而挡视线），也可以只要弹窗不要声音。
    /// </summary>
    public bool NotifySound { get; set; } = true;

    /// <summary>任务失败（以及磁盘满导致的暂停）时在右下角弹出通知。默认开。</summary>
    public bool NotifyFailPopup { get; set; } = true;

    /// <summary>
    /// 任务失败时播放提示音。默认关——失败提醒本来就不常来，
    /// 升级后突然多出一种声音容易吓人，想要的人自己勾。
    /// </summary>
    public bool NotifyFailSound { get; set; } = false;

    /// <summary>
    /// 任务完成后自动做的事：None / OpenFile / OpenFolder / Shutdown / Sleep。
    /// </summary>
    public string DoneAction { get; set; } = "None";

    /// <summary>接管浏览器里的下载（需要安装配套浏览器扩展）。</summary>
    public bool BrowserTakeover { get; set; } = true;

    /// <summary>本地接管端口，只监听 127.0.0.1。</summary>
    public int ApiPort { get; set; } = 51800;

    /// <summary>嗅探网页中的音视频资源。</summary>
    public bool MediaSniff { get; set; } = true;

    /// <summary>在系统托盘（通知区域）显示 DMaster 的图标。</summary>
    public bool ShowTrayIcon { get; set; } = true;

    /// <summary>点关闭按钮时最小化到托盘（而不是退出）。关掉 ShowTrayIcon 时这个项没有意义。</summary>
    /// <summary>启动时自动检查更新（每天最多一次）。</summary>
    public bool UpdateAutoCheck { get; set; } = true;

    /// <summary>更新清单地址（默认 GitHub Release 的 latest 资产）。</summary>
    public string UpdateFeedUrl { get; set; } = DefaultUpdateFeed;

    /// <summary>上次自动检查的日期（yyyy-MM-dd）。</summary>
    public string UpdateLastCheck { get; set; } = "";

    /// <summary>更新清单默认地址。</summary>
    public const string DefaultUpdateFeed = "https://github.com/FunnyGold/DMaster/releases/latest/download/dmaster-update.json";
    public bool CloseToTray { get; set; } = true;

    /// <summary>开机自动启动（写 HKCU 的 Run 键）。</summary>
    public bool StartWithWindows { get; set; } = false;

    /// <summary>DASH 音视频分轨下载完后，如果机器上有 ffmpeg 就自动合并成一个文件。</summary>
    public bool MergeAudioVideo { get; set; } = true;

    /// <summary>HLS 下完后如果是 TS，且机器上有 ffmpeg，就无损转成 mp4。</summary>
    public bool ConvertHlsToMp4 { get; set; } = true;

    /// <summary>
    /// 主播放列表（master playlist）里有多路码率时选哪一路。
    /// auto=最高，lowest=最低，1080/720/480=优先不超过该高度。
    /// </summary>
    public string HlsQuality { get; set; } = "auto";

    /// <summary>界面主题：light / dark。</summary>
    public string Theme { get; set; } = "light";
    /// <summary>连接面板高度（像素），拖动分隔条后记住。</summary>
    public int PeersPanelHeight { get; set; } = 228;

    // ---- 全局快捷键 ----

    /// <summary>全局快捷键默认组合。</summary>
    public const string DefaultHotkeyShowWindow = "Ctrl+Alt+D";
    public const string DefaultHotkeyPauseAll = "Ctrl+Alt+S";
    public const string DefaultHotkeyNewTask = "Ctrl+Alt+N";

    /// <summary>显示主窗口的全局快捷键（空字符串表示禁用该动作）。</summary>
    public string HotkeyShowWindow { get; set; } = DefaultHotkeyShowWindow;

    /// <summary>暂停全部任务的全局快捷键（空字符串表示禁用该动作）。</summary>
    public string HotkeyPauseAll { get; set; } = DefaultHotkeyPauseAll;

    /// <summary>新建下载任务的全局快捷键（空字符串表示禁用该动作）。</summary>
    public string HotkeyNewTask { get; set; } = DefaultHotkeyNewTask;

    // ---- 定时下载 ----

    /// <summary>每天到点自动把所有待下载的任务开跑。</summary>
    public bool ScheduleEnabled { get; set; } = false;

    /// <summary>每天的开始时间，HH:mm。</summary>
    public string ScheduleStart { get; set; } = "02:00";

    /// <summary>
    /// 上次自动开始的日期（yyyy-MM-dd）。存盘是为了让软件重启之后，
    /// 同一天不会因为定时又自动跑一遍。
    /// </summary>
    public string ScheduleLastRun { get; set; } = "";

    // ---- 代理 ----

    /// <summary>代理模式：None / System / AutoConfig / Manual。</summary>
    public string ProxyMode { get; set; } = "System";

    /// <summary>手动模式下代理类型：HTTP / SOCKS5。</summary>
    public string ProxyType { get; set; } = "HTTP";

    /// <summary>手动模式下的代理主机。</summary>
    public string ProxyHost { get; set; } = "";

    /// <summary>手动模式下的代理端口。</summary>
    public int ProxyPort { get; set; } = 8080;

    /// <summary>代理认证的用户名，留空表示不认证。</summary>
    public string ProxyUsername { get; set; } = "";

    /// <summary>代理认证的密码。</summary>
    [JsonConverter(typeof(ProtectedStringJsonConverter))]
    public string ProxyPassword { get; set; } = "";

    // ---- 扫描 ----

    /// <summary>
    /// 扫描结果的文件名前面加上页面上的发布日期，比如「[2026-01-13] 某某资源.mp4」。
    /// 同名的资源内容不同时，靠它区分。
    /// </summary>
    public bool PrefixScanDate { get; set; } = true;

    /// <summary>手动添加任务、剪贴板监视时用的 UA。扩展接管下载时会带它自己的 UA，不走这里。</summary>
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";

    public string UserAgent { get; set; } = DefaultUserAgent;

    public long SpeedLimitBytesPerSec => SpeedLimitKB <= 0 ? 0 : SpeedLimitKB * 1024L;

    public int BufferSize => Math.Clamp(BufferSizeKB, 16, 1024) * 1024;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}

/// <summary>目标文件已存在时的处理方式。</summary>
public enum ExistingFileAction
{
    /// <summary>自动加 (1)、(2)…（默认）。</summary>
    Rename,

    /// <summary>直接覆盖同名文件。</summary>
    Overwrite,

    /// <summary>跳过，不下载。</summary>
    Skip
}

/// <summary>剪贴板链接的处理方式。</summary>
public enum ClipboardMode
{
    /// <summary>不监视剪贴板。</summary>
    Off,

    /// <summary>只把链接填进下载框，等用户回车（默认）。</summary>
    Fill,

    /// <summary>复制到链接就自动开始下载。</summary>
    Start
}

/// <summary>下载前的磁盘空间检查策略。</summary>
public enum DiskCheckMode
{
    /// <summary>按文件大小估：需求量的 5%，夹在 4MB–512MB（默认）。</summary>
    Auto,

    /// <summary>固定给系统留 N MB。</summary>
    Fixed,

    /// <summary>不检查（写到满为止）。</summary>
    Off
}

/// <summary>下载完成后的做种策略。</summary>
public enum SeedMode
{
    /// <summary>下完就停（默认）。</summary>
    Off,

    /// <summary>做到指定分享率。</summary>
    Ratio,

    /// <summary>做种指定时长。</summary>
    Time
}

/// <summary>下载目录的分类方式。</summary>
public enum FolderSortMode
{
    /// <summary>不分类，全放默认目录。</summary>
    Off,

    /// <summary>按站点域名。</summary>
    BySite,

    /// <summary>按文件类型（视频/音频/文档…）。</summary>
    ByType,

    /// <summary>先站点再类型。</summary>
    BySiteAndType
}
