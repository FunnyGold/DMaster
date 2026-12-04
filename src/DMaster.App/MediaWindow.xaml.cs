using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DMaster.Core;

namespace DMaster.App;

public partial class MediaWindow : ChromeWindow
{
    private readonly BrowserBridge _bridge;
    private readonly AppSettings _settings;

    /// <summary>选中项快速变化时，只认最后一次解析的结果。</summary>
    private int _variantToken;

    public MediaWindow(BrowserBridge bridge, AppSettings settings)
    {
        InitializeComponent();

        _bridge = bridge;
        _settings = settings;

        MediaList.ItemsSource = bridge.Media;
        _bridge.MediaChanged += OnMediaChanged;

        // 初始化时会给 Checked 赋值，所以放在订阅事件之后、赋值之前设好标志
        _loadingSniff = true;
        AutoSniffBox.IsChecked = _settings.MediaSniff;
        _loadingSniff = false;

        UpdateInfo();
        Closed += (_, _) => _bridge.MediaChanged -= OnMediaChanged;
    }

    /// <summary>初始化填值时会触发 Checked，用这个标志跳过，免得一打开就写盘。</summary>
    private bool _loadingSniff;

    private void AutoSniff_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSniff) return;

        _settings.MediaSniff = AutoSniffBox.IsChecked == true;
        AppServices.SaveSettings();
    }

    private void OnMediaChanged()
        => Dispatcher.BeginInvoke(new Action(UpdateInfo));

    private void UpdateInfo()
    {
        CountText.Text = $"{_bridge.Media.Count} 个候选";
        EmptyHint.Visibility = _bridge.Media.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadBtn.IsEnabled = _bridge.Media.Count > 0;
        DownloadAllBtn.IsEnabled = _bridge.Media.Count > 0;
        ClearBtn.IsEnabled = _bridge.Media.Count > 0;
    }

    private void Download_Click(object sender, RoutedEventArgs e) => DownloadSelection();

    private void MediaList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (MediaList.SelectedItem != null) DownloadSelection();
    }

    /// <summary>
    /// 选中单条 DASH 时去把清单拉下来，填清晰度下拉。
    /// 拿不到清单（要登录 / 已过期）就保持禁用，下载仍按最高画质走。
    /// </summary>
    private async void MediaList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var token = ++_variantToken;

        QualityBox.Items.Clear();
        QualityBox.IsEnabled = false;

        var items = MediaList.SelectedItems.Cast<MediaItem>().ToList();

        if (items.Count != 1) return;

        var item = items[0];

        if (item.Kind != "dash" && !DashDownloader.LooksLikeDash(item.Url)) return;

        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = true };
            NetProxy.Apply(handler, _settings);
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", _settings.UserAgent);

            var xml = await http.GetStringAsync(item.Url);

            if (token != _variantToken) return;

            var variants = DashDownloader.ListVariants(xml, new Uri(item.Url));

            if (token != _variantToken) return;

            QualityBox.Items.Add("自动（最高画质）");

            foreach (var variant in variants) QualityBox.Items.Add(variant);

            QualityBox.SelectedIndex = 0;
            QualityBox.IsEnabled = variants.Count > 1;
        }
        catch
        {
            // 解析失败就不给选，行为回到“自动”
        }
    }

    /// <summary>行内那个「下载」按钮：只下这一条，不看当前选中项。</summary>
    private void RowDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not MediaItem item) return;

        var folder = _settings.DefaultFolder;
        if (!AppServices.EnsureWritableFolder(folder, out var fallback))
        {
            folder = fallback;
            _settings.DefaultFolder = folder;
        }

        if (_settings.ConfirmBulkAdd)
        {
            var req = new PromptRequest
            {
                Url = item.Url,
                Referer = item.Referer ?? item.PageUrl,
                Cookie = item.Cookie,
                FileName = BrowserBridge.SuggestNameFor(item),
                LinkText = item.Title
            };

            var picks = DownloadPrompt.Ask(new[] { req }, folder);
            if (picks is null) return;

            var pick = picks[0];
            folder = pick.Folder;

            if (_bridge.AddMediaDownload(item, folder, _settings.DefaultThreads, null, pick.FileName) == null)
            {
                AppServices.ShowError("这条媒体地址无法识别。");
                return;
            }
        }
        else if (_bridge.AddMediaDownload(item, folder, _settings.DefaultThreads, null) == null)
        {
            AppServices.ShowError("这条媒体地址无法识别。");
            return;
        }

        var owner = Owner ?? Application.Current.MainWindow;
        if (owner != null && !ReferenceEquals(owner, this)) owner.Activate();
        Close();
    }

    private void DownloadAll_Click(object sender, RoutedEventArgs e)
    {
        if (_bridge.Media.Count == 0) return;

        MediaList.SelectedItems.Clear();
        foreach (var item in _bridge.Media.ToList()) MediaList.SelectedItems.Add(item);
        DownloadSelection();
    }

    private void DownloadSelection()
    {
        var items = MediaList.SelectedItems.Cast<MediaItem>().ToList();
        if (items.Count == 0)
        {
            AppServices.ShowError("先选中要下载的条目（可按住 Ctrl 多选）。");
            return;
        }

        var folder = _settings.DefaultFolder;
        if (!AppServices.EnsureWritableFolder(folder, out var fallback))
        {
            folder = fallback;
            _settings.DefaultFolder = folder;
        }

        var started = 0;
        var skipped = 0;

        // 只有单选时才把下拉里的清晰度带上；多选一律按各条目的最高画质
        var quality = items.Count == 1 ? (QualityBox.SelectedItem as DashVariant)?.Id : null;

        // 勾着「下载前确认」就先把这批媒体拼成一次确认（多条会走列表窗）
        Dictionary<string, string>? pickedNames = null;

        if (_settings.ConfirmBulkAdd)
        {
            var requests = items.Select(item => new PromptRequest
            {
                Url = item.Url,
                Referer = item.Referer ?? item.PageUrl,
                Cookie = item.Cookie,
                FileName = BrowserBridge.SuggestNameFor(item),
                LinkText = item.Title
            }).ToList();

            var picks = DownloadPrompt.Ask(requests, folder);
            if (picks is null) return;

            pickedNames = picks
                .GroupBy(p => p.Url, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().FileName, StringComparer.OrdinalIgnoreCase);

            if (picks.Count > 0) folder = picks[0].Folder;
        }

        foreach (var item in items)
        {
            string? wanted = null;
            if (pickedNames is not null && !pickedNames.TryGetValue(item.Url, out wanted)) continue;

            if (_bridge.AddMediaDownload(item, folder, _settings.DefaultThreads, quality, wanted) != null) started++;
            else skipped++;
        }

        if (skipped > 0)
            AppServices.ShowError($"{skipped} 条媒体地址无法识别，已跳过。");

        if (started > 0)
        {
            // 下载已交给主窗口的任务列表
            var owner = Owner ?? Application.Current.MainWindow;
            if (owner != null && !ReferenceEquals(owner, this)) owner.Activate();
            Close();
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _bridge.ClearMedia();
        UpdateInfo();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
