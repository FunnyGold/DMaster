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

/// <summary>瑞士纸张新界面专用的状态色（Swiss.* token），旧 StateBrushConverter 保留给旧绑定。</summary>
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

/// <summary>
/// 新任务表副标题：把旧表格的「大小 / 健康 / 线程」与来源描述合并成一行，
/// 避免瑞士版减少列数后丢失信息；只用于展示，不改任务模型或存储格式。
/// </summary>
public sealed class SwissTaskMetaConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var parts = new List<string>();
        var size = values.Length > 0 ? values[0] as string : null;
        var health = values.Length > 1 ? values[1] as string : null;
        var threads = values.Length > 2 ? values[2] as string : null;
        var error = values.Length > 3 ? values[3] as string : null;
        var sub = values.Length > 4 ? values[4] as string : null;

        if (!string.IsNullOrWhiteSpace(size)) parts.Add(size);
        if (!string.IsNullOrWhiteSpace(health)) parts.Add("健康 " + health);
        if (!string.IsNullOrWhiteSpace(threads)) parts.Add(threads);
        if (!string.IsNullOrWhiteSpace(error)) parts.Add(error);
        if (!string.IsNullOrWhiteSpace(sub)) parts.Add(sub);

        return string.Join("  ·  ", parts);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
