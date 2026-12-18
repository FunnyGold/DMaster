using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using DMaster.Core;

namespace DMaster.App;

public partial class MainWindow : SwissWindow
{
    private readonly TaskManager _manager;
    private readonly AppSettings _settings;
    private readonly BrowserBridge _bridge;
    private MediaWindow? _mediaWindow;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _clipTimer;
    private readonly DispatcherTimer _saveTimer;

    private DispatcherTimer? _diskTimer;
    private int _diskBusy;
    private int _peersHeight = 228;
    private HwndSource? _hotkeySource;
    private readonly HashSet<int> _registeredHotkeyIds = new();
    private AddTaskWindow? _addTaskWindow;
    private bool _updateBusy;
    private UpdateInfo? _activeUpdateInfo;
    private readonly DispatcherTimer _doneTimer;
    private readonly List<DownloadTask> _doneBatch = new();
    private DispatcherTimer? _diagTimer;
    private string _lastClipboard = "";
    private bool _closing;
    private bool _reallyExit;
    private bool _trayHintShown;
    private TrayIcon? _tray;

    /// <summary>启动初始化是否已经跑过（Loaded 和 --tray 两条路径共用一个入口）。</summary>
    private bool _startupDone;
    private long _lastFailurePopupMs;

    /// <summary>关机/休眠已经排上号了，避免每个任务结束都重复触发一次倒计时。</summary>
    private bool _shutdownScheduled;
    private ICollectionView? _taskView;
    private string? _hiddenSortMember;
    private ListSortDirection _hiddenSortDirection = ListSortDirection.Descending;
    private readonly string _notice = AppServices.StartupNotice ?? "";

    /// <summary>当前侧边栏选中的筛选类别，对应 MatchesState 里的分支。</summary>
    private int _filterIndex;

    /// <summary>队列大小探测是否正在进行，防止批量加任务时并发起一堆重复探测。</summary>
    private bool _probingSizes;

    /// <summary>界面时钟计数器，攒到 60 次（30 秒）才查一次定时下载。</summary>
    private int _scheduleTick;

    /// <summary>
    /// 侧边栏的固定几行。Index 是筛选分支号，列表顺序是给人看的顺序
    /// （「待下载」排在第三，但它的分支号是 5）。
    /// </summary>
    private static readonly SidebarFilter[] FixedFilters =
    {
        new() { Index = 0, Name = "全部" },
        new() { Index = 1, Name = "下载中" },
        new() { Index = 5, Name = "待下载" },
        new() { Index = 2, Name = "已完成" },
        new() { Index = 3, Name = "已暂停" },
        new() { Index = 4, Name = "失败" }
    };

    /// <summary>固定状态项 + 后面动态追加的分组项，一起作为侧边栏数据源。</summary>
    private readonly ObservableCollection<SidebarFilter> _filters = new();

    /// <summary>当前正在看哪个分组；为空表示看的是状态分类。</summary>
    private string? _activeGroup;

    /// <summary>
    /// 切换主题后的刷新入口。任务状态色已经改为样式里的 DynamicResource
    /// （Swiss.StateProgress / Swiss.StateDot / Swiss.StateText），主题字典整体替换时
    /// 会自动重新取色，所以这里不再重绑 TaskGrid.ItemsSource——重绑会清空选中项、
    /// 把滚动位置弹回顶部并收起 Peers 抽屉。
    /// </summary>
    public void RefreshTheme()
    {
        // 无需手动重绑；保留方法供设置窗切换主题/取消预览时调用。
    }

    public MainWindow()
    {
        InitializeComponent();

        _manager = AppServices.Manager;
        _settings = AppServices.Settings;
        _bridge = new BrowserBridge(_manager, _settings, Dispatcher);

        // 列表绑定到带筛选的视图，任务本身还是那一份
        _taskView = new CollectionViewSource { Source = _manager.Tasks }.View;
        _taskView.Filter = FilterTask;
        TaskGrid.ItemsSource = _taskView;

        // 全局快捷键：Ctrl+Alt+S 暂停全部 / Ctrl+Alt+D 显示主窗
        SourceInitialized += (_, _) => RegisterGlobalHotkeys();

        // 启动后自动检查一次更新（每天最多一次）
        Loaded += async (_, _) => await AutoCheckUpdatesAsync();

        // 底部连接面板的收起按钮
        PeersPanel.CloseRequested += () =>
        {
            PeersCard.Visibility = Visibility.Collapsed;
            PeersSplitter.Visibility = Visibility.Collapsed;
            PeersPanel.Detach();
        };

        // 记住上次拖出来的面板高度；面板默认收起，行高为 0，不占地方
        _peersHeight = ClampPeersHeight(_settings.PeersPanelHeight);

        SizeChanged += (_, _) =>
        {
            if (PeersCard.Visibility == Visibility.Visible)
                PeersRow.Height = new GridLength(ClampPeersHeight(PeersRow.ActualHeight));
        };

        // 主窗隐藏/最小化时别每秒轮询连接
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) PeersPanel.Resume();
            else PeersPanel.Suspend();
        };

        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) PeersPanel.Suspend();
            else if (IsVisible) PeersPanel.Resume();
        };

        foreach (var f in FixedFilters) _filters.Add(f);
        FilterList.ItemsSource = _filters;
        FilterList.SelectedIndex = 0;
        _filterIndex = 0;

        _manager.Tasks.CollectionChanged += Tasks_CollectionChanged;
        _manager.TaskCompleted += OnTaskCompletedBackground;
        _manager.TaskFailed += OnTaskFailedBackground;
        _manager.ResumeReset += OnResumeResetBackground;

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _uiTimer.Tick += (_, _) =>
        {
            UpdateStatus();

            // 定时检查没必要跟界面一样 500ms 一次，30 秒足够精确到分钟了
            if (++_scheduleTick < 60) return;
            _scheduleTick = 0;
            CheckSchedule();
        };
        _uiTimer.Start();

        _clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _clipTimer.Tick += (_, _) => CheckClipboard();
        if (_settings.ClipboardMode != ClipboardMode.Off) _clipTimer.Start();

        // 下载目录占用：60 秒刷一次，启动时先刷一次
        _diskTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _diskTimer.Tick += (_, _) => RefreshDiskUsage();
        _diskTimer.Start();
        RefreshDiskUsage();

        // 长期运行自检：每 10 分钟记一行内存/任务数，出问题时能回头看
        _diagTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _diagTimer.Tick += (_, _) => LogDiagnostics();
        _diagTimer.Start();
        LogDiagnostics();

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _saveTimer.Tick += (_, _) => AppServices.SaveTasks();
        _saveTimer.Start();

        // 完成通知合并：一批任务在 1.2 秒内完成时只弹一条
        _doneTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _doneTimer.Tick += (_, _) => FlushDoneBatch();

        Loaded += OnLoaded;
        SizeChanged += (_, _) => ApplyResponsiveLayout();
        UpdateAll();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => InitializeStartup();

    /// <summary>托盘图标有没有建起来（开机自启时用来判断能不能藏窗口）。</summary>
    public bool HasTray => _tray != null;

    /// <summary>
    /// 启动初始化。正常启动由 Loaded 触发；以 --tray 启动时窗口从不显示、Loaded 不会来，
    /// 由 App 显式调这一份。加了幂等保护，两条路径不会重复执行。
    /// </summary>
    public void InitializeStartup()
    {
        if (_startupDone) return;
        _startupDone = true;

        VersionText.Text = AppInfo.Version;

        StartBridge();
        StartTray();

        // 上次退出时还排在队列里的任务，这里补探测一次大小
        _ = _manager.ProbeQueuedSizesAsync();

        // 启动时也按设置清一次：否则昨天就该清掉的已完成任务会一直留到下一次下载完成
        PruneCompletedTasks();

        var startUrls = Environment.GetCommandLineArgs().Skip(1).Where(FileNaming.IsHttpUrl).ToList();

        if (startUrls.Count > 0)
        {
            if (_settings.ConfirmBulkAdd)
            {
                var picks = DownloadPrompt.Ask(
                    startUrls.Select(u => new PromptRequest { Url = u }).ToList(), _settings.DefaultFolder);

                if (picks is not null) AddConfirmed(picks, startNow: true);
            }
            else
            {
                foreach (var arg in startUrls)
                    AddTasks(new[] { arg }, _settings.DefaultFolder, _settings.DefaultThreads, startNow: true, silent: true);
            }
        }
    }

    // ---------- 托盘 ----------

    private void StartTray()
    {
        if (!_settings.ShowTrayIcon) return;
        if (_tray != null) return;

        try
        {
            _tray = new TrayIcon();
            _tray.ShowRequested += ShowFromTray;
            _tray.MenuRequested += ShowTrayMenu;
        }
        catch (Exception ex)
        {
            // 没有托盘也不影响下载，记一笔就行
            Diag.Log("tray init failed: " + ex);
            _tray = null;
        }
    }

    /// <summary>
    /// 设置里改完托盘开关后立刻生效：勾上就创建图标，取消就销毁。
    /// 销毁前如果窗口是隐藏的，先把它显示出来，否则程序会变成没有界面的幽灵进程。
    /// </summary>
    private void ApplyTraySettings()
    {
        if (_settings.ShowTrayIcon)
        {
            StartTray();
            return;
        }

        if (_tray == null) return;

        if (!IsVisible) ShowFromTray();

        _tray.Dispose();
        _tray = null;
    }

    /// <summary>托盘右键菜单：自绘窗口，不用 WinForms 的系统菜单。</summary>
    private void ShowTrayMenu()
    {
        var menu = new TrayMenuWindow
        {
            OpenRequested = ShowFromTray,
            ResumeAllRequested = () => _manager.StartAll(),
            PauseAllRequested = () => _manager.PauseAll(),
            OpenFolderRequested = OpenDefaultFolder,
            ExitRequested = ExitFromTray
        };

        menu.Show();
        menu.Activate();
    }

    // ---------- 全局快捷键 ----------

    private const int WmHotkey = 0x0312;
    private const int HotkeyPauseAll = 0x4D41;
    private const int HotkeyShow = 0x4D42;
    private const int HotkeyNewTask = 0x4D43;

    /// <summary>按固定顺序注册的三个全局动作：动作 ID、提示名、从设置里读取组合键文本。</summary>
    private static readonly (int Id, string ActionName, Func<AppSettings, string?> ReadSpec)[] HotkeyActions =
    {
        (HotkeyShow, "显示主窗口", s => s.HotkeyShowWindow),
        (HotkeyPauseAll, "暂停全部任务", s => s.HotkeyPauseAll),
        (HotkeyNewTask, "新建下载任务", s => s.HotkeyNewTask)
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private void RegisterGlobalHotkeys()
    {
        if (_hotkeySource is null)
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;

            _hotkeySource = HwndSource.FromHwnd(handle);
            _hotkeySource?.AddHook(HotkeyWndProc);
        }

        ApplyHotkeys(_settings, notifyFailures: false);
    }

    /// <summary>
    /// 设置保存后由主窗调用：先注销我们自己注册成功的旧键，再按 _settings 里最新的组合键重注册，
    /// 注册失败的动作会记日志并通知用户；不会和旧注册重复。
    /// </summary>
    public void ReloadHotkeysFromSettings()
    {
        // 窗口句柄还没创建（从未显示过）时不能注册；等 SourceInitialized 时会按设置注册。
        if (_hotkeySource is null) return;

        ApplyHotkeys(_settings, notifyFailures: true);
    }

    private void ApplyHotkeys(AppSettings settings, bool notifyFailures)
    {
        var hwnd = _hotkeySource?.Handle ?? IntPtr.Zero;
        if (hwnd == IntPtr.Zero) return;

        // 只注销我们注册成功的 ID；先全部注销再按最新设置逐个注册，重载不会残留旧组合键
        UnregisterRegisteredHotkeys(hwnd);

        var registered = new List<string>();
        var failed = new List<string>();

        foreach (var (id, actionName, readSpec) in HotkeyActions)
        {
            var raw = readSpec(settings);
            // 旧配置里没有这三个字段时反序列化会保留默认值；只有显式 null 才回退到默认
            raw ??= id switch
            {
                HotkeyShow => AppSettings.DefaultHotkeyShowWindow,
                HotkeyPauseAll => AppSettings.DefaultHotkeyPauseAll,
                _ => AppSettings.DefaultHotkeyNewTask
            };

            if (!TryParseHotkey(raw, out var parsed, out var error))
            {
                Diag.Log($"[hotkey] {actionName} 配置无效（{raw}）：{error}");
                failed.Add($"{actionName}：配置无效（{error}）");
                continue;
            }

            if (parsed is null)
            {
                Diag.Log($"[hotkey] {actionName} 已禁用");
                continue;
            }

            var spec = parsed.Value;

            if (RegisterHotKey(hwnd, id, spec.Modifiers, spec.VirtualKey))
            {
                _registeredHotkeyIds.Add(id);
                registered.Add($"{actionName}={spec.Display}");
            }
            else
            {
                var code = Marshal.GetLastWin32Error();
                Diag.Log($"[hotkey] 注册失败 {actionName} {spec.Display}：Win32Error={code}");
                failed.Add($"{actionName}：{spec.Display} 注册失败（可能被其它程序占用）");
            }
        }

        Diag.Log($"[hotkey] 已注册：{(registered.Count == 0 ? "无" : string.Join("，", registered))}；未生效：{(failed.Count == 0 ? "无" : string.Join("；", failed))}");

        if (notifyFailures && failed.Count > 0)
        {
            NotificationHost.Show("部分快捷键未生效",
                "以下全局快捷键没能注册，可能被其它程序占用：",
                string.Join("\n", failed), warning: true);
        }
    }

    private void UnregisterRegisteredHotkeys(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        foreach (var id in _registeredHotkeyIds)
            UnregisterHotKey(hwnd, id);

        _registeredHotkeyIds.Clear();
    }

    private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotkey) return IntPtr.Zero;

        switch (wParam.ToInt32())
        {
            case HotkeyPauseAll:
                _manager.PauseAll();
                NotificationHost.Show("已暂停全部", "所有任务已暂停。");
                handled = true;
                break;

            case HotkeyShow:
                ShowFromTray();
                handled = true;
                break;

            case HotkeyNewTask:
                // 在托盘/最小化或别的程序前台按热键：先把主窗叫回来，再打开新建下载任务对话框
                ShowFromTray();
                ShowAddTask();
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    private async void MenuUploadLimit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || item.Tag is not string tag || !int.TryParse(tag, out var kb)) return;

        var torrents = SelectedTasks().Where(t => t.Kind == TaskKind.Torrent).ToList();

        if (torrents.Count == 0)
        {
            AppServices.ShowError("只有 BT 任务可以单独设上传限速。");
            return;
        }

        var failed = 0;

        foreach (var task in torrents)
        {
            try
            {
                await _manager.TorrentEngine.SetUploadLimitAsync(task, kb);
            }
            catch (Exception ex)
            {
                failed++;
                Diag.Log("[bt] 设置上传限速失败：" + ex.Message);
            }
        }

        AppServices.SaveTasks();

        NotificationHost.Show("上传限速已保存",
            kb > 0 ? $"{torrents.Count} 个任务：{kb} KB/s" : "恢复为跟随全局设置。",
            failed > 0 ? $"{failed} 个任务更新失败（可能没在运行）。" : null);
    }

    private async Task AutoCheckUpdatesAsync()
    {
        try
        {
            if (!_settings.UpdateAutoCheck) return;
            if (_settings.UpdateLastCheck == DateTime.Now.ToString("yyyy-MM-dd")) return;

            await Task.Delay(TimeSpan.FromSeconds(8));

            if (!IsVisible) return;

            await CheckForUpdatesAsync(silent: true);
        }
        catch
        {
            // 自动检查失败不打扰用户
        }
    }

    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (_updateBusy) return;

        _updateBusy = true;

        try
        {
            var info = await UpdateChecker.CheckAsync(UpdateService.FeedUrl(_settings));

            if (info == null)
            {
                Diag.Log("[update] 检查更新未获得有效清单，不记录今日已检查");
                if (!silent) NotificationHost.Show("检查更新失败", "没能获取更新清单。", warning: true);
                return;
            }

            // 只有拿到合法清单才记录今天已经检查过；失败/被拒绝时下次启动仍会重试。
            _settings.UpdateLastCheck = DateTime.Now.ToString("yyyy-MM-dd");
            AppServices.SaveSettings();

            if (info.Version <= UpdateService.CurrentVersion)
            {
                if (!silent) NotificationHost.Show("已是最新版本", $"当前 {UpdateService.VersionText}。");
                return;
            }

            ShowUpdateDialog(info);
        }
        catch (Exception ex)
        {
            Diag.Log("[update] 检查失败：" + ex.Message);

            if (!silent) NotificationHost.Show("检查更新失败", ex.Message, warning: true);
        }
        finally
        {
            _updateBusy = false;
        }
    }

    /// <summary>弹出更新确认窗（下载/校验/安装都在窗里完成）。</summary>
    public void ShowUpdateDialog(UpdateInfo info)
    {
        var dialog = new UpdateWindow(info) { Owner = this };
        _activeUpdateInfo = info;
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            _activeUpdateInfo = null;
        }
    }

    /// <summary>
    /// 由更新窗调用：写计划并启动独立的更新助手进程；启动成功后设置退出标志并关闭主窗口，
    /// 由助手等待本进程退出后完成安装/覆盖并拉起新版本。启动失败时返回 false，程序保持运行。
    /// </summary>
    public bool InstallUpdateAndRestart(string packagePath, bool isPortable, out string error)
    {
        var info = _activeUpdateInfo;
        if (info == null)
        {
            error = "没有正在处理的更新信息。";
            return false;
        }

        if (!UpdateApplyHelper.TryStart(info, packagePath, isPortable, out error))
            return false;

        // helper 已成功拉起，允许更新窗随主窗口一起关闭（安装阶段不再拦截关闭）。
        foreach (Window owned in OwnedWindows)
        {
            if (owned is UpdateWindow updateWindow)
                updateWindow.AllowCloseForInstall();
        }

        _reallyExit = true;
        Close();
        return true;
    }
    private void ShowFromTray()
    {
        if (!IsVisible) Show();

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitFromTray()
    {
        _reallyExit = true;
        Close();

        // 以 --tray 启动时主窗口从头到尾没显示过（连锁窗口句柄都还没建），
        // 这种"从未 Show 过"的窗口 Close() 之后程序未必会退出——
        // ShutdownMode 默认按"最后一个窗口关闭"来判，数为 0 时可能没人来收尾。
        // 补一刀，保证托盘「退出」一定真的把进程结束掉，不留幽灵进程。
        try { Application.Current?.Shutdown(); } catch { }
    }

    private void OpenDefaultFolder()
    {
        try
        {
            Directory.CreateDirectory(_settings.DefaultFolder);
            Process.Start("explorer.exe", $"\"{_settings.DefaultFolder}\"");
        }
        catch (Exception ex)
        {
            AppServices.ShowError("打开下载目录失败。", ex);
        }
    }

    private void StartBridge()
    {
        if (!_settings.BrowserTakeover)
        {
            _bridge.Stop();
            return;
        }

        if (!_bridge.Start())
        {
            StatusText.Text = $"⚠ 浏览器接管启动失败：{_bridge.LastError}（可在设置里换一个端口）";
        }
    }

    private void Media_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_mediaWindow != null && _mediaWindow.IsLoaded)
            {
                _mediaWindow.Activate();
                return;
            }

            _mediaWindow = new MediaWindow(_bridge, _settings) { Owner = this };
            _mediaWindow.Show();
            _mediaWindow.Activate();
        }
        catch (Exception ex)
        {
            Diag.Log("Media_Click failed: " + ex);
            AppServices.ShowError("打开媒体嗅探窗口失败。", ex);
        }
    }

    private void UpdateAll()
    {
        UpdateEmptyHint();
        UpdateButtons();
        UpdateStatus();
    }

    /// <summary>瑞士纸张主窗的宽度断点：只调整字号、搜索框宽度与状态块显隐，不删功能入口。</summary>
    private void ApplyResponsiveLayout()
    {
        if (SummaryBlock is null || TitleDivider is null || SearchFrame is null || PageTitleText is null) return;

        var width = ActualWidth;
        if (width <= 0) return;

        if (width < 1120)
        {
            PageTitleText.FontSize = 34;
            SummaryBlock.Visibility = Visibility.Collapsed;
            TitleDivider.Visibility = Visibility.Collapsed;
            SearchFrame.Width = 260;
        }
        else if (width < 1280)
        {
            PageTitleText.FontSize = 40;
            SummaryBlock.Visibility = Visibility.Visible;
            TitleDivider.Visibility = Visibility.Visible;
            SearchFrame.Width = 296;
        }
        else
        {
            PageTitleText.FontSize = 46;
            SummaryBlock.Visibility = Visibility.Visible;
            TitleDivider.Visibility = Visibility.Visible;
            SearchFrame.Width = 322;
        }
    }

    private void UpdateStatus()
    {
        var tasks = _manager.Tasks;
        UpdateFilterCounts();
        var active = tasks.Count(t => t.IsRunning);
        var done = tasks.Count(t => t.State == TaskState.Completed);

        var visible = _taskView is CollectionView view ? view.Count : tasks.Count;
        var filterNote = visible != tasks.Count ? $" · 筛选后 {visible}" : "";

        // 队列预估：还有几个没开始、加起来多大、按当前速度大概还要多久
        var queued = tasks.Where(t => t.State is TaskState.Held or TaskState.Queued).ToList();
        if (queued.Count > 0)
        {
            filterNote += $" · 队列 {queued.Count} 个";

            // 只有探测过、知道大小的才算得出来
            var knownBytes = queued.Sum(t => t.TotalBytes > 0 ? t.TotalBytes : 0);
            if (knownBytes > 0)
            {
                filterNote += $" / {DownloadTask.FormatBytes(knownBytes)}";

                var speedNow = _manager.TotalSpeed;
                if (speedNow > 1024)
                    filterNote += $" / 约 {DownloadTask.FormatDuration(knownBytes / speedNow)}";
            }
        }

        StatusText.Text = _notice.Length > 0
            ? $"⚠ {_notice}    ·    共 {tasks.Count} 个任务 · 下载中 {active} · 已完成 {done}{filterNote}"
            : $"共 {tasks.Count} 个任务 · 下载中 {active} · 已完成 {done}{filterNote}";
        var speed = _manager.TotalSpeed;
        var speedText = speed > 0 ? $"{DownloadTask.FormatBytes((long)speed)}/s" : "";

        TotalSpeedText.Text = speedText.Length > 0 ? $"↓ {speedText}" : "";
        var speedParts = speedText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        SidebarSpeed.Text = speedParts.Length > 0 ? speedParts[0] : "—";
        SidebarSpeedUnit.Text = speedParts.Length > 1 ? speedParts[1] : "MB/s";
        SummaryText.Text = $"{active} 个进行中  /  {tasks.Count} 个任务";

        CaptureText.Text = _bridge.Running
            ? $"● 接管 {_bridge.Port}"
            : (_settings.BrowserTakeover ? "○ 接管未启动" : "接管已关闭");

        MediaBtn.Content = _bridge.Media.Count > 0 ? $"媒体嗅探 ({_bridge.Media.Count})" : "媒体嗅探";

        _tray?.SetTooltip(active > 0
            ? (speed > 0
                ? $"DMaster · 下载中 {active} · ↓{DownloadTask.FormatBytes((long)speed)}/s"
                : $"DMaster · 下载中 {active} · 已完成 {done}")
            : $"DMaster · 共 {tasks.Count} 个任务");

        var running = tasks.Where(t => t.IsRunning).ToList();
        if (running.Count > 0)
        {
            Taskbar.ProgressState = TaskbarItemProgressState.Normal;
            Taskbar.ProgressValue = running.Average(t => t.Progress);
        }
        else
        {
            Taskbar.ProgressState = TaskbarItemProgressState.None;
        }
    }

    private void UpdateEmptyHint()
    {
        if (_manager.Tasks.Count == 0)
        {
            EmptyTitle.Text = "还没有下载任务";
            EmptySub.Text = "点击「新建任务」粘贴链接，或把链接 / .txt 列表文件拖进这个窗口";
            EmptyHint.Visibility = Visibility.Visible;
            return;
        }

        EmptyTitle.Text = "没有匹配的任务";
        EmptySub.Text = "换个关键字，或把左侧筛选改回「全部」";
        EmptyHint.Visibility = _taskView is null || _taskView.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // 占位提示的显隐由 XAML 里的 MultiDataTrigger 处理：输入为空且搜索框没有键盘焦点时才显示，
        // 聚焦时让开光标位置。
        ApplyFilter();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        SearchBox.Clear();
        TaskGrid.Focus();
        e.Handled = true;
    }

    private void FilterList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 初始化阶段 SelectionChanged 可能早于字段赋值触发
        if (FilterList?.SelectedItem is not SidebarFilter filter) return;

        if (filter.IsGroup)
        {
            if (_activeGroup == filter.GroupName) return;
            _activeGroup = filter.GroupName;
            ApplyFilter();
            return;
        }

        if (_activeGroup == null && _filterIndex == filter.Index) return;

        _activeGroup = null;
        _filterIndex = filter.Index;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        _taskView?.Refresh();
        UpdateEmptyHint();
        UpdateStatus();
    }

    /// <summary>瑞士版把大小/健康/线程并进副标题后，用右键菜单保留这三个旧列的排序入口（再次点击换向）。</summary>
    private void MenuSortHidden_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string member } || _taskView is null) return;

        if (_hiddenSortMember == member)
            _hiddenSortDirection = _hiddenSortDirection == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
        else
        {
            _hiddenSortMember = member;
            _hiddenSortDirection = ListSortDirection.Descending;
        }

        _taskView.SortDescriptions.Clear();
        _taskView.SortDescriptions.Add(new SortDescription(member, _hiddenSortDirection));
        ApplyFilter();
    }

    /// <summary>侧边栏每一类现在有多少条——随任务状态变化实时刷新。</summary>
    private void UpdateFilterCounts()
    {
        var tasks = _manager.Tasks;

        foreach (var filter in FixedFilters)
        {
            filter.Count = filter.Index switch
            {
                1 => tasks.Count(t => t.State is TaskState.Probing or TaskState.Downloading),
                2 => tasks.Count(t => t.State == TaskState.Completed),
                3 => tasks.Count(t => t.State == TaskState.Paused),
                4 => tasks.Count(t => t.State is TaskState.Failed or TaskState.Canceled),
                5 => tasks.Count(t => t.State is TaskState.Held or TaskState.Queued),
                _ => tasks.Count
            };
        }

        SyncGroupFilters(tasks);
    }

    /// <summary>
    /// 把任务里出现过的分组同步到侧边栏。分组集合没变就不动列表——
    /// 这个方法每 500ms 跑一次，无脑重建会把用户当前选中项冲掉。
    /// </summary>
    private void SyncGroupFilters(IReadOnlyList<DownloadTask> tasks)
    {
        var groups = tasks
            .Select(t => t.Group)
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var shown = _filters.Skip(FixedFilters.Length).Select(f => f.GroupName).ToList();

        if (!shown.SequenceEqual(groups, StringComparer.OrdinalIgnoreCase))
        {
            while (_filters.Count > FixedFilters.Length)
                _filters.RemoveAt(_filters.Count - 1);

            foreach (var g in groups)
                _filters.Add(new SidebarFilter { Index = -1, Name = "# " + g, GroupName = g });

            // 正在看的分组如果被删干净了，退回「全部」，别让用户干瞪着空列表
            if (_activeGroup is { Length: > 0 } active
                && !groups.Contains(active, StringComparer.OrdinalIgnoreCase))
            {
                _activeGroup = null;
                _filterIndex = 0;
                FilterList.SelectedIndex = 0;
                ApplyFilter();
            }
        }

        foreach (var f in _filters.Where(f => f.IsGroup))
            f.Count = tasks.Count(t => string.Equals(t.Group, f.GroupName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>行过滤：先看状态下拉，再按关键字匹配文件名 / 链接 / 错误信息。</summary>
    private bool FilterTask(object item)
    {
        if (item is not DownloadTask task) return false;
        if (!MatchesState(task)) return false;

        var query = SearchBox?.Text?.Trim();
        if (string.IsNullOrEmpty(query)) return true;

        return Has(task.FileName, query)
            || Has(task.Url, query)
            || Has(task.Error, query)
            || Has(task.SizeText, query);

        static bool Has(string? text, string q)
            => !string.IsNullOrEmpty(text) && text.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesState(DownloadTask task)
    {
        // 正在看某个分组时，状态分类就不参与了——分组本身已经够窄了
        if (_activeGroup is { Length: > 0 } group)
            return string.Equals(task.Group, group, StringComparison.OrdinalIgnoreCase);

        return _filterIndex switch
        {
            // 只算真正在跑的。排队中的归到「待下载」，否则侧边栏会出现
            // 「下载中 10」但只有 3 个进度条在动的怪现象。
            1 => task.State is TaskState.Probing or TaskState.Downloading,
            2 => task.State == TaskState.Completed,
            3 => task.State == TaskState.Paused,
            4 => task.State is TaskState.Failed or TaskState.Canceled,
            5 => task.State is TaskState.Held or TaskState.Queued,
            _ => true
        };
    }

    private void UpdateButtons()
    {
        var hasSelection = TaskGrid.SelectedItems.Count > 0;
        StartBtn.IsEnabled = hasSelection;
        PauseBtn.IsEnabled = hasSelection;
        RemoveBtn.IsEnabled = hasSelection;
        OpenFolderBtn.IsEnabled = hasSelection;
    }

    private void Tasks_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateAll();

        // 新加进来的排队任务还不知道多大，后台补一次探测，队列预估才有数
        if (e.Action == NotifyCollectionChangedAction.Add)
            KickSizeProbe();
    }

    /// <summary>
    /// 批量加 N 个任务会触发 N 次 CollectionChanged，每次起一个探测循环就变成
    /// N 个循环抢同一批任务（加 20 个 = 400 次请求）。用一个标志把它们合并成一次。
    /// </summary>
    private async void KickSizeProbe()
    {
        if (_probingSizes) return;

        _probingSizes = true;
        try { await _manager.ProbeQueuedSizesAsync(); }
        catch { /* 探测失败不影响排队 */ }
        finally { _probingSizes = false; }
    }

    private List<DownloadTask> SelectedTasks()
        => TaskGrid.SelectedItems.OfType<DownloadTask>().ToList();

    private int AddTasks(IEnumerable<string> urls, string folder, int threads, bool startNow, bool silent = false)
    {
        var added = 0;
        foreach (var url in urls.Where(FileNaming.IsHttpUrl).Distinct())
        {
            if (_manager.Tasks.Any(t => t.Url == url
                                        && t.State is not TaskState.Completed and not TaskState.Failed))
                continue;

            var task = new DownloadTask
            {
                Url = url,
                TargetFolder = folder,
                Threads = threads,
                Source = "新建任务"
            };

            // 不立即开始就标成 Held：那是"用户攒着不动"的语义，Pump 不会自动挑走它，
            // 但「全部开始」认它。不标的话会停在 Queued 上，看着像在排队其实没人调度它。
            if (!startNow) task.State = TaskState.Held;

            _manager.Tasks.Add(task);
            if (startNow) _manager.Start(task);
            added++;
        }

        if (added > 0) AppServices.SaveTasks();
        else if (!silent) AppServices.ShowError("没有可添加的链接，或该链接已在列表中。");

        return added;
    }

    /// <summary>把确认窗里点过「开始下载」的条目变成任务（目录和文件名以窗里选的为准）。</summary>
    private int AddConfirmed(IReadOnlyList<PromptPick> picks, bool startNow)
    {
        var added = 0;

        foreach (var pick in picks)
        {
            if (_manager.Tasks.Any(t => string.Equals(t.Url, pick.Url, StringComparison.OrdinalIgnoreCase)
                                        && t.State is not TaskState.Completed and not TaskState.Failed))
                continue;

            var task = new DownloadTask
            {
                Url = pick.Url,
                TargetFolder = pick.Folder,
                Threads = Math.Clamp(_settings.DefaultThreads, 1, 32),
                Source = "新建任务"
            };

            // 名字带扩展名才预设路径；没有就交给引擎按服务器返回的名字来
            if (!string.IsNullOrWhiteSpace(pick.FileName) && Path.HasExtension(pick.FileName))
                task.FilePath = FileNaming.EnsureUnique(Path.Combine(pick.Folder, pick.FileName));

            if (!startNow) task.State = TaskState.Held;

            _manager.Tasks.Add(task);
            if (startNow) _manager.Start(task);
            added++;
        }

        if (added > 0) AppServices.SaveTasks();

        return added;
    }

    // ---------- 工具栏 ----------

    private void NewTask_Click(object sender, RoutedEventArgs e) => ShowAddTask();

    /// <summary>打开「新建下载任务」对话框；工具栏按钮和全局快捷键共用同一份逻辑。</summary>
    private void ShowAddTask()
    {
        // 对话框已经开着（例如连续按热键）时不再叠第二个，激活已有窗口即可
        if (_addTaskWindow != null)
        {
            try { _addTaskWindow.Activate(); } catch { }
            return;
        }

        var dlg = new AddTaskWindow(_settings.DefaultFolder, _settings.DefaultThreads, "",
                                    _manager.Tasks.Select(t => t.Url))
        {
            Owner = this
        };

        _addTaskWindow = dlg;
        try
        {
            if (dlg.ShowDialog() != true) return;

            foreach (var task in dlg.CreatedTasks)
            {
                _manager.Tasks.Add(task);
                if (dlg.StartNow) _manager.Start(task);
            }

            AppServices.SaveTasks();
        }
        finally
        {
            _addTaskWindow = null;
        }
    }


    /// <summary>把磁力链变成一个 BT 任务；返回 0 表示被拒（重复或链接无效）。</summary>
    private int AddMagnetTask(string magnet, string folder, bool startNow, bool silent = false)
    {
        string hash;
        try
        {
            hash = TorrentEngine.ParseMagnet(magnet);
        }
        catch (Exception ex)
        {
            if (!silent) AppServices.ShowError("磁力链解析失败：" + ex.Message);
            return 0;
        }

        var duplicate = !string.IsNullOrEmpty(hash) && _manager.Tasks.Any(t =>
            t.Kind == TaskKind.Torrent &&
            string.Equals(t.InfoHash, hash, StringComparison.OrdinalIgnoreCase) &&
            t.State is not TaskState.Completed and not TaskState.Failed);

        if (duplicate)
        {
            if (!silent) AppServices.ShowError("这个磁力任务已经在列表里了。");
            return 0;
        }

        var task = new DownloadTask
        {
            Kind = TaskKind.Torrent,
            Url = magnet,
            Magnet = magnet,
            InfoHash = hash,
            Source = "磁链",
            // 真名要等元数据；先用 infohash 前 8 位占位
            TorrentName = "磁力链 " + (hash.Length >= 8 ? hash[..8] : hash),
            TargetFolder = folder
        };

        if (!startNow) task.State = TaskState.Held;

        _manager.Tasks.Add(task);
        if (startNow) _manager.Start(task);

        AppServices.SaveTasks();
        return 1;
    }

    /// <summary>把 .torrent 变成一个 BT 任务；返回 0 表示被拒（重复或文件损坏）。</summary>
    private int AddTorrentTask(string torrentPath, string folder, bool startNow, bool silent = false)
    {
        TorrentInfo info;
        try
        {
            info = TorrentEngine.Inspect(torrentPath);
        }
        catch (Exception ex)
        {
            if (!silent) AppServices.ShowError("种子打不开：" + ex.Message);
            return 0;
        }

        // 多文件种子先让用户挑一遍
        List<string>? selected = null;
        if (info.Files.Count > 1)
        {
            var picker = new TorrentFilesWindow(info.Name, info.Files) { Owner = this };
            if (picker.ShowDialog() != true) return 0;
            selected = picker.SelectedPaths is { Count: > 0 } picked ? picked.ToList() : null;
        }

        var duplicate = _manager.Tasks.Any(t =>
            t.Kind == TaskKind.Torrent &&
            !string.IsNullOrEmpty(t.InfoHash) &&
            string.Equals(t.InfoHash, info.InfoHash, StringComparison.OrdinalIgnoreCase) &&
            t.State is not TaskState.Completed and not TaskState.Failed);

        if (duplicate)
        {
            if (!silent) AppServices.ShowError("这个种子已经在列表里了。");
            return 0;
        }

        var task = new DownloadTask
        {
            Kind = TaskKind.Torrent,
            Url = "torrent:" + info.InfoHash,
            TorrentPath = torrentPath,
            InfoHash = info.InfoHash,
            TorrentName = info.Name,
            Source = "BT种子",
            TorrentFileCount = info.Files.Count,
            TargetFolder = folder,
            TotalBytes = info.Size,
            FilePath = Path.Combine(folder, info.Name),
            SelectedFiles = selected
        };

        if (!startNow) task.State = TaskState.Held;

        _manager.Tasks.Add(task);
        if (startNow) _manager.Start(task);

        AppServices.SaveTasks();
        return 1;
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        foreach (var task in SelectedTasks())
            _manager.Start(task);
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        foreach (var task in SelectedTasks())
            _manager.Pause(task);
    }

    private void Remove_Click(object sender, RoutedEventArgs e) => RemoveSelected(deleteFiles: false);

    private void StartAll_Click(object sender, RoutedEventArgs e) => _manager.StartAll();

    private void PauseAll_Click(object sender, RoutedEventArgs e) => _manager.PauseAll();

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var task = SelectedTasks().FirstOrDefault();
        if (task != null) OpenTaskFolder(task);
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow(_settings) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        _manager.ApplySettings();
        AppServices.SaveSettings();

        // 托盘开关可能在这次设置里被改过：开就建，关就撤，不用重启程序
        ApplyTraySettings();

        _clipTimer.Stop();
        if (_settings.ClipboardMode != ClipboardMode.Off) _clipTimer.Start();

        // 端口 / 开关变化后重启接管服务
        StartBridge();

        // 设置窗已把校验后的组合键写回 _settings：立即注销旧键并按新键重注册
        ReloadHotkeysFromSettings();
    }

    // ---------- 右键菜单 ----------

    private void MenuStart_Click(object sender, RoutedEventArgs e)
    {
        foreach (var task in SelectedTasks()) _manager.Start(task);
    }

    /// <summary>
    /// 失败重试的"温和版"：把线程数压到 1 再下。
    /// 像 DDoS-Guard 那种站点明确写了"每秒最多 1 个请求、最多 5 个并发"，
    /// 8 线程过去必然 403，单线程反而能过。
    /// </summary>
    private void MenuRetrySingle_Click(object sender, RoutedEventArgs e)
    {
        var targets = SelectedTasks();
        if (targets.Count == 0) return;

        foreach (var task in targets)
        {
            task.Threads = 1;
            task.Error = null;

            // 失败的任务通常一个字节都没拿到，把上次的进度和分段清干净再下
            if (task.State is TaskState.Failed or TaskState.Canceled)
            {
                task.DownloadedBytes = 0;
                task.Segments.Clear();
            }

            _manager.Start(task);
        }

        AppServices.SaveTasks();
        UpdateAll();
    }

    /// <summary>
    /// 队列顺序。TaskManager 取下一个任务时按任务列表的显示顺序挑，
    /// 所以这里改的是「下一个轮到谁」，不是单纯的显示排序。
    /// </summary>
    private void MenuMoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void MenuMoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MenuMoveTop_Click(object sender, RoutedEventArgs e)
    {
        var task = SelectedTasks().FirstOrDefault();
        if (task is null) return;

        var from = _manager.Tasks.IndexOf(task);
        if (from <= 0) return;

        _manager.Tasks.Move(from, 0);
        AppServices.SaveTasks();
        UpdateStatus();
    }

    private void MoveSelected(int delta)
    {
        var task = SelectedTasks().FirstOrDefault();
        if (task is null) return;

        var from = _manager.Tasks.IndexOf(task);
        var to = from + delta;
        if (from < 0 || to < 0 || to >= _manager.Tasks.Count) return;

        _manager.Tasks.Move(from, to);
        AppServices.SaveTasks();
        UpdateStatus();
    }

    /// <summary>把「待下载」和「排队中」的任务一口气清掉，磁盘上已经下好的文件不动。</summary>
    private async void MenuClearQueue_Click(object sender, RoutedEventArgs e)
    {
        var queued = _manager.Tasks.Where(t => t.State is TaskState.Held or TaskState.Queued).ToList();

        if (queued.Count == 0)
        {
            NotificationHost.Show("队列是空的", "没有待下载或排队中的任务", null, false, null);
            return;
        }

        // 指定 owner，否则对话框可能弹到主窗后面，看着像"点了没反应"
        var ok = MessageWindow.Confirm(
            $"确定要清空队列吗？\n\n这 {queued.Count} 个任务会从列表里移除。\n已经下载到磁盘的文件不会被删除。",
            "清空队列", warning: true, owner: this);

        if (!ok) return;

        foreach (var task in queued)
        {
            // 必须走 RemoveAsync：它内部先 Pause，把任务从 TaskManager 的待启动队列里摘掉。
            // 直接 Tasks.Remove 只是从界面列表里消失，调度器还攥着引用，迟早会给它起个下载。
            try { await _manager.RemoveAsync(task, deleteFiles: false); } catch { }
        }

        AppServices.SaveTasks();
        UpdateAll();
    }

    /// <summary>
    /// 从 0 开始重下：清进度、清分段、删临时文件。
    /// 「开始 / 继续」是接着下，「单线程重新下载」只改线程数，只有这个会把已下的丢掉。
    /// </summary>
    private void MenuRestart_Click(object sender, RoutedEventArgs e)
    {
        var targets = SelectedTasks();
        if (targets.Count == 0) return;

        foreach (var task in targets)
        {
            task.Error = null;
            // 必须先改成未完成状态：TaskManager.Start 看到 Completed 会直接返回
            task.State = TaskState.Queued;
            task.DownloadedBytes = 0;
            task.TotalBytes = -1;
            task.Segments.Clear();

            // 临时文件不删的话，DownloadEngine 的 resumable 判断会认为还能接着下；
            // 目标文件不删的话，ResolveFilePath 的 EnsureUnique 会给它加个「(1)」变成另存一份
            try
            {
                var part = FileNaming.PartPath(task.FilePath);
                if (File.Exists(part)) File.Delete(part);
                if (File.Exists(task.FilePath)) File.Delete(task.FilePath);
            }
            catch
            {
                // 文件被别的程序占用也照下不误，写的时候会覆盖
            }

            _manager.Start(task);
        }

        AppServices.SaveTasks();
        UpdateAll();
    }

    /// <summary>右键点到哪一行就选哪一行——DataGrid 默认不会帮你选。</summary>
    private void TaskGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var row = FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row == null || row.IsSelected) return;
        TaskGrid.SelectedItems.Clear();
        row.IsSelected = true;
    }

    private static T? FindAncestor<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T match) return match;
            child = VisualTreeHelper.GetParent(child);
        }

        return null;
    }

    private void MenuPause_Click(object sender, RoutedEventArgs e)
    {
        foreach (var task in SelectedTasks()) _manager.Pause(task);
    }

    private void MenuOpenFile_Click(object sender, RoutedEventArgs e)
    {
        var task = SelectedTasks().FirstOrDefault();
        if (task != null) OpenTaskFile(task);
    }

    private void MenuOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var task = SelectedTasks().FirstOrDefault();
        if (task != null) OpenTaskFolder(task);
    }

    private void MenuCopyUrl_Click(object sender, RoutedEventArgs e)
    {
        var task = SelectedTasks().FirstOrDefault();
        if (task == null) return;
        try { Clipboard.SetText(task.Url); } catch { }
    }

    /// <summary>
    /// 给选中的任务设分组。分组名只是给人看的筛选标签，不影响下载本身；
    /// 留空就是取消分组。
    /// </summary>
    private void MenuSetGroup_Click(object sender, RoutedEventArgs e)
    {
        var tasks = SelectedTasks().ToList();
        if (tasks.Count == 0) return;

        var initial = tasks.Count == 1 ? tasks[0].Group : "";

        var known = _manager.Tasks
            .Select(t => t.Group)
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();

        var prompt = tasks.Count == 1
            ? "给它设一个分组名，留空表示取消分组："
            : $"给这 {tasks.Count} 个任务设同一个分组名，留空表示取消分组：";

        var hint = known.Count > 0 ? "已有的分组：" + string.Join("、", known) : "";

        var dlg = new PromptWindow(prompt, initial, hint) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        foreach (var t in tasks) t.Group = dlg.Value;

        AppServices.SaveTasks();
        UpdateAll();
    }



    private async void MenuPickFiles_Click(object sender, RoutedEventArgs e)
    {
        var task = SelectedTasks().FirstOrDefault();
        if (task == null) return;

        if (task.Kind != TaskKind.Torrent || task.TorrentFileCount <= 1)
        {
            AppServices.ShowError("这个任务不是多文件种子。");
            return;
        }

        if (string.IsNullOrEmpty(task.TorrentPath) || !File.Exists(task.TorrentPath))
        {
            AppServices.ShowError("磁力链任务的种子信息还没拿到，暂时改不了文件选择。");
            return;
        }

        TorrentInfo info;
        try
        {
            info = TorrentEngine.Inspect(task.TorrentPath);
        }
        catch (Exception ex)
        {
            AppServices.ShowError("种子读不出来：" + ex.Message);
            return;
        }

        var dlg = new TorrentFilesWindow(task.TorrentName ?? info.Name, info.Files, task.SelectedFiles, "应用")
        {
            Owner = this
        };

        if (dlg.ShowDialog() != true) return;

        var applied = await _manager.UpdateTorrentSelectionAsync(task, dlg.SelectedPaths?.ToList());
        AppServices.SaveTasks();

        NotificationHost.Show(
            applied ? "文件选择已更新" : "文件选择已保存",
            applied ? "正在按新的选择重新分配下载。" : "下次开始时生效。");
    }

    private void MenuRemove_Click(object sender, RoutedEventArgs e) => RemoveSelected(deleteFiles: false);

    private void MenuRemoveFiles_Click(object sender, RoutedEventArgs e) => RemoveSelected(deleteFiles: true);

    private async void RemoveSelected(bool deleteFiles)
    {
        var items = SelectedTasks();
        if (items.Count == 0) return;

        if (deleteFiles)
        {
            var confirmed = MessageWindow.Confirm(
                $"将删除 {items.Count} 个任务以及它们的文件（含未下载完的临时文件），确定吗？",
                "删除任务和文件", warning: true, owner: this);
            if (!confirmed) return;
        }

        try
        {
            foreach (var task in items)
                await _manager.RemoveAsync(task, deleteFiles);

            AppServices.SaveTasks();
        }
        catch (Exception ex)
        {
            // 删文件失败（被占用、权限不足）不该让整个删除流程炸掉
            AppServices.ShowError("删除时出错（文件可能正被占用）：", ex);
        }
    }

    // ---------- 列表交互 ----------

    private void TaskGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateButtons();
        UpdatePeersPanel();
    }

    /// <summary>选中 BT 任务时自动展开底部连接面板；别的任务收起。</summary>
    private void UpdatePeersPanel()
    {
        var task = TaskGrid.SelectedItem as DownloadTask;

        if (task == null || task.Kind != TaskKind.Torrent)
        {
            PeersCard.Visibility = Visibility.Collapsed;
            PeersSplitter.Visibility = Visibility.Collapsed;
            PeersRow.Height = new GridLength(0);
            PeersPanel.Detach();
            return;
        }

        if (PeersCard.Visibility == Visibility.Visible && ReferenceEquals(PeersPanel.CurrentTask, task))
            return;

        PeersPanel.Attach(task);
        PeersCard.Visibility = Visibility.Visible;
        PeersSplitter.Visibility = Visibility.Visible;
        PeersRow.Height = new GridLength(ClampPeersHeight(_peersHeight));
    }

    /// <summary>连接面板高度：最小 120，最多是「任务区之外剩下的高度」再留 128 给任务列表。</summary>
    private int ClampPeersHeight(double value)
    {
        var available = RightPane.ActualHeight > 0
            ? RightPane.ActualHeight
            : Math.Max(300, Height - 210);

        var max = Math.Max(120, (int)available - 128);
        return (int)Math.Clamp(value, 120, max);
    }

    private void PeersSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _peersHeight = ClampPeersHeight(PeersRow.ActualHeight);
        PeersRow.Height = new GridLength(_peersHeight);
        _settings.PeersPanelHeight = _peersHeight;
        AppServices.SaveSettings();
    }

    private void TaskGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TaskGrid.SelectedItem is not DownloadTask task) return;

        if (task.State == TaskState.Completed) OpenTaskFile(task);
        else if (task.State is TaskState.Paused or TaskState.Failed) _manager.Start(task);
    }

    private void OpenTaskFile(DownloadTask task)
    {
        if (string.IsNullOrEmpty(task.FilePath) || !File.Exists(task.FilePath))
        {
            AppServices.ShowError("文件还没有下载完成，或已被移动。");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = task.FilePath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppServices.ShowError("无法打开文件。", ex);
        }
    }

    private void OpenTaskFolder(DownloadTask task)
    {
        var path = task.FilePath;
        if (string.IsNullOrEmpty(path))
        {
            path = string.IsNullOrWhiteSpace(task.TargetFolder) ? _settings.DefaultFolder : task.TargetFolder;
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                return;
            }
            AppServices.ShowError("目录不存在。");
            return;
        }

        try
        {
            if (File.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            else
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            AppServices.ShowError("无法打开文件夹。", ex);
        }
    }

    // ---------- 快速添加 / 拖放 / 剪贴板 ----------

    private void BtAdd_Click(object sender, RoutedEventArgs e) => ShowBtAddWindow();

    /// <summary>打开「BT 下载」窗口（可预填一条磁力链），确认后加入任务。</summary>
    private void ShowBtAddWindow(string? prefill = null)
    {
        try
        {
            var dlg = new BtAddWindow(_settings.DefaultFolder, prefill) { Owner = this };
            var result = dlg.ShowDialog();
            if (result != true) return;

            AddBtItems(dlg.Items, dlg.Folder);
        }
        catch (Exception ex)
        {
            Diag.Log("[btadd] 异常：" + ex);
        }
    }



    /// <summary>把「BT 下载」窗口里的条目变成任务。</summary>
    private int AddBtItems(IEnumerable<BtItem> items, string folder)
    {
        var added = 0;

        foreach (var item in items)
        {
            if (!string.IsNullOrEmpty(item.Path))
                added += AddTorrentTask(item.Path!, folder, startNow: true, silent: true);
            else if (!string.IsNullOrEmpty(item.Magnet))
                added += AddMagnetTask(item.Magnet!, folder, startNow: true, silent: true);
        }

        if (added > 0)
        {
            var hasMagnet = items.Any(x => !string.IsNullOrEmpty(x.Magnet));
            NotificationHost.Show("已加入下载",
                $"{added} 个 BT 任务已加入。",
                hasMagnet ? "磁力链正在获取种子信息，拿到后自动开始下载。" : null);
        }

        return added;
    }
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        var ok = e.Data.GetDataPresent(DataFormats.Text) || e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        // 拖进来的是 .torrent 文件就按种子处理
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop)!;
            var torrents = files.Where(f => f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)).ToArray();

            if (torrents.Length > 0)
            {
                var torrentAdded = torrents.Sum(f => AddTorrentTask(f, _settings.DefaultFolder, startNow: true));
                if (torrentAdded > 0)
                    NotificationHost.Show("已加入种子", $"{torrentAdded} 个种子已加入并开始下载。");
                return;
            }
        }

        // 拖进来的是磁力链文字，也走 BT 下载窗
        if (e.Data.GetDataPresent(DataFormats.Text))
        {
            var dropped = (e.Data.GetData(DataFormats.Text) as string)?.Trim() ?? "";
            if (dropped.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                ShowBtAddWindow(dropped);
                return;
            }

            if (Ed2kLink.IsLink(dropped))
            {
                Ed2kLink.HandOff(dropped, $"拖进来的是 ED2K 链接：{Ed2kLink.Describe(dropped)}");
                return;
            }
        }

        var urls = ReadUrlsFrom(e.Data);
        if (urls.Count == 0)
        {
            NotificationHost.Show("没有找到链接", "拖进来的内容里没有 http/https 下载地址。", warning: true);
            return;
        }

        if (_settings.ConfirmBulkAdd)
        {
            var picks = DownloadPrompt.Ask(
                urls.Select(u => new PromptRequest { Url = u }).ToList(), _settings.DefaultFolder);

            if (picks is null) return;

            var picked = AddConfirmed(picks, startNow: true);
            if (picked > 0 && urls.Count > 1)
                NotificationHost.Show("已加入下载", $"{picked} 个链接已加入并开始下载。");

            return;
        }

        // 一条就顺手开下；一次拖进来一堆先攒进待下载，免得几十个任务同时抢带宽
        var startNow = urls.Count == 1;
        var added = AddTasks(urls, _settings.DefaultFolder, _settings.DefaultThreads, startNow);

        // AddTasks 会跳过列表里已有的链接，所以提示里的数字要用实际加进去的数量，
        // 拿 urls.Count 报会让人以为全加上了
        if (added > 0 && !startNow)
        {
            var skipped = urls.Count - added;
            var message = skipped > 0
                ? $"{added} 个链接已进入队列（{skipped} 个已在列表里，跳过），点「全部开始」或右键单独开始。"
                : $"{added} 个链接已进入队列，点「全部开始」或右键单独开始。";

            NotificationHost.Show("已加入待下载", message, warning: skipped > 0);
        }
    }

    /// <summary>
    /// 从拖放数据里抠出全部 http(s) 链接：既认直接拖过来的文本，
    /// 也认拖进来的 .txt 列表文件（每行一条，空行和 # 开头的行会被忽略）。
    /// </summary>
    private static List<string> ReadUrlsFrom(IDataObject data)
    {
        var raw = new List<string>();

        if (data.GetDataPresent(DataFormats.Text))
            raw.Add((string?)data.GetData(DataFormats.Text) ?? "");

        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var f in files)
            {
                if (!f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    // 不清洗编码：URL 全是 ASCII，就算文件是 GBK，按 UTF-8 读也只是中文注释变乱码，
                    // 链接本身照样能提出来。有 BOM 的记事本文件会按 BOM 正确解码。
                    using var sr = new StreamReader(f, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    raw.Add(sr.ReadToEnd());
                }
                catch
                {
                    // 单个文件读不了就跳过，别让整个拖放失败
                }
            }
        }

        return raw
            .SelectMany(s => s.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            .Select(s => s.Trim())
            .Where(s => s.Length > 0 && !s.StartsWith("#", StringComparison.Ordinal))
            .Where(FileNaming.IsHttpUrl)
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// 定时下载：到点把「待下载」里的任务全部开跑。
    /// 同一个日期只触发一次，日期存进 settings 里，所以软件中途重启也不会重复跑；
    /// 错过时间点太久（超过 12 小时）就不补了，免得大白天天一开软件就满速下载。
    /// </summary>
    private void CheckSchedule()
    {
        if (_closing || !_settings.ScheduleEnabled) return;
        if (!TimeSpan.TryParse(_settings.ScheduleStart, out var at)) return;

        var now = DateTime.Now;
        var today = now.ToString("yyyy-MM-dd");

        if (_settings.ScheduleLastRun == today) return;      // 今天已经跑过了

        var late = now.TimeOfDay - at;
        if (late < TimeSpan.Zero) return;                    // 还没到点
        if (late > TimeSpan.FromHours(12)) return;           // 错过太久，等明天

        var pending = _manager.Tasks.Count(t =>
            t.State is TaskState.Paused or TaskState.Failed or TaskState.Held or TaskState.Queued);

        // 今天这笔账先记下：就算没有待下载的任务，之后手动加了也不该当天再被"定时"触发一次
        _settings.ScheduleLastRun = today;
        AppServices.SaveSettings();

        if (pending == 0) return;

        _manager.StartAll();
        NotificationHost.Show("定时下载已开始",
            $"{_settings.ScheduleStart} 到点，{pending} 个任务开始下载。");
        ShowFromTray();
    }

    private void CheckClipboard()
    {
        if (_closing || _settings.ClipboardMode == ClipboardMode.Off) return;

        try
        {
            if (!Clipboard.ContainsText()) return;

            var text = Clipboard.GetText().Trim();
            if (text.Length is 0 or > 2048) return;
            if (text == _lastClipboard) return;

            _lastClipboard = text;

            // ED2K 链接：不做引擎，只提示 / 转交外部客户端；设置里关掉就完全不碰
            if (Ed2kLink.IsLink(text))
            {
                if (!_settings.Ed2kEnabled) return;
                var linkText = text.Trim();
                var description = Ed2kLink.Describe(linkText);

                if (_settings.ClipboardMode == ClipboardMode.Start)
                {
                    Ed2kLink.HandOff(linkText, $"剪贴板里的 ED2K 链接：{description}");
                }
                else
                {
                    NotificationHost.Show("检测到 ED2K 链接",
                        description,
                        "DMaster 不支持 ED2K 下载；点这条通知选择用哪个程序打开。",
                        onClick: () => Ed2kLink.HandOff(linkText, $"ED2K 链接：{description}"));
                }

                return;
            }

            // 快捷输入框去掉了，现在剪贴板只管磁力链：
            // 普通 http 链接留给「新建任务」，这里不打扰。
            if (!text.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)) return;

            string hash;
            try { hash = TorrentEngine.ParseMagnet(text); }
            catch { return; }

            if (_manager.Tasks.Any(t => t.Kind == TaskKind.Torrent
                                        && string.Equals(t.InfoHash, hash, StringComparison.OrdinalIgnoreCase)
                                        && t.State is not TaskState.Completed and not TaskState.Failed))
                return;

            if (_settings.ClipboardMode == ClipboardMode.Start)
            {
                // 明确选了"自动开始"：直接进队列，不弹窗
                AddMagnetTask(text, _settings.DefaultFolder, startNow: true, silent: true);
                return;
            }

            // 默认只弹窗预填，由用户确认后再生效。
            // 主窗在托盘/最小化时也要有反应：先把窗口叫回来，再弹 BT 下载窗（不再静默丢弃）。
            if (!IsVisible || WindowState == WindowState.Minimized)
                ShowFromTray();

            ShowBtAddWindow(text);
        }
        catch
        {
            // 剪贴板可能被其他程序占用
        }
    }

    /// <summary>把 1.2 秒内完成的任务合并成一条通知。</summary>
    private void FlushDoneBatch()
    {
        _doneTimer.Stop();

        if (_doneBatch.Count == 0) return;

        var batch = _doneBatch.ToList();
        _doneBatch.Clear();

        if (!_settings.NotifyOnComplete) return;

        if (batch.Count == 1)
        {
            var task = batch[0];
            NotificationHost.Show("下载完成", task.FileName, task.SizeText, warning: false, task.FilePath);
        }
        else
        {
            var total = batch.Sum(t => t.TotalBytes > 0 ? t.TotalBytes : t.DownloadedBytes);
            NotificationHost.Show("下载完成", $"{batch.Count} 个任务已下载完成",
                $"合计 {DownloadTask.FormatBytes(total)}，点开主窗口查看。");
        }
    }

    private void OnTaskCompletedBackground(DownloadTask task)
        => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (task.Skipped)
            {
                // 「同名文件已存在」被跳过：别报"下载完成"，也别触发打开文件之类的动作
                if (_settings.NotifyOnComplete)
                    NotificationHost.Show("已跳过", task.FileName, "同名文件已经存在，没有重复下载。",
                        warning: false, task.FilePath);
            }
            else
            {
                // 声音和弹窗是两个独立开关：有人只要声音，有人只要弹窗
                if (_settings.NotifySound)
                {
                    try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
                }

                if (_settings.NotifyOnComplete)
                {
                    _doneBatch.Add(task);
                    _doneTimer.Stop();
                    _doneTimer.Start();
                }

                RunDoneAction(task);
            }

            MaybeRunShutdownAction();
            UpdateStatus();
            PruneCompletedTasks();
            RefreshDiskUsage();
        }));

    /// <summary>
    /// 任务本来有进度，却只能从头下（服务器换了文件 / 本地记录坏了）。
    /// 后台线程发出，切到 UI 线程弹一条，别让进度条无声归零。
    /// </summary>
    private void OnResumeResetBackground(DownloadTask task, string reason)
        => Dispatcher.BeginInvoke(new Action(() =>
        {
            NotificationHost.Show("从头开始下载", task.FileName, reason, warning: true);
        }));

    /// <summary>
    /// 「下载完成后自动…」里打开文件/文件夹的部分，每个任务完成都执行。
    /// 关机和休眠不在这里——它们必须等全部任务结束，见 MaybeRunShutdownAction。
    /// </summary>
    private void RunDoneAction(DownloadTask task)
    {
        var action = _settings.DoneAction;
        if (string.IsNullOrEmpty(action) || action == "None") return;

        try
        {
            switch (action)
            {
                case "OpenFile":
                    if (File.Exists(task.FilePath))
                        Process.Start(new ProcessStartInfo(task.FilePath) { UseShellExecute = true });
                    break;

                case "OpenFolder":
                    if (File.Exists(task.FilePath))
                        Process.Start("explorer.exe", $"/select,\"{task.FilePath}\"");
                    break;
            }
        }
        catch
        {
            // 动作失败不影响下载本身，通知已经弹过了
        }
    }

    /// <summary>统计下载目录占用 + 所在磁盘剩余，放到后台算，别卡界面。</summary>
    private async void RefreshDiskUsage()
    {
        if (Interlocked.Exchange(ref _diskBusy, 1) == 1) return;

        try
        {
            var folder = _settings.DefaultFolder;

            var (bytes, free) = await Task.Run(() =>
            {
                long total = 0;

                try
                {
                    if (Directory.Exists(folder))
                        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                        {
                            try { total += new FileInfo(file).Length; } catch { }
                        }
                }
                catch
                {
                    // 目录里可能有正被占用的文件，算到多少是多少
                }

                long freeBytes = 0;
                try
                {
                    var root = Path.GetPathRoot(Path.GetFullPath(folder));
                    if (!string.IsNullOrEmpty(root))
                        freeBytes = new DriveInfo(root).AvailableFreeSpace;
                }
                catch { }

                return (total, freeBytes);
            });

            DiskUsageText.Text = $"下载目录 {DownloadTask.FormatBytes(bytes)} · 剩余 {DownloadTask.FormatBytes(free)}";
        }
        catch
        {
            DiskUsageText.Text = "";
        }
        finally
        {
            Interlocked.Exchange(ref _diskBusy, 0);
        }
    }

    /// <summary>长期运行自检：内存、任务数、做种数、总速度写进 diag.log。</summary>
    private void LogDiagnostics()
    {
        try
        {
            var self = System.Diagnostics.Process.GetCurrentProcess();
            self.Refresh();

            var tasks = _manager.Tasks;
            var running = tasks.Count(t => t.State == TaskState.Downloading);
            var seeding = tasks.Count(t => t.State == TaskState.Seeding);

            Diag.Log($"[diag] mem={self.WorkingSet64 / 1024 / 1024}MB " +
                     $"tasks={tasks.Count} running={running} seeding={seeding} " +
                     $"speed={_manager.TotalSpeed / 1024:0}KB/s threads={self.Threads.Count}");
        }
        catch
        {
            // 自检本身不能影响主流程
        }
    }

    /// <summary>
    /// 按设置清掉列表里"已完成"的任务。只动列表，不删磁盘上的文件。
    /// 保留条数为 0 时，任务一完成就移出列表。
    /// </summary>
    private void PruneCompletedTasks()
    {
        if (!_settings.AutoClearCompleted) return;

        var keep = Math.Clamp(_settings.KeepCompletedCount, 0, 500);

        // 按"完成时刻"排，而不是创建时刻：一个昨天建、今天才下完的大文件，
        // 不该比今天建今天下完的小文件先被清掉。
        var removable = _manager.Tasks
            .Where(t => t.State == TaskState.Completed)
            .OrderByDescending(t => t.CompletedAt ?? t.CreatedAt)
            .Skip(keep)
            .ToList();

        if (removable.Count == 0) return;

        foreach (var task in removable)
        {
            try { _manager.Tasks.Remove(task); } catch { }
        }

        try { AppServices.SaveTasks(); } catch { }
    }

    /// <summary>还有任务在排队、探测或下载中。</summary>
    private bool HasActiveDownload() => _manager.HasActiveDownload();

    /// <summary>
    /// 关机 / 休眠必须等所有任务都结束才执行。
    /// 并发下载时如果按"第一个完成就关"，剩下的任务会被直接砍掉；
    /// 而且失败的任务也算结束——否则挂机等关机的人永远等不到。
    /// </summary>
    private void MaybeRunShutdownAction()
    {
        if (_shutdownScheduled) return;

        var action = _settings.DoneAction;
        if (action != "Shutdown" && action != "Sleep") return;
        if (HasActiveDownload()) return;

        var shutdown = action == "Shutdown";

        try
        {
            // 关机留 60 秒缓冲，用户反悔了还能 shutdown /a 取消
            Process.Start("shutdown.exe", shutdown ? "/s /t 60" : "/h");
            _shutdownScheduled = true;
        }
        catch
        {
            return;
        }

        if (_settings.NotifyOnComplete)
        {
            var failed = _manager.Tasks.Count(t => t.State == TaskState.Failed);

            var detail = shutdown
                ? "所有任务已结束，60 秒后关机。要取消请运行 shutdown /a"
                : "所有任务已结束，即将休眠。";

            if (failed > 0) detail += $"\n其中 {failed} 个任务失败，可以回去看看。";

            NotificationHost.Show(shutdown ? "准备关机" : "准备休眠", "DMaster", detail,
                warning: failed > 0);
        }
    }

    private void OnTaskFailedBackground(DownloadTask task)
        => Dispatcher.BeginInvoke(new Action(() =>
        {
            UpdateStatus();

            // 失败也算"这个任务结束了"。放在下面那个节流 return 之前，
            // 否则连续失败时会被通知节流吞掉，挂机等关机的人就一直等不到。
            MaybeRunShutdownAction();

            // 合并短时间内的多个失败，避免通知刷屏
            var now = Environment.TickCount64;
            if (now - _lastFailurePopupMs < 4000) return;
            _lastFailurePopupMs = now;

            var error = task.Error ?? "未知错误";

            var hint = "";

            if (error.Contains("denied", StringComparison.OrdinalIgnoreCase)
                || error.Contains("拒绝访问")
                || error.Contains("另一个进程"))
            {
                hint = "\n提示：保存目录可能不可写，可以在「设置」里换一个保存位置。";
            }

            // 磁盘满这类会停在 Paused（文件还在，接着下就行），别吓唬人说"失败"
            var title = task.State == TaskState.Paused ? "下载已暂停" : "下载失败";

            // 声音和弹窗同样分开；节流在上面，连续失败不会响成一片
            if (_settings.NotifyFailSound)
            {
                try { System.Media.SystemSounds.Hand.Play(); } catch { }
            }

            // 只用右下角通知，不再弹 MessageBox——系统对话框会抢焦点、挡住主窗口，
            // 用户正在列表里操作的时候尤其讨厌。
            if (_settings.NotifyFailPopup)
                NotificationHost.Show(title, task.FileName, error + hint, warning: true, task.FilePath);
        }));

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        // 点右上角关闭：默认收进托盘继续在后台跑；彻底退出走托盘菜单的「退出」
        // 托盘图标被关掉时没有地方可收，直接退出
        if (!_reallyExit && _settings.ShowTrayIcon && _settings.CloseToTray && _tray != null)
        {
            e.Cancel = true;
            Hide();

            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _tray.ShowBalloon("DMaster 还在后台运行",
                    "双击托盘图标可以重新打开；要彻底退出请右键托盘图标选「退出」。");
            }

            return;
        }

        _closing = true;
        _uiTimer.Stop();
        _clipTimer.Stop();
        _saveTimer.Stop();
        _doneTimer.Stop();
        var handle = new WindowInteropHelper(this).Handle;
        UnregisterRegisteredHotkeys(handle);
        _hotkeySource?.RemoveHook(HotkeyWndProc);
        _hotkeySource = null;

        AppServices.SaveTasks();
        _manager.Shutdown();
        _bridge.Dispose();

        _tray?.Dispose();
        _tray = null;
    }

    // ---------- 快捷键文本解析 / 格式化（设置窗校验与主窗注册共用） ----------

    /// <summary>
    /// 把 "Ctrl+Alt+D" 这类文本解析成 Win32 热键规格。
    /// 留空合法（表示禁用该动作）；不合法时返回 false 并给出中文原因，绝不抛出异常。
    /// 支持修饰键 Ctrl/Control、Alt、Shift（至少一个），主键 A-Z、0-9、F1-F24 及少量常用扩展键；
    /// 拒绝 Win 键、纯修饰键、多个主键和未知内容。
    /// </summary>
    internal static bool TryParseHotkey(string? text, out HotkeySpec? spec, out string error)
    {
        spec = null;
        error = "";

        if (string.IsNullOrWhiteSpace(text)) return true;

        var tokens = text.Trim().Split('+');
        uint modifiers = 0;
        string? mainName = null;
        uint mainVk = 0;

        foreach (var rawToken in tokens)
        {
            var token = rawToken.Trim();

            if (token.Length == 0)
            {
                error = "格式不正确：出现了多余的「+」。示例：Ctrl+Alt+D";
                return false;
            }

            switch (token.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= HotkeySpec.ModControl;
                    continue;
                case "ALT":
                    modifiers |= HotkeySpec.ModAlt;
                    continue;
                case "SHIFT":
                    modifiers |= HotkeySpec.ModShift;
                    continue;
                case "WIN":
                case "WINDOWS":
                case "META":
                case "SUPER":
                case "CMD":
                    error = "不支持 Win 键，请使用 Ctrl / Alt / Shift 组合。";
                    return false;
            }

            if (mainName != null)
            {
                error = $"无法识别「{token}」：一个快捷键只能有一个主键。";
                return false;
            }

            if (!TryParseMainKey(token, out mainVk, out var keyName))
            {
                error = $"无法识别「{token}」：主键支持 A-Z、0-9、F1-F24、Space、Insert、Home、End、PageUp、PageDown 和方向键。";
                return false;
            }

            mainName = keyName;
        }

        if (mainName is null)
        {
            error = "缺少主键，例如 D、1 或 F1-F24。";
            return false;
        }

        if (modifiers == 0)
        {
            error = "至少需要按住 Ctrl、Alt 或 Shift 中的一个修饰键。";
            return false;
        }

        spec = new HotkeySpec(modifiers, mainVk, FormatHotkeyModifiers(modifiers) + "+" + mainName);
        return true;
    }

    /// <summary>
    /// 把按键捕获得到的「修饰键状态 + WPF Key」转成热键规格；校验规则与 <see cref="TryParseHotkey"/> 一致。
    /// </summary>
    internal static bool TryCreateHotkey(ModifierKeys modifiers, Key key, out HotkeySpec? spec, out string error)
    {
        spec = null;
        error = "";

        if ((modifiers & ModifierKeys.Windows) != 0)
        {
            error = "不支持 Win 键，请使用 Ctrl / Alt / Shift 组合。";
            return false;
        }

        uint mods = 0;
        if ((modifiers & ModifierKeys.Control) != 0) mods |= HotkeySpec.ModControl;
        if ((modifiers & ModifierKeys.Alt) != 0) mods |= HotkeySpec.ModAlt;
        if ((modifiers & ModifierKeys.Shift) != 0) mods |= HotkeySpec.ModShift;

        if (mods == 0)
        {
            error = "至少需要按住 Ctrl、Alt 或 Shift 中的一个修饰键。";
            return false;
        }

        if (!TryMapKey(key, out var vk, out var name))
        {
            error = "不支持这个主键：请用 A-Z、0-9、F1-F24、Space、Insert、Home、End、PageUp、PageDown 或方向键。";
            return false;
        }

        spec = new HotkeySpec(mods, vk, FormatHotkeyModifiers(mods) + "+" + name);
        return true;
    }

    /// <summary>
    /// 给设置页回显用：null 用默认值，合法文本转成规范格式（如 Ctrl+Alt+D），空串保持禁用。
    /// 损坏的旧配置回退到默认值，避免设置页一打开就显示无法解析的内容。
    /// </summary>
    internal static string NormalizeHotkeyText(string? text, string fallback)
    {
        if (text is null) return fallback;
        return TryParseHotkey(text, out var spec, out _) ? spec?.Display ?? "" : fallback;
    }

    private static string FormatHotkeyModifiers(uint modifiers)
    {
        var parts = new List<string>(3);
        if ((modifiers & HotkeySpec.ModControl) != 0) parts.Add("Ctrl");
        if ((modifiers & HotkeySpec.ModAlt) != 0) parts.Add("Alt");
        if ((modifiers & HotkeySpec.ModShift) != 0) parts.Add("Shift");
        return string.Join("+", parts);
    }

    private static bool TryParseMainKey(string token, out uint vk, out string name)
    {
        vk = 0;
        name = "";

        var upper = token.Trim().ToUpperInvariant();
        if (upper.Length == 1)
        {
            var c = upper[0];
            if (c is >= 'A' and <= 'Z')
            {
                vk = (uint)(0x41 + (c - 'A'));
                name = c.ToString();
                return true;
            }

            if (c is >= '0' and <= '9')
            {
                vk = (uint)(0x30 + (c - '0'));
                name = c.ToString();
                return true;
            }
        }

        if (upper.Length is >= 2 and <= 3 && upper[0] == 'F'
            && int.TryParse(upper.AsSpan(1), out var fn)
            && fn is >= 1 and <= 24
            && string.Equals(upper, "F" + fn, StringComparison.Ordinal))
        {
            vk = (uint)(0x70 + fn - 1);
            name = "F" + fn;
            return true;
        }

        switch (upper)
        {
            case "SPACE": vk = 0x20; name = "Space"; return true;
            case "INSERT": vk = 0x2D; name = "Insert"; return true;
            case "HOME": vk = 0x24; name = "Home"; return true;
            case "END": vk = 0x23; name = "End"; return true;
            case "PAGEUP": vk = 0x21; name = "PageUp"; return true;
            case "PAGEDOWN": vk = 0x22; name = "PageDown"; return true;
            case "UP": vk = 0x26; name = "Up"; return true;
            case "DOWN": vk = 0x28; name = "Down"; return true;
            case "LEFT": vk = 0x25; name = "Left"; return true;
            case "RIGHT": vk = 0x27; name = "Right"; return true;
        }

        return false;
    }

    private static bool TryMapKey(Key key, out uint vk, out string name)
    {
        vk = 0;
        name = "";

        var code = (int)key;
        if (code >= (int)Key.A && code <= (int)Key.Z)
        {
            vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            name = key.ToString();
            return true;
        }

        if (code >= (int)Key.D0 && code <= (int)Key.D9)
        {
            vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            name = ((char)('0' + (code - (int)Key.D0))).ToString();
            return true;
        }

        if (code >= (int)Key.F1 && code <= (int)Key.F24)
        {
            vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            name = key.ToString();
            return true;
        }

        switch (key)
        {
            case Key.Space: vk = 0x20; name = "Space"; return true;
            case Key.Insert: vk = 0x2D; name = "Insert"; return true;
            case Key.Home: vk = 0x24; name = "Home"; return true;
            case Key.End: vk = 0x23; name = "End"; return true;
            case Key.PageUp: vk = 0x21; name = "PageUp"; return true;
            case Key.PageDown: vk = 0x22; name = "PageDown"; return true;
            case Key.Up: vk = 0x26; name = "Up"; return true;
            case Key.Down: vk = 0x28; name = "Down"; return true;
            case Key.Left: vk = 0x25; name = "Left"; return true;
            case Key.Right: vk = 0x27; name = "Right"; return true;
        }

        return false;
    }
}

/// <summary>解析并格式化后的全局快捷键规格：Modifiers 为 Win32 MOD_* 标志，VirtualKey 为虚拟键码。</summary>
internal readonly record struct HotkeySpec(uint Modifiers, uint VirtualKey, string Display)
{
    internal const uint ModAlt = 0x0001;
    internal const uint ModControl = 0x0002;
    internal const uint ModShift = 0x0004;

    internal bool SameCombination(HotkeySpec other)
        => Modifiers == other.Modifiers && VirtualKey == other.VirtualKey;
}
