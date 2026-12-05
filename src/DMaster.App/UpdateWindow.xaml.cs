using System.ComponentModel;
using System.IO;
using System.Windows;
using DMaster.Core;

namespace DMaster.App;

/// <summary>发现新版本后的确认窗：显示版本与更新说明，点「立即更新」才下载安装。</summary>
public partial class UpdateWindow : ChromeWindow
{
    private readonly UpdateInfo _info;
    private bool _busy;

    public UpdateWindow(UpdateInfo info)
    {
        InitializeComponent();

        _info = info;
        TitleText.Text = $"发现新版本 v{info.Version}";
        VersionText.Text = $"当前版本 {UpdateService.VersionText} → 新版本 v{info.Version}";
        NotesText.Text = string.IsNullOrWhiteSpace(info.Notes) ? "（这个版本没有附带更新说明）" : info.Notes;

        Closing += OnClosing;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // 下载/安装途中不让关，避免留个半截
        if (_busy) e.Cancel = true;
    }

    private void Later_Click(object sender, RoutedEventArgs e) => Close();

    private void Update_Click(object sender, RoutedEventArgs e) => _ = StartUpdateAsync();

    private async Task StartUpdateAsync()
    {
        if (_busy) return;

        _busy = true;
        ButtonsPanel.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 0;
        StatusText.Text = "正在下载更新包…";

        var dest = Path.Combine(Path.GetTempPath(), "DMaster-update", $"DMaster-Setup-{_info.Version}.exe");

        try
        {
            var progress = new Progress<double>(p =>
            {
                Progress.Value = p * 100;
                StatusText.Text = $"正在下载… {p:P0}";
            });

            var ok = await UpdateChecker.DownloadAsync(_info, dest, progress);

            if (!ok)
            {
                StatusText.Text = "下载的文件和清单里的 SHA-256 不一致，已放弃。";
                _busy = false;
                ButtonsPanel.IsEnabled = true;
                return;
            }

            Progress.Value = 100;
            StatusText.Text = "校验通过，正在退出并安装…";

            if (Owner is MainWindow main)
            {
                main.InstallUpdateAndRestart(dest);
                return;
            }

            // 理论上不会走到这里；兜底直接关掉程序，让用户自己重开
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            StatusText.Text = "更新失败：" + ex.Message;
            _busy = false;
            ButtonsPanel.IsEnabled = true;
        }
    }
}
