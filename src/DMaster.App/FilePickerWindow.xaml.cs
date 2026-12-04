using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DMaster.App;

public enum PickerMode
{
    OpenFile,
    OpenFolder,
    SaveFile
}

public sealed class FileEntry
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool IsFolder { get; init; }
    public string SizeText { get; init; } = "";
    public bool MatchesFilter { get; init; }

    public override string ToString() => Name;
}

/// <summary>自绘的文件/文件夹选择器（替换系统 OpenFileDialog / OpenFolderDialog / SaveFileDialog）。</summary>
public partial class FilePickerWindow : ChromeWindow
{
    private readonly ObservableCollection<FileEntry> _entries = new();
    private string _current = "";
    private string[] _patterns = Array.Empty<string>();

    public FilePickerWindow()
    {
        InitializeComponent();
        EntryList.ItemsSource = _entries;
    }

    public PickerMode Mode { get; set; } = PickerMode.OpenFile;

    /// <summary>打开时进入的目录；空则用桌面/文档。</summary>
    public string? InitialPath { get; set; }

    /// <summary>"文本文件|*.txt|所有文件|*.*" 这样的过滤器，只取最后一段作为匹配规则。</summary>
    public string Filter { get; set; } = "";

    public bool MultiSelect { get; set; }

    public string DefaultExtension { get; set; } = "";

    /// <summary>用户输入的默认文件名（保存模式）。</summary>
    public string SuggestedName { get; set; } = "";

    public string? Result { get; private set; }
    public string[] Results { get; private set; } = Array.Empty<string>();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _patterns = ParsePatterns(Filter);
        OkBtn.Content = Mode switch
        {
            PickerMode.SaveFile => "保存",
            PickerMode.OpenFolder => "选择文件夹",
            _ => "打开"
        };

        if (Mode == PickerMode.OpenFolder && NameBox.Parent is Grid nameRow)
            nameRow.Visibility = Visibility.Collapsed;

        if (Mode == PickerMode.SaveFile)
        {
            NameBox.Text = SuggestedName;
            HintText.Text = "输入文件名后点「保存」";
        }
        else
        {
            HintText.Text = _patterns.Length > 0
                ? "只显示 " + string.Join("、", _patterns)
                : "显示全部文件";
        }

        FillDrives();
        NavigateTo(string.IsNullOrWhiteSpace(InitialPath) ? DefaultStart() : InitialPath!);
    }

    // ---------------- 目录 / 列表 ----------------

    /// <summary>没指定初始目录时，按用途挑一个最顺手的起点。</summary>
    private string DefaultStart()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        // 选程序（*.exe）从 Program Files 开始
        if (Mode == PickerMode.OpenFile && _patterns.Any(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (Directory.Exists(programFiles)) return programFiles;
        }

        // 选文件（种子/文本）从下载目录开始；保存从文档开始
        if (Mode == PickerMode.OpenFile && Directory.Exists(downloads)) return downloads;
        if (Mode == PickerMode.SaveFile && Directory.Exists(documents)) return documents;

        if (Directory.Exists(desktop)) return desktop;
        return Directory.Exists(documents) ? documents : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private void FillDrives()
    {
        var drives = new List<string>();

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.IsReady) drives.Add(drive.RootDirectory.FullName);
                }
                catch
                {
                    // 光驱/网络盘读不到就跳过
                }
            }
        }
        catch
        {
            // 枚举驱动器失败就只留快捷位置
        }

        DriveBox.ItemsSource = drives;
    }

    private void NavigateTo(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);

            if (File.Exists(full)) full = Path.GetDirectoryName(full) ?? full;
            if (!Directory.Exists(full)) return;

            _current = full;
            PathBox.Text = full;

            var entries = new List<FileEntry>();

            foreach (var dir in SafeDirs(full))
            {
                entries.Add(new FileEntry
                {
                    Name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar)),
                    FullPath = dir,
                    IsFolder = true
                });
            }

            if (Mode != PickerMode.OpenFolder)
            {
                foreach (var file in SafeFiles(full))
                {
                    var name = Path.GetFileName(file);

                    if (!Matches(name)) continue;

                    long length = 0;
                    try { length = new FileInfo(file).Length; } catch { }

                    entries.Add(new FileEntry
                    {
                        Name = name,
                        FullPath = file,
                        IsFolder = false,
                        SizeText = Core.DownloadTask.FormatBytes(length)
                    });
                }
            }

            _entries.Clear();
            foreach (var entry in entries
                         .OrderBy(e => e.IsFolder ? 0 : 1)
                         .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                _entries.Add(entry);
            }


        }
        catch
        {
            // 路径无效就直接忽略
        }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.EnumerateDirectories(dir).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeFiles(string dir)
    {
        try { return Directory.EnumerateFiles(dir).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    private bool Matches(string fileName)
        => _patterns.Length == 0 || _patterns.Any(p => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p, fileName, true));

    private static string[] ParsePatterns(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return Array.Empty<string>();

        // "文本文件|*.txt|所有文件|*.*" → 取最后一段
        var last = filter.Split('|').LastOrDefault() ?? "";
        return last.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    // ---------------- 交互 ----------------

    private void Go_Click(object sender, RoutedEventArgs e) => NavigateTo(PathBox.Text);

    private void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) NavigateTo(PathBox.Text);
    }

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        var parent = Path.GetDirectoryName(_current.TrimEnd(Path.DirectorySeparatorChar));
        if (!string.IsNullOrEmpty(parent)) NavigateTo(parent);
    }

    private void GoDesktop_Click(object sender, RoutedEventArgs e)
        => NavigateTo(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));

    private void GoDownloads_Click(object sender, RoutedEventArgs e)
        => NavigateTo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));

    private void GoDocuments_Click(object sender, RoutedEventArgs e)
        => NavigateTo(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

    private void DriveBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DriveBox.SelectedItem is string drive) NavigateTo(drive);
    }

    private void EntryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EntryList.SelectedItem is not FileEntry entry) return;

        if (entry.IsFolder)
        {
            HintText.Text = entry.FullPath;
            return;
        }

        if (Mode != PickerMode.OpenFolder && NameBox.Visibility == Visibility.Visible)
        {
            NameBox.Text = entry.Name;
            HintText.Text = entry.FullPath;
        }
    }

    private void EntryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EntryList.SelectedItem is not FileEntry entry) return;

        if (entry.IsFolder)
        {
            NavigateTo(entry.FullPath);
            return;
        }

        if (Mode == PickerMode.OpenFile)
        {
            AcceptFiles(new[] { entry.FullPath });
        }
    }

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Ok_Click(sender, e);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        switch (Mode)
        {
            case PickerMode.SaveFile:
                AcceptSave();
                break;

            case PickerMode.OpenFolder:
                AcceptFolder();
                break;

            default:
                AcceptOpen();
                break;
        }
    }

    private void AcceptFolder()
    {
        var folder = EntryList.SelectedItem is FileEntry { IsFolder: true } entry
            ? entry.FullPath
            : _current;

        if (!Directory.Exists(folder))
        {
            MessageWindow.Show("先选一个文件夹。", "选择文件夹", owner: this);
            return;
        }

        Result = folder;
        Results = new[] { folder };
        DialogResult = true;
    }

    private void AcceptOpen()
    {
        var selected = EntryList.SelectedItems.OfType<FileEntry>().Where(x => !x.IsFolder).Select(x => x.FullPath).ToList();

        if (selected.Count == 0)
        {
            var typed = NameBox.Text.Trim();

            if (typed.Length > 0)
            {
                var full = Path.IsPathRooted(typed) ? typed : Path.Combine(_current, typed);
                if (File.Exists(full)) selected.Add(full);
            }
        }

        if (selected.Count == 0)
        {
            MessageWindow.Show("先选一个文件。", "打开文件", owner: this);
            return;
        }

        AcceptFiles(MultiSelect ? selected.ToArray() : new[] { selected[0] });
    }

    private void AcceptFiles(string[] files)
    {
        Result = files[0];
        Results = files;
        DialogResult = true;
    }

    private void AcceptSave()
    {
        var name = NameBox.Text.Trim();

        if (name.Length == 0)
        {
            MessageWindow.Show("先输入文件名。", "保存文件", owner: this);
            return;
        }

        var full = Path.IsPathRooted(name) ? name : Path.Combine(_current, name);

        if (string.IsNullOrEmpty(Path.GetExtension(full)) && !string.IsNullOrEmpty(DefaultExtension))
            full += DefaultExtension.StartsWith('.') ? DefaultExtension : "." + DefaultExtension;

        if (File.Exists(full) &&
            !MessageWindow.Confirm($"文件已存在，要覆盖吗？\n\n{full}", "保存文件", warning: true, owner: this))
            return;

        Result = full;
        Results = new[] { full };
        DialogResult = true;
    }
}

/// <summary>自绘文件选择器的静态入口，调用方式和系统对话框接近。</summary>
internal static class FileDialogs
{
    public static string? PickFolder(Window? owner, string? initial, string title)
    {
        var window = new FilePickerWindow
        {
            Mode = PickerMode.OpenFolder,
            Title = title,
            InitialPath = initial,
            Owner = owner
        };

        return window.ShowDialog() == true ? window.Result : null;
    }

    public static string[]? PickFiles(Window? owner, string initial, string title, string filter, bool multi)
    {
        var window = new FilePickerWindow
        {
            Mode = PickerMode.OpenFile,
            Title = title,
            InitialPath = initial,
            Filter = filter,
            MultiSelect = multi,
            Owner = owner
        };

        return window.ShowDialog() == true ? window.Results : null;
    }

    public static string? SaveFile(Window? owner, string initial, string title, string suggestedName, string filter, string defaultExtension)
    {
        var window = new FilePickerWindow
        {
            Mode = PickerMode.SaveFile,
            Title = title,
            InitialPath = initial,
            SuggestedName = suggestedName,
            Filter = filter,
            DefaultExtension = defaultExtension,
            Owner = owner
        };

        return window.ShowDialog() == true ? window.Result : null;
    }
}
