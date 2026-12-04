using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using DMaster.Core;

namespace DMaster.App;

/// <summary>「下载选定链接」列表里的一行。</summary>
public sealed class LinkRow : INotifyPropertyChanged
{
    private bool _selected = true;
    private bool _isVisible = true;
    private string _sizeText = "…";
    private string _typeText = "";

    public string Url { get; init; } = "";
    public string Text { get; init; } = "";
    public string FileName { get; init; } = "";
    public bool IsHtml { get; init; }
    public bool IsImage { get; init; }
    public bool IsDuplicate { get; init; }

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            OnPropertyChanged();
        }
    }

    public string TypeText
    {
        get => _typeText;
        set
        {
            if (_typeText == value) return;
            _typeText = value;
            OnPropertyChanged();
        }
    }

    public string SizeText
    {
        get => _sizeText;
        set
        {
            if (_sizeText == value) return;
            _sizeText = value;
            OnPropertyChanged();
        }
    }

    public string TextShown => string.IsNullOrWhiteSpace(Text) ? "—" : Text;

    /// <summary>被「隐藏…」筛选掉时为 false，绑定到行的 Visibility。</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value) return;
            _isVisible = value;
            OnPropertyChanged();
        }
    }

    /// <summary>被筛选隐藏之前的勾选状态，取消隐藏时还原。</summary>
    public bool SelectedBeforeFilter { get; set; } = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>用户勾选、准备建任务的一条链接。</summary>
public sealed record PickedLink(string Url, string? Description, string? FileName = null, bool Held = false);

/// <summary>
/// 右键「使用 DMaster 下载选定链接」弹出的列表窗：勾选要下的链接，可选过滤掉网页/图片/重复项。
/// </summary>
public partial class PromptLinksWindow : ChromeWindow
{
    private readonly ObservableCollection<LinkRow> _rows = new();
    private readonly CancellationTokenSource _cts = new();

    private readonly string _referer;
    private readonly string _cookie;
    private readonly string _userAgent;

    private string _folder;

    /// <summary>最多探测多少行的大小；超出的一律显示「—」，免得几百个链接时卡很久。</summary>
    private const int MaxProbe = 80;

    public List<PickedLink> Picked { get; } = new();

    /// <summary>用户最终选定的保存目录（可以在窗口里改）。</summary>
    public string Folder => _folder;

    public PromptLinksWindow(
        PromptLinksRequest request,
        string folder,
        IReadOnlyCollection<string> existingUrls)
    {
        InitializeComponent();

        _folder = folder;
        _referer = request.Referer ?? request.PageUrl ?? "";
        _cookie = request.Cookie ?? "";
        _userAgent = request.UserAgent ?? "";

        FolderText.Text = $"保存到：{_folder}";
        FolderText.ToolTip = _folder;

        var existing = new HashSet<string>(existingUrls, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in request.Items ?? new List<PromptLinkItem>())
        {
            var url = (item.Url ?? "").Trim();
            if (url.Length == 0 || !FileNaming.IsHttpUrl(url)) continue;

            var duplicate = !seen.Add(url) || existing.Contains(url);
            var name = FileNaming.FromUrl(url);
            if (string.IsNullOrWhiteSpace(name)) name = "download";

            var row = new LinkRow
            {
                Url = url,
                Text = CleanText(item.Text),
                FileName = FileNaming.Sanitize(name),
                TypeText = FileNaming.TypeText(url),
                IsHtml = FileNaming.LooksLikeHtml(url),
                IsImage = FileNaming.LooksLikeImage(url),
                IsDuplicate = duplicate
            };

            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(LinkRow.Selected)) UpdateCount();
            };

            _rows.Add(row);
        }

        LinkList.ItemsSource = _rows;

        UpdateCount();
        UpdateOptionLabels();

        Loaded += (_, _) => _ = ProbeSizesAsync();
        Closed += (_, _) => _cts.Cancel();
    }

    private static string CleanText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var flat = string.Join(' ', text.Split(new[] { '\r', '\n', '\t' },
            StringSplitOptions.RemoveEmptyEntries)).Trim();
        return flat.Length > 120 ? flat[..120] + "…" : flat;
    }

    // ---------- 交互 ----------

    /// <summary>点行上任意空白处也能勾选 / 取消（勾选框本身交给自己处理，避免翻两次）。</summary>
    private void Row_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not LinkRow row) return;
        if (e.OriginalSource is DependencyObject source && FindAncestorCheckBox(source) != null) return;

        row.Selected = !row.Selected;
        e.Handled = true;
    }

    private static CheckBox? FindAncestorCheckBox(DependencyObject? node)
    {
        while (node != null)
        {
            if (node is CheckBox box) return box;

            node = node is Visual
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return null;
    }

    private void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var picked = FileDialogs.PickFolder(this,
            Directory.Exists(_folder) ? _folder : null, "选择保存位置");

        if (picked == null) return;
        if (!AppServices.IsFolderWritable(picked))
        {
            AppServices.ShowError($"这个目录无法写入：\n{picked}\n\n请换一个位置。");
            return;
        }

        _folder = picked;
        FolderText.Text = $"保存到：{_folder}";
        FolderText.ToolTip = _folder;
    }

    // ---------- 过滤 ----------

    /// <summary>
    /// 只改每一行的可见性，不重建列表 —— 几百个链接也是点一下立刻见效，
    /// 不会出现「点了等半天」的感觉。
    /// </summary>
    private void ApplyFilter()
    {
        if (_rows.Count == 0)
        {
            UpdateCount();
            return;
        }

        var hideHtml = HideHtml.IsChecked == true;
        var hideImages = HideImages.IsChecked == true;
        var hideDuplicates = HideDuplicates.IsChecked == true;

        foreach (var row in _rows)
        {
            var hide = (hideHtml && row.IsHtml)
                       || (hideImages && row.IsImage)
                       || (hideDuplicates && row.IsDuplicate);

            if (hide)
            {
                // 被藏起来的也一并取消勾选：既看不见，也绝不会被下载
                if (row.IsVisible) row.SelectedBeforeFilter = row.Selected;

                row.Selected = false;
                row.IsVisible = false;
            }
            else
            {
                if (!row.IsVisible) row.Selected = row.SelectedBeforeFilter;

                row.IsVisible = true;
            }
        }

        UpdateCount();
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (LinkList == null) return;   // InitializeComponent 期间可能先触发

        ApplyFilter();
        UpdateOptionLabels();
    }

    /// <summary>把「这个开关能隐藏几项」直接写在开关上，点了到底有没有效果一眼可见。</summary>
    private void UpdateOptionLabels()
    {
        if (HideHtml == null || HideImages == null || HideDuplicates == null) return;

        HideHtml.Content = $"隐藏 HTML 网页（{_rows.Count(r => r.IsHtml)}）";
        HideImages.Content = $"隐藏该网页上的图片（{_rows.Count(r => r.IsImage)}）";
        HideDuplicates.Content = $"隐藏重复文件（{_rows.Count(r => r.IsDuplicate)}）";
    }

    private List<LinkRow> VisibleRows() => _rows.Where(r => r.IsVisible).ToList();

    private void UpdateCount()
    {
        if (CountText == null) return;

        var visible = VisibleRows();
        var selected = visible.Count(r => r.Selected);

        CountText.Text = _rows.Count == 0
            ? "没有拿到链接"
            : visible.Count == _rows.Count
                ? $"共 {_rows.Count} 项 · 已选 {selected} 项"
                : $"共 {_rows.Count} 项 · 显示 {visible.Count} 项（已隐藏 {_rows.Count - visible.Count} 项）· 已选 {selected} 项";

        if (EmptyHint != null)
        {
            var empty = _rows.Count > 0 && visible.Count == 0;

            EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            EmptyHint.Text = empty
                ? "当前筛选把所有链接都隐藏了。\n把上面的勾去掉就能重新看到它们。"
                : "";
        }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in VisibleRows()) row.Selected = true;
        UpdateCount();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in VisibleRows()) row.Selected = false;
        UpdateCount();
    }

    // ---------- 大小 / 类型的后台探测 ----------

    private async Task ProbeSizesAsync()
    {
        if (_rows.Count == 0) return;

        var token = _cts.Token;

        // 注意：client / gate 必须活到所有任务结束，这里 await 完再释放
        using var handler = new HttpClientHandler { AllowAutoRedirect = true };
        NetProxy.Apply(handler, AppServices.Settings);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        using var gate = new SemaphoreSlim(6);

        // 链接太多时只探前面一部分，其余留给用户自己判断
        foreach (var row in _rows.Skip(MaxProbe))
            row.SizeText = "—";

        var tasks = _rows.Take(MaxProbe).Select(row => ProbeOneAsync(client, gate, row, token)).ToList();

        try { await Task.WhenAll(tasks); }
        catch { /* 窗口关了就结束 */ }
    }

    private async Task ProbeOneAsync(HttpClient client, SemaphoreSlim gate, LinkRow row, CancellationToken token)
    {
        try
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, row.Url);

            if (!string.IsNullOrWhiteSpace(_referer) && Uri.TryCreate(_referer, UriKind.Absolute, out var referer))
                request.Headers.Referrer = referer;
            if (!string.IsNullOrWhiteSpace(_userAgent))
                request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
            if (!string.IsNullOrWhiteSpace(_cookie))
                request.Headers.TryAddWithoutValidation("Cookie", _cookie);

            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

            var length = response.Content.Headers.ContentLength;
            var type = TypeFromContentType(response.Content.Headers.ContentType?.MediaType);

            var sizeText = length is > 0 ? DownloadTask.FormatBytes(length.Value) : "未知";

            await Dispatcher.InvokeAsync(() =>
            {
                row.SizeText = sizeText;
                if (type != null) row.TypeText = type;
            });
        }
        catch
        {
            try { await Dispatcher.InvokeAsync(() => row.SizeText = "未知"); } catch { }
        }
        finally
        {
            gate.Release();
        }
    }

    private static string? TypeFromContentType(string? mediaType)
    {
        if (string.IsNullOrWhiteSpace(mediaType)) return null;

        var mt = mediaType.Split(';')[0].Trim().ToLowerInvariant();

        if (mt.StartsWith("image/")) return "图片";
        if (mt.StartsWith("video/")) return "视频";
        if (mt.StartsWith("audio/")) return "音频";
        if (mt.Contains("html")) return "HTML 网页";
        if (mt == "application/pdf") return "PDF 文档";
        if (mt.Contains("zip") || mt.Contains("rar") || mt.Contains("7z") || mt.Contains("tar")) return "压缩包";
        if (mt.StartsWith("text/")) return "文本";

        return null;
    }

    // ---------- 确定 ----------

    private void Start_Click(object sender, RoutedEventArgs e) => Collect(held: false);

    private void Queue_Click(object sender, RoutedEventArgs e) => Collect(held: true);

    private void Collect(bool held)
    {
        var selected = VisibleRows().Where(r => r.Selected).ToList();

        if (selected.Count == 0)
        {
            AppServices.ShowError("没有勾选任何链接。");
            return;
        }

        var useText = UseTextAsDescription.IsChecked == true;
        var useName = UseTextAsFileName.IsChecked == true;

        Picked.Clear();

        foreach (var row in selected)
        {
            var description = useText && row.Text.Length > 0 ? row.Text : null;

            string? fileName = null;

            if (useName && row.Text.Length > 0)
            {
                var ext = Path.GetExtension(FileNaming.FromUrl(row.Url));
                fileName = FileNaming.Sanitize(row.Text + ext);
            }

            Picked.Add(new PickedLink(row.Url, description, fileName, held));
        }

        DialogResult = true;
    }
}
