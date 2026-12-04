using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using DMaster.Core;

namespace DMaster.App;

/// <summary>
/// 多文件种子的"挑文件"窗：按目录树展示，勾掉的设为不下载。
/// 加种子时用一次；已经加过的任务也能从右键菜单再打开来改。
/// </summary>
public partial class TorrentFilesWindow : ChromeWindow
{
    private readonly TorrentNode _root = new() { Name = "", IsFolder = true };

    /// <param name="torrentName">种子名，只用于标题</param>
    /// <param name="files">种子里的文件列表</param>
    /// <param name="selected">当前已选路径；null 或空表示全选</param>
    /// <param name="applyText">确认按钮文字</param>
    public TorrentFilesWindow(string torrentName, IEnumerable<TorrentFileEntry> files,
                              IReadOnlyCollection<string>? selected = null, string? applyText = null)
    {
        InitializeComponent();

        var initial = selected is { Count: > 0 }
            ? new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase)
            : null;

        HeaderText.Text = $"「{torrentName}」里有多份文件，勾选要下的；没勾的不会占用磁盘和带宽。";

        if (applyText is { Length: > 0 })
            OkBtn.Content = applyText;

        BuildTree(files, initial);

        FileTree.ItemsSource = _root.Children;

        foreach (var node in AllNodes(_root))
            node.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(TorrentNode.IsChecked)) UpdateCount();
            };

        UpdateCount();
    }

    /// <summary>用户取消时返回 null；否则返回勾选的路径（全选返回空列表表示不限制）。</summary>
    public IReadOnlyList<string>? SelectedPaths { get; private set; }

    private static IEnumerable<TorrentNode> AllNodes(TorrentNode node)
    {
        foreach (var child in node.Children)
        {
            yield return child;

            foreach (var sub in AllNodes(child))
                yield return sub;
        }
    }

    private void BuildTree(IEnumerable<TorrentFileEntry> files, HashSet<string>? initial)
    {
        foreach (var file in files)
        {
            var parts = file.Path.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries);
            var folder = _root;

            for (var i = 0; i < parts.Length - 1; i++)
                folder = folder.GetOrAddFolder(parts[i]);

            var node = new TorrentNode
            {
                Name = parts.Length > 0 ? parts[^1] : file.Path,
                FullPath = file.Path,
                Size = file.Size,
                IsFolder = false,
                Parent = folder,
                IsChecked = initial == null || initial.Contains(file.Path)
            };

            folder.Children.Add(node);
        }

        // 自下而上算一次目录的三态
        foreach (var node in AllNodes(_root).Where(n => n.IsFolder).Reverse().ToList())
            node.RefreshFromChildren();
    }

    private void UpdateCount()
    {
        var files = AllNodes(_root).Where(n => !n.IsFolder).ToList();
        var picked = files.Count(n => n.IsChecked == true);
        var bytes = files.Where(n => n.IsChecked == true).Sum(n => n.Size);

        CountText.Text = $"已选 {picked}/{files.Count} 个，共 {DownloadTask.FormatBytes(bytes)}";
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var node in AllNodes(_root))
            if (node.IsFolder) node.SetCheckedSilently(true);

        foreach (var node in AllNodes(_root).Where(n => !n.IsFolder))
            node.IsChecked = true;

        UpdateCount();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var node in AllNodes(_root).Where(n => !n.IsFolder))
            node.IsChecked = false;

        UpdateCount();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var files = AllNodes(_root).Where(n => !n.IsFolder).ToList();
        var picked = files.Where(n => n.IsChecked == true).Select(n => n.FullPath!).ToList();

        if (picked.Count == 0)
        {
            AppServices.ShowError("至少要勾一个文件。");
            return;
        }

        // 全选就不记录，省得以后种子里多出来的文件被误判成"没选"
        SelectedPaths = picked.Count == files.Count ? new List<string>() : picked;
        DialogResult = true;
    }
}

/// <summary>树节点：目录或者文件。目录的勾选状态是三态（部分选中显示横杠）。</summary>
public sealed class TorrentNode : INotifyPropertyChanged
{
    private bool? _isChecked = true;
    private bool _suppress;

    public string Name { get; init; } = "";
    public string? FullPath { get; init; }
    public long Size { get; init; }
    public bool IsFolder { get; init; }

    public ObservableCollection<TorrentNode> Children { get; } = new();

    public TorrentNode? Parent { get; set; }

    public string SizeText => DownloadTask.FormatBytes(IsFolder ? TotalSize() : Size);

    private long TotalSize()
    {
        long total = 0;
        foreach (var child in Children)
            total += child.IsFolder ? child.TotalSize() : child.Size;

        return total;
    }

    public bool? IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;

            // 三态复选框点出来的中间态（On → Indeterminate）：目录当"全不选"处理，
            // 否则用户点一下目录会得到一堆半勾着的子项，非常反直觉。
            if (IsFolder && value == null)
            {
                _isChecked = false;
                OnPropertyChanged();
                PropagateToChildren(false);
                Parent?.RefreshFromChildren();
                return;
            }

            _isChecked = value;
            OnPropertyChanged();

            if (_suppress) return;

            // 勾目录 → 子项全跟着变；勾文件 → 父目录重新算三态
            if (IsFolder && value != null)
                PropagateToChildren(value.Value);

            Parent?.RefreshFromChildren();
        }
    }

    private void PropagateToChildren(bool value)
    {
        if (!IsFolder) return;

        _suppress = true;
        foreach (var child in Children)
        {
            child.IsChecked = value;
            child.PropagateToChildren(value);
        }
        _suppress = false;
    }

    public void SetCheckedSilently(bool value)
    {
        _suppress = true;
        _isChecked = value;
        OnPropertyChanged(nameof(IsChecked));
        _suppress = false;
    }

    /// <summary>根据子项重算自己的三态。</summary>
    public void RefreshFromChildren()
    {
        if (!IsFolder || Children.Count == 0) return;

        var all = Children.All(c => c.IsChecked == true);
        var none = Children.All(c => c.IsChecked == false);

        _suppress = true;
        _isChecked = all ? true : none ? false : null;
        OnPropertyChanged(nameof(IsChecked));
        _suppress = false;

        Parent?.RefreshFromChildren();
    }

    public TorrentNode GetOrAddFolder(string name)
    {
        var existing = Children.FirstOrDefault(c => c.IsFolder && c.Name == name);
        if (existing != null) return existing;

        var node = new TorrentNode { Name = name, IsFolder = true, Parent = this, IsChecked = true };
        Children.Add(node);
        return node;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
