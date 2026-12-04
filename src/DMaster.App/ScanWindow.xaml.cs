using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DMaster.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DMaster.App;

/// <summary>
/// 「深度扫描」窗口：从一个页面出发，把页面里、以及它链到的子页面里的媒体地址一次性列出来，
/// 勾选后直接建任务。抓取引擎在 <see cref="SiteScanner"/>，这里只管交互、进度和动态渲染。
/// </summary>
public partial class ScanWindow : ChromeWindow
{
    private readonly string _startUrl;
    private readonly string _cookie;
    private readonly string _userAgent;

    private readonly ObservableCollection<ScanRow> _rows = new();
    private readonly HashSet<string> _existing;
    private CancellationTokenSource? _cts;
    private bool _running;

    /// <summary>只有在动态抓取时才会创建（XAML 里放 WebView2 会在开窗时就拉起一堆渲染进程）。</summary>
    private WebView2? _browser;

    /// <summary>用户勾选、准备下载的地址。</summary>
    public List<PickedHit> Picked { get; } = new();

    public ScanWindow(string startUrl, string? referer, string? cookie, string? userAgent,
                      IReadOnlyCollection<string>? existingUrls = null)
    {
        InitializeComponent();

        _startUrl = startUrl;
        _cookie = cookie ?? "";
        _userAgent = userAgent ?? "";
        _existing = new HashSet<string>(existingUrls ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        UrlBox.Text = startUrl;
        UrlBox.ToolTip = startUrl;

        HitList.ItemsSource = _rows;
        UpdateCount();

        Closed += (_, _) =>
        {
            _cts?.Cancel();
            DisposeBrowser();
        };

        Loaded += (_, _) => FitToWorkArea();
    }

    /// <summary>窗口比屏幕还高时夹回工作区，保证底部按钮看得见。</summary>
    private void FitToWorkArea()
    {
        var work = SystemParameters.WorkArea;

        MaxHeight = Math.Max(420, work.Height - 30);
        MaxWidth = Math.Max(640, work.Width - 30);

        if (Height > MaxHeight) Height = MaxHeight;
        if (Width > MaxWidth) Width = MaxWidth;

        if (Top + Height > work.Bottom) Top = Math.Max(work.Top, work.Bottom - Height);
        if (Top < work.Top) Top = work.Top;
        if (Left + Width > work.Right) Left = Math.Max(work.Left, work.Right - Width);
        if (Left < work.Left) Left = work.Left;
    }

    // ---------- 扫描 ----------

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;

        var dynamic = ModeDynamic.IsChecked == true;

        var options = new ScanOptions
        {
            MaxPages = Math.Clamp(ParseInt(MaxPagesBox.Text, 30), 1, 300),
            FollowLinks = FollowLinks.IsChecked == true,
            SameHostOnly = SameHost.IsChecked == true,
            ScopeToStartPath = ScopeToStart.IsChecked == true,
            WantVideo = WantVideo.IsChecked == true,
            WantAudio = WantAudio.IsChecked == true,
            WantImage = WantImage.IsChecked == true,
            WantFile = WantFile.IsChecked == true,
            LinkKeyword = KeywordBox.Text?.Trim(),
            ExtensionFilter = ExtBox.Text?.Trim(),
            ExcludeExtensions = ExcludeExtBox.Text?.Trim(),
            Concurrency = dynamic ? 1 : 3
        };

        _rows.Clear();
        UpdateCount();

        SetRunning(true);
        Bar.Value = 0;
        StatusText.Text = "正在抓取第一页…";

        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        BrowserFetcher? fetcher = null;

        if (dynamic)
        {
            BrowserHost.Visibility = Visibility.Visible;
            BrowserCaption.Text = "正在启动内置浏览器…";

            _browser = new WebView2 { Focusable = false };
            BrowserContainer.Children.Add(_browser);

            fetcher = new BrowserFetcher(_browser, _cookie, _userAgent, Dispatcher);

            if (!await fetcher.TryInitAsync())
            {
                fetcher = null;
                DisposeBrowser();
                BrowserHost.Visibility = Visibility.Collapsed;
                StatusText.Text = "动态抓取启动不了（WebView2 运行时不可用），已改用静态抓取";
            }
        }

        var progress = new Progress<ScanProgress>(p =>
        {
            var total = Math.Max(p.PagesTotal, 1);
            Bar.Value = Math.Min(100, p.PagesDone * 100.0 / total);
            StatusText.Text = $"已扫 {p.PagesDone}/{total} 页 · 找到 {p.Hits} 个资源"
                              + (p.Failed > 0 ? $" · {p.Failed} 页打不开" : "");

            if (BrowserHost.Visibility == Visibility.Visible)
                BrowserCaption.Text = "正在渲染：" + p.Current;
        });

        try
        {
            var outcome = await SiteScanner.ScanAsync(
                _startUrl, options, _cookie, _userAgent, progress, token,
                fetcher is null ? null : fetcher.FetchAsync,
                AppServices.Settings);

            foreach (var hit in outcome.Hits)
                AddRow(hit);

            ApplyFilter();
            Bar.Value = 100;

            if (!string.IsNullOrEmpty(outcome.Error))
            {
                StatusText.Text = outcome.Error;
            }
            else if (_rows.Count == 0)
            {
                StatusText.Text = outcome.PagesFailed > 0 && outcome.PagesScanned <= 1
                    ? "这一页打不开（可能需要登录，或者网站挡了直接抓取）"
                    : dynamic
                        ? "渲染完了也没找到符合条件的资源——把「只抓这些后缀」清空、或放宽「要哪些」再试一次"
                        : "扫完了但没找到资源——这个站可能是 JS 动态加载的，把上面的「抓取方式」换成动态抓取再试";
            }
            else
            {
                var failed = outcome.PagesFailed > 0 ? $"、{outcome.PagesFailed} 页打不开" : "";
                var more = outcome.Truncated ? "（链接比页数上限多，后面的没扫）" : "";
                StatusText.Text = $"完成：扫了 {outcome.PagesScanned} 页{failed}，共 {_rows.Count} 个资源{more}";
            }
        }
        catch (OperationCanceledException)
        {
            Bar.Value = 100;
            StatusText.Text = $"已停止，扫到 {_rows.Count} 个资源";
        }
        catch (Exception ex)
        {
            StatusText.Text = "扫描出错：" + ex.Message;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;

            fetcher?.Dispose();
            DisposeBrowser();
            BrowserHost.Visibility = Visibility.Collapsed;

            SetRunning(false);
            UpdateCount();
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        StatusText.Text = "正在停止…";
    }

    private void DisposeBrowser()
    {
        try { _browser?.Dispose(); } catch { }
        try { BrowserContainer.Children.Clear(); } catch { }
        _browser = null;
    }

    private void AddRow(ScanHit hit)
    {
        var name = FileNaming.FromUrl(hit.Url);
        if (string.IsNullOrWhiteSpace(name)) name = "download";

        // 同名不同内容的资源很常见，把页面上的日期顶到文件名前面（[2026-01-13] 某某资源.mp4）
        var prefix = AppServices.Settings.PrefixScanDate && !string.IsNullOrEmpty(hit.UploadDate)
            ? $"[{hit.UploadDate}] "
            : "";

        var row = new ScanRow
        {
            Url = hit.Url,
            SourcePage = hit.SourcePage,
            SourcePageShown = ShortenSource(hit.SourcePage),
            TypeText = hit.TypeText,
            FileName = FileNaming.Sanitize(prefix + name),
            Text = hit.Text,
            UploadDate = hit.UploadDate,
            IsHtml = hit.Group == "page" || FileNaming.LooksLikeHtml(hit.Url),
            IsImage = hit.Group == "image" || FileNaming.LooksLikeImage(hit.Url),
            IsDuplicate = _existing.Contains(hit.Url)
        };

        row.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ScanRow.Selected)) UpdateCount();
        };

        _rows.Add(row);
    }

    /// <summary>
    /// 「来自页面」列里显示什么。同站就把 scheme://host 去掉只留路径，省出地方给真正有用的部分；
    /// 跨站时保留完整地址，不然不同站点的 /a/b 看起来一模一样。鼠标悬停始终有完整 URL。
    /// </summary>
    private string ShortenSource(string url)
    {
        if (string.IsNullOrEmpty(url)) return "—";

        var sameHost = Uri.TryCreate(url, UriKind.Absolute, out var u)
                       && Uri.TryCreate(_startUrl, UriKind.Absolute, out var s)
                       && string.Equals(u.Host, s.Host, StringComparison.OrdinalIgnoreCase);

        if (!sameHost) return url;

        var i = url.IndexOf("://", StringComparison.Ordinal);
        if (i < 0) return url;

        var j = url.IndexOf('/', i + 3);
        return j < 0 ? "/" : url[j..];
    }

    private void SetRunning(bool running)
    {
        _running = running;

        ScanButton.IsEnabled = !running;
        ScanButton.Content = running ? "扫描中…" : "重新扫描";
        StopButton.IsEnabled = running;

        MaxPagesBox.IsEnabled = !running;
        KeywordBox.IsEnabled = !running;
        ExtBox.IsEnabled = !running;
        ExcludeExtBox.IsEnabled = !running;
        FollowLinks.IsEnabled = !running;
        SameHost.IsEnabled = !running;
        WantVideo.IsEnabled = !running;
        WantAudio.IsEnabled = !running;
        WantImage.IsEnabled = !running;
        WantFile.IsEnabled = !running;
        ModeStatic.IsEnabled = !running;
        ModeDynamic.IsEnabled = !running;
    }

    private static int ParseInt(string? text, int fallback)
        => int.TryParse((text ?? "").Trim(), out var value) ? value : fallback;

    // ---------- 列表交互 ----------

    private void UpdateCount()
    {
        // XAML 里 OptUseText 的 IsChecked="True" 会在解析到它时就触发 Filter_Changed，
        // 那时底部这一排控件还没建出来，必须挡一下。
        if (CountText == null || DownloadButton == null) return;

        var visible = _rows.Count(r => r.IsVisible);
        var selected = _rows.Count(r => r.IsVisible && r.Selected);

        CountText.Text = _rows.Count == 0
            ? "还没有结果"
            : visible == _rows.Count
                ? $"共 {_rows.Count} 个资源 · 已选 {selected} 个"
                : $"共 {_rows.Count} 个资源 · 显示 {visible} 个（已隐藏 {_rows.Count - visible} 个）· 已选 {selected} 个";

        DownloadButton.IsEnabled = !_running && selected > 0;
        if (QueueButton != null) QueueButton.IsEnabled = !_running && selected > 0;

        if (EmptyHint != null)
        {
            var empty = _rows.Count > 0 && visible == 0;

            EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            EmptyHint.Text = empty
                ? "当前筛选把所有结果都隐藏了。\n把「结果筛选」里的勾去掉就能重新看到它们。"
                : "";
        }
    }

    /// <summary>表头那两个字：可见的已经全选就全不选，否则全选（隐藏的行不参与）。</summary>
    /// <summary>点一下「文件名」表头：升序，再点降序。null 表示还没排过（保持扫描顺序）。</summary>
    private bool? _nameAscending;

    private void SortByName_Click(object sender, MouseButtonEventArgs e)
    {
        if (_rows.Count == 0) return;

        _nameAscending = _nameAscending != true;   // 第一次点变升序，再点变降序

        var sorted = (_nameAscending == true
                ? _rows.OrderBy(r => r.FileName, StringComparer.OrdinalIgnoreCase)
                : _rows.OrderByDescending(r => r.FileName, StringComparer.OrdinalIgnoreCase))
            .ToList();

        // 用 Move 而不是清空重填：Move 不会重建行，勾选状态和滚动位置都保得住
        for (var i = 0; i < sorted.Count; i++)
        {
            var index = _rows.IndexOf(sorted[i]);
            if (index != i) _rows.Move(index, i);
        }

        SortArrow.Text = _nameAscending == true ? "▲" : "▼";
    }

    private void ToggleAll_Click(object sender, MouseButtonEventArgs e)
    {
        var visible = _rows.Where(r => r.IsVisible).ToList();
        if (visible.Count == 0) return;

        var all = visible.All(r => r.Selected);
        foreach (var row in visible) row.Selected = !all;

        UpdateCount();
    }

    /// <summary>点行上任意空白处也能勾选 / 取消（勾选框本身交给自己处理，避免翻两次）。</summary>
    private void Row_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not ScanRow row) return;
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

    // ---------- 选项联动 ----------

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (ModeHint == null || ModeDynamic == null) return;

        ModeHint.Text = ModeDynamic.IsChecked == true
            ? "动态抓取会用一个看不见的内置浏览器把每个页面真正打开一遍，脚本算出来的地址也能拿到；每页多花 1～2 秒，而且是串行的。"
            : "静态抓取直接读网页源码，不执行 JS：跑得快，但靠脚本算出来的地址抓不到。";
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        // 「进入链接再找一层」关掉时，页数就没意义了，灰一下给个提示
        if (MaxPagesBox != null && FollowLinks != null)
            MaxPagesBox.IsEnabled = !_running && FollowLinks.IsChecked == true;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyFilter();

    /// <summary>
    /// 结果筛选：只改每一行的可见性，不重建列表，所以几百行也是点一下立刻见效。
    /// </summary>
    private void ApplyFilter()
    {
        if (_rows.Count == 0)
        {
            UpdateCount();
            return;
        }

        var hideHtml = OptHideHtml.IsChecked == true;
        var hideImages = OptHideImages.IsChecked == true;
        var hideDuplicate = OptHideDuplicate.IsChecked == true;

        foreach (var row in _rows)
        {
            var hide = (hideHtml && row.IsHtml)
                       || (hideImages && row.IsImage)
                       || (hideDuplicate && row.IsDuplicate);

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

    // ---------- 收尾 ----------

    private void Download_Click(object sender, RoutedEventArgs e) => Collect(held: false);

    private void Queue_Click(object sender, RoutedEventArgs e) => Collect(held: true);

    private void Collect(bool held)
    {
        Picked.Clear();

        var useText = OptUseText.IsChecked == true;
        var useName = OptUseName != null && OptUseName.IsChecked == true;
        var prefixDate = AppServices.Settings.PrefixScanDate;

        foreach (var row in _rows)
        {
            if (!row.IsVisible || !row.Selected) continue;

            var description = useText && row.Text.Length > 0 ? row.Text : null;

            var fileName = row.FileName;

            // 勾了「将链接文字用作文件名」就用标题当名字，扩展名沿用原来按地址推出来的
            if (useName && row.Text.Length > 0)
            {
                var ext = Path.GetExtension(FileNaming.FromUrl(row.Url));
                var prefix = prefixDate && row.UploadDate.Length > 0 ? $"[{row.UploadDate}] " : "";
                fileName = FileNaming.Sanitize(prefix + row.Text + ext);
            }

            Picked.Add(new PickedHit(row.Url, description, fileName, held));
        }

        if (Picked.Count == 0)
        {
            AppServices.ShowError("还没有选中任何资源。");
            return;
        }

        DialogResult = true;
    }
}

/// <summary>用户勾选、准备建任务的一条扫描结果。</summary>
public sealed record PickedHit(string Url, string? Description, string? FileName = null, bool Held = false);

/// <summary>
/// 扫描结果的列宽。表头和每个数据行都绑到这一份上，所以拖动表头的分隔条，
/// 下面所有行会跟着一起变宽变窄——自绘表头没有 GridView 的列宽同步，只能自己共享。
/// </summary>
public sealed class ScanColumns : System.ComponentModel.INotifyPropertyChanged
{
    public static ScanColumns Current { get; } = new();

    private GridLength _name = new(200);
    private GridLength _type = new(84);
    private GridLength _url = new(300);
    private GridLength _text = new(200);
    private GridLength _from = new(210);

    public GridLength Name
    {
        get => _name;
        set => Set(ref _name, value, nameof(Name));
    }

    public GridLength Type
    {
        get => _type;
        set => Set(ref _type, value, nameof(Type));
    }

    /// <summary>
    /// 地址列。以前是 Width="*"，GridSplitter 跨不过弹性列，
    /// 拖这一列的分隔条要么没反应要么把邻列挤飞；改成固定宽 + 末尾留一个
    /// 空的 * 填充列吸收剩余空间，五列就都能拖了。
    /// </summary>
    public GridLength Url
    {
        get => _url;
        set => Set(ref _url, value, nameof(Url));
    }

    public GridLength Text
    {
        get => _text;
        set => Set(ref _text, value, nameof(Text));
    }

    public GridLength From
    {
        get => _from;
        set => Set(ref _from, value, nameof(From));
    }

    private void Set(ref GridLength field, GridLength value, string name)
    {
        if (field == value) return;

        field = value;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>扫描结果一行。</summary>
public sealed class ScanRow : INotifyPropertyChanged
{
    public string Url { get; init; } = "";
    public string SourcePage { get; init; } = "";
    public string TypeText { get; init; } = "";
    public string FileName { get; init; } = "";

    /// <summary>链接上的文字，勾了「将链接文字用作下载描述」就带进任务里。</summary>
    public string Text { get; init; } = "";

    /// <summary>列表里显示用，没有文字时补个短横。</summary>
    public string TextShown => string.IsNullOrWhiteSpace(Text) ? "—" : Text;

    /// <summary>「来自页面」列表里显示的样子：同一个站就只留路径，跨站才显示完整地址。</summary>
    public string SourcePageShown { get; init; } = "";

    /// <summary>页面上的发布日期（yyyy-MM-dd），可能为空。</summary>
    public string UploadDate { get; init; } = "";

    public bool IsHtml { get; init; }
    public bool IsImage { get; init; }
    public bool IsDuplicate { get; init; }

    private bool _selected = true;
    private bool _isVisible = true;

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
        }
    }

    /// <summary>被「结果筛选」隐藏时为 false，绑定到行的 Visibility。</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value) return;
            _isVisible = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
        }
    }

    /// <summary>被筛选隐藏之前的勾选状态，取消隐藏时还原。</summary>
    public bool SelectedBeforeFilter { get; set; } = true;

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// 动态抓取器：拿窗口里那个隐藏的 WebView2 真的把页面打开、跑完脚本，
/// 再把「渲染后的 DOM + performance 里出现过的媒体地址」拼成一段 HTML 交给同一个解析器。
/// 所有 WebView2 调用都切回 UI 线程，调用方可以在任意线程 await。
/// </summary>
internal sealed class BrowserFetcher : IDisposable
{
    /// <summary>只把像媒体的资源拼进结果，避免把 API 请求也当成候选页面。</summary>
    private const string ExtractScript = """
        (function () {
            var out = [];
            try {
                if (document.documentElement) out.push(document.documentElement.outerHTML);
            } catch (e) {}

            out.push('<!--dm-resources-->');

            var rx = /\.(m3u8|mpd|mp4|webm|mov|mkv|flv|mp3|m4a|aac|ogg|opus|wav|flac|jpe?g|png|gif|webp|avif|zip|rar|7z|pdf)(\?|$)/i;

            try {
                var list = performance.getEntriesByType('resource');
                for (var i = 0; i < list.length; i++) {
                    var u = list[i].name;
                    if (!u || !rx.test(u)) continue;
                    out.push('<a href="' + u.replace(/&/g, '&amp;').replace(/"/g, '%22') + '"></a>');
                }
            } catch (e) {}

            return out.join('');
        })()
        """;

    private readonly WebView2 _view;
    private readonly Dispatcher _dispatcher;
    private readonly string _cookie;
    private readonly string _userAgent;

    private bool _ready;

    public BrowserFetcher(WebView2 view, string cookie, string userAgent, Dispatcher dispatcher)
    {
        _view = view;
        _cookie = cookie;
        _userAgent = userAgent;
        _dispatcher = dispatcher;
    }

    public async Task<bool> TryInitAsync()
    {
        return await _dispatcher.InvokeAsync(TryInitCoreAsync).Task.Unwrap().ConfigureAwait(false);
    }

    private async Task<bool> TryInitCoreAsync()
    {
        if (_ready) return true;

        try
        {
            // 用户数据目录放便携目录里，别去碰 %TEMP% 和 %APPDATA%
            var dataDirectory = Path.Combine(AppContext.BaseDirectory, "data", "webview2");
            Directory.CreateDirectory(dataDirectory);

            var environment = await CoreWebView2Environment.CreateAsync(null, dataDirectory);
            await _view.EnsureCoreWebView2Async(environment);

            var core = _view.CoreWebView2;

            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = false;

            if (!string.IsNullOrWhiteSpace(_userAgent))
                core.Settings.UserAgent = _userAgent;

            _ready = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public Task<string?> FetchAsync(string url, CancellationToken token)
        => _dispatcher.InvokeAsync(() => FetchCoreAsync(url, token)).Task.Unwrap();

    private async Task<string?> FetchCoreAsync(string url, CancellationToken token)
    {
        if (!_ready && !await TryInitCoreAsync()) return null;
        if (token.IsCancellationRequested) return null;

        var core = _view.CoreWebView2;
        ApplyCookies(core, url, _cookie);

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            core.NavigationCompleted -= OnNavigationCompleted;
            completion.TrySetResult(args.IsSuccess);
            if (!args.IsSuccess) completion.TrySetException(new InvalidOperationException(args.WebErrorStatus.ToString()));
        }

        core.NavigationCompleted += OnNavigationCompleted;

        using var registration = token.Register(() =>
        {
            completion.TrySetCanceled(token);
        });

        try
        {
            core.Navigate(url);
            await completion.Task.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            core.NavigationCompleted -= OnNavigationCompleted;
        }

        // 单页应用导航完成后还会再拉一批数据，给一点时间
        await Task.Delay(800, token).ConfigureAwait(true);

        try
        {
            var json = await core.ExecuteScriptAsync(ExtractScript).ConfigureAwait(true);
            return JsonSerializer.Deserialize<string>(json);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把扩展传来的 Cookie 头拆成一条条塞进浏览器，登录态才带得过去。</summary>
    private static void ApplyCookies(CoreWebView2 core, string url, string cookieHeader)
    {
        if (string.IsNullOrWhiteSpace(cookieHeader)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;

        try
        {
            var manager = core.CookieManager;

            foreach (var part in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var index = part.IndexOf('=');
                if (index <= 0) continue;

                var name = part[..index].Trim();
                var value = part[(index + 1)..].Trim();
                if (name.Length == 0) continue;

                manager.AddOrUpdateCookie(manager.CreateCookie(name, value, uri.Host, "/"));
            }
        }
        catch
        {
            // Cookie 塞不进去不影响抓取，只是可能抓不到登录后的内容
        }
    }

    public void Dispose()
    {
        try { _view.Dispose(); } catch { }
    }
}
