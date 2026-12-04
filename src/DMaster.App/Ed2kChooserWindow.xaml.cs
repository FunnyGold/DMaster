using System.IO;
using System.Windows;
using DMaster.Core;

namespace DMaster.App;

/// <summary>遇到 ED2K 链接时让用户挑打开方式（用户没设过默认值时才弹）。</summary>
public partial class Ed2kChooserWindow : ChromeWindow
{
    public Ed2kChooserWindow(string link, string reason)
    {
        InitializeComponent();

        ReasonText.Text = reason;
        LinkText.Text = Ed2kLink.Describe(link);

        var choices = Ed2kClients.BuildChoices(AppServices.Settings?.Ed2kHandler)
            .Where(c => c.Value != Ed2kClients.AskEveryTime)
            .ToList();

        ChoiceList.ItemsSource = choices;

        var current = AppServices.Settings?.Ed2kHandler;
        ChoiceList.SelectedItem = choices.FirstOrDefault(c => c.Value == current) ?? choices.FirstOrDefault();
    }

    /// <summary>用户选的打开方式（"shell" 或 exe 路径）。</summary>
    public string? SelectedValue { get; private set; }

    /// <summary>是否勾了"记住"。</summary>
    public bool Remember => RememberBox.IsChecked == true;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        SelectedValue = (ChoiceList.SelectedItem as Ed2kChoice)?.Value;

        if (string.IsNullOrEmpty(SelectedValue))
        {
            AppServices.ShowError("先选一个程序，或者点「浏览其它程序…」自己挑一个。");
            return;
        }

        DialogResult = true;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var picked = FileDialogs.PickFiles(this, "", "选择支持 ED2K 的程序", "程序 (*.exe)|*.exe", false);
        if (picked == null || picked.Length == 0) return;
        var fileName = picked[0];

        var choices = (ChoiceList.ItemsSource as List<Ed2kChoice>) ?? new List<Ed2kChoice>();
        var existing = choices.FirstOrDefault(c => string.Equals(c.Value, fileName, StringComparison.OrdinalIgnoreCase));

        if (existing == null)
        {
            existing = new Ed2kChoice
            {
                Display = Path.GetFileNameWithoutExtension(fileName) + "（手动选择）",
                Value = fileName
            };

            choices.Add(existing);
            ChoiceList.ItemsSource = null;
            ChoiceList.ItemsSource = choices;
        }

        ChoiceList.SelectedItem = existing;
    }
}
