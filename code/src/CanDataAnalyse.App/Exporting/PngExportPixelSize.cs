using System.Windows;
using System.Windows.Media;

namespace CanDataAnalyse.App.Exporting;

public static class PngExportPixelSize
{
    public static Size Calculate(Size displaySize, DpiScale dpiScale)
    {
        var width = Math.Max(
            0,
            (int)Math.Round(displaySize.Width * dpiScale.DpiScaleX));
        var height = Math.Max(
            0,
            (int)Math.Round(displaySize.Height * dpiScale.DpiScaleY));
        return new Size(width, height);
    }
}
