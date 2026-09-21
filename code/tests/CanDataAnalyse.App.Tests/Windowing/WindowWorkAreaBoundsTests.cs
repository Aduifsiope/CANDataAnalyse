using System.Windows;
using System.Windows.Media;
using CanDataAnalyse.App.Windowing;

namespace CanDataAnalyse.App.Tests.Windowing;

public sealed class WindowWorkAreaBoundsTests
{
    [Test]
    public void ClampFitsLargeStartupWindowInsideLowResolutionWorkArea()
    {
        var result = WindowWorkAreaBounds.Clamp(
            new Rect(-80, -60, 1440, 880),
            new Rect(0, 0, 1280, 720));

        Assert.That(result, Is.EqualTo(new Rect(0, 0, 1280, 720)));
    }

    [Test]
    public void ClampKeepsRestoredWindowInsideTheCurrentWorkArea()
    {
        var result = WindowWorkAreaBounds.Clamp(
            new Rect(3600, -30, 1000, 700),
            new Rect(1920, 0, 1920, 1080));

        Assert.Multiple(() =>
        {
            Assert.That(result.Left, Is.EqualTo(2840));
            Assert.That(result.Top, Is.Zero);
            Assert.That(result.Width, Is.EqualTo(1000));
            Assert.That(result.Height, Is.EqualTo(700));
        });
    }

    [Test]
    public void ClampHandlesFractionalDpiWorkAreaWhenWindowFillsHeight()
    {
        var workArea = WindowMonitorWorkArea.ToDeviceIndependentRect(
            new Rect(0, 437, 1920, 1080),
            new Matrix(2d / 3d, 0, 0, 2d / 3d, 0, 0));

        var result = WindowWorkAreaBounds.Clamp(
            workArea,
            workArea);

        Assert.That(result, Is.EqualTo(workArea));
    }

    [Test]
    public void ClampHandlesFractionalDpiWorkAreaWhenWindowFillsWidth()
    {
        const double fractionalLeft = 291.3333333333333d;
        var workArea = new Rect(fractionalLeft, 0, 1280, 720);

        var result = WindowWorkAreaBounds.Clamp(
            new Rect(fractionalLeft, 0, 1280, 720),
            workArea);

        Assert.That(result, Is.EqualTo(workArea));
    }

    [Test]
    public void ClampDoesNotThrowWhenFloatingPointTravelRoundsBelowOrigin()
    {
        const double origin = 291.3333333333333d;
        const double roundedTravel = -5.684341886080802E-14d;

        var result = WindowWorkAreaBounds.Clamp(
            new Rect(origin, 0, 1280, 720),
            new Rect(origin, 0, 1280 + roundedTravel, 720));

        Assert.That(result.Left, Is.EqualTo(origin));
    }

    [Test]
    public void ConvertsCurrentMonitorPhysicalWorkAreaToWpfCoordinates()
    {
        var result = WindowMonitorWorkArea.ToDeviceIndependentRect(
            new Rect(1920, 0, 2880, 1620),
            new Matrix(2d / 3d, 0, 0, 2d / 3d, 0, 0));

        Assert.That(result, Is.EqualTo(new Rect(1280, 0, 1920, 1080)));
    }

    [Test]
    public void UsesFallbackWhenAWindowHandleIsNotAvailable()
    {
        var fallback = new Rect(0, 0, 1280, 720);

        var result = WindowMonitorWorkArea.GetForWindow(
            IntPtr.Zero,
            Matrix.Identity,
            fallback);

        Assert.That(result, Is.EqualTo(fallback));
    }
}
