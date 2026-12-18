using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DMaster.Core;

namespace DMaster.App;

public partial class SettingsWindow : ChromeWindow
{
    private static readonly int[] ThreadOptions = { 1, 2, 4, 8, 16, 32 };

    /// <summary>「下载完成后」下拉框的选项。</summary>
    private static readonly KeyValuePair<string, string>[] DoneOptions =
    {
        new("None", "什么都不做"),
        new("OpenFile", "打开下载好的文件"),
        new("OpenFolder", "打开所在文件夹并选中它"),
        new("Shutdown", "关机（等所有任务都结束后，再倒计时 60 秒）"),
        new("Sleep", "休眠（等所有任务都结束后）")
    };

    /// <summary>「HLS 码率」下拉框的选项。</summary>
    private static readonly KeyValuePair<string, string>[] HlsQualityOptions =
    {
        new("auto", "自动（这几路里最高的）"),
        new("1080", "1080p 优先"),
        new("720", "720p 优先"),
        new("480", "480p 优先"),
        new("lowest", "最低码率（最省流量）")
    };

    private readonly AppSettings _settings;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;

        FolderBox.Text = settings.DefaultFolder;
        TempFolderBox.Text = settings.TempFolder ?? "";

        HotkeyShowBox.Text = MainWindow.NormalizeHotkeyText(settings.HotkeyShowWindow, AppSettings.DefaultHotkeyShowWindow);
        HotkeyPauseBox.Text = MainWindow.NormalizeHotkeyText(settings.HotkeyPauseAll, AppSettings.DefaultHotkeyPauseAll);
        HotkeyNewBox.Text = MainWindow.NormalizeHotkeyText(settings.HotkeyNewTask, AppSettings.DefaultHotkeyNewTask);

        ThreadBox.ItemsSource = ThreadOptions;
        ThreadBox.SelectedItem = ThreadOptions.Contains(settings.DefaultThreads) ? settings.DefaultThreads : 8;

        var concurrency = Enumerable.Range(1, 10).ToArray();
        ConcurrentBox.ItemsSource = concurrency;
        ConcurrentBox.SelectedItem = concurrency.Contains(settings.MaxConcurrentTasks) ? settings.MaxConcurrentTasks : 3;

        SpeedBox.Text = settings.SpeedLimitKB.ToString();
        RetryBox.Text = settings.MaxRetries.ToString();
        ClipboardModeBox.ItemsSource = new[] { "不处理", "弹出 BT 下载窗", "自动开始下载" };
        ClipboardModeBox.SelectedIndex = settings.ClipboardMode switch
        {
            ClipboardMode.Off => 0,
            ClipboardMode.Start => 2,
            _ => 1
        };

        ExistingFileBox.ItemsSource = new[] { "自动加序号 (1)、(2)", "覆盖同名文件", "跳过不下载" };
        ExistingFileBox.SelectedIndex = settings.ExistingFile switch
        {
            ExistingFileAction.Overwrite => 1,
            ExistingFileAction.Skip => 2,
            _ => 0
        };

        AutoClearBox.IsChecked = settings.AutoClearCompleted;

        var keepOptions = new[] { 0, 5, 10, 20, 50, 100 };
        KeepCountBox.ItemsSource = keepOptions;
        KeepCountBox.SelectedItem = keepOptions.Contains(settings.KeepCompletedCount) ? settings.KeepCompletedCount : 20;

        BufferBox.Text = settings.BufferSizeKB.ToString();

        FolderSortBox.ItemsSource = new[] { "不分类", "按站点（域名）", "按文件类型", "站点 + 类型" };
        FolderSortBox.SelectedIndex = settings.FolderSort switch
        {
            FolderSortMode.BySite => 1,
            FolderSortMode.ByType => 2,
            FolderSortMode.BySiteAndType => 3,
            _ => 0
        };

        SpeedScheduleBox.IsChecked = settings.SpeedScheduleEnabled;
        SpeedStartBox.Text = settings.SpeedScheduleStart;
        SpeedEndBox.Text = settings.SpeedScheduleEnd;
        SpeedScheduleLimitBox.Text = settings.SpeedScheduleLimitKB.ToString();

        SmartSegmentsBox.IsChecked = settings.SmartSegments;

        DiskCheckBox.ItemsSource = new[] { "自动（按文件大小）", "固定余量", "不检查" };
        DiskCheckBox.SelectedIndex = settings.DiskCheckMode switch
        {
            DiskCheckMode.Fixed => 1,
            DiskCheckMode.Off => 2,
            _ => 0
        };
        DiskMarginBox.Text = settings.DiskMarginMB.ToString();

        BtPortBox.Text = settings.TorrentPort.ToString();
        BtUploadBox.Text = settings.TorrentUploadLimitKB.ToString();
        BtDhtBox.IsChecked = settings.TorrentDht;

        BtSeedModeBox.ItemsSource = new[] { "不做种（下完就停）", "按分享率停", "按时长停" };
        BtSeedModeBox.SelectedIndex = settings.TorrentSeedMode switch
        {
            SeedMode.Ratio => 1,
            SeedMode.Time => 2,
            _ => 0
        };
        BtSeedRatioBox.Text = settings.TorrentSeedRatio.ToString("0.0");
        BtSeedMinutesBox.Text = settings.TorrentSeedMinutes.ToString();
        BtMetaTimeoutBox.Text = settings.TorrentMetadataTimeoutSeconds.ToString();

        BtProxyNone.IsChecked = settings.BtProxyMode == TorrentProxyMode.None;
        BtProxySystem.IsChecked = settings.BtProxyMode == TorrentProxyMode.System;
        BtProxyPac.IsChecked = settings.BtProxyMode == TorrentProxyMode.Pac;
        BtProxyPacBox.Text = settings.BtProxyPacUrl ?? "";
        BtProxyPacBox.IsEnabled = settings.BtProxyMode == TorrentProxyMode.Pac;

        BtPexBox.IsChecked = settings.TorrentPex;
        BtLpdBox.IsChecked = settings.TorrentLpd;
        BtEncryptOnlyBox.IsChecked = settings.TorrentEncryptOnly;
        BtAutoTrackersBox.Text = settings.TorrentAutoTrackers;
        BtAutoUrlTrackersBox.IsChecked = settings.TorrentAutoUrlTrackers;
        BtTrackerListUrlBox.Text = settings.TorrentTrackerListUrl ?? "";

        Ed2kEnabledBox.IsChecked = settings.Ed2kEnabled;
        ApplyEd2kEnabled();

        var ed2kChoices = Ed2kClients.BuildChoices(settings.Ed2kHandler);
        Ed2kHandlerBox.ItemsSource = ed2kChoices;
        Ed2kHandlerBox.DisplayMemberPath = "Display";
        Ed2kHandlerBox.SelectedItem = ed2kChoices.FirstOrDefault(c => string.Equals(c.Value, settings.Ed2kHandler, StringComparison.OrdinalIgnoreCase))
                                      ?? ed2kChoices[0];

        StreamParallelBox.ItemsSource = new[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        StreamParallelBox.SelectedItem = Math.Clamp(settings.StreamParallelism, 1, 8);

        NotifyCountBox.ItemsSource = new[] { 1, 2, 3, 4, 5 };
        NotifyCountBox.SelectedItem = Math.Clamp(settings.NotifyMaxVisible, 1, 5);

        var secondOptions = new[] { 2.0, 3.0, 4.5, 6.0, 10.0 };
        NotifySecondsBox.ItemsSource = secondOptions;
        var wantedSeconds = Math.Clamp(settings.NotifyDurationMs, 2000, 15000) / 1000.0;
        NotifySecondsBox.SelectedItem = secondOptions
            .OrderBy(v => Math.Abs(v - wantedSeconds))
            .First();
        ConfirmQuickAddBox.IsChecked = settings.ConfirmQuickAdd;
        ConfirmBulkBox.IsChecked = settings.ConfirmBulkAdd;
        AutoResumeBox.IsChecked = settings.AutoResumeOnStartup;
        UpdateAutoBox.IsChecked = settings.UpdateAutoCheck;
        UpdateFeedBox.Text = settings.UpdateFeedUrl ?? "";
        UpdateVersionText.Text = $"当前版本 {UpdateService.VersionText}";
        UpdateFeedBox.TextChanged += UpdateFeedBox_TextChanged;
        Closed += (_, _) => CancelUpdateCheck();
        NotifyBox.IsChecked = settings.NotifyOnComplete;
        SoundBox.IsChecked = settings.NotifySound;
        FailPopupBox.IsChecked = settings.NotifyFailPopup;
        FailSoundBox.IsChecked = settings.NotifyFailSound;
        TakeoverBox.IsChecked = settings.BrowserTakeover;
        SniffBox.IsChecked = settings.MediaSniff;
        PortBox.Text = settings.ApiPort.ToString();
        TrayBox.IsChecked = settings.CloseToTray;
        ShowTrayBox.IsChecked = settings.ShowTrayIcon;
        TrayBox.IsEnabled = settings.ShowTrayIcon;
        AutoStartBox.IsChecked = AutoStart.IsEnabled;

        // 放在 ShowTrayBox 之后赋值：勾上这个会顺手把托盘图标打开
        MinimizedBox.IsChecked = settings.StartMinimized;
        MergeBox.IsChecked = settings.MergeAudioVideo;
        ConvertBox.IsChecked = settings.ConvertHlsToMp4;
        PrefixDateBox.IsChecked = settings.PrefixScanDate;

        HlsQualityBox.ItemsSource = HlsQualityOptions;
        HlsQualityBox.DisplayMemberPath = "Value";
        HlsQualityBox.SelectedValuePath = "Key";
        HlsQualityBox.SelectedValue = HlsQualityOptions.Any(o => o.Key == settings.HlsQuality)
            ? settings.HlsQuality
            : "auto";

        UaBox.Text = settings.UserAgent;

        DataDirBox.Text = DataPaths.Dir;
        RefreshAboutInfo();
        UpdateFfmpegStatus();

        DoneBox.ItemsSource = DoneOptions;
        DoneBox.DisplayMemberPath = "Value";
        DoneBox.SelectedValuePath = "Key";
        DoneBox.SelectedValue = DoneOptions.Any(o => o.Key == settings.DoneAction)
            ? settings.DoneAction
            : "None";

        ScheduleBox.IsChecked = settings.ScheduleEnabled;
        ScheduleTimeBox.Text = string.IsNullOrWhiteSpace(settings.ScheduleStart) ? "02:00" : settings.ScheduleStart;

        LoadProxy(settings);

        _originalTheme = settings.Theme;
        DarkBox.IsChecked = string.Equals(settings.Theme, ThemeManager.Dark, StringComparison.OrdinalIgnoreCase);

        // 按“取消”或直接关窗时，把预览过的主题还原
        Closed += (_, _) =>
        {
            if (DialogResult != true) RestoreTheme();
        };

        NavList.SelectedIndex = 0;
    }

    /// <summary>左侧导航换页：只让选中的那一页可见。</summary>
    private void Nav_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // XAML 解析期间控件可能还没建全，挡一下
        if (PageDownload is null) return;

        var tag = (NavList.SelectedItem as System.Windows.Controls.ListBoxItem)?.Tag as string ?? "download";

        PageDownload.Visibility = tag == "download" ? Visibility.Visible : Visibility.Collapsed;
        PageAppearance.Visibility = tag == "appearance" ? Visibility.Visible : Visibility.Collapsed;
        PageStartup.Visibility = tag == "startup" ? Visibility.Visible : Visibility.Collapsed;
        PageBrowser.Visibility = tag == "browser" ? Visibility.Visible : Visibility.Collapsed;
        PageProxy.Visibility = tag == "proxy" ? Visibility.Visible : Visibility.Collapsed;
        PageMedia.Visibility = tag == "media" ? Visibility.Visible : Visibility.Collapsed;
        PageSchedule.Visibility = tag == "schedule" ? Visibility.Visible : Visibility.Collapsed;
        PageBt.Visibility = tag == "bt" ? Visibility.Visible : Visibility.Collapsed;
        PageHotkeys.Visibility = tag == "hotkeys" ? Visibility.Visible : Visibility.Collapsed;
        PageAbout.Visibility = tag == "about" ? Visibility.Visible : Visibility.Collapsed;

        // 每次进入关于页刷新一次：主题预览切换后诊断摘要里的主题行也能跟上。
        if (tag == "about") RefreshAboutInfo();
    }

    private readonly string _originalTheme;

    private void RestoreTheme()
    {
        ThemeManager.Apply(_originalTheme);
        (Application.Current.MainWindow as MainWindow)?.RefreshTheme();
    }

    private void DarkBox_Toggled(object sender, RoutedEventArgs e)
    {
        ThemeManager.Apply(DarkBox.IsChecked == true ? ThemeManager.Dark : ThemeManager.Light);
        (Application.Current.MainWindow as MainWindow)?.RefreshTheme();
    }

    /// <summary>
    /// 没有托盘图标时，"关闭时最小化到托盘"就没有落脚点了，直接禁用这一项，
    /// 免得用户勾了却找不到程序。
    /// </summary>
    private void ShowTrayBox_Toggled(object sender, RoutedEventArgs e)
    {
        var on = ShowTrayBox.IsChecked == true;
        TrayBox.IsEnabled = on;
    }

    private void LoadProxy(AppSettings settings)
    {
        ProxyTypeBox.ItemsSource = new[] { "HTTP", "SOCKS5" };
        ProxyTypeBox.SelectedIndex =
            string.Equals(settings.ProxyType, "SOCKS5", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        ProxyHostBox.Text = settings.ProxyHost;
        ProxyPortBox.Text = settings.ProxyPort.ToString();
        ProxyUserBox.Text = settings.ProxyUsername;
        ProxyPassBox.Password = settings.ProxyPassword;

        switch (NetProxy.ParseMode(settings.ProxyMode))
        {
            case ProxyMode.None: ProxyNone.IsChecked = true; break;
            case ProxyMode.AutoConfig: ProxyAuto.IsChecked = true; break;
            case ProxyMode.Manual: ProxyManual.IsChecked = true; break;
            default: ProxySystem.IsChecked = true; break;
        }

        UpdateProxyPanel();
    }

    private void ProxyMode_Changed(object sender, RoutedEventArgs e) => UpdateProxyPanel();

    /// <summary>只有手动模式那几格能填；自动脚本模式给一句说明。</summary>
    private void UpdateProxyPanel()
    {
        // XAML 解析期间勾选框可能先于后面的控件创建，这里要挡一下
        if (ManualPanel == null || PacHint == null) return;

        var manual = ProxyManual.IsChecked == true;
        ManualPanel.IsEnabled = manual;
        ManualPanel.Opacity = manual ? 1 : 0.45;

        PacHint.Text = ProxyAuto.IsChecked == true
            ? "脚本由系统解析：用的是「Internet 选项 → 连接 → 局域网设置」里配的那个 .pac 地址。"
            : "";
    }

    private void OpenExtension_Click(object sender, RoutedEventArgs e)
    {
        var dir = ExtensionFolder();

        if (!Directory.Exists(dir))
        {
            AppServices.ShowError($"没找到扩展目录：\n{dir}\n\n发布版的扩展在 exe 同级的 extension 文件夹里。");
            return;
        }

        try { System.Diagnostics.Process.Start("explorer.exe", $"\"{dir}\""); }
        catch (Exception ex) { AppServices.ShowError("打开目录失败。", ex); }
    }

    /// <summary>
    /// 把 ffmpeg 到底找没找到摆出来。两个开关都依赖它，但之前找不到时是静默跳过的，
    /// 勾了没效果还查不出原因。
    /// </summary>
    private void UpdateFfmpegStatus()
    {
        var path = Ffmpeg.Locate();

        if (path is null)
        {
            FfmpegText.Text = "ffmpeg：未找到 —— 上面两个开关现在不会生效。";
            FfmpegHint.Text = "把 ffmpeg.exe 放到软件同目录（和 DMaster.exe 一起），或者装好并加入 PATH，再点「重新检测」。";
        }
        else
        {
            FfmpegText.Text = "ffmpeg：已找到";
            FfmpegHint.Text = path;
        }
    }

    private void FfmpegRecheck_Click(object sender, RoutedEventArgs e) => UpdateFfmpegStatus();

    private UpdateInfo? _pendingUpdate;
    private string? _pendingFeed;
    private CancellationTokenSource? _updateCheckCts;

    private void ClearPendingUpdate()
    {
        _pendingUpdate = null;
        _pendingFeed = null;
        if (UpdateNowBtn != null) UpdateNowBtn.Visibility = Visibility.Collapsed;
    }

    private void CancelUpdateCheck()
    {
        var cts = _updateCheckCts;
        if (cts is null) return;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 检查刚好已结束并释放 CTS
        }
    }

    private void UpdateFeedBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var hadPending = _pendingUpdate != null || _pendingFeed != null;
        ClearPendingUpdate();

        if (_updateCheckCts != null)
        {
            CancelUpdateCheck();
            UpdateStatusText.Text = "更新源已更改，请重新检查更新。";
        }
        else if (hadPending)
        {
            UpdateStatusText.Text = "更新源已更改，请重新检查更新。";
        }
    }

    private async void UpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        CancelUpdateCheck();
        var cts = new CancellationTokenSource();
        _updateCheckCts = cts;
        var feed = UpdateService.ResolveFeedUrl(UpdateFeedBox.Text);

        ClearPendingUpdate();
        UpdateCheckBtn.IsEnabled = false;
        UpdateStatusText.Text = "检查中…";

        try
        {
            var info = await UpdateChecker.CheckAsync(feed, cts.Token);
            if (!ReferenceEquals(_updateCheckCts, cts)) return;

            if (cts.IsCancellationRequested)
            {
                ClearPendingUpdate();
                if (string.Equals(UpdateService.ResolveFeedUrl(UpdateFeedBox.Text), feed, StringComparison.Ordinal))
                    UpdateStatusText.Text = "检查已取消。";
                return;
            }

            var currentFeed = UpdateService.ResolveFeedUrl(UpdateFeedBox.Text);
            if (!string.Equals(currentFeed, feed, StringComparison.Ordinal))
            {
                ClearPendingUpdate();
                UpdateStatusText.Text = "更新源已更改，请重新检查更新。";
                return;
            }

            var current = UpdateService.CurrentVersion;

            if (info == null)
            {
                ClearPendingUpdate();
                UpdateStatusText.Text = "没拿到更新清单（检查地址或网络）。";
                return;
            }

            if (info.Version > current)
            {
                _pendingUpdate = info;
                _pendingFeed = feed;
                UpdateStatusText.Text = $"发现新版本 v{info.Version}（当前 {UpdateService.VersionText}）。点「立即更新」下载安装。";
                UpdateNowBtn.Visibility = Visibility.Visible;
            }
            else
            {
                ClearPendingUpdate();
                UpdateStatusText.Text = $"已是最新版本（{UpdateService.VersionText}）。";
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_updateCheckCts, cts))
            {
                ClearPendingUpdate();
                if (string.Equals(UpdateService.ResolveFeedUrl(UpdateFeedBox.Text), feed, StringComparison.Ordinal))
                    UpdateStatusText.Text = "检查已取消。";
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_updateCheckCts, cts))
            {
                ClearPendingUpdate();
                UpdateStatusText.Text = "检查失败：" + ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_updateCheckCts, cts))
            {
                _updateCheckCts = null;
                UpdateCheckBtn.IsEnabled = true;
            }
            cts.Dispose();
        }
    }

    private void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        var info = _pendingUpdate;
        if (info == null)
        {
            ClearPendingUpdate();
            return;
        }

        var currentFeed = UpdateService.ResolveFeedUrl(UpdateFeedBox.Text);
        if (_pendingFeed == null || !string.Equals(currentFeed, _pendingFeed, StringComparison.Ordinal))
        {
            ClearPendingUpdate();
            UpdateStatusText.Text = "更新源已更改，请重新检查更新。";
            return;
        }

        var main = Owner as MainWindow ?? Application.Current.MainWindow as MainWindow;
        if (main == null)
        {
            ClearPendingUpdate();
            UpdateStatusText.Text = "无法打开更新窗口：未找到主窗口，请从主窗口重试。";
            return;
        }

        // 设置窗是模态的，先关掉再弹更新窗，避免模态套模态
        ClearPendingUpdate();
        Close();
        main.ShowUpdateDialog(info);
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e) => OpenDataDirectory(DataPaths.Dir);

    private static void OpenDataDirectory(string dir)
    {
        if (!Directory.Exists(dir))
        {
            AppServices.ShowError($"数据目录不存在：\n{dir}");
            return;
        }

        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); }
        catch (Exception ex) { AppServices.ShowError("打开目录失败。", ex); }
    }

    // ---------- 关于页：版本/构建信息、固定外链、诊断、许可证折叠 ----------

    // 外链只允许这四个固定 https 常量；OpenLink_Click 按按钮名取常量，不读取任何用户可编辑的文本。
    private const string GitHubRepoUrl = "https://github.com/FunnyGold/DMaster";
    private const string GitHubReleasesUrl = "https://github.com/FunnyGold/DMaster/releases";
    private const string GitHubIssuesUrl = "https://github.com/FunnyGold/DMaster/issues";
    private const string GitHubReadmeUrl = "https://github.com/FunnyGold/DMaster#readme";

    /// <summary>刷新关于页的版本号、构建/发现信息与只读诊断摘要。</summary>
    private void RefreshAboutInfo()
    {
        if (AboutVersionText is null) return;

        AboutVersionText.Text = AppInfo.Version;

        var arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        AboutBuildLine.Text =
            $"提交 {AppInfo.CommitDisplay} · {arch} · {RuntimeInformation.FrameworkDescription} · " +
            $"Windows {Environment.OSVersion.Version} · {AboutDiagnostics.Edition}";

        if (DiagSummaryBox is not null)
            DiagSummaryBox.Text = AboutDiagnostics.Build();
    }

    private void OpenLink_Click(object sender, RoutedEventArgs e)
    {
        var url = (sender as FrameworkElement)?.Name switch
        {
            nameof(LinkGitHubBtn) => GitHubRepoUrl,
            nameof(LinkReleasesBtn) => GitHubReleasesUrl,
            nameof(LinkIssuesBtn) => GitHubIssuesUrl,
            nameof(LinkReadmeBtn) => GitHubReadmeUrl,
            _ => null
        };
        if (url is null) return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppServices.ShowError("打开链接失败。", ex);
        }
    }

    private void OpenDiagLog_Click(object sender, RoutedEventArgs e)
    {
        var logPath = Path.Combine(DataPaths.Dir, "diag.log");

        if (!File.Exists(logPath))
        {
            // 没日志时先告知，再把数据目录打开，方便用户确认 data 的位置。
            AppServices.ShowError($"还没有诊断日志：\n{logPath}\n\n点「确定」后打开数据目录。");
            OpenDataDirectory(DataPaths.Dir);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{logPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppServices.ShowError("打开诊断日志失败。", ex);
        }
    }

    private void CopyDiag_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = AboutDiagnostics.Build();
            DiagSummaryBox.Text = text;
            Clipboard.SetText(text);
            CopyDiagStatus.Text = "已复制到剪贴板";
        }
        catch (Exception ex)
        {
            CopyDiagStatus.Text = "复制失败：" + ex.Message;
        }
    }

    private void NoticesToggle_Click(object sender, RoutedEventArgs e)
    {
        var show = NoticesPanel.Visibility != Visibility.Visible;
        NoticesPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        NoticesToggleBtn.Content = show ? "收起第三方致谢" : "查看完整第三方致谢";
    }

    private void MitLicenseToggle_Click(object sender, RoutedEventArgs e)
    {
        var show = MitLicensePanel.Visibility != Visibility.Visible;
        MitLicensePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        MitLicenseToggleBtn.Content = show ? "收起 MIT 许可证" : "查看 MIT 许可证";
    }

    private static string ExtensionFolder()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "extension");
        if (Directory.Exists(beside)) return beside;

        // 开发时从 bin 往上找仓库里的 browser-extension
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "browser-extension");
            if (Directory.Exists(candidate)) return candidate;
        }

        return beside;
    }

    private async void BtTrackerListTest_Click(object sender, RoutedEventArgs e)
    {
        var url = BtTrackerListUrlBox.Text.Trim();

        if (url.Length == 0)
        {
            BtTrackerListStatus.Text = "先填一个网址。";
            return;
        }

        BtTrackerListTestBtn.IsEnabled = false;
        BtTrackerListStatus.Text = "正在获取…";

        try
        {
            TrackerListSource.Invalidate(url);
            var list = await TrackerListSource.GetAsync(url);

            BtTrackerListStatus.Text = list.Count > 0
                ? $"获取到 {list.Count} 个 Tracker。"
                : "没获取到（检查网址是否能打开、里面是否是 tracker 列表）。";
        }
        catch (Exception ex)
        {
            BtTrackerListStatus.Text = "获取失败：" + ex.Message;
        }
        finally
        {
            BtTrackerListTestBtn.IsEnabled = true;
        }
    }

    private async void BtProxyTest_Click(object sender, RoutedEventArgs e)
    {
        var mode = BtProxyPac.IsChecked == true ? TorrentProxyMode.Pac
            : BtProxySystem.IsChecked == true ? TorrentProxyMode.System
            : TorrentProxyMode.None;

        BtProxyTestBtn.IsEnabled = false;
        BtProxyTestText.Text = "测试中…";

        try
        {
            BtProxyTestText.Text = await TorrentProxyProbe.TestAsync(mode, BtProxyPacBox.Text.Trim());
        }
        catch (Exception ex)
        {
            BtProxyTestText.Text = "测试失败：" + ex.Message;
        }
        finally
        {
            BtProxyTestBtn.IsEnabled = true;
        }
    }

    private void BtProxy_Changed(object sender, RoutedEventArgs e)
    {
        if (BtProxyPacBox != null)
            BtProxyPacBox.IsEnabled = BtProxyPac.IsChecked == true;
    }

    private void Ed2kEnabled_Changed(object sender, RoutedEventArgs e) => ApplyEd2kEnabled();

    private void ApplyEd2kEnabled()
    {
        var on = Ed2kEnabledBox.IsChecked == true;

        Ed2kHandlerBox.IsEnabled = on;
        Ed2kBrowseBtn.IsEnabled = on;
        Ed2kHandlerLabel.Opacity = on ? 1 : 0.45;

        if (Ed2kHandlerHint != null) Ed2kHandlerHint.Opacity = on ? 1 : 0.45;
    }

    private void Ed2kBrowse_Click(object sender, RoutedEventArgs e)
    {
        var picked = FileDialogs.PickFiles(this, "", "选择支持 ED2K 的程序", "程序 (*.exe)|*.exe", false);
        if (picked == null || picked.Length == 0) return;
        var fileName = picked[0];

        var list = (Ed2kHandlerBox.ItemsSource as IEnumerable<Ed2kChoice>)?.ToList() ?? new List<Ed2kChoice>();
        var existing = list.FirstOrDefault(c => string.Equals(c.Value, fileName, StringComparison.OrdinalIgnoreCase));

        if (existing == null)
        {
            existing = new Ed2kChoice
            {
                Display = $"自定义（{Path.GetFileNameWithoutExtension(fileName)}）",
                Value = fileName
            };

            list.Add(existing);
        }

        Ed2kHandlerBox.ItemsSource = list;
        Ed2kHandlerBox.SelectedItem = existing;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var folder = FileDialogs.PickFolder(this,
            Directory.Exists(FolderBox.Text) ? FolderBox.Text : null, "选择默认保存位置");

        if (folder != null) FolderBox.Text = folder;
    }

    private void BrowseTemp_Click(object sender, RoutedEventArgs e)
    {
        var folder = FileDialogs.PickFolder(this,
            Directory.Exists(TempFolderBox.Text) ? TempFolderBox.Text : null, "选择临时文件存放位置");

        if (folder != null) TempFolderBox.Text = folder;
    }

    /// <summary>
    /// 勾了「开机后最小化」就必须有托盘图标，否则启动后没有任何入口能把界面叫出来。
    /// </summary>
    private void MinimizedBox_Toggled(object sender, RoutedEventArgs e)
    {
        if (MinimizedBox.IsChecked != true) return;

        ShowTrayBox.IsChecked = true;
        TrayBox.IsEnabled = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        // 快捷键先校验：任何无效或互相冲突的组合都要阻止保存，避免写入后注册崩溃或静默失效
        var hotkeyLabels = new[] { "显示主窗口", "暂停全部任务", "新建下载任务" };
        var hotkeyBoxes = new[] { HotkeyShowBox, HotkeyPauseBox, HotkeyNewBox };
        var parsedHotkeys = new HotkeySpec?[hotkeyBoxes.Length];

        for (var i = 0; i < hotkeyBoxes.Length; i++)
        {
            if (!MainWindow.TryParseHotkey(hotkeyBoxes[i].Text, out var parsed, out var error))
            {
                AppServices.ShowError($"「{hotkeyLabels[i]}」的快捷键无效：\n{error}\n\n请重新录入，或点「恢复默认」。");
                hotkeyBoxes[i].Focus();
                return;
            }

            parsedHotkeys[i] = parsed;
        }

        for (var i = 0; i < parsedHotkeys.Length; i++)
        {
            if (parsedHotkeys[i] is not { } first) continue;

            for (var j = i + 1; j < parsedHotkeys.Length; j++)
            {
                if (parsedHotkeys[j] is { } second && first.SameCombination(second))
                {
                    AppServices.ShowError(
                        $"快捷键冲突：「{hotkeyLabels[i]}」和「{hotkeyLabels[j]}」不能使用同一个组合键（{first.Display}）。\n\n" +
                        "请给其中一个换一个组合，或清除其中一个。");
                    hotkeyBoxes[j].Focus();
                    return;
                }
            }
        }

        var ed2kWasEnabled = _settings.Ed2kEnabled;
        var lpdWasEnabled = _settings.TorrentLpd;
        var folder = FolderBox.Text.Trim();
        if (folder.Length == 0)
        {
            AppServices.ShowError("请选择默认保存目录。");
            return;
        }

        if (!AppServices.IsFolderWritable(folder))
        {
            AppServices.ShowError($"这个目录无法写入：\n{folder}\n\n请换一个位置（例如 D 盘下的文件夹）。");
            return;
        }

        var temp = TempFolderBox.Text.Trim();
        if (temp.Length == 0) temp = "";

        if (temp.Length > 0 && !AppServices.IsFolderWritable(temp))
        {
            AppServices.ShowError($"临时文件目录无法写入：\n{temp}\n\n请换一个位置，或者留空（跟下载文件放一起）。");
            return;
        }

        if (!string.Equals(temp, _settings.TempFolder ?? "", StringComparison.OrdinalIgnoreCase))
        {
            // 已经在跑的任务，临时文件句柄还开在旧目录里；这时候换目录，
            // 收尾时会去新目录找 .part，直接报「临时文件已丢失」。
            var busy = AppServices.Manager?.Tasks.Any(t =>
                t.State is TaskState.Queued or TaskState.Probing or TaskState.Downloading) == true;

            if (busy)
            {
                AppServices.ShowError(
                    "还有任务正在下载，临时文件目录现在不能改。\n\n" +
                    "等这些任务下完（或者先暂停它们）再改，否则它们收尾时会找不到自己的临时文件。\n\n" +
                    "其它设置不受影响，改完这里再点一次保存即可。");
                return;
            }
        }

        if (!int.TryParse(SpeedBox.Text.Trim(), out var speed) || speed < 0 || speed > 10_000_000)
        {
            AppServices.ShowError("限速请填写 0 或正整数（单位 KB/s）。");
            return;
        }

        if (!int.TryParse(RetryBox.Text.Trim(), out var retries) || retries is < 1 or > 50)
        {
            AppServices.ShowError("分段重试次数请填写 1-50 之间的数字（默认 5）。");
            return;
        }

        if (!int.TryParse(PortBox.Text.Trim(), out var port) || port is < 1024 or > 65535)
        {
            AppServices.ShowError("接管端口请填写 1024-65535 之间的数字（默认 51800）。");
            return;
        }

        // 定时时间：允许 "2:00" 这种写法，统一规格化成两位数再存
        if (!TimeSpan.TryParse(ScheduleTimeBox.Text.Trim(), out var scheduleAt)
            || scheduleAt < TimeSpan.Zero
            || scheduleAt >= TimeSpan.FromDays(1))
        {
            AppServices.ShowError("定时时间请按 24 小时制填「时:分」，例如 02:00 或 23:30。");
            return;
        }

        _settings.ScheduleEnabled = ScheduleBox.IsChecked == true;
        _settings.ScheduleStart = $"{scheduleAt.Hours:00}:{scheduleAt.Minutes:00}";
        ScheduleTimeBox.Text = _settings.ScheduleStart;

        _settings.DefaultFolder = folder;
        _settings.TempFolder = temp;
        _settings.DefaultThreads = ThreadBox.SelectedItem is int t ? t : 8;
        _settings.MaxConcurrentTasks = ConcurrentBox.SelectedItem is int c ? c : 3;
        _settings.SpeedLimitKB = speed;
        _settings.MaxRetries = retries;
        _settings.ClipboardMode = ClipboardModeBox.SelectedIndex switch
        {
            0 => ClipboardMode.Off,
            2 => ClipboardMode.Start,
            _ => ClipboardMode.Fill
        };

        _settings.ExistingFile = ExistingFileBox.SelectedIndex switch
        {
            1 => ExistingFileAction.Overwrite,
            2 => ExistingFileAction.Skip,
            _ => ExistingFileAction.Rename
        };

        _settings.AutoClearCompleted = AutoClearBox.IsChecked == true;
        _settings.KeepCompletedCount = KeepCountBox.SelectedItem is int keep ? keep : 20;

        if (int.TryParse(BufferBox.Text.Trim(), out var bufferKb))
            _settings.BufferSizeKB = Math.Clamp(bufferKb, 16, 1024);

        _settings.NotifyMaxVisible = NotifyCountBox.SelectedItem is int visible ? visible : 3;
        _settings.NotifyDurationMs = (int)Math.Round(
            (NotifySecondsBox.SelectedItem is double seconds ? seconds : 4.5) * 1000);
        _settings.FolderSort = FolderSortBox.SelectedIndex switch
        {
            1 => FolderSortMode.BySite,
            2 => FolderSortMode.ByType,
            3 => FolderSortMode.BySiteAndType,
            _ => FolderSortMode.Off
        };

        _settings.SpeedScheduleEnabled = SpeedScheduleBox.IsChecked == true;
        if (!string.IsNullOrWhiteSpace(SpeedStartBox.Text)) _settings.SpeedScheduleStart = SpeedStartBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(SpeedEndBox.Text)) _settings.SpeedScheduleEnd = SpeedEndBox.Text.Trim();
        if (int.TryParse(SpeedScheduleLimitBox.Text.Trim(), out var scheduledLimit))
            _settings.SpeedScheduleLimitKB = Math.Clamp(scheduledLimit, 0, 1024 * 1024);

        _settings.SmartSegments = SmartSegmentsBox.IsChecked == true;

        _settings.DiskCheckMode = DiskCheckBox.SelectedIndex switch
        {
            1 => DiskCheckMode.Fixed,
            2 => DiskCheckMode.Off,
            _ => DiskCheckMode.Auto
        };

        if (int.TryParse(DiskMarginBox.Text.Trim(), out var marginMb))
            _settings.DiskMarginMB = Math.Clamp(marginMb, 0, 1024 * 1024);

        _settings.StreamParallelism = StreamParallelBox.SelectedItem is int streamParallel ? streamParallel : 4;

        if (int.TryParse(BtPortBox.Text.Trim(), out var btPort))
            _settings.TorrentPort = Math.Clamp(btPort, 1024, 65535);

        if (int.TryParse(BtUploadBox.Text.Trim(), out var btUpload))
            _settings.TorrentUploadLimitKB = Math.Clamp(btUpload, 0, 1024 * 1024);

        _settings.TorrentDht = BtDhtBox.IsChecked == true;

        _settings.TorrentSeedMode = BtSeedModeBox.SelectedIndex switch
        {
            1 => SeedMode.Ratio,
            2 => SeedMode.Time,
            _ => SeedMode.Off
        };

        if (double.TryParse(BtSeedRatioBox.Text.Trim(), out var seedRatio))
            _settings.TorrentSeedRatio = Math.Clamp(seedRatio, 0.1, 100);

        if (int.TryParse(BtSeedMinutesBox.Text.Trim(), out var seedMinutes))
            _settings.TorrentSeedMinutes = Math.Clamp(seedMinutes, 1, 60 * 24 * 30);

        if (int.TryParse(BtMetaTimeoutBox.Text.Trim(), out var metaTimeout))
            _settings.TorrentMetadataTimeoutSeconds = Math.Clamp(metaTimeout, 30, 3600);

        var proxyBefore = _settings.BtProxyMode;
        var pacBefore = _settings.BtProxyPacUrl;

        _settings.BtProxyMode = BtProxyPac.IsChecked == true
            ? TorrentProxyMode.Pac
            : BtProxySystem.IsChecked == true ? TorrentProxyMode.System : TorrentProxyMode.None;
        _settings.BtProxyPacUrl = BtProxyPacBox.Text.Trim();

        _settings.TorrentPex = BtPexBox.IsChecked == true;
        var encryptOnlyBefore = _settings.TorrentEncryptOnly;

        _settings.TorrentLpd = BtLpdBox.IsChecked == true;
        _settings.TorrentEncryptOnly = BtEncryptOnlyBox.IsChecked == true;
        _settings.TorrentAutoTrackers = BtAutoTrackersBox.Text;
        _settings.TorrentAutoUrlTrackers = BtAutoUrlTrackersBox.IsChecked == true;
        _settings.TorrentTrackerListUrl = BtTrackerListUrlBox.Text.Trim();

        _settings.Ed2kEnabled = Ed2kEnabledBox.IsChecked == true;
        _settings.Ed2kHandler = (Ed2kHandlerBox.SelectedItem as Ed2kChoice)?.Value ?? "";

        // 从开切到关：把已经在后台跑的内置 eMule 结束掉（后台做，别卡住设置窗口）
        if (ed2kWasEnabled && !_settings.Ed2kEnabled)
            _ = Task.Run(Ed2kRunner.Shutdown);

        if (lpdWasEnabled != _settings.TorrentLpd)
            NotificationHost.Show("LPD 设置已保存", "重启 DMaster 后生效。", "本地对等体发现需要重建引擎的监听。");

        if (proxyBefore != _settings.BtProxyMode ||
            !string.Equals(pacBefore ?? "", _settings.BtProxyPacUrl, StringComparison.Ordinal))
            NotificationHost.Show("BitTorrent 代理已保存", "重启 DMaster 后生效。", "代理在引擎启动时装配。");

        if (encryptOnlyBefore != _settings.TorrentEncryptOnly)
            NotificationHost.Show("连接加密设置已保存",
                "重启 DMaster 后生效。",
                _settings.TorrentEncryptOnly ? "现在只允许加密连接（RC4Header/RC4Full）。" : "恢复为优先加密、允许明文兜底。");
        _settings.ConfirmQuickAdd = ConfirmQuickAddBox.IsChecked == true;
        _settings.ConfirmBulkAdd = ConfirmBulkBox.IsChecked == true;
        _settings.AutoResumeOnStartup = AutoResumeBox.IsChecked == true;
        _settings.UpdateAutoCheck = UpdateAutoBox.IsChecked == true;
        _settings.UpdateFeedUrl = UpdateFeedBox.Text.Trim();
        _settings.NotifyOnComplete = NotifyBox.IsChecked == true;
        _settings.NotifySound = SoundBox.IsChecked == true;
        _settings.NotifyFailPopup = FailPopupBox.IsChecked == true;
        _settings.NotifyFailSound = FailSoundBox.IsChecked == true;
        _settings.BrowserTakeover = TakeoverBox.IsChecked == true;
        _settings.MediaSniff = SniffBox.IsChecked == true;
        _settings.ApiPort = port;
        _settings.CloseToTray = TrayBox.IsChecked == true;
        _settings.ShowTrayIcon = ShowTrayBox.IsChecked == true;
        _settings.StartMinimized = MinimizedBox.IsChecked == true;

        // 勾了「开机后最小化」却没托盘图标 = 启动后没有入口，这里强制打开
        if (_settings.StartMinimized) _settings.ShowTrayIcon = true;
        _settings.MergeAudioVideo = MergeBox.IsChecked == true;
        _settings.ConvertHlsToMp4 = ConvertBox.IsChecked == true;
        _settings.PrefixScanDate = PrefixDateBox.IsChecked == true;
        _settings.HlsQuality = HlsQualityBox.SelectedValue as string ?? "auto";
        _settings.UserAgent = string.IsNullOrWhiteSpace(UaBox.Text)
            ? AppSettings.DefaultUserAgent
            : UaBox.Text.Trim();
        _settings.DoneAction = DoneBox.SelectedValue as string ?? "None";
        _settings.Theme = DarkBox.IsChecked == true ? ThemeManager.Dark : ThemeManager.Light;
        // 写回规范化后的文本；空字符串 = 禁用该动作的全局热键
        _settings.HotkeyShowWindow = parsedHotkeys[0]?.Display ?? "";
        _settings.HotkeyPauseAll = parsedHotkeys[1]?.Display ?? "";
        _settings.HotkeyNewTask = parsedHotkeys[2]?.Display ?? "";

        SaveProxy();

        var autoStart = AutoStartBox.IsChecked == true;
        _settings.StartWithWindows = autoStart;

        // 每次保存都重写一遍启动项：这样「启动后最小化」这个开关能让
        // 注册表/快捷方式里的 --tray 参数立刻跟上，不用用户去重新勾一次开机自启
        if (!AutoStart.Apply(autoStart, _settings.StartMinimized))
            AppServices.ShowError("写入开机自启失败：当前环境不允许修改启动项（可能被安全软件或系统策略拦住）。其它设置已保存。");

        DialogResult = true;
    }

    private void UaReset_Click(object sender, RoutedEventArgs e)
    {
        UaBox.Text = AppSettings.DefaultUserAgent;
        UaBox.CaretIndex = UaBox.Text.Length;
    }

    private void SaveProxy()
    {
        var mode = ProxyNone.IsChecked == true ? ProxyMode.None
                 : ProxyAuto.IsChecked == true ? ProxyMode.AutoConfig
                 : ProxyManual.IsChecked == true ? ProxyMode.Manual
                 : ProxyMode.System;

        _settings.ProxyMode = NetProxy.ModeText(mode);
        _settings.ProxyType = ProxyTypeBox.SelectedIndex == 1 ? "SOCKS5" : "HTTP";
        _settings.ProxyHost = ProxyHostBox.Text.Trim();

        if (int.TryParse(ProxyPortBox.Text.Trim(), out var port) && port is > 0 and < 65536)
            _settings.ProxyPort = port;

        _settings.ProxyUsername = ProxyUserBox.Text.Trim();
        _settings.ProxyPassword = ProxyPassBox.Password;
    }

    // ---------- 快捷键页：录入 / 清除 / 恢复默认 ----------

    private const string HotkeyCapturePlaceholder = "请按下快捷键…";
    private const string HotkeyDefaultHint = "点击输入框或「按下新快捷键」开始录入；Esc 取消，Backspace / Delete 清除。";

    private TextBox? _captureBox;
    private string _capturePrevious = "";

    private static string HotkeyActionName(TextBox box) => box.Name switch
    {
        nameof(HotkeyShowBox) => "显示主窗口",
        nameof(HotkeyPauseBox) => "暂停全部任务",
        _ => "新建下载任务"
    };

    private void HotkeyBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 点击输入框即进入录入状态（不依赖 GotKeyboardFocus，避免 Tab 经过时被误当成开始录入）
        if (sender is TextBox box && _captureBox != box) BeginHotkeyCapture(box);
    }

    private void HotkeyBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box && _captureBox == box)
        {
            EndHotkeyCapture(restorePrevious: true);
            HotkeyHint.Text = HotkeyDefaultHint;
        }
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || _captureBox != box) return;

        // Alt 组合在 WPF 里是 Key.System，真正的按键在 SystemKey 里
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // 录入期间所有按键都由这里接管，避免 Enter 误触默认按钮「保存」或 Tab 把焦点跳走
        e.Handled = true;

        if (key == Key.Escape)
        {
            EndHotkeyCapture(restorePrevious: true);
            HotkeyHint.Text = "已取消录入，原快捷键保持不变。";
            return;
        }

        if (key is Key.Back or Key.Delete)
        {
            EndHotkeyCapture(restorePrevious: false);
            box.Text = "";
            HotkeyHint.Text = $"已清除「{HotkeyActionName(box)}」的快捷键：点击「保存」后该动作不再有全局热键。";
            return;
        }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift)
        {
            HotkeyHint.Text = "已按住修饰键，继续按下主键（例如 D、1 或 F1）。";
            return;
        }

        if (key is Key.LWin or Key.RWin || (Keyboard.Modifiers & ModifierKeys.Windows) != 0)
        {
            HotkeyHint.Text = "不支持 Win 键，请使用 Ctrl / Alt / Shift + 主键。";
            return;
        }

        if (key == Key.System) return;

        if (MainWindow.TryCreateHotkey(Keyboard.Modifiers, key, out var spec, out var error))
        {
            EndHotkeyCapture(restorePrevious: false);
            box.Text = spec?.Display ?? "";
            HotkeyHint.Text = $"已录入「{HotkeyActionName(box)}」：{box.Text}（点击「保存」后生效）。";
        }
        else
        {
            // 缺少修饰键或不支持的主键：不结束录入，让用户直接重按；Esc 取消并还原
            HotkeyHint.Text = error + " 请重按，或按 Esc 取消。";
        }
    }

    private void HotkeyCaptureBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TextBox box }) return;
        box.Focus();
        Keyboard.Focus(box);
        BeginHotkeyCapture(box);
    }

    private void HotkeyClearBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TextBox box }) return;
        EndHotkeyCapture(restorePrevious: false);
        box.Text = "";
        HotkeyHint.Text = $"已清除「{HotkeyActionName(box)}」的快捷键：点击「保存」后该动作不再有全局热键。";
    }

    private void ResetHotkeysBtn_Click(object sender, RoutedEventArgs e)
    {
        EndHotkeyCapture(restorePrevious: false);
        HotkeyShowBox.Text = AppSettings.DefaultHotkeyShowWindow;
        HotkeyPauseBox.Text = AppSettings.DefaultHotkeyPauseAll;
        HotkeyNewBox.Text = AppSettings.DefaultHotkeyNewTask;
        HotkeyHint.Text = "已恢复默认快捷键（Ctrl+Alt+D / Ctrl+Alt+S / Ctrl+Alt+N），点击「保存」后生效。";
    }

    private void BeginHotkeyCapture(TextBox box)
    {
        if (_captureBox == box) return;

        // 上一行还在录入的话先还原，避免它的占位文本被保存进设置
        EndHotkeyCapture(restorePrevious: true);

        _captureBox = box;
        _capturePrevious = box.Text;
        box.Text = HotkeyCapturePlaceholder;
        HotkeyHint.Text = $"正在录入「{HotkeyActionName(box)}」：请按下 Ctrl / Alt / Shift + 主键；Esc 取消，Backspace / Delete 清除。";
    }

    private void EndHotkeyCapture(bool restorePrevious)
    {
        var box = _captureBox;
        if (box is null) return;

        _captureBox = null;
        if (restorePrevious) box.Text = _capturePrevious;
        _capturePrevious = "";
    }
}
