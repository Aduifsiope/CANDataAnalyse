using System.Windows;

namespace CanDataAnalyse.App.Exporting;

public partial class PngExportWindow : Window
{
    private readonly int _currentWidth;
    private readonly int _currentHeight;

    public PngExportWindow(Size currentPlotSize)
    {
        InitializeComponent();

        _currentWidth = Math.Max(
            0,
            (int)Math.Round(currentPlotSize.Width));
        _currentHeight = Math.Max(
            0,
            (int)Math.Round(currentPlotSize.Height));
        CurrentSizeOption.Content =
            $"当前尺寸（{_currentWidth} × {_currentHeight}）";

        var currentSizeIsValid =
            _currentWidth > 0 && _currentHeight > 0;
        CurrentSizeOption.IsEnabled = currentSizeIsValid;
        CurrentSizeOption.IsChecked = currentSizeIsValid;
        FullHdOption.IsChecked = !currentSizeIsValid;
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
