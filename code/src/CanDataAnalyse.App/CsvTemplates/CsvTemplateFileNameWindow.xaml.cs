using System.Windows;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.CsvTemplates;

public partial class CsvTemplateFileNameWindow : Window
{
    public CsvTemplateFileNameWindow(string suggestedFileName)
    {
        InitializeComponent();
        FileNameTextBox.Text = suggestedFileName;
        Loaded += (_, _) =>
        {
            FileNameTextBox.Focus();
            FileNameTextBox.SelectAll();
        };
    }

    public string FileName => FileNameTextBox.Text.Trim();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(FileName))
        {
            MessageBox.Show(
                this,
                T("CsvFileName.Required", "请输入模板文件名。"),
                T("CsvFileName.EmptyTitle", "文件名为空"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        DialogResult = true;
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);
}
