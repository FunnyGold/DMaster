using System.ComponentModel;
using System.Runtime.CompilerServices;
using DMaster.Core;

namespace DMaster.App;

/// <summary>连接列表的一行（原地更新，不整表重建）。</summary>
public sealed class PeerRow : INotifyPropertyChanged
{
    private string _client = "";
    private string _direction = "";
    private string _encryption = "";
    private string _flags = "—";
    private string _progress = "";
    private string _down = "";
    private string _up = "";

    public PeerRow(string key, TorrentEngine.PeerSnapshot peer)
    {
        Key = key;
        Address = peer.Address;
        Port = peer.Port;
        Update(peer);
    }

    public string Key { get; }
    public string Address { get; }
    public int Port { get; }

    /// <summary>排序用的原始值。</summary>
    public long DownloadBytes { get; private set; }
    public double ProgressValue { get; private set; }

    public string Client { get => _client; private set => Set(ref _client, value); }
    public string Direction { get => _direction; private set => Set(ref _direction, value); }
    public string Encryption { get => _encryption; private set => Set(ref _encryption, value); }
    public string Flags { get => _flags; private set => Set(ref _flags, value); }
    public string Progress { get => _progress; private set => Set(ref _progress, value); }
    public string Down { get => _down; private set => Set(ref _down, value); }
    public string Up { get => _up; private set => Set(ref _up, value); }

    public void Update(TorrentEngine.PeerSnapshot peer)
    {
        Client = string.IsNullOrWhiteSpace(peer.Client) ? "未知" : peer.Client;
        Direction = peer.Direction;
        Encryption = peer.Encryption;
        ProgressValue = peer.ProgressPercent;
        Progress = peer.ProgressPercent.ToString("0.0") + "%";
        DownloadBytes = peer.DownloadSpeed;
        Down = DownloadTask.FormatBytes(peer.DownloadSpeed) + "/s";
        Up = DownloadTask.FormatBytes(peer.UploadSpeed) + "/s";

        var flags = new List<string>();
        if (peer.IsSeeder) flags.Add("种子");
        if (peer.IsChoking) flags.Add("被阻塞");
        if (peer.AmInterested) flags.Add("感兴趣");

        Flags = flags.Count == 0 ? "—" : string.Join("/", flags);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set(ref string field, string value, [CallerMemberName] string? name = null)
    {
        if (string.Equals(field, value, StringComparison.Ordinal)) return;

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
