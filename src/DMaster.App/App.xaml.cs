using System.Windows;
using System.Windows.Threading;

namespace DMaster.App;

public partial class App : Application
{
    /// <summary>
    /// 单实例闸门。托盘图标、开机自启这些机制很容易让人开出第二个 DMaster，
    /// 两个进程抢同一个 tasks.json 会互相覆盖，还容易出现"怎么又弹了一个窗口"。
    /// </summary>
    private static Mutex? _instanceMutex;

    /// <summary>本会话里每类未处理异常出现了几次，用来判断"是不是一直在错"。</summary>
    private readonly Dictionary<string, int> _unhandledCounts = new(StringComparer.Ordinal);

    private bool _restartOffered;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 自动更新助手分支：必须在单实例互斥锁、eMule 清理、AppServices 初始化和主窗/托盘之前处理。
        // helper 要等待旧主进程退出才能替换文件，不能拿单实例锁，也不能打开主窗口或托盘。
        var helperExitCode = UpdateApplyHelper.TryHandleCommandLine(e.Args);
        if (helperExitCode.HasValue)
        {
            if (string.Equals(
                    Environment.GetEnvironmentVariable(UpdateApplyHelper.HelperCopyEnvironmentVariable),
                    "1",
                    StringComparison.Ordinal))
            {
                UpdateApplyHelper.ScheduleSelfCleanup();
            }
            Environment.Exit(helperExitCode.Value);
            return;
        }

        // 上次被强杀留下的内置 eMule 先清掉
        try { Ed2kRunner.KillStale(); } catch { }

        _instanceMutex = new Mutex(true, @"Local\DMaster.SingleInstance", out var isFirst);

        if (!isFirst)
        {
            _instanceMutex.Dispose();
            _instanceMutex = null;

            // Shutdown() 在 OnStartup 阶段会被 StartupUri 抢在前面，进程并不真的退出，
            // 直接 Environment.Exit 更干脆——这时候什么都还没初始化，没有要收尾的东西。
            Environment.Exit(0);
            return;
        }

        base.OnStartup(e);

        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args)
            => AppServices.LogUnhandled(args.ExceptionObject as Exception);

        try
        {
            AppServices.Init();
        }
        catch (Exception ex)
        {
            MessageWindow.Show($"初始化失败：{ex.Message}", "DMaster", warning: true);
            Shutdown(1);
            return;
        }

        // 带了内置 eMule 且用户还没选过：默认就用它（后台跑，不弹选择窗）
        try
        {
            if (string.IsNullOrEmpty(AppServices.Settings.Ed2kHandler) && Ed2kRunner.IsAvailable())
            {
                AppServices.Settings.Ed2kHandler = "bundled";
                AppServices.SaveSettings();
            }
        }
        catch
        {
            // 设置写不进去就算了，下次照样会问
        }

        ThemeManager.Apply(AppServices.Settings?.Theme);

        StartMainWindow(e.Args);
    }

    /// <summary>
    /// 建主窗口。带 --tray 启动（开机自启、且设置了「启动后最小化到托盘」）时
    /// 只做初始化不显示窗口，用户从托盘图标打开。
    /// </summary>
    private void StartMainWindow(string[] args)
    {
        var wantTray = args.Any(a => string.Equals(a, AutoStart.TrayArg, StringComparison.OrdinalIgnoreCase));

        // 托盘图标被关掉时不能藏起来——藏了就没有任何入口，成了幽灵进程
        if (wantTray && AppServices.Settings?.ShowTrayIcon != true)
        {
            Diag.Log("startup: 要求最小化但没有托盘图标，改为正常显示窗口");
            wantTray = false;
        }

        var window = new MainWindow();
        MainWindow = window;

        if (!wantTray)
        {
            window.Show();
            return;
        }

        // 窗口不显示时不会触发 Loaded，这里的初始化得显式跑一遍
        window.InitializeStartup();

        if (!window.HasTray)
        {
            // 托盘没建起来（比如被系统挡住），退回去显示窗口，别让程序躲在后台没界面
            Diag.Log("startup: 托盘创建失败，改为显示窗口");
            window.Show();
        }
        else
        {
            Diag.Log("startup: 已按 --tray 启动，主窗口保持隐藏");
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // 只记日志，不打断下载：下载失败已经有右下角通知，别再糊一个系统对话框吓人
        AppServices.LogUnhandled(e.Exception);
        e.Handled = true;

        // 但"同一个错误反复出现"说明界面状态已经不可信了，继续静默跑只会越错越怪。
        // 计次（按异常类型），到阈值时给一次重启的选择，只问一次。
        var key = e.Exception.GetType().FullName ?? "unknown";
        _unhandledCounts.TryGetValue(key, out var seen);
        _unhandledCounts[key] = ++seen;

        if (seen < 3 || _restartOffered) return;
        _restartOffered = true;

        var answer = MessageWindow.Confirm(
            $"DMaster 遇到了重复的内部错误（{e.Exception.GetType().Name}，本会话第 {seen} 次）。\n\n" +
            "下载本身不受影响，但界面状态可能已经不准确了。建议重启程序。\n\n现在重启吗？",
            "DMaster", warning: true);

        if (answer)
            RestartApp();
    }

    /// <summary>
    /// 重启自己。必须先把单实例互斥量放掉——否则新进程一起来就发现"已经有一个在跑"，
    /// 直接自行退出了，看起来像重启失败。
    /// </summary>
    private static void RestartApp()
    {
        try
        {
            try { _instanceMutex?.ReleaseMutex(); } catch { }
            try { _instanceMutex?.Dispose(); } catch { }
            _instanceMutex = null;

            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch
        {
            // 起不来就算了，至少把当前窗口关掉
        }

        Application.Current?.Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // DMaster 退出：内置 eMule 也要一起退出
        try { Ed2kRunner.Shutdown(); } catch { }

        try { AppServices.SaveTasks(); } catch { }
        try { AppServices.Manager?.Dispose(); } catch { }

        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }

        base.OnExit(e);
    }
}
