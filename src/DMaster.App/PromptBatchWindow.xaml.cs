using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using DMaster.Core;

namespace DMaster.App;

/// <summary>
/// 一次点击触发了好几个下载时（图片组、附件列表、页面批量跳转），
/// 合成一个窗口确认：勾选要下的，统一选保存位置，点一次就开始。
/// 只有一条时仍然走原来的单条确认窗。
/// </summary>
public partial class PromptBatchWindow : ChromeWindow
{
    public sealed class BatchItem : INotifyPropertyChanged
    {
        private bool _isChecked = true;

        public string Url { get; init; } = "";
        public string Name { get; init; } = "";

        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed record BatchPick(string Url, string Name, string Folder);

    public List<BatchPick> Picked { get; } = new();

    private readonly List<BatchItem> _items = new();

    public PromptBatchWindow(IReadOnlyList<PromptRequest> requests, string defaultFolder)
    {
        InitializeComponent();

        foreach (var req in requests)
        {
            _items.Add(new BatchItem
            {
                Url = (req.Url ?? "").Trim(),
                Name = PromptNaming.Suggest(req.Url, req.FileName)
            });
        }

        FileList.ItemsSource = _items;
        FolderBox.Text = defaultFolder ?? "";
        HeaderText.Text = $"这次点击触发了 {_items.Count} 个下载，勾选要下的，点「开始下载」一起加进队列。";
        foreach (var item in _items)
            item.PropertyChanged += (_, _) => UpdateCount();

        UpdateCount();

        Loaded += (_, _) =>
        {
            FileList.Focus();
            UpdateCount();
        };
    }

    private void UpdateCount()
    {
        var n = _items.Count(i => i.IsChecked);
        StartButton.Content = n > 0 ? $"开始下载（{n}）" : "开始下载";
        CountText.Text = $"已选 {n} / {_items.Count}";
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsChecked = true;
        UpdateCount();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsChecked = false;
        UpdateCount();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var folder = FileDialogs.PickFolder(this,
            Directory.Exists(FolderBox.Text) ? FolderBox.Text : null, "选择保存位置");

        if (folder != null) FolderBox.Text = folder;
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        var folder = FolderBox.Text.Trim();

        if (folder.Length == 0)
        {
            AppServices.ShowError("请选择保存目录。");
            return;
        }

        if (!AppServices.IsFolderWritable(folder))
        {
            AppServices.ShowError($"这个目录无法写入：\n{folder}\n\n请换一个位置（例如 D 盘下的文件夹）。");
            return;
        }

        var checkedItems = _items.Where(i => i.IsChecked).ToList();
        if (checkedItems.Count == 0)
        {
            AppServices.ShowError("没有勾选任何文件。");
            return;
        }

        Picked.Clear();
        foreach (var item in checkedItems)
            Picked.Add(new BatchPick(item.Url, item.Name, folder));

        DialogResult = true;
    }
}
