using System.Windows;
using System.Windows.Media;

namespace DMaster.App;

/// <summary>自绘的消息框（替换系统 MessageBox）。</summary>
public partial class MessageWindow : ChromeWindow
{
    private MessageWindow()
    {
        InitializeComponent();
    }

    public static void Show(string message, string title = "DMaster", bool warning = false, Window? owner = null)
        => ShowCore(message, title, warning, owner, cancel: false);

    public static bool Confirm(string message, string title = "DMaster", bool warning = false, Window? owner = null)
        => ShowCore(message, title, warning, owner, cancel: true);

    private static bool ShowCore(string message, string title, bool warning, Window? owner, bool cancel)
    {
        var window = new MessageWindow { Title = title };

        var ownerWindow = owner ?? System.Windows.Application.Current?.MainWindow;

        if (ownerWindow != null && ownerWindow.IsVisible && !ReferenceEquals(ownerWindow, window))
            window.Owner = ownerWindow;

        window.MessageText.Text = message;
        window.CancelBtn.Visibility = cancel ? Visibility.Visible : Visibility.Collapsed;

        if (warning && window.TryFindResource("StatePaused") is Brush brush)
            window.Accent.Background = brush;

        try
        {
            return window.ShowDialog() == true;
        }
        catch (InvalidOperationException)
        {
            // owner 正在关闭（退出流程里弹错误框）时 ShowDialog 会抛，忽略即可
            return false;
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
