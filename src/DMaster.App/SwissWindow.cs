using System.Windows;
using System.Windows.Input;
using System.Windows.Shell;

namespace DMaster.App;

/// <summary>
/// 瑞士纸张风格的新窗口基类：不使用旧 ChromeWindow 的 36px 标题条，
/// 由页面自己画报头与窗口按钮，同时保留无边框窗口的拖动/缩放能力。
/// </summary>
public class SwissWindow : Window
{
    public SwissWindow()
    {
        WindowStyle = WindowStyle.None;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });
    }

    public void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && ResizeMode != ResizeMode.NoResize)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }

        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); } catch { /* 鼠标已经松开 */ }
    }

    public void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    public void Max_Click(object sender, RoutedEventArgs e)
    {
        if (ResizeMode == ResizeMode.NoResize) return;
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    public void Close_Click(object sender, RoutedEventArgs e) => Close();
}
