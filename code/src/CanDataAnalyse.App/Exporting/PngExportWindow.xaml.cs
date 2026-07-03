using System.Windows;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Exporting;

public partial class PngExportWindow : Window
{
    private readonly int _currentWidth;
    private readonly int _currentHeight;
    private readonly LocalizationSubscription _localizationSubscription;

    public PngExportWindow(Size currentPlotSize)
    {
        InitializeComponent();

        _currentWidth = Math.Max(
            0,
            (int)Math.Round(currentPlotSize.Width));
        _currentHeight = Math.Max(
            0,
            (int)Math.Round(currentPlotSize.Height));
        _localizationSubscription = new LocalizationSubscription(RefreshLocalizedText);
        Closed += (_, _) => _localizationSubscription.Dispose();
        RefreshLocalizedText();

        var currentSizeIsValid =
            _currentWidth > 0 && _currentHeight > 0;
        CurrentSizeOption.IsEnabled = currentSizeIsValid;
        CurrentSizeOption.IsChecked = currentSizeIsValid;
        FullHdOption.IsChecked = !currentSizeIsValid;
    }

    private void RefreshLocalizedText()
    {
        CurrentSizeOption.Content = LocalizationRuntime.FormatOrFallback(
            "PngExport.CurrentSizeFormat",
            "当前尺寸（{0} × {1}）",
            [_currentWidth, _currentHeight]);
        FullHdOption.Content = LocalizationRuntime.GetStringOrFallback(
            "PngExport.FullHd",
            "高清（1920 × 1080）");
    }

    public PngExportOptions? SelectedOptions { get; private set; }

    private PngExportOptions CreateSelectedOptions() =>
        CurrentSizeOption.IsChecked == true
            ? new PngExportOptions(_currentWidth, _currentHeight)
            : PngExportOptions.FullHd;

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        SelectedOptions = CreateSelectedOptions();
        DialogResult = true;
    }
}
