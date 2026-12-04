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
