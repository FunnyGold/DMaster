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
    private bool _installing;
    private bool _closing;
    private bool _cancelRequested;
    private bool _acceptProgress;
    private CancellationTokenSource? _downloadCts;

    public UpdateWindow(UpdateInfo info)
    {
        InitializeComponent();

        _info = info;
        TitleText.Text = $"发现新版本 v{info.Version}";
        VersionText.Text = $"当前版本 {UpdateService.VersionText} → 新版本 v{info.Version}";
        NotesText.Text = string.IsNullOrWhiteSpace(info.Notes) ? "（这个版本没有附带更新说明）" : info.Notes;

        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _closing = true;
            _acceptProgress = false;
            CancelDownload();
        };
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // 只有真正进入 helper/安装阶段才阻止关闭；下载阶段关闭/Alt+F4 等价于取消下载并放行关闭。
        if (_installing)
        {
            e.Cancel = true;
            return;
        }

        if (_busy)
        {
            _closing = true;
            _acceptProgress = false;
            _cancelRequested = true;
            CancelDownload();
        }
    }

    /// <summary>主窗口确认 helper 已启动、即将退出时调用：放行本窗关闭，避免把主窗口退出流程卡住。</summary>
    internal void AllowCloseForInstall()
    {
        _installing = false;
        _busy = false;
        _closing = true;
        _acceptProgress = false;
        CancelDownload();
    }

    private void CancelDownload()
    {
        var cts = _downloadCts;
        if (cts is null) return;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 下载任务刚好已收尾并释放 CTS
        }
    }

    private void Later_Click(object sender, RoutedEventArgs e) => Close();

    private void Update_Click(object sender, RoutedEventArgs e) => _ = StartUpdateAsync();

    private void CancelDownload_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy || _installing || _closing) return;

        _cancelRequested = true;
        _acceptProgress = false;
        CancelDownloadBtn.IsEnabled = false;
        StatusText.Text = "正在取消下载…";
        CancelDownload();
    }

    private void ShowRetryButtons()
    {
        _cancelRequested = false;
        UpdateBtn.IsEnabled = true;
        LaterBtn.IsEnabled = true;
        CancelDownloadBtn.Visibility = Visibility.Collapsed;
        CancelDownloadBtn.IsEnabled = false;
        Progress.Visibility = Visibility.Collapsed;
    }

    private async Task StartUpdateAsync()
    {
        if (_busy) return;

        var isPortable = !UpdateService.IsInstalledCopy();
        if (isPortable && !_info.HasPortablePackage)
        {
            Diag.Log("[update] 已中止：当前是便携版，但更新清单缺少 portableUrl / portableSha256 / portableSize");
            StatusText.Text = "当前是便携版，但更新清单缺少便携包信息（portableUrl / portableSha256 / portableSize），已中止更新。请等待发布者修正清单；不会改用安装包。";
            return;
        }

        _busy = true;
        _installing = false;
        _closing = false;
        _cancelRequested = false;
        _acceptProgress = true;

        UpdateBtn.IsEnabled = false;
        LaterBtn.IsEnabled = false;
        CancelDownloadBtn.Content = "取消下载";
        CancelDownloadBtn.Visibility = Visibility.Visible;
        CancelDownloadBtn.IsEnabled = true;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 0;
        StatusText.Text = isPortable ? "正在下载便携更新包…" : "正在下载安装包…";

        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        var token = cts.Token;

        var dest = isPortable
            ? Path.Combine(Path.GetTempPath(), "DMaster-update", $"DMaster-{_info.Version}-portable.zip")
            : Path.Combine(Path.GetTempPath(), "DMaster-update", $"DMaster-Setup-{_info.Version}.exe");

        try
        {
            var progress = new Progress<double>(p =>
            {
                if (!_acceptProgress || _closing || _installing || _cancelRequested) return;
                Progress.Value = p * 100;
                StatusText.Text = $"正在下载… {p:P0}";
            });

            var result = isPortable
                ? await UpdateChecker.DownloadPortableWithResultAsync(_info, dest, progress, token)
                : await UpdateChecker.DownloadWithResultAsync(_info, dest, progress, token);

            _acceptProgress = false;

            if (_closing)
            {
                // 用户已通过关闭窗/Alt+F4 取消并关闭，不再操作界面，.part 由下载器 finally 清理。
                return;
            }

            if (!result.Success)
            {
                var cancelled = result.Reason == DownloadFailureReason.Cancelled;
                Diag.Log(
                    $"[update] {(cancelled ? "下载取消" : "下载/校验失败")}：原因={result.Reason}；{result.Detail}；" +
                    $"期望大小={result.ExpectedSize}；实际大小={result.ActualSize}；" +
                    $"Content-Length={result.ContentLength?.ToString() ?? "无"}；已比较哈希={result.HashCompared}");

                StatusText.Text = cancelled
                    ? "已取消下载。"
                    : (result.Reason == DownloadFailureReason.HashMismatch ? "校验失败：" : "下载失败：") + result.Message;

                _busy = false;
                _installing = false;
                ShowRetryButtons();
                return;
            }

            // 下载和校验都通过：从这里开始才是真正的安装阶段，锁定按钮并拦截关闭。
            _installing = true;
            _acceptProgress = false;
            UpdateBtn.IsEnabled = false;
            LaterBtn.IsEnabled = false;
            CancelDownloadBtn.Visibility = Visibility.Collapsed;
            CancelDownloadBtn.IsEnabled = false;
            Progress.Value = 100;
            StatusText.Text = "校验通过，正在退出并安装…";

            var main = Owner as MainWindow ?? Application.Current.MainWindow as MainWindow;
            if (main == null)
            {
                _installing = false;
                _busy = false;
                ShowRetryButtons();
                StatusText.Text = "安装失败：找不到主窗口，无法启动更新助手，请重试。";
                Diag.Log("[update] 找不到主窗口，未能启动更新助手");
                return;
            }

            if (!main.InstallUpdateAndRestart(dest, isPortable, out var error))
            {
                _installing = false;
                _busy = false;
                ShowRetryButtons();
                StatusText.Text = "安装失败：无法启动更新助手：" + error;
                Diag.Log("[update] 启动更新助手失败：" + error);
                return;
            }

            // 主窗口已设置 _reallyExit 并关闭（本窗也已放行关闭），不再操作界面。
        }
        catch (OperationCanceledException) when (_cancelRequested || token.IsCancellationRequested)
        {
            _acceptProgress = false;
            Diag.Log("[update] 下载已取消（异常路径）");
            if (!_closing)
            {
                _busy = false;
                _installing = false;
                ShowRetryButtons();
                StatusText.Text = "已取消下载。";
            }
        }
        catch (Exception ex)
        {
            _acceptProgress = false;
            Diag.Log("[update] 更新流程异常：" + ex);
            if (!_closing)
            {
                _busy = false;
                _installing = false;
                ShowRetryButtons();
                StatusText.Text = "更新失败：" + ex.Message;
            }
        }
        finally
        {
            _acceptProgress = false;
            if (ReferenceEquals(_downloadCts, cts)) _downloadCts = null;
            cts.Dispose();
        }
    }
}
