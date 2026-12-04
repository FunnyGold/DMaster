using System.IO;
using System.Text;
using System.Windows;
using DMaster.Core;

namespace DMaster.App;

public partial class AddTaskWindow : ChromeWindow
{
    private static readonly int[] ThreadOptions = { 1, 2, 4, 8, 16, 32 };

    /// <summary>当前任务列表里已有的链接，「从任务列表导入」用。</summary>
    private readonly List<string> _existing;

    public List<DownloadTask> CreatedTasks { get; } = new();
    public bool StartNow { get; private set; }

    public AddTaskWindow(string folder, int threads, string? prefill = null,
                         IEnumerable<string>? existingUrls = null)
    {
        InitializeComponent();

        _existing = (existingUrls ?? Array.Empty<string>()).ToList();

        FolderBox.Text = folder;
        ThreadBox.ItemsSource = ThreadOptions;
        ThreadBox.SelectedItem = ThreadOptions.Contains(threads) ? threads : 8;

        if (!string.IsNullOrWhiteSpace(prefill))
            UrlBox.Text = prefill.Trim();

        UpdateStats();

        Loaded += (_, _) =>
        {
            UrlBox.Focus();
            UrlBox.CaretIndex = UrlBox.Text.Length;
        };
    }

    /// <summary>
    /// 从多行文本里提链接：空行、# 开头的注释行、不是 http/https 的行都跳过。
    /// </summary>
    private static List<string> Parse(string text) => text
        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(s => s.Trim())
        .Where(s => s.Length > 0 && !s.StartsWith("#", StringComparison.Ordinal))
        .Where(FileNaming.IsHttpUrl)
        .Distinct()
        .ToList();

    private void UrlBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => UpdateStats();

    private void UpdateStats()
    {
        if (StatsText == null) return;   // 构造期间 TextChanged 可能早于控件就位

        var lines = UrlBox.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0 && !s.StartsWith("#", StringComparison.Ordinal))
            .ToList();

        var good = lines.Count(FileNaming.IsHttpUrl);
        var bad = lines.Count - good;

        StatsText.Text = lines.Count == 0
            ? ""
            : bad == 0
                ? $"有效链接 {good} 条"
                : $"有效链接 {good} 条（另外 {bad} 行不符合 http/https 格式，会被跳过）";
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var folder = FileDialogs.PickFolder(this,
            Directory.Exists(FolderBox.Text) ? FolderBox.Text : null, "选择保存位置");

        if (folder != null) FolderBox.Text = folder;
    }

    private void Load_Click(object sender, RoutedEventArgs e)
    {
        var picked = FileDialogs.PickFiles(this, "", "选择链接列表", "文本文件|*.txt", false);
        if (picked == null || picked.Length == 0) return;

        try
        {
            // 记事本存的 txt 可能是 GBK，但链接本身是 ASCII，按 UTF-8 读也能提出来
            using var sr = new StreamReader(picked[0], Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            UrlBox.Text = sr.ReadToEnd();
        }
        catch (Exception ex)
        {
            AppServices.ShowError("读取失败：" + ex.Message);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var list = Parse(UrlBox.Text);
        if (list.Count == 0)
        {
            AppServices.ShowError("文本框里没有有效的 http/https 链接可存。");
            return;
        }

        var savePath = FileDialogs.SaveFile(this, "", "保存链接列表",
            "下载链接列表.txt", "文本文件|*.txt", ".txt");

        if (savePath == null) return;

        try
        {
            File.WriteAllText(savePath, string.Join(Environment.NewLine, list), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            AppServices.ShowError("保存失败：" + ex.Message);
        }
    }

    private void ImportFromTasks_Click(object sender, RoutedEventArgs e)
    {
        if (_existing.Count == 0)
        {
            AppServices.ShowError("任务列表是空的，没有可导入的链接。");
            return;
        }

        UrlBox.Text = string.Join(Environment.NewLine, _existing);
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => Collect(held: false);

    private void Queue_Click(object sender, RoutedEventArgs e) => Collect(held: true);

    private void Collect(bool held)
    {
        var urls = Parse(UrlBox.Text);

        if (urls.Count == 0)
        {
            var raw = UrlBox.Text;

            if (raw.Contains("magnet:", StringComparison.OrdinalIgnoreCase))
                AppServices.ShowError("这是磁力链，请用工具栏的「BT下载」添加。");
            else if (Ed2kLink.IsLink(raw.Trim()))
                AppServices.ShowError("这是 ED2K 链接，DMaster 不支持 ED2K 下载（可在「设置 → BitTorrent」里配置交给外部程序）。");
            else
                AppServices.ShowError("没有可用的下载地址。每行一个 http / https 链接。");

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

        // 限速留空 = 用全局设置；填了就得是能认出来的正整数
        var speedText = SpeedBox.Text.Trim();
        var speedKB = 0;
        if (speedText.Length > 0 && (!int.TryParse(speedText, out speedKB) || speedKB < 0))
        {
            AppServices.ShowError("限速只能填数字（单位 KB/s），留空表示用全局设置。");
            return;
        }

        var threads = ThreadBox.SelectedItem is int t ? t : 8;
        var user = UserBox.Text.Trim();
        var pass = PassBox.Password;

        CreatedTasks.Clear();

        foreach (var url in urls)
        {
            CreatedTasks.Add(new DownloadTask
            {
                Url = url,
                TargetFolder = folder,
                Threads = threads,
                SpeedLimitKB = speedKB,
                Source = "新建任务",
                Username = user.Length > 0 ? user : null,
                Password = user.Length > 0 ? pass : null,
                // 加入队列的任务先挂成「待下载」，等用户回主界面自己点开始
                State = held ? TaskState.Held : TaskState.Queued
            });
        }

        StartNow = !held;
        DialogResult = true;
    }
}
