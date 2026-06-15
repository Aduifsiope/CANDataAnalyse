using System.Windows;
using System.Windows.Media;
using CanDataAnalyse.App.Exporting;

namespace CanDataAnalyse.App.Tests.Exporting;

public sealed class PngExportPixelSizeTests
{
    [Test]
    public void CalculateConvertsDeviceIndependentUnitsToPixels()
    {
        var result = PngExportPixelSize.Calculate(
            new Size(1280, 720),
            new DpiScale(1.5, 1.25));

        Assert.That(result, Is.EqualTo(new Size(1920, 900)));
    }

    [Test]
    public void CalculateKeepsZeroDimensionsInvalid()
    {
        var result = PngExportPixelSize.Calculate(
            new Size(0, 720),
            new DpiScale(1.5, 1.5));

        Assert.That(result, Is.EqualTo(new Size(0, 1080)));
    }
}
