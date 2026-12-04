using DMaster.Core;
using System.Windows;

namespace DMaster.App;

/// <summary>用户在确认窗里确认下来的一条下载。</summary>
internal sealed record PromptPick(string Url, string FileName, string Folder);

/// <summary>
/// 确认窗的统一入口：一条走单条窗（可改文件名），多条走列表窗（勾选 + 统一目录）。
/// 浏览器接管、手动添加、拖放、媒体列表都从这里过，省得每处各写一套。
/// </summary>
internal static class DownloadPrompt
{
    /// <summary>返回用户确认的条目；用户在窗里点取消时返回 null。</summary>
    public static List<PromptPick>? Ask(IReadOnlyList<PromptRequest> requests, string defaultFolder)
    {
        if (requests.Count == 0) return new List<PromptPick>();

        if (requests.Count == 1)
        {
            var win = new PromptDownloadWindow(requests[0], defaultFolder);
            AttachOwner(win);

            if (win.ShowDialog() != true) return null;

            return new List<PromptPick> { new(win.Url, win.FileName, win.Folder) };
        }

        var batch = new PromptBatchWindow(requests, defaultFolder);
        AttachOwner(batch);

        if (batch.ShowDialog() != true) return null;

        return batch.Picked.Select(p => new PromptPick(p.Url, p.Name, p.Folder)).ToList();
    }

    /// <summary>
    /// 主窗口可见就做它的模态子窗；软件缩在托盘时就单独弹。
    /// 无论哪种，都先抢到最前——主窗被浏览器压住时，普通子窗只会藏在后面。
    /// 拿到焦点后立刻把 Topmost 松掉，免得一直压在别的程序上面。
    /// </summary>
    public static void AttachOwner(Window win)
    {
        if (Application.Current?.MainWindow is { } owner
            && !ReferenceEquals(owner, win)
            && owner.IsVisible)
        {
            if (owner.WindowState == WindowState.Minimized)
                owner.WindowState = WindowState.Normal;

            win.Owner = owner;
        }

        // 浏览器最大化的时候，普通窗口会被压在后面——用户看到的是"什么都没弹"，
        // 但浏览器那份下载已经被取消了。所以确认窗在整个打开期间都保持置顶，
        // 关掉才松掉；另外闪一下任务栏按钮，提醒"这里有个窗口等你"。
        win.Topmost = true;

        win.Loaded += (_, _) =>
        {
            try
            {
                win.Activate();
                win.Focus();
            }
            catch
            {
                // 窗口还没准备好就跳过，不影响正常显示
            }

            WindowAttention.BringToFront(win);
        };

        win.Closed += (_, _) =>
        {
            try { win.Topmost = false; } catch { }
        };
    }
}

/// <summary>
/// 把窗口推到最前面并闪任务栏。SetForegroundWindow 在别人占着前台时会被系统拒绝，
/// 所以再补一个 FlashWindowEx——至少让用户看见任务栏在闪，而不是以为程序没反应。
/// </summary>
internal static class WindowAttention
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    private const uint FLASHW_ALL = 3;
    private const uint FLASHW_TIMERNOFG = 12;

    public static void BringToFront(Window win)
    {
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(win).Handle;
            if (handle == IntPtr.Zero) return;

            SetForegroundWindow(handle);

            var info = new FLASHWINFO
            {
                cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(FLASHWINFO)),
                hwnd = handle,
                dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG,
                uCount = 3,
                dwTimeout = 0
            };

            FlashWindowEx(ref info);
        }
        catch
        {
            // 抢前台失败不影响窗口显示
        }
    }
}
