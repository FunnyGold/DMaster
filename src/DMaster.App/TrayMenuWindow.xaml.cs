using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;

namespace DMaster.App;

/// <summary>托盘图标的右键菜单（自绘，替换 WinForms ContextMenuStrip）。</summary>
public partial class TrayMenuWindow : Window
{
    public Action? OpenRequested { get; set; }
    public Action? ResumeAllRequested { get; set; }
    public Action? PauseAllRequested { get; set; }
    public Action? OpenFolderRequested { get; set; }
    public Action? ExitRequested { get; set; }

    public TrayMenuWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => Close();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Loaded += (_, _) => PlaceAtCursor();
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
        Close();
        action?.Invoke();
    }

    private void Open_Click(object sender, RoutedEventArgs e) => Act(OpenRequested);
    private void ResumeAll_Click(object sender, RoutedEventArgs e) => Act(ResumeAllRequested);
    private void PauseAll_Click(object sender, RoutedEventArgs e) => Act(PauseAllRequested);
    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Act(OpenFolderRequested);
    private void Exit_Click(object sender, RoutedEventArgs e) => Act(ExitRequested);
}
