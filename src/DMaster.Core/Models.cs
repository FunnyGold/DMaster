using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace DMaster.Core;

public enum TaskState
{
    Queued,
    Probing,
    Downloading,
    Paused,
    Completed,
    Failed,
    Canceled,

    /// <summary>用户先攒在队列里、等自己点「开始」才下（不参与自动调度，也不会自动开始）。</summary>
    Held,

    /// <summary>数据已经下完，正在后台做种（受做种策略约束）。</summary>
    Seeding
}

/// <summary>普通 HTTP 文件，或 HLS(m3u8) 流。</summary>
public enum DownloadMode
{
    Http = 0,
    Hls = 1,
    Dash = 2
}

/// <summary>任务的下载引擎：HTTP 系列，还是 BitTorrent。</summary>
public enum TaskKind
{
    Http = 0,
    Torrent = 1
}

/// <summary>文件的一个分段（Range 区间，End 为闭区间；End = -1 表示长度未知的单流下载）。</summary>
public sealed class Segment
{
    public int Index { get; set; }
    public long Start { get; set; }
    public long End { get; set; } = -1;
    public long Done { get; set; }

    [JsonIgnore]
    public long Length => End >= Start ? End - Start + 1 : 0;

    [JsonIgnore]
    public bool IsComplete => Length > 0 && Done >= Length;
}

public sealed class DownloadTask : INotifyPropertyChanged
{
    private string _filePath = "";
    private long _totalBytes = -1;
    private long _downloaded;
    private int _threads = 8;
    private TaskState _state = TaskState.Queued;
    private double _speed;
    private string? _error;
    private string? _resumeNote;
    private long _lastTickBytes;
    private double _uploadSpeed;
    private double _seedRatio;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = "";
    public string TargetFolder { get; set; } = "";

    /// <summary>
    /// 用户自己起的分组名（比如「课程」「音乐」）。空表示没分组，
    /// 侧边栏会把所有非空分组列出来，点一下就只看那一组。
    /// </summary>
    public string Group { get; set; } = "";

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int Threads
    {
        get => _threads;
        set
        {
            if (_threads == value) return;
            _threads = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ThreadsText));
        }
    }

    [JsonIgnore]
    public string ThreadsText => $"{_threads} 线程";
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public bool SupportsRange { get; set; }

    /// <summary>接管的浏览器下载会带上页面地址 / 站点 Cookie / 浏览器 UA。</summary>
    public string? Referer { get; set; }

    [JsonConverter(typeof(ProtectedStringJsonConverter))]
    public string? Cookie { get; set; }
    public string? UserAgent { get; set; }

    /// <summary>HTTP Basic 认证的用户名，为空表示这个站点不需要认证。</summary>
    [JsonConverter(typeof(ProtectedStringJsonConverter))]
    public string? Username { get; set; }

    /// <summary>HTTP Basic 认证的密码。</summary>
    [JsonConverter(typeof(ProtectedStringJsonConverter))]
    public string? Password { get; set; }

    /// <summary>这个任务单独的限速（KB/s），0 表示跟随全局设置。</summary>
    public int SpeedLimitKB { get; set; }

    /// <summary>任务描述。右键菜单里勾了「将链接文字用作下载描述」时写这里。</summary>
    public string? Description { get; set; }

    public DownloadMode Mode { get; set; } = DownloadMode.Http;

    /// <summary>这条任务交给哪个引擎跑。</summary>
    public TaskKind Kind { get; set; } = TaskKind.Http;

    /// <summary>Torrent 任务的 .torrent 文件路径；磁力链任务为空。</summary>
    public string? TorrentPath { get; set; }

    /// <summary>磁力链原文（磁力任务才有）。</summary>
    public string? Magnet { get; set; }

    /// <summary>多文件种子里勾选的路径；空表示全都要。</summary>
    public List<string>? SelectedFiles { get; set; }

    /// <summary>种子里一共有几个文件（列表副标题用）。</summary>
    public int TorrentFileCount { get; set; }

    /// <summary>做种时的上传速度（字节/秒，瞬态）。</summary>
    [JsonIgnore]
    public double UploadSpeed
    {
        get => _uploadSpeed;
        set
        {
            if (Math.Abs(_uploadSpeed - value) < 1) return;
            _uploadSpeed = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SpeedText));
        }
    }

    /// <summary>当前分享率（瞬态）。</summary>
    [JsonIgnore]
    public double SeedRatio
    {
        get => _seedRatio;
        set
        {
            if (Math.Abs(_seedRatio - value) < 0.01) return;
            _seedRatio = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateText));
        }
    }

    /// <summary>Torrent 的 infohash，用来去重和显示。</summary>
    public string? InfoHash { get; set; }

    /// <summary>种子名（从 .torrent 读出来，瞬态）。</summary>
    [JsonIgnore]
    public string? TorrentName { get; set; }

    [JsonIgnore]
    public bool IsTorrent => Kind == TaskKind.Torrent;

    /// <summary>DASH 清晰度：指定 Representation 的 id；留空表示自动选最高码率。</summary>
    public string? Quality { get; set; }

    public List<Segment> Segments { get; set; } = new();

    [JsonIgnore]
    public RequestContext Context => new(Referer, Cookie, UserAgent, Username, Password);

    public string FilePath
    {
        get => _filePath;
        set
        {
            if (_filePath == value) return;
            _filePath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FileName));
        }
    }

    public long TotalBytes
    {
        get => _totalBytes;
        set
        {
            if (_totalBytes == value) return;
            _totalBytes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Progress));
            OnPropertyChanged(nameof(PercentText));
            OnPropertyChanged(nameof(SizeText));
            OnPropertyChanged(nameof(EtaText));
        }
    }

    public long DownloadedBytes
    {
        get => Volatile.Read(ref _downloaded);
        set
        {
            Interlocked.Exchange(ref _downloaded, value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Progress));
            OnPropertyChanged(nameof(PercentText));
            OnPropertyChanged(nameof(EtaText));
        }
    }

    public TaskState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(IsRunning));
        }
    }

    public double Speed
    {
        get => _speed;
        set
        {
            if (Math.Abs(_speed - value) < 1) return;
            _speed = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(EtaText));
        }
    }

    public string? Error
    {
        get => _error;
        set
        {
            if (_error == value) return;
            _error = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Notice));
        }
    }

    /// <summary>
    /// 续传失效、只能从头下时的说明（瞬态，不存盘）。空表示没发生过。
    /// 和 Error 分开：任务并没有失败，只是退回从头下载。
    /// </summary>
    [JsonIgnore]
    public string? ResumeNote
    {
        get => _resumeNote;
        set
        {
            if (_resumeNote == value) return;
            _resumeNote = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Notice));
        }
    }

    /// <summary>状态列上悬停显示的话：有错误显示错误，否则显示续传失效的原因。</summary>
    [JsonIgnore]
    public string? Notice => _error ?? _resumeNote;

    /// <summary>这条任务是因为"同名文件已存在"被跳过的（瞬态，不存盘）。</summary>
    [JsonIgnore]
    public bool Skipped { get; set; }

    /// <summary>TaskManager 已接管移除流程（瞬态，不存盘）：阻止后台线程继续写回断点信息。</summary>
    [JsonIgnore]
    internal volatile bool RemovalRequested;

    /// <summary>完成时刻（瞬态，不存盘），清理已完成任务时按它排序。</summary>
    [JsonIgnore]
    public DateTime? CompletedAt { get; set; }

    [JsonIgnore]
    public string FileName
    {
        get
        {
            if (!string.IsNullOrEmpty(_filePath))
            {
                var n = Path.GetFileName(_filePath);
                if (!string.IsNullOrEmpty(n)) return n;
            }

            if (Kind == TaskKind.Torrent && !string.IsNullOrWhiteSpace(TorrentName))
                return TorrentName!;

            var guess = FileNaming.FromUrl(Url);
            return string.IsNullOrEmpty(guess) ? Url : guess;
        }
    }

    public override string ToString() => FileName;

    /// <summary>来源渠道：磁链 / BT种子 / 浏览器扩展 / 新建任务 / 媒体嗅探 …（旧任务没有这个字段时按其它信息推断）。</summary>
    public string Source { get; set; } = "";

    /// <summary>单任务上传限速（KB/s，0 = 用全局设置）。</summary>
    public int UploadLimitKB { get; set; }

    private int _seeders = -1;
    private int _leechers = -1;

    [JsonIgnore] public int Seeders => _seeders;

    [JsonIgnore] public int Leechers => _leechers;

    /// <summary>tracker 报的做种/下载者数，没拿到时为空。</summary>
    [JsonIgnore]
    public string HealthText => _seeders < 0 ? "" : $"{_seeders}/{_leechers}";

    /// <summary>tracker scrape 回来的健康度（做种数 / 下载者数）。</summary>
    /// <summary>改了来源/限速等展示字段后让列表刷新。</summary>
    public void RefreshSubText() => OnPropertyChanged(nameof(SubText));

    public void UpdateHealth(int seeders, int leechers)
    {
        if (_seeders == seeders && _leechers == leechers) return;

        _seeders = seeders;
        _leechers = leechers;
        OnPropertyChanged(nameof(HealthText));
    }

    [JsonIgnore]
    public string SourceLabel
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Source)) return Source;

            if (Kind == TaskKind.Torrent)
                return string.IsNullOrWhiteSpace(Magnet) ? "BT种子" : "磁链";

            return "普通下载";
        }
    }

    /// <summary>任务列表里文件名下面那行：来源 · 描述/地址。</summary>
    [JsonIgnore]
    public string SubText
    {
        get
        {
            var source = SourceLabel;

            if (!string.IsNullOrWhiteSpace(Description)) return source + " · " + Description;

            if (Kind == TaskKind.Torrent)
            {
                var text = string.IsNullOrWhiteSpace(InfoHash)
                    ? source
                    : source + " · " + InfoHash[..Math.Min(8, InfoHash.Length)];

                if (SelectedFiles is { Count: > 0 } picked && TorrentFileCount > picked.Count)
                    text += $" · 已选 {picked.Count}/{TorrentFileCount} 个文件";

                if (UploadLimitKB > 0)
                    text += $" · 上传限 {UploadLimitKB} KB/s";

                return text;
            }
            return source + " · " + Url;
        }
    }

    [JsonIgnore]
    public double Progress
    {
        get
        {
            if (ProgressTotal > 0) return Math.Clamp((double)ProgressDone / ProgressTotal, 0, 1);
            if (_totalBytes > 0) return Math.Clamp((double)DownloadedBytes / _totalBytes, 0, 1);
            return _state == TaskState.Completed ? 1 : 0;
        }
    }

    /// <summary>HLS 这类"按分段计数"的任务用它报告进度；-1 表示不用。</summary>
    [JsonIgnore] public long ProgressDone { get; set; } = -1;
    [JsonIgnore] public long ProgressTotal { get; set; } = -1;

    [JsonIgnore]
    public string PercentText
    {
        get
        {
            if (_state == TaskState.Completed) return "100%";
            if (ProgressTotal > 0) return $"{Progress * 100:0.0}%";
            return _totalBytes > 0 ? $"{Progress * 100:0.0}%" : "";
        }
    }

    [JsonIgnore]
    public string SizeText
    {
        get
        {
            if (ProgressTotal > 0) return $"{ProgressDone}/{ProgressTotal} 段";
            if (_totalBytes > 0) return FormatBytes(_totalBytes);
            return DownloadedBytes > 0 ? FormatBytes(DownloadedBytes) : "";
        }
    }

    [JsonIgnore]
    public string EtaText
    {
        get
        {
            if (_state != TaskState.Downloading || _totalBytes <= 0 || _speed < 1024) return "";
            var remain = _totalBytes - DownloadedBytes;
            if (remain <= 0) return "";
            var sec = remain / _speed;
            if (sec < 1) return "即将完成";
            if (sec < 60) return $"{sec:0} 秒";
            if (sec < 3600) return $"{sec / 60:0} 分 {sec % 60:0} 秒";
            return $"{sec / 3600:0} 时 {sec % 3600 / 60:0} 分";
        }
    }

    [JsonIgnore]
    public string StateText => _state switch
    {
        TaskState.Queued => "排队中",
        TaskState.Probing => "解析中",
        TaskState.Downloading => "下载中",
        TaskState.Paused => "已暂停",
        TaskState.Completed => "已完成",
        TaskState.Failed => "失败",
        TaskState.Canceled => "已取消",
        TaskState.Held => "待下载",
        TaskState.Seeding => _seedRatio >= 0.01 ? $"做种中 {_seedRatio:0.00}" : "做种中",
        _ => ""
    };

    [JsonIgnore]
    public bool IsRunning => _state is TaskState.Downloading or TaskState.Probing or TaskState.Queued or TaskState.Seeding;

    internal void AddDownloaded(long bytes) => Interlocked.Add(ref _downloaded, bytes);

    /// <summary>由管理器的定时器每 0.5s 调用：更新速度、剩余时间等展示属性。</summary>
    public void Tick(double dtSeconds)
    {
        var cur = Volatile.Read(ref _downloaded);
        var delta = cur - _lastTickBytes;
        _lastTickBytes = cur;

        double inst = dtSeconds > 0 ? delta / dtSeconds : 0;
        if (_state == TaskState.Downloading)
            _speed = _speed <= 0 ? inst : _speed * 0.7 + inst * 0.3;
        else
            _speed = 0;

        OnPropertyChanged(nameof(DownloadedBytes));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(Speed));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(EtaText));
    }

    [JsonIgnore]
    public string SpeedText =>
        _state == TaskState.Seeding && _uploadSpeed > 0
            ? "↑ " + FormatBytes((long)_uploadSpeed) + "/s"
            : _state == TaskState.Downloading && _speed > 0
                ? FormatBytes((long)_speed) + "/s"
                : "";

    public static string FormatBytes(long value)
    {
        if (value < 0) return "";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = value;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{v:0} B" : $"{v:0.00} {units[u]}";
    }

    /// <summary>把秒数说成人话，队列预估用。</summary>
    public static string FormatDuration(double seconds)
    {
        if (seconds <= 0) return "";
        var sec = (long)seconds;

        if (sec < 60) return $"{sec} 秒";
        if (sec < 3600) return $"{sec / 60} 分 {sec % 60} 秒";
        if (sec < 86400) return $"{sec / 3600} 时 {sec % 3600 / 60} 分";
        return $"{sec / 86400} 天 {sec % 86400 / 3600} 时";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
