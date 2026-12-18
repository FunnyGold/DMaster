using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace DMaster.App;

/// <summary>
/// 右下角弹出的小通知：几秒后自动淡出，鼠标放上去会停住，点一下定位到文件。
/// </summary>
public partial class NotificationWindow : Window
{
    /// <summary>每条通知停留多久，启动时由设置同步过来（2000–15000ms）。</summary>
    public static int DurationMs { get; set; } = 4500;

    private readonly DispatcherTimer _life;
    private readonly string? _filePath;
    private readonly Action? _onClick;
    private bool _dismissing;

    public NotificationWindow(string title, string body, string? detail, bool warning, string? filePath, Action? onClick = null)
    {
        InitializeComponent();

        _filePath = filePath;
        _onClick = onClick;

        Title = title;
        TitleText.Text = title;
        BodyText.Text = body;
        DetailText.Text = detail ?? "";
        DetailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;

        // 保持为动态资源引用：通知弹出后切换主题，色条也会跟着换色（不能取一次 Brush 固定成本地值）
        AccentBar.SetResourceReference(Border.BackgroundProperty, warning ? "Swiss.Failed" : "Swiss.Done");

        _life = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Clamp(DurationMs, 2000, 15000)) };
        _life.Tick += (_, _) => Dismiss();
    }

    public void ShowAnimated()
    {
        Opacity = 0;
        Show();
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        _life.Start();
    }

    private void Root_MouseEnter(object sender, MouseEventArgs e) => _life.Stop();

    private void Root_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_dismissing) _life.Start();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Dismiss();
    }

    private void Root_Click(object sender, MouseButtonEventArgs e)
    {
        Dismiss();

        if (_onClick != null)
        {
            try { _onClick(); } catch { }
            return;
        }

        Reveal();
    }

    private void Dismiss()
    {
        if (_dismissing) return;
        _dismissing = true;
        _life.Stop();

        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) =>
        {
            try { Close(); } catch { }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>在资源管理器里选中这个文件；文件已不在了就退而打开所在目录。</summary>
    private void Reveal()
    {
        if (string.IsNullOrEmpty(_filePath)) return;

        try
        {
            // ed2k:// / http(s):// 这类不是文件，直接交给系统处理器
            if (_filePath.StartsWith("ed2k://", StringComparison.OrdinalIgnoreCase) ||
                _filePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                _filePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                _filePath.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo(_filePath) { UseShellExecute = true });
                return;
            }

            if (File.Exists(_filePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_filePath}\"")
                {
                    UseShellExecute = false
                });
                return;
            }

            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"")
                {
                    UseShellExecute = false
                });
            }
        }
        catch (Exception ex)
        {
            Diag.Log($"通知点击定位失败：{_filePath} — {ex.Message}");
        }
    }
}
