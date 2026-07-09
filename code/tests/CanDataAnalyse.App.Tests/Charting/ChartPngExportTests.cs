using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.WPF;

namespace CanDataAnalyse.App.Tests.Charting;

[Apartment(ApartmentState.STA)]
public sealed class ChartPngExportTests
{
    [TestCase(ChartDisplayMode.Overlay)]
    [TestCase(ChartDisplayMode.StackedSignals)]
    public void AdapterExportsRequestedPngDimensions(ChartDisplayMode mode)
    {
        var (adapter, controller) = CreateAdapter(mode);
        var path = TemporaryPngPath();

        try
        {
            adapter.SavePng(path, 640, 360);

            var frame = ReadPng(path);
            Assert.Multiple(() =>
            {
                Assert.That(frame.PixelWidth, Is.EqualTo(640));
                Assert.That(frame.PixelHeight, Is.EqualTo(360));
                Assert.That(new FileInfo(path).Length, Is.GreaterThan(0));
                Assert.That(
                    adapter.GetCurrentViewport(640),
                    Is.EqualTo(new ChartWorkspaceViewport(0, 10, 640)));
                Assert.That(controller.LegendItems.Count, Is.EqualTo(2));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void ExportOmitsCursorAndRestoresItsVisibility()
    {
        var (adapter, controller) = CreateAdapter(ChartDisplayMode.Overlay);
        var withVisibleCursorPath = TemporaryPngPath();
        var hiddenCursorPath = TemporaryPngPath();
        var activePlot = adapter.Plots.Single();
        adapter.ShowCursor(
            5,
            controller.GetCursorSamples(5),
            activePlot,
            5);

        try
        {
            adapter.SavePng(withVisibleCursorPath, 640, 360);

            Assert.That(
                activePlot.GetPlottables<Crosshair>().Single().IsVisible,
                Is.True);

            adapter.HideCursor();
            adapter.SavePng(hiddenCursorPath, 640, 360);

            Assert.That(
                File.ReadAllBytes(withVisibleCursorPath),
                Is.EqualTo(File.ReadAllBytes(hiddenCursorPath)));
        }
        finally
        {
            File.Delete(withVisibleCursorPath);
            File.Delete(hiddenCursorPath);
        }
    }

    [Test]
    public void ExportOmitsHiddenSeriesPixels()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "First", "Blue", "#2563EB"),
            Source(0x101, "Second", "Red", "#DC2626")
        });
        var viewport = new ChartWorkspaceViewport(0, 10, 640);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        var allVisiblePath = TemporaryPngPath();
        var redHiddenPath = TemporaryPngPath();

        try
        {
            adapter.Render(controller.BuildSnapshot(viewport), viewport);
            adapter.SavePng(allVisiblePath, 640, 360);

            controller.ToggleVisibility(
                controller.LegendItems.Single(item => item.SignalName == "Red").Key);
            adapter.Render(controller.BuildSnapshot(viewport), viewport);
            adapter.SavePng(redHiddenPath, 640, 360);

            Assert.Multiple(() =>
            {
                Assert.That(ContainsRedPixels(ReadPng(allVisiblePath)), Is.True);
                Assert.That(ContainsRedPixels(ReadPng(redHiddenPath)), Is.False);
            });
        }
        finally
        {
            File.Delete(allVisiblePath);
            File.Delete(redHiddenPath);
        }
    }

    [Test]
    public void AdapterRejectsInvalidExportArgumentsBeforeCreatingFile()
    {
        var (adapter, _) = CreateAdapter(ChartDisplayMode.Overlay);
        var path = TemporaryPngPath();

        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentException>(
                () => adapter.SavePng(string.Empty, 640, 360));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => adapter.SavePng(path, 0, 360));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => adapter.SavePng(path, 640, 0));
            Assert.That(File.Exists(path), Is.False);
        });
    }

    [Test]
    public void ControlReportsVisibleSeriesAndRaisesAvailabilityChanges()
    {
        var control = new ChartWorkspaceControl();
        var changes = 0;
        control.ExportAvailabilityChanged += (_, _) => changes++;

        control.SetSources(new[] { Source(0x100, "First", "A", "#2563EB") });
        var controller = GetController(control);
        controller.ToggleVisibility(controller.LegendItems.Single().Key);
        control.SetSources(new[] { Source(0x100, "First", "A", "#2563EB") });

        Assert.Multiple(() =>
        {
            Assert.That(control.HasVisibleSeries, Is.False);
            Assert.That(changes, Is.EqualTo(2));
        });
    }

    [Test]
    public void ControlRejectsExportWithoutVisibleSeries()
    {
        var control = new ChartWorkspaceControl();

        Assert.Throws<InvalidOperationException>(
            () => control.ExportPng(
                TemporaryPngPath(),
                new PngExportOptions(640, 360)));
    }

    [Test]
    public void InvalidVisibleSourceIsNotExportable()
    {
        var signal = new SelectedSignal(
            0x100,
            CanFrameFormat.Standard,
            "Message",
            "Invalid",
            "unit",
            "#2563EB",
            true);
        var control = new ChartWorkspaceControl();
        control.SetSources(new[]
        {
            new ChartSeriesSource(
                new SignalTimeSeries(
                    signal,
                    new[] { double.NaN },
                    new[] { 1d }))
        });

        Assert.That(control.HasVisibleSeries, Is.False);
    }

    [Test]
    public void PngExportLegendMarksTickAlignedCurves()
    {
        var control = new ChartWorkspaceControl();
        var source = Source(0x100, "First", "Voltage", "#2563EB");
        control.SetSources(new[] { source });
        var controller = GetController(control);
        controller.SetYAxisTickReference(source.Key);
        controller.SetYAxisTickAlignment(source.Key, 12.5d, 0.5d, true);

        var label = (string)typeof(ChartWorkspaceControl)
            .GetMethod(
                "FormatExportLegendLabel",
                BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { controller.LegendItems.Single() })!;

        Assert.That(label, Does.Contain("12.5"));
    }

    private static (ScottPlotChartAdapter Adapter, ChartWorkspaceController Controller)
        CreateAdapter(ChartDisplayMode mode)
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "First", "A", "#2563EB"),
            Source(0x101, "Second", "B", "#DC2626")
        });
        controller.SetMode(mode);
        var viewport = new ChartWorkspaceViewport(0, 10, 640);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        return (adapter, controller);
    }

    private static ChartWorkspaceController GetController(
        ChartWorkspaceControl control) =>
        (ChartWorkspaceController)typeof(ChartWorkspaceControl)
            .GetField(
                "_controller",
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!
            .GetValue(control)!;

    private static ChartSeriesSource Source(
        uint messageId,
        string messageName,
        string signalName,
        string color)
    {
        var selected = new SelectedSignal(
            messageId,
            CanFrameFormat.Standard,
            messageName,
            signalName,
            "unit",
            color,
            true);
        return new ChartSeriesSource(
            new SignalTimeSeries(
                selected,
                new[] { 0d, 5d, 10d },
                new[] { 1d, 2d, 3d }));
    }

    private static BitmapFrame ReadPng(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = new PngBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        return decoder.Frames[0];
    }

    private static bool ContainsRedPixels(BitmapFrame frame)
    {
        var converted = new FormatConvertedBitmap(
            frame,
            System.Windows.Media.PixelFormats.Bgra32,
            null,
            0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);

        for (var index = 0; index < pixels.Length; index += 4)
        {
            var blue = pixels[index];
            var green = pixels[index + 1];
            var red = pixels[index + 2];
            if (red > 170 && green < 120 && blue < 120)
            {
                return true;
            }
        }

        return false;
    }

    private static string TemporaryPngPath() =>
        Path.Combine(
            Path.GetTempPath(),
            $"CanDataAnalyse-{Guid.NewGuid():N}.png");
}
