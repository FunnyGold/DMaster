using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DMaster.Core;

namespace DMaster.App;

/// <summary>
/// 主窗口底部内嵌的「连接」面板：选中 BT 任务时自动出现，每秒刷新对等体列表。
/// 和原来的独立窗口用的是同一套逻辑，只是不再需要右键打开。
/// </summary>
public partial class PeersPanel : UserControl
{
    private readonly ObservableCollection<PeerRow> _rows = new();
    private readonly DispatcherTimer _timer;
    private bool _refreshing;
    private DownloadTask? _task;
    private PeerSort _sort = PeerSort.Address;

    public PeersPanel()
    {
        InitializeComponent();

        PeerGrid.ItemsSource = _rows;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await RefreshAsync();

        Unloaded += (_, _) => StopTimer();
    }

    /// <summary>用户点了面板右上角的「收起」。</summary>
    public event Action? CloseRequested;

    public DownloadTask? CurrentTask => _task;

    /// <summary>绑定一个 BT 任务并开始刷新。</summary>
    public void Attach(DownloadTask task)
    {
        _task = task;
        TaskTitle.Text = "连接：" + (task.TorrentName ?? task.FileName);
        CountText.Text = "正在读取…";

        _rows.Clear();
        _timer.Start();

        _ = RefreshAsync();
    }

    /// <summary>主窗隐藏 / 最小化时暂停刷新，省 CPU。</summary>
    public void Suspend() => _timer.Stop();

    /// <summary>主窗重新可见时继续刷新。</summary>
    public void Resume()
    {
        if (_task == null) return;

        _timer.Start();
        _ = RefreshAsync();
    }

    /// <summary>停止刷新并清空（切到非 BT 任务时）。</summary>
    public void Detach()
    {
        StopTimer();
        _task = null;
        _rows.Clear();
        TaskTitle.Text = "连接";
        CountText.Text = "";
    }

    private void StopTimer()
    {
        _timer.Stop();
        _refreshing = false;
    }

    private async Task RefreshAsync()
    {
        var task = _task;
        if (_refreshing || task == null || !IsVisible) return;

        _refreshing = true;

        try
        {
            var peers = await AppServices.Manager.TorrentEngine.GetPeerSnapshotsAsync(task.Id);

            var alive = new HashSet<string>(peers.Select(KeyOf), StringComparer.OrdinalIgnoreCase);

            // 删掉已经断开的
            for (var i = _rows.Count - 1; i >= 0; i--)
                if (!alive.Contains(_rows[i].Key)) _rows.RemoveAt(i);

            var existing = _rows.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
            var added = false;

            foreach (var peer in peers)
            {
                var key = KeyOf(peer);

                if (existing.TryGetValue(key, out var row))
                {
                    row.Update(peer);
                    continue;
                }

                _rows.Add(new PeerRow(key, peer));
                added = true;
            }

            // 只在成员变化时重排，避免每秒刷新把用户的滚动/选择顶掉
            if (added) ApplySort();

            var down = peers.Sum(p => p.DownloadSpeed);
            var up = peers.Sum(p => p.UploadSpeed);

            CountText.Text = peers.Count == 0
                ? "当前没有连接"
                : $"{peers.Count} 个连接 · 种子 {peers.Count(p => p.IsSeeder)}" +
                  (down > 0 || up > 0
                      ? $" · ↓{DownloadTask.FormatBytes(down)}/s ↑{DownloadTask.FormatBytes(up)}/s"
                      : "");
        }
        catch
        {
            CountText.Text = "读取失败（任务可能已停止）";
        }
        finally
        {
            _refreshing = false;
        }
    }

    private enum PeerSort
    {
        Address,
        Speed,
        Progress
    }

    private void ApplySort()
    {
        var sorted = _sort switch
        {
            PeerSort.Speed => _rows.OrderByDescending(r => r.DownloadBytes).ThenBy(r => r.Address, StringComparer.OrdinalIgnoreCase).ToList(),
            PeerSort.Progress => _rows.OrderByDescending(r => r.ProgressValue).ThenBy(r => r.Address, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => _rows.OrderBy(r => r.Address, StringComparer.OrdinalIgnoreCase).ToList()
        };

        for (var i = 0; i < sorted.Count; i++)
        {
            var index = _rows.IndexOf(sorted[i]);
            if (index != i) _rows.Move(index, i);
        }
    }

    private void SetSort(PeerSort sort)
    {
        _sort = sort;
        ApplySort();
    }

    private void SortAddress_Click(object sender, RoutedEventArgs e) => SetSort(PeerSort.Address);
    private void SortSpeed_Click(object sender, RoutedEventArgs e) => SetSort(PeerSort.Speed);
    private void SortProgress_Click(object sender, RoutedEventArgs e) => SetSort(PeerSort.Progress);

    private void CopyAddress_Click(object sender, RoutedEventArgs e)
        => CopyRows(r => $"{r.Address}:{r.Port}");

    private void CopyClient_Click(object sender, RoutedEventArgs e)
        => CopyRows(r => r.Client);

    /// <summary>复制选中的行；没选中就复制全部。</summary>
    private void CopyRows(Func<PeerRow, string> format)
    {
        var rows = PeerGrid.SelectedItems.Count > 0
            ? PeerGrid.SelectedItems.Cast<PeerRow>().ToList()
            : _rows.ToList();

        if (rows.Count == 0) return;

        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, rows.Select(format)));
        }
        catch
        {
            // 剪贴板被占用时忽略
        }
    }

    private static string KeyOf(TorrentEngine.PeerSnapshot peer) => peer.Address + ":" + peer.Port;

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
