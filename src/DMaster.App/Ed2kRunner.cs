using System.Diagnostics;
using System.Threading;
using System.IO;
using System.Runtime.InteropServices;

namespace DMaster.App;

/// <summary>
/// 内置的 eMule 引擎：DMaster 自带一份绿色 eMule，收到 ed2k 链接时在后台启动/复用，
/// 并把它的窗口藏起来（和 BitComet 的做法一样）。DMaster 退出时把它一起结束。
/// </summary>
internal static class Ed2kRunner
{
    private static readonly object Gate = new();

    /// <summary>DMaster 目录下的 ed2k\emule.exe；没有就返回 null。</summary>
    public static string? BundledExe()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ed2k", "emule.exe");
        return File.Exists(path) ? path : null;
    }

    public static bool IsAvailable() => BundledExe() != null;

    /// <summary>首次使用还没走完 eMule 初始化向导（没有 preferences.dat）。</summary>
    public static bool NeedsFirstRun()
    {
        var exe = BundledExe();
        if (exe == null) return true;

        // eMule 优先用 %LOCALAPPDATA%\eMule\config，没有时才用 exe 旁边的 config
        var local = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "eMule", "config", "preferences.dat");

        var portable = Path.Combine(Path.GetDirectoryName(exe)!, "config", "preferences.dat");

        return !File.Exists(local) && !File.Exists(portable);
    }

    /// <summary>
    /// 把链接交给内置 eMule。已有实例时新进程会把链接转发过去（eMule 单实例），
    /// 只有首次运行会把窗口留着让用户走一遍向导。
    /// </summary>
    public static bool Submit(string link, out string? error, out bool firstRun)
    {
        error = null;
        firstRun = NeedsFirstRun();

        var exe = BundledExe();
        if (exe == null)
        {
            error = "DMaster 不再内置 eMule。把官方 emule.exe 放到程序目录的 ed2k\\ 文件夹，或到「设置 → BitTorrent」改成交给外部程序。";
            return false;
        }

        try
        {
            lock (Gate)
            {
                Process.Start(new ProcessStartInfo(exe, $"\"{link}\"")
                {
                    WorkingDirectory = Path.GetDirectoryName(exe)!,
                    UseShellExecute = false
                });
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        // 向导没走完就别藏窗口，否则用户没法点
        if (!firstRun)
            _ = HideWindowsLaterAsync(exe);

        return true;
    }

    /// <summary>
    /// DMaster 退出时调用：先让 eMule 正常退出（这样它会保存 preferences.dat，
    /// 下次不再弹首次向导），关不掉再强杀。
    /// </summary>
    public static void Shutdown()
    {
        var exe = BundledExe();
        if (exe == null) return;

        // 给正常关闭留 1.6 秒；超时直接强杀——退出不该被一个卡住的外部程序拖住
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(1.6);

        foreach (var process in SafeProcesses().Where(p => IsBundled(p, exe)).ToList())
        {
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) break;

            try
            {
                CloseGracefully(process, left);
            }
            catch
            {
                // 关不掉就交给下面的强杀
            }
        }

        KillAll();
    }

    /// <summary>发 WM_CLOSE，再点掉"真的要退出eMule?"里的"是"。</summary>
    private static void CloseGracefully(Process process, TimeSpan timeout)
    {
        var main = WindowsOf(process.Id)
            .FirstOrDefault(h => TitleOf(h).StartsWith("eMule v", StringComparison.OrdinalIgnoreCase));

        if (main != IntPtr.Zero)
            PostMessage(main, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        var hardDeadline = DateTime.UtcNow + timeout;
        var deadline = hardDeadline;

        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited) return;
            Thread.Sleep(120);

            // 关窗确认框：标题"关闭eMule"，按钮"是"
            var dialog = WindowsOf(process.Id)
                .FirstOrDefault(h => TitleOf(h) == "关闭eMule");

            if (dialog == IntPtr.Zero) continue;

            var yes = ChildButtons(dialog).FirstOrDefault(b => TextOf(b) == "是");
            if (yes != IntPtr.Zero)
            {
                SendMessage(yes, BM_CLICK, IntPtr.Zero, IntPtr.Zero);

                // 点完"是"再给它一点时间落盘配置，但不超过总预算
                var extra = DateTime.UtcNow + TimeSpan.FromMilliseconds(600);
                deadline = extra < hardDeadline ? extra : hardDeadline;
            }
        }

        try { if (!process.HasExited) process.WaitForExit(250); } catch { }
    }

    private static IEnumerable<IntPtr> ChildButtons(IntPtr parent)
    {
        var result = new List<IntPtr>();

        EnumChildWindows(parent, (handle, _) =>
        {
            var cls = new char[64];
            var length = GetClassNameW(handle, cls, cls.Length);
            var name = length > 0 ? new string(cls, 0, length) : "";

            if (name == "Button") result.Add(handle);
            return true;
        }, IntPtr.Zero);

        return result;
    }

    private static string TextOf(IntPtr handle)
    {
        var buffer = new char[512];
        var length = GetWindowTextW(handle, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : "";
    }

    private const uint WM_CLOSE = 0x0010;
    private const uint BM_CLICK = 0x00F5;

    /// <summary>启动时调用：清掉上次崩溃/强杀留下的残留进程。</summary>
    public static void KillStale() => KillAll();

    // ---------- 内部 ----------

    private static void KillAll()
    {
        var exe = BundledExe();
        if (exe == null) return;

        lock (Gate)
        {
            foreach (var process in SafeProcesses())
            {
                try
                {
                    if (!IsBundled(process, exe)) continue;
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // 进程可能刚好自己退了
                }
            }
        }
    }

    private static IEnumerable<Process> SafeProcesses()
    {
        Process[] list;
        try { list = Process.GetProcessesByName("emule"); }
        catch { return Array.Empty<Process>(); }

        return list;
    }

    private static bool IsBundled(Process process, string exe)
    {
        try
        {
            var path = process.MainModule?.FileName;
            return path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>等 eMule 主窗建出来后把它藏起来；向导窗不动。</summary>
    private static async Task HideWindowsLaterAsync(string exe)
    {
        for (var round = 0; round < 16; round++)
        {
            await Task.Delay(400);

            var hidden = 0;

            foreach (var process in SafeProcesses())
            {
                if (!IsBundled(process, exe)) continue;

                foreach (var handle in WindowsOf(process.Id))
                {
                    var title = TitleOf(handle);
                    if (string.IsNullOrEmpty(title)) continue;

                    // 只藏主窗口（"eMule v0.50a"），首次向导让人看见
                    if (!title.StartsWith("eMule v", StringComparison.OrdinalIgnoreCase)) continue;

                    if (ShowWindow(handle, SW_HIDE)) hidden++;
                }
            }

            if (hidden > 0 && round >= 3) return;
        }
    }

    private static IEnumerable<IntPtr> WindowsOf(int pid)
    {
        var result = new List<IntPtr>();

        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var owner);
            if (owner == pid) result.Add(handle);
            return true;
        }, IntPtr.Zero);

        return result;
    }

    private static string TitleOf(IntPtr handle)
    {
        var buffer = new char[512];
        var length = GetWindowTextW(handle, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : "";
    }

    private const int SW_HIDE = 0;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, char[] text, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, char[] name, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);
}
