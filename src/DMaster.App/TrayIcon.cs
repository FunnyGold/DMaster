using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DMaster.App;

/// <summary>
/// 系统托盘图标。关掉主窗口后程序继续在后台跑，双击图标可以再打开。
/// 优先用打包进来的 Assets\DMaster.ico，和 exe / 任务栏是同一个图标；读不到才退回手绘。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _notify;
    private readonly Icon _icon;
    private readonly IntPtr _handle;
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action? MenuRequested;

    private const string Title = "DMaster 下载器";

    public TrayIcon()
    {
        (_icon, _handle) = LoadIcon();

        _notify = new NotifyIcon
        {
            Icon = _icon,
            Text = Title,
            Visible = true
        };

        _notify.DoubleClick += (_, _) => ShowRequested?.Invoke();
        _notify.BalloonTipClicked += (_, _) => ShowRequested?.Invoke();

        // 右键菜单自己画（TrayMenuWindow），不用 WinForms 的 ContextMenuStrip
        _notify.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) MenuRequested?.Invoke();
        };
    }


    public void ShowBalloon(string title, string text, bool warning = false)
    {
        try
        {
            _notify.ShowBalloonTip(3000, title, text,
                warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }
        catch
        {
            // 气泡通知失败不影响下载
        }
    }

    public void SetTooltip(string text)
    {
        try { _notify.Text = text.Length > 63 ? text[..63] : text; }
        catch { }
    }

    /// <summary>
    /// 从 exe 内嵌资源取图标，保证托盘和窗口/任务栏是同一个图形。
    /// 资源流加载出来的 Icon 自己持有句柄，不需要 DestroyIcon，所以返回 Zero。
    /// </summary>
    private static (Icon Icon, IntPtr Handle) LoadIcon()
    {
        try
        {
            var sri = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/DMaster.ico"));

            if (sri?.Stream is { } stream)
            {
                using (stream)
                    return (new Icon(stream, new Size(32, 32)), IntPtr.Zero);
            }
        }
        catch
        {
            // 资源没打进包（比如单独跑某个测试工程）时退回手绘
        }

        return CreateIcon();
    }

    private static (Icon Icon, IntPtr Handle) CreateIcon()
    {
        using var bitmap = new Bitmap(32, 32);

        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using (var bg = new SolidBrush(Color.FromArgb(0x2D, 0x7F, 0xF9)))
                g.FillEllipse(bg, 1, 1, 30, 30);

            using var pen = new Pen(Color.White, 3.2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };

            g.DrawLine(pen, 16, 8, 16, 20.5f);
            g.DrawLines(pen, new[]
            {
                new PointF(10.5f, 15f), new PointF(16f, 20.5f), new PointF(21.5f, 15f)
            });
        }

        var handle = bitmap.GetHicon();
        return (Icon.FromHandle(handle), handle);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _notify.Visible = false;

            _notify.Dispose();
        }
        catch
        {
            // 退出时忽略
        }

        try { _icon.Dispose(); } catch { }
        if (_handle != IntPtr.Zero) DestroyIcon(_handle);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
