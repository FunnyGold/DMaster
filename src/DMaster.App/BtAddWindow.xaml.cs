using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using DMaster.Core;

namespace DMaster.App;

/// <summary>
/// 「BT 下载」窗口：磁力链和 .torrent 文件都从这里加，替代原来的快捷输入框。
/// </summary>
public partial class BtAddWindow : ChromeWindow
{
    private readonly ObservableCollection<BtItem> _items = new();

    public BtAddWindow(string folder, string? initialMagnet = null)
    {
        InitializeComponent();

        FolderBox.Text = folder;
        ItemList.ItemsSource = _items;

        if (!string.IsNullOrWhiteSpace(initialMagnet))
        {
            // 预填的链接直接进列表：用户打开窗口就能点「开始下载」，不用再点一次「添加」
            MagnetBox.Text = initialMagnet.Trim();
            TryAddMagnet();
        }

        UpdateHint();
    }

    /// <summary>用户确认后要加入的条目（文件或磁力链）。</summary>
    public IReadOnlyList<BtItem> Items => _items;

    /// <summary>保存目录。</summary>
    public string Folder => FolderBox.Text.Trim();

    private void UpdateHint()
    {
        HintText.Text = _items.Count == 0 ? "列表还是空的" : $"共 {_items.Count} 项";
        OkBtn.IsEnabled = _items.Count > 0;
    }

    // ---------- 加磁力链 ----------

    private void AddMagnet_Click(object sender, RoutedEventArgs e) => TryAddMagnet();

    private void Magnet_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) TryAddMagnet();
    }

    private void TryAddMagnet()
    {
        var text = MagnetBox.Text.Trim();
        if (text.Length == 0) return;

        if (Ed2kLink.IsLink(text))
        {
            if (AppServices.Settings is { Ed2kEnabled: false })
            {
                MessageWindow.Show("ED2K 支持已在「设置 → BitTorrent」里关闭。", "ED2K", owner: this);
                return;
            }

            Ed2kLink.HandOff(text, "这是 ED2K 链接，DMaster 的 BT 下载不支持 ED2K。");
            return;
        }

        if (!text.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            // 也允许直接粘 .torrent 的完整路径
            if (text.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(text))
            {
                AddTorrentFiles(new[] { text });
                MagnetBox.Clear();
                return;
            }

            AppServices.ShowError("磁力链要以 magnet: 开头，或者粘贴 .torrent 文件的完整路径。");
            return;
        }

        string hash;
        try
        {
            hash = TorrentEngine.ParseMagnet(text);
        }
        catch (Exception ex)
        {
            AppServices.ShowError("磁力链解析失败：" + ex.Message);
            return;
        }

        if (_items.Any(i => i.Magnet != null && string.Equals(i.Hash, hash, StringComparison.OrdinalIgnoreCase)))
        {
            AppServices.ShowError("这条磁力链已经在列表里了。");
            return;
        }

        _items.Add(new BtItem
        {
            Kind = "磁力链",
            Title = "磁力链 " + (hash.Length >= 8 ? hash[..8] : hash),
            Detail = text.Length > 120 ? text[..120] + "…" : text,
            Magnet = text,
            Hash = hash
        });

        MagnetBox.Clear();
        UpdateHint();
    }

    // ---------- 加种子文件 ----------

    private void PickFiles_Click(object sender, RoutedEventArgs e)
    {
        var files = FileDialogs.PickFiles(this, "", "选择种子文件", "种子文件 (*.torrent)|*.torrent", true);
        if (files == null || files.Length == 0) return;

        AddTorrentFiles(files);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

        var files = (string[])e.Data.GetData(DataFormats.FileDrop)!;
        AddTorrentFiles(files.Where(f => f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)));
    }

    private void AddTorrentFiles(IEnumerable<string> paths)
    {
        var added = 0;

        foreach (var path in paths)
        {
            TorrentInfo info;
            try
            {
                info = TorrentEngine.Inspect(path);
            }
            catch (Exception ex)
            {
                AppServices.ShowError($"「{Path.GetFileName(path)}」打不开：{ex.Message}");
                continue;
            }

            if (_items.Any(i => i.Path != null && string.Equals(i.Hash, info.InfoHash, StringComparison.OrdinalIgnoreCase)))
                continue;

            _items.Add(new BtItem
            {
                Kind = "种子",
                Title = info.Name,
                Detail = $"{DownloadTask.FormatBytes(info.Size)} · {info.Files.Count} 个文件 · {Path.GetFileName(path)}",
                Path = path,
                Hash = info.InfoHash
            });

            added++;
        }

        if (added > 0)
        {
            MagnetBox.Clear();
            UpdateHint();
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in ItemList.SelectedItems.Cast<BtItem>().ToList())
            _items.Remove(item);

        UpdateHint();
    }

    // ---------- 目录 / 确认 ----------

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var folder = FileDialogs.PickFolder(this,
            Directory.Exists(FolderBox.Text) ? FolderBox.Text : null, "选择保存目录");

        if (folder != null) FolderBox.Text = folder;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_items.Count == 0)
        {
            AppServices.ShowError("先把磁力链或种子加进列表。");
            return;
        }

        var folder = FolderBox.Text.Trim();
        if (folder.Length == 0)
        {
            AppServices.ShowError("请选择保存目录。");
            return;
        }

        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex)
        {
            AppServices.ShowError("保存目录不可用：" + ex.Message);
            return;
        }

        DialogResult = true;
    }
}

/// <summary>「BT 下载」窗口里的一行：一条磁力链或一个 .torrent。</summary>
public sealed class BtItem
{
    public string Kind { get; init; } = "";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string? Magnet { get; init; }
    public string? Path { get; init; }
    public string Hash { get; init; } = "";
}
