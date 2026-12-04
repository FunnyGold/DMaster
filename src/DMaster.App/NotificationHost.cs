using System.Windows;
using System.Windows.Threading;

namespace DMaster.App;

/// <summary>
/// 负责把通知窗口摞在屏幕右下角，最多同时显示 3 个，超出的让最早的先退场。
/// </summary>
public static class NotificationHost
{
    /// <summary>最多同时显示几条，启动时由设置同步过来（1–5）。</summary>
    public static int MaxVisible { get; set; } = 3;
    private const double Gap = 8;
    private const double Edge = 12;
    private const double FallbackHeight = 96;

    private static readonly List<NotificationWindow> Open = new();
    private static readonly object Gate = new();

    public static void Show(string title, string body, string? detail = null, bool warning = false, string? filePath = null, Action? onClick = null)
    {
        var app = Application.Current;
        if (app is null) return;

        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(() => Show(title, body, detail, warning, filePath, onClick)));
            return;
        }

        var window = new NotificationWindow(title, body, detail, warning, filePath, onClick);

        lock (Gate)
        {
            Open.Add(window);

            while (Open.Count > MaxVisible)
            {
                var oldest = Open[0];
                Open.RemoveAt(0);
                try { oldest.Close(); } catch { }
            }
        }

        window.Closed += (_, _) =>
        {
            lock (Gate) Open.Remove(window);
            Layout();
        };

        window.ShowAnimated();
        app.Dispatcher.BeginInvoke(new Action(Layout), DispatcherPriority.Loaded);
    }

    private static void Layout()
    {
        var area = SystemParameters.WorkArea;

        lock (Gate)
        {
            var bottom = area.Bottom - Edge;

            for (var i = Open.Count - 1; i >= 0; i--)
            {
                var window = Open[i];
                var height = window.ActualHeight > 1 ? window.ActualHeight : FallbackHeight;
                var width = window.Width > 1 ? window.Width : 380;

                window.Left = area.Right - width - Edge;
                window.Top = bottom - height;
                bottom -= height + Gap;
            }
        }
    }
}
