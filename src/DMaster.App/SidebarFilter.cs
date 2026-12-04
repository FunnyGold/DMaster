using System.ComponentModel;

namespace DMaster.App;

/// <summary>
/// 左侧导航栏的一行：筛选类别 + 实时任务数。
/// Index 对应 MatchesState 里的分支，和界面上排第几无关——
/// 把「待下载」排在第三位不用动筛选逻辑。
/// </summary>
public sealed class SidebarFilter : INotifyPropertyChanged
{
    private int _count;

    public int Index { get; init; }

    public string Name { get; init; } = "";

    /// <summary>
    /// 非空表示这一行是"分组"入口而不是状态筛选：Index 会是 -1，
    /// 点它就只看 Group 等于这个名字的任务。
    /// </summary>
    public string GroupName { get; init; } = "";

    public bool IsGroup => GroupName.Length > 0;

    public int Count
    {
        get => _count;
        set
        {
            if (_count == value) return;
            _count = value;
            OnPropertyChanged(nameof(Count));
            OnPropertyChanged(nameof(CountText));
        }
    }

    /// <summary>数量为 0 时不显示数字，免得侧边栏一排「0」太吵。</summary>
    public string CountText => _count > 0 ? _count.ToString() : "";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>让 UIA 和无障碍工具读到的是名字，而不是 DMaster.App.SidebarFilter。</summary>
    public override string ToString() => Name;

    private void OnPropertyChanged(string name)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
