using System.Windows;

namespace DMaster.App;

/// <summary>要用户填一行字的小弹窗（目前用于给任务设分组名）。</summary>
public partial class PromptWindow : ChromeWindow
{
    public string Value => ValueBox.Text.Trim();

    public PromptWindow(string prompt, string initial = "", string hint = "")
    {
        InitializeComponent();

        PromptText.Text = prompt;
        ValueBox.Text = initial;
        HintText.Text = hint;
        HintText.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        Loaded += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
