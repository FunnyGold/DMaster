using System.Windows;
using System.Windows.Input;

namespace DMaster.App;

/// <summary>
/// 自绘标题栏的窗口基类：去掉系统标题栏，用模板画一条 36px 的标题条
/// （拖动、双击最大化由 WindowChrome 处理，按钮可点）。
/// </summary>
public class ChromeWindow : Window
{
    public ChromeWindow()
    {
        // 隐式样式只按精确类型匹配，子类不会自动套用，这里手动取一次。
        SetResourceReference(StyleProperty, typeof(ChromeWindow));
    }
}
