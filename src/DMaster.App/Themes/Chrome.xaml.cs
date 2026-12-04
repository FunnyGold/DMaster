using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DMaster.App;

/// <summary>自绘窗口模板里的按钮逻辑。</summary>
public partial class ChromeResources : ResourceDictionary
{
    public ChromeResources()
    {
        InitializeComponent();
    }

    private static Window? Owner(object sender)
        => sender is DependencyObject d ? Window.GetWindow(d) : null;

    private void Min_Click(object sender, RoutedEventArgs e)
    {
        if (Owner(sender) is { } window) window.WindowState = WindowState.Minimized;
    }

    private void Max_Click(object sender, RoutedEventArgs e)
    {
        if (Owner(sender) is not Window window) return;
        if (window.ResizeMode == ResizeMode.NoResize) return;

        window.WindowState = window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
        => Owner(sender)?.Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Owner(sender) is not Window window) return;

        if (e.ClickCount == 2 && window.ResizeMode != ResizeMode.NoResize)
        {
            window.WindowState = window.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            return;
        }

        if (e.ButtonState != MouseButtonState.Pressed) return;

        try { window.DragMove(); } catch { /* 鼠标已经松开 */ }
    }
}
