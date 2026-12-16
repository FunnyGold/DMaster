using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using DMaster.Core;

namespace DMaster.App;

/// <summary>
/// 状态列的颜色从主题字典里取，这样浅色/深色两套主题各自有自己的状态色。
/// </summary>
public sealed class StateBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value is TaskState state
            ? state switch
            {
                TaskState.Downloading or TaskState.Probing => "StateRunning",
                TaskState.Completed => "StateDone",
                TaskState.Failed => "StateFailed",
                TaskState.Paused => "StatePaused",
                _ => "StateIdle"
            }
            : "StateIdle";

        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>瑞士纸张新界面专用的状态色：与旧窗口的 State* 钥匙分开，避免未迁移窗口被串色。</summary>
public sealed class SwissStateBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value is TaskState state
            ? state switch
            {
                TaskState.Downloading or TaskState.Probing => "Swiss.Accent",
                TaskState.Completed => "Swiss.Done",
                TaskState.Failed => "Swiss.Failed",
                TaskState.Paused => "Swiss.Paused",
                _ => "Swiss.Idle"
            }
            : "Swiss.Idle";

        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
