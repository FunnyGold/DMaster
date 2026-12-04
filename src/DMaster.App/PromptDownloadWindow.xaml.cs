using System.IO;
using System.Windows;
using DMaster.Core;

namespace DMaster.App;

/// <summary>
/// 右键「使用 DMaster 下载」弹出的确认窗：显示地址，让用户改保存位置和文件名。
/// </summary>
public partial class PromptDownloadWindow : ChromeWindow
{
    public string Url { get; }
    public string Folder { get; private set; }
    public string FileName { get; private set; } = "";

    /// <summary>最终要写进任务里的下载描述；用户没勾「把链接文字用作下载描述」时是 null。</summary>
    public string? Description { get; private set; }

    /// <summary>按 URL 推导出来的原始文件名，取消「用链接文字作文件名」时恢复它。</summary>
    private readonly string _suggestedName;

    /// <summary>扩展抓来的页面发布日期（"YYYY-MM-DD"），没有就是空串。</summary>
    private readonly string _pageDate;

    /// <summary>「用链接文字作文件名」当前是否生效。</summary>
    private bool _useLinkName;

    /// <summary>「文件名前加日期」当前是否生效。</summary>
    private bool _usePageDate;

    public PromptDownloadWindow(PromptRequest request, string defaultFolder)
    {
        InitializeComponent();

        Url = (request.Url ?? "").Trim();
        Folder = string.IsNullOrWhiteSpace(defaultFolder) ? "" : defaultFolder;

        _suggestedName = SuggestName(request);

        _pageDate = NormalizeDate(request.PageDate);

        UrlBox.Text = Url;
        FolderBox.Text = Folder;
        NameBox.Text = _suggestedName;

        // 没抓到日期就不显示这个选项，免得用户点了却没反应
        if (_pageDate.Length > 0)
        {
            UsePageDateBtn.Visibility = Visibility.Visible;
            UsePageDateBtn.ToolTip = $"在文件名前加上 {_pageDate}";
        }

        // 旧版扩展只发 source，新版分开发了 linkText / pageTitle
        var linkText = (request.LinkText ?? "").Trim();
        if (linkText.Length == 0) linkText = (request.Source ?? "").Trim();

        var pageTitle = (request.PageTitle ?? "").Trim();

        if (linkText.Length > 0)
        {
            LinkTextBox.Text = linkText;
            LinkTextBox.ToolTip = linkText;
            UseLinkTextBox.IsChecked = true;
        }
        else
        {
            LinkTextCard.Visibility = Visibility.Collapsed;
            // 没有链接文字，「用链接文字作文件名」就没有意义
            UseLinkNameBtn.Visibility = Visibility.Collapsed;
        }

        // 页面标题和链接文字一样时就不用重复显示了
        if (pageTitle.Length > 0 && !string.Equals(pageTitle, linkText, StringComparison.Ordinal))
        {
            var shown = pageTitle.Length > 120 ? pageTitle[..120] + "…" : pageTitle;
            SourceText.Text = $"来自页面：{shown}";
            SourceText.ToolTip = pageTitle;
        }
        else
        {
            SourceText.Visibility = Visibility.Collapsed;
        }

        UrlBox.ToolTip = Url;

        NameHint.Text = "留空则按服务器返回的名字保存；已存在的同名文件会自动加 (1)、(2)";

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
            NameBox.CaretIndex = NameBox.Text.Length;
        };
    }


    private static string SuggestName(PromptRequest request)
        => PromptNaming.Suggest(request.Url, request.FileName);

    /// <summary>把 "2026-10-21" / "2026/10/21" / ISO 时间串统一成 "YYYY-MM-DD"；认不出来就返回空串。</summary>
    private static string NormalizeDate(string? raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length < 8) return "";

        var head = s.Length > 10 && (s[4] == '-' || s[4] == '/') ? s[..10] : s;
        head = head.Replace('/', '-');

        return DateTime.TryParse(head, out var dt) ? dt.ToString("yyyy-MM-dd") : "";
    }

    /// <summary>当前选项下应该得到的文件名（不含日期前缀）。</summary>
    private string ComposeName()
    {
        var name = _suggestedName;

        if (_useLinkName && LinkTextBox.Text.Trim().Length > 0)
        {
            var ext = Path.GetExtension(name);
            if (ext.Length == 0) ext = Path.GetExtension(FileNaming.FromUrl(Url));
            name = FileNaming.Sanitize(LinkTextBox.Text.Trim() + ext);
        }

        return name;
    }

    private void ToggleLinkName_Click(object sender, RoutedEventArgs e)
    {
        if (LinkTextBox.Text.Trim().Length == 0) return;

        _useLinkName = !_useLinkName;
        UpdateOptionVisuals();
        RebuildName();
    }

    private void TogglePageDate_Click(object sender, RoutedEventArgs e)
    {
        if (_pageDate.Length == 0) return;

        _usePageDate = !_usePageDate;
        UpdateOptionVisuals();
        RebuildName();
    }

    /// <summary>按钮的选中态靠背景色和勾号表示，比勾选框显眼。</summary>
    private void UpdateOptionVisuals()
    {
        PaintOption(UseLinkNameBtn, _useLinkName, "用链接文字作文件名");
        PaintOption(UsePageDateBtn, _usePageDate, "文件名前加日期");
    }

    private void PaintOption(System.Windows.Controls.Button? btn, bool on, string text)
    {
        if (btn == null) return;

        btn.Content = on ? "✓ " + text : text;
        btn.Background = (System.Windows.Media.Brush)FindResource(on ? "Accent" : "SoftBg");
        btn.Foreground = (System.Windows.Media.Brush)FindResource(on ? "InputBg" : "TextMain");
    }

    /// <summary>根据两个选项重算「文件名」框里的内容。</summary>
    private void RebuildName()
    {
        if (NameBox == null || LinkTextBox == null) return;

        var prefix = _usePageDate && _pageDate.Length > 0 ? $"[{_pageDate}] " : "";

        NameBox.Text = prefix + ComposeName();
        NameBox.CaretIndex = NameBox.Text.Length;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var folder = FileDialogs.PickFolder(this,
            Directory.Exists(FolderBox.Text) ? FolderBox.Text : null, "选择保存位置");

        if (folder != null) FolderBox.Text = folder;
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (!FileNaming.IsHttpUrl(Url))
        {
            AppServices.ShowError("这个地址不是 http / https 链接，无法下载。");
            return;
        }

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

        // 勾选项的结果已经在 NameBox 里了，用户还可能手动改过，直接用它
        var typed = Path.GetFileName(NameBox.Text.Trim());

        Folder = folder;

        // 留空就是「交给服务器」：不预设路径，让引擎按 Content-Disposition 或地址推断。
        // 以前这里 Sanitize("") 会得到 "download"，于是一个没有扩展名的文件落盘，
        // 和界面上「留空则按服务器返回的名字保存」的说明对不上。
        FileName = typed.Length == 0 ? "" : FileNaming.Sanitize(typed);

        var linkText = LinkTextBox.Text.Trim();
        if (UseLinkTextBox.IsChecked == true && linkText.Length > 0)
            Description = linkText.Length > 200 ? linkText[..200] : linkText;

        DialogResult = true;
    }
}
