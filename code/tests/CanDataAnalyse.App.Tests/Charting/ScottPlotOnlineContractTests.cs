using ScottPlot;
using SkiaSharp;
using System.Diagnostics;

namespace CanDataAnalyse.App.Tests.Charting;

public sealed class ScottPlotOnlineContractTests
{
    [Test]
    public void InstalledDataLoggerSupportsIrregularAndEqualXBatchAppendWithBoundedEviction()
    {
        var plot = new Plot();
        var line = plot.Add.DataLogger();
        line.ManageAxisLimits = false;
        line.ConnectStyle = ConnectStyle.StepHorizontal;
        line.Add(new[] { 0.1, 0.2, 0.2, 2.4 }, new[] { 1d, 2d, 3d, 4d });
        var marker = plot.Add.DataLogger();
        marker.ManageAxisLimits = false;
        marker.LineWidth = 0;
        marker.MarkerSize = 4;
        marker.Add(new[] { 0.1, 0.2, 0.2, 2.4 }, new[] { 1d, 2d, 3d, 4d });
        plot.Axes.SetLimits(0, 3, 0, 5);

        plot.RenderInMemory(640, 480);
        line.Data.Coordinates.RemoveRange(0, 2);
        marker.Data.Coordinates.RemoveRange(0, 2);
        plot.RenderInMemory(640, 480);

        Assert.Multiple(() =>
        {
            Assert.That(line.Data.Coordinates.Select(point => point.X), Is.EqualTo(new[] { 0.2, 2.4 }));
            Assert.That(marker.Data.Coordinates.Select(point => point.Y), Is.EqualTo(new[] { 3d, 4d }));
        });
    }

    [Test]
    public void IncrementallyAddedLineChangesRenderedPixels()
    {
        var plot = new Plot();
        var line = plot.Add.DataLogger();
        line.ManageAxisLimits = false;
        line.LineWidth = 3;
        plot.Axes.SetLimits(0, 2, 0, 3);
        var emptyPixels = RenderPixels(plot);

        line.Add(new[] { 0.25, 1.75 }, new[] { 1d, 2d });
        var plottedPixels = RenderPixels(plot);

        Assert.That(plottedPixels.SequenceEqual(emptyPixels), Is.False);
    }

    [TestCase(200_000)]
    [TestCase(1_000_000)]
    [Explicit("Compares official growing-data plot types with the same irregular samples.")]
    [Category("M23Performance")]
    public void CompareDataLoggerAndSignalXYRenderCost(int sampleCount)
    {
        var xs = Enumerable.Range(0, sampleCount)
            .Select(index => index / 1000d).ToList();
        var ys = Enumerable.Range(0, sampleCount)
            .Select(index => (double)(index % 100)).ToList();
        var loggerPlot = new Plot();
        var logger = loggerPlot.Add.DataLogger();
        logger.ConnectStyle = ConnectStyle.StepHorizontal;
        logger.MarkerSize = 0;
        logger.ManageAxisLimits = false;
        logger.Add(xs.ToArray(), ys.ToArray());
        loggerPlot.Axes.SetLimits(0, 200, 0, 100);
        var signalPlot = new Plot();
        var signal = signalPlot.Add.SignalXY(xs, ys);
        signal.ConnectStyle = ConnectStyle.StepHorizontal;
        signal.MarkerSize = 0;
        signalPlot.Axes.SetLimits(0, 200, 0, 100);
        loggerPlot.RenderInMemory(1280, 720);
        signalPlot.RenderInMemory(1280, 720);

        var loggerTimer = Stopwatch.StartNew();
        loggerPlot.RenderInMemory(1280, 720);
        loggerTimer.Stop();
        var signalTimer = Stopwatch.StartNew();
        signalPlot.RenderInMemory(1280, 720);
        signalTimer.Stop();
        TestContext.WriteLine($"{sampleCount} visible history: DataLogger {loggerTimer.ElapsedMilliseconds} ms; " +
                              $"SignalXY {signalTimer.ElapsedMilliseconds} ms");

        xs.Add(sampleCount / 1000d);
        ys.Add(42);
        Assert.That(signal.Data.Count, Is.EqualTo(sampleCount + 1));
    }

    private static byte[] RenderPixels(Plot plot)
    {
        using var bitmap = new SKBitmap(640, 480);
        using var canvas = new SKCanvas(bitmap);
        plot.Render(canvas, 640, 480);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
