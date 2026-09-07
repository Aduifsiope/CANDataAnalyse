using System.Windows;

namespace CanDataAnalyse.App.Exporting;

public partial class ExcelExportWindow : Window
{
    public ExcelExportWindow()
    {
        InitializeComponent();
    }

    public ExcelExportOptions? SelectedOptions { get; private set; }

    private ExcelExportOptions CreateSelectedOptions() =>
        PerSecondSummaryOption.IsChecked == true
            ? ExcelExportOptions.PerSecondSummary
            : ExcelExportOptions.Default;

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        SelectedOptions = CreateSelectedOptions();
        DialogResult = true;
    }
}
