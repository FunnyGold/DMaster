using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;

namespace DMaster.App;

/// <summary>托盘图标的右键菜单（自绘，替换 WinForms ContextMenuStrip）。</summary>
public partial class TrayMenuWindow : Window
{
    /// <summary>
    /// 关闭时会话切换触发的激活/失活消息可能在同一关闭流程里再次触发 Deactivated。
    /// 不挡住这次重入，第二个 Close() 会撞上 WPF 的"窗口关闭期间"检查并抛 InvalidOperationException。
    /// </summary>
    private bool _closing;

    public Action? OpenRequested { get; set; }
    public Action? ResumeAllRequested { get; set; }
    public Action? PauseAllRequested { get; set; }
    public Action? OpenFolderRequested { get; set; }
    public Action? ExitRequested { get; set; }

    public TrayMenuWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => CloseMenu();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) CloseMenu();
        };
        Loaded += (_, _) => PlaceAtCursor();
    }

    /// <summary>托盘菜单会被失焦、Esc、菜单项点击等多条路径关闭，保证只执行一次关闭。</summary>
    private void CloseMenu()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void PlaceAtCursor()
    {
        var cursor = System.Windows.Forms.Cursor.Position;

        Left = cursor.X - ActualWidth + 8;
        Top = cursor.Y - ActualHeight - 6;

        var area = SystemParameters.WorkArea;

        if (Left < area.Left) Left = area.Left;
        if (Left + ActualWidth > area.Right) Left = area.Right - ActualWidth;
        if (Top < area.Top) Top = cursor.Y + 12;
        if (Top + ActualHeight > area.Bottom) Top = area.Bottom - ActualHeight;
    }

    private void Act(Action? action)
    {
        CloseMenu();
        action?.Invoke();
    }

    private void Open_Click(object sender, RoutedEventArgs e) => Act(OpenRequested);
    private void ResumeAll_Click(object sender, RoutedEventArgs e) => Act(ResumeAllRequested);
    private void PauseAll_Click(object sender, RoutedEventArgs e) => Act(PauseAllRequested);
    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Act(OpenFolderRequested);
    private void Exit_Click(object sender, RoutedEventArgs e) => Act(ExitRequested);
}
