using System.Windows;

namespace DMaster.App;

/// <summary>
/// 主题切换：应用资源里的第 0 本合并字典就是主题字典，换掉它所有 DynamicResource 会自动更新。
/// </summary>
public static class ThemeManager
{
    public const string Light = "light";
    public const string Dark = "dark";

    public static string Current { get; private set; } = Light;

    public static void Apply(string? theme)
    {
        var name = string.Equals(theme, Dark, StringComparison.OrdinalIgnoreCase) ? Dark : Light;
        Current = name;

        var app = Application.Current;
        if (app is null) return;

        var uri = new Uri(name == Dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative);
        var dictionary = new ResourceDictionary { Source = uri };

        var merged = app.Resources.MergedDictionaries;

        if (merged.Count == 0) merged.Add(dictionary);
        else merged[0] = dictionary;
    }
}
