using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.CsvTemplates;

public partial class CsvTemplateSelectionWindow : Window
{
    private readonly CsvTemplateLibrary _library;
    private readonly LocalizationSubscription _localizationSubscription;

    public CsvTemplateSelectionWindow(CsvTemplateLibrary? library = null)
    {
        InitializeComponent();
        _library = library ?? new CsvTemplateLibrary();
        _localizationSubscription = new LocalizationSubscription(RefreshTemplates);
        Closed += (_, _) => _localizationSubscription.Dispose();
        DirectoryText.Text = _library.DirectoryPath;
        Loaded += (_, _) => RefreshTemplates();
    }

    public CsvTemplate? SelectedTemplate { get; private set; }

    public string? SelectedTemplatePath { get; private set; }

    private void Refresh_Click(object sender, RoutedEventArgs e) =>
        RefreshTemplates();

    private void TemplateList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        ConfirmButton.IsEnabled =
            TemplateList.SelectedItem is CsvTemplateLibraryEntry { IsValid: true };
    }

    private void TemplateList_MouseDoubleClick(
        object sender,
        MouseButtonEventArgs e)
    {
        if (ConfirmButton.IsEnabled)
        {
            ConfirmSelection();
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) =>
        ConfirmSelection();

    private void RefreshTemplates()
    {
        try
        {
            var selectedPath =
                (TemplateList.SelectedItem as CsvTemplateLibraryEntry)?.FilePath;
            var entries = _library.Discover();
            TemplateList.ItemsSource = entries;
            if (selectedPath is not null)
            {
                TemplateList.SelectedItem = entries.FirstOrDefault(entry =>
                    string.Equals(
                        entry.FilePath,
                        selectedPath,
                        StringComparison.OrdinalIgnoreCase));
            }
            SummaryText.Text = entries.Count == 0
                ? T(
                    "CsvSelection.Empty",
                    "模板目录为空，请先在 CSV 模板编辑器中保存模板。")
                : F("CsvSelection.CountFormat", "共 {0} 个模板", entries.Count);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidDataException or NotSupportedException)
        {
            TemplateList.ItemsSource = null;
            SummaryText.Text = exception.Message;
            MessageBox.Show(
                this,
                exception.Message,
                T("CsvSelection.DirectoryUnavailable", "模板目录不可用"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ConfirmSelection()
    {
        if (TemplateList.SelectedItem is not CsvTemplateLibraryEntry
            {
                IsValid: true,
                Template: not null
            } entry)
        {
            return;
        }

        SelectedTemplate = entry.Template;
        SelectedTemplatePath = entry.FilePath;
        DialogResult = true;
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);

    private static string F(string key, string fallback, params object?[] arguments) =>
        LocalizationRuntime.FormatOrFallback(key, fallback, arguments);
}
