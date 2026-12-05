using CanDataAnalyse.App.Workspace;
using System.Threading;
using System.Reflection;
using System.Diagnostics;
using System.Windows;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;
using CanDataAnalyse.Devices.Session;
using ScottPlot.Plottables;
using ScottPlot.WPF;

namespace CanDataAnalyse.App.Tests.Charting;

[Apartment(ApartmentState.STA)]
public sealed class OnlineChartAdapterTests
{
    [Test]
    public void OnlineReadoutTracksRetainedSamplesAcrossAppendAndTrim()
    {
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard, "Status", "A", "V", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 2d }, new[] { 30d }));
        var samples = Enumerable.Range(0, 3).Select(i => new OnlineSignalSample(signal, i + 1, i, (i + 1) * 10, (i + 1) * 10)).ToArray();
        var control = new ChartWorkspaceControl();
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        control.StartOnlineSources([source], samples, () => (new[] { source }, samples));
        var controller = (ChartWorkspaceController)typeof(ChartWorkspaceControl)
            .GetField("_controller", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;
        var first = controller.GetCursorSamples(0).Single();
        var legend = (ChartSignalValueItem)((System.Windows.Controls.ListBox)control.FindName("SignalItemsControl")).Items[0];
        Assert.That(legend.StatisticsText, Is.EqualTo(controller.LegendItems.Single().StatisticsText));
        Assert.That(legend.StatisticsText, Does.Contain("30").And.Contain("20").And.Contain("10"));
        Assert.That(first.Value, Is.EqualTo(10));
        Assert.That(first.Source.Series.Values, Is.EqualTo(new[] { 10d, 20d, 30d }));
        typeof(ChartWorkspaceControl).GetField("_measurementCursorEnabled", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(control, true);
        typeof(ChartWorkspaceControl).GetField("_cursorASeconds", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(control, 0d);
        typeof(ChartWorkspaceControl).GetField("_cursorBSeconds", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(control, 2d);
        Invoke(control, "RefreshMeasurementCursorValues", false);
        Assert.That(legend.CursorAValueText, Is.EqualTo("10"));
        Assert.That(legend.DeltaYText, Is.EqualTo("20"));
        control.AppendOnlineSamples([new OnlineSignalSample(signal, 4, 3, 40, 40)], 3, false);
        Assert.That(controller.GetCursorSamples(0).Single().Value, Is.EqualTo(30));
        Assert.That(controller.GetLatestSamples().Single().Value, Is.EqualTo(40));
        Assert.That(legend.StatisticsText, Does.Contain("35"));
        Assert.That(controller.GetLatestSamples().Single().Source.Series.Values, Is.EqualTo(new[] { 30d, 40d }));
        Assert.That(legend.CursorAValueText, Is.EqualTo("--"));
        Assert.That(legend.DeltaYText, Is.EqualTo("--"));
    }

    [Test]
    public void HidingFirstOverlaySeriesKeepsAnotherPhysicalAxisVisible()
    {
        var a = new SelectedSignal(0x123, CanFrameFormat.Standard, "Status", "A", "V", "#2563EB", true);
        var b = a with { SignalName = "B" };
        var sources = new[] { a, b }.Select(s => new ChartSeriesSource(new SignalTimeSeries(s, new[] { 0d }, new[] { 1d }))).ToArray();
        var controller = new ChartWorkspaceController(); controller.SetSources(sources);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        adapter.SetSeriesVisibility(sources[0].Key, false);
        var visibleLine = adapter.Plots.Single().GetPlottables<DataLogger>().Single(line => line.IsVisible);
        Assert.That(visibleLine.Axes.YAxis.IsVisible, Is.True);
    }

    [Test]
    public void HistoricalOnlineSubplotRemainsWhenAnotherSeriesIsHidden()
    {
        var a = new SelectedSignal(0x123, CanFrameFormat.Standard, "Status", "A", "V", "#2563EB", true);
        var b = a with { SignalName = "B" };
        var sources = new[] { a, b }.Select(s => new ChartSeriesSource(new SignalTimeSeries(s, new[] { 100d }, new[] { 2d }))).ToArray();
        var controller = new ChartWorkspaceController(); controller.SetSources(sources); controller.SetMode(ChartDisplayMode.StackedSignals);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot()); adapter.SetOnlineRelativeTime(true);
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        adapter.ResetOnlineSamples(new[] { new OnlineSignalSample(a, 1, 0, 1, 1), new OnlineSignalSample(b, 2, 0, 1, 1), new OnlineSignalSample(b, 3, 100, 2, 2) });
        var retainedPlot = adapter.Plots[1];
        adapter.SetSeriesVisibility(sources[0].Key, false);
        Assert.That(adapter.Plots, Is.EqualTo(new[] { retainedPlot }));
        Assert.That(retainedPlot.GetPlottables<DataLogger>().Any(line => line.IsVisible && line.LineWidth > 0), Is.True);
    }

    [Test]
    public void StackedStaticPlotUsesViewportFitRange()
    {
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard, "Status", "A", "V", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d, 1d, 2d, 3d }, new[] { 2000d, 10d, 20d, 2000d }));
        var controller = new ChartWorkspaceController(); controller.SetSources([source]); controller.SetMode(ChartDisplayMode.StackedSignals);
        var viewport = new ChartWorkspaceViewport(1, 2, 800); controller.FitYAxisToViewport(viewport);
        var adapter = new ScottPlotChartAdapter(new WpfPlot()); adapter.Render(controller.BuildSnapshot(viewport), viewport);
        Assert.That(adapter.Plots.Single().Axes.GetLimits().Top, Is.LessThan(30));
        Assert.That(adapter.Plots.Single().Axes.GetLimits().Bottom, Is.GreaterThan(0));
    }

    [Test]
    public void HiddenOnlineLegendDoesNotReceiveNewValues()
    {
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard, "Status", "A", "V", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d }));
        var samples = new[] { new OnlineSignalSample(signal, 1, 0, 1, 1) };
        var control = new ChartWorkspaceControl();
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        control.StartOnlineSources([source], samples, () => (new[] { source }, samples));
        var item = (ChartSignalValueItem)((System.Windows.Controls.ListBox)control.FindName("SignalItemsControl")).Items[0];
        Invoke(control, "ToggleSignalVisibility", item);
        var hiddenValue = item.ValueText;
        control.AppendOnlineSamples([new OnlineSignalSample(signal, 2, 1, 123, 123)], null, false);
        Assert.That(item.ValueText, Is.EqualTo(hiddenValue));
    }

    [Test]
    public void DenseOnlineStairsUseFastStrokeRenderingWithoutDiscardingSamples()
    {
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard, "Status", "Value", "V", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d }));
        var controller = new ChartWorkspaceController(); controller.SetSources([source]);
        var viewport = new ChartWorkspaceViewport(0, 60, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true); adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        var samples = Enumerable.Range(1, 10_000).Select(i => new OnlineSignalSample(signal, i, i / 1000d, i % 256, i % 256)).ToArray();
        adapter.ResetOnlineSamples(samples);
        var line = adapter.Plots.Single().GetPlottables<DataLogger>().Single(logger => logger.LineWidth > 0);
        Assert.That(line.LineStyle.AntiAlias, Is.False, "Dense live stair paths must avoid Skia's expensive antialiased stroke tessellation.");
        Assert.That(line.Data.Coordinates.Select(point => point.X), Is.EqualTo(samples.Select(sample => sample.TimeSeconds)));
        Assert.That(line.Data.Coordinates.Select(point => point.Y), Is.EqualTo(samples.Select(sample => sample.Value)));
        var render = Stopwatch.StartNew(); adapter.Plots.Single().RenderInMemory(980, 650);
        TestContext.WriteLine($"10,000 dense stair points rendered in {render.Elapsed.TotalMilliseconds:F1} ms");
        Assert.That(render.ElapsedMilliseconds, Is.LessThan(1000));
    }

    [Test]
    public void StaticEvidenceRelativeAxisAndCursorsKeepSubMillisecondResolutionAcrossReload()
    {
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard, "Status", "Value", "V", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { .00000001, .00000002 }, new[] { 7d, 8d }));
        var control = new ChartWorkspaceControl(); control.SetSources([source], relativeTime: true);
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        control.SetMeasurementInterval(.00000001, .00000002);
        Invoke(control, "ChartWorkspaceControl_Unloaded", control, new RoutedEventArgs());
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        var plot = GetAdapter(control).Plots.Single();
        var ticks = (ScottPlot.TickGenerators.NumericAutomatic)plot.Axes.Bottom.TickGenerator;
        Assert.That(ticks.LabelFormatter(.00000001), Is.EqualTo("0.00000001"));
        Assert.That(ticks.LabelFormatter(.00000002), Is.EqualTo("0.00000002"));
        var status = (System.Windows.Controls.TextBlock)control.FindName("MeasurementCursorStatusText");
        Assert.That(status.Text, Does.Contain("0.00000001 s"));
        Assert.That(status.Text, Does.Contain("ΔT: 0.00000001 s"));
        Assert.That(status.Text, Does.Not.Contain("1970"));
        var anchor = new OnlineChartTimeAnchor(new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.FromHours(8)), 0);
        control.SetOnlineTimeAnchor(anchor);
        var samples = new[] { new OnlineSignalSample(signal, 1, .00000001, 7, 7) };
        control.StartOnlineSources([source], samples, () => (new[] { source }, samples));
        var sample = new ChartDisplayDataBuilder().FindNearestSample(source, .00000001)!;
        Invoke(control, "UpdateCursorValues", (object)new[] { sample });
        var items = (System.Windows.Controls.ListBox)control.FindName("SignalItemsControl");
        Assert.That(((ChartSignalValueItem)items.Items[0]).TimeText, Is.EqualTo(anchor.FormatTimestamp(.00000001)));
    }

    [TestCase(ChartDisplayMode.Overlay)]
    [TestCase(ChartDisplayMode.StackedSignals)]
    public void CalendarAxisHoverAndMeasurementUseOneAnchorAcrossReloadAndFollowing(ChartDisplayMode mode)
    {
        var anchor = new OnlineChartTimeAnchor(
            new DateTimeOffset(2026, 10, 8, 23, 59, 59, TimeSpan.FromHours(8)), 500);
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard,
            "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 500d }, new[] { 7d }));
        var samples = new[] { new OnlineSignalSample(signal, 1, 500, 7, 7) };
        var control = new ChartWorkspaceControl();
        control.SetOnlineTimeAnchor(anchor);
        control.StartOnlineSources(new[] { source }, samples, () => (new[] { source }, samples));
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        control.SetMode(mode);
        var adapter = GetAdapter(control);
        var plot = adapter.Plots.Single();
        var line = plot.GetPlottables<DataLogger>().Single(logger => logger.LineWidth > 0);
        Invoke(control, "TrackUserPointerDown", new Point(100, 100));
        line.Axes.YAxis.Range.Set(-10, 10);
        Invoke(control, "TryNotifyUserViewportDrag", new Point(100, 140));
        control.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        control.AppendOnlineSamples(new[] { new OnlineSignalSample(signal, 2, 502.125, 8, 8) }, null, true);
        control.ResumeOnlineFollowLatest();
        Invoke(control, "ChartWorkspaceControl_Unloaded", control, new RoutedEventArgs());
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        plot.RenderInMemory(800, 400);
        var ticks = (ScottPlot.TickGenerators.NumericAutomatic)plot.Axes.Bottom.TickGenerator;
        var sample = new ChartCursorSample(source, 502.125, 8, "1970", "8", "Ready");
        Invoke(control, "UpdateCursorValues", (object)new[] { sample });
        var items = (System.Windows.Controls.ListBox)typeof(ChartWorkspaceControl)
            .GetField("SignalItemsControl", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;
        var item = (ChartSignalValueItem)items.Items.Cast<object>().Single();
        Invoke(control, "UpdateMeasurementCursor", 500d);
        Invoke(control, "UpdateMeasurementCursor", 502.125);
        var status = (System.Windows.Controls.TextBlock)typeof(ChartWorkspaceControl)
            .GetField("MeasurementCursorStatusText", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;
        Assert.Multiple(() =>
        {
            Assert.That(item.TimeText, Is.EqualTo(anchor.FormatTimestamp(502.125)));
            Assert.That(item.EnumText, Is.EqualTo(" = Ready"));
            Assert.That(status.Text, Does.Contain("A: " + anchor.FormatTimestamp(500)));
            Assert.That(status.Text, Does.Contain("B: " + anchor.FormatTimestamp(502.125)));
            Assert.That(status.Text, Does.Not.Contain("1970"));
            Assert.That(ticks.LabelFormatter(502.125), Is.EqualTo(
                ChartTimeFormatter.FormatAxisTick(anchor.ToUnixSeconds(502.125),
                    ChartTimeFormatter.CrossesLocalDate(
                        anchor.ToUnixSeconds(plot.Axes.GetLimits().Left),
                        anchor.ToUnixSeconds(plot.Axes.GetLimits().Right)))));
            Assert.That(plot.Axes.Bottom.TickGenerator.Ticks.Any(tick => tick.Label.Contains("1970")), Is.False);
            Assert.That(line.Axes.YAxis.Range.Min, Is.EqualTo(-10));
            Assert.That(line.Axes.YAxis.Range.Max, Is.EqualTo(10));
            Assert.That(line.Data.Coordinates.Select(point => point.X).Take(1), Is.EqualTo(new[] { 500d }));
        });
    }

    [Test]
    public void CalendarDisplayWaitsForAnchorWithoutShowing1970()
    {
        var control = new ChartWorkspaceControl();
        control.SetOnlineTimeAnchor(null);
        control.StartOnlineSources(Array.Empty<ChartSeriesSource>(), Array.Empty<OnlineSignalSample>(),
            () => (Array.Empty<ChartSeriesSource>(), Array.Empty<OnlineSignalSample>()));
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        var plot = GetAdapter(control).Plots.Single();
        var ticks = (ScottPlot.TickGenerators.NumericAutomatic)plot.Axes.Bottom.TickGenerator;
        Assert.That(ticks.LabelFormatter(0), Is.EqualTo("--"));
    }

    [Test]
    public void FirstValidDeviceTimeSetsDateWindowEvenBeforeSelectedSignalArrives()
    {
        var anchor = new OnlineChartTimeAnchor(DateTimeOffset.Now, 500);
        var control = new ChartWorkspaceControl();
        control.SetOnlineTimeAnchor(anchor);
        control.StartOnlineSources(Array.Empty<ChartSeriesSource>(), Array.Empty<OnlineSignalSample>(),
            () => (Array.Empty<ChartSeriesSource>(), Array.Empty<OnlineSignalSample>()));
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        Assert.That(GetAdapter(control).GetCurrentViewport(800).EndSeconds, Is.EqualTo(500));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void HoverAndMeasurementTimesUseRelativeSecondsOnlyWhenOnline(bool online)
    {
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard,
            "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 12.345 }, new[] { 7d }));
        var control = new ChartWorkspaceControl();
        if (online)
        {
            var samples = new[] { new OnlineSignalSample(signal, 1, 12.345, 7, 7) };
            control.StartOnlineSources(new[] { source }, samples, () => (new[] { source }, samples));
        }
        else
            control.SetSources(new[] { source });

        var sample = new ChartDisplayDataBuilder().FindNearestSample(source, 12.345)!;
        Invoke(control, "UpdateCursorValues", (object)new[] { sample with { EnumText = "Ready" } });
        var items = (System.Windows.Controls.ListBox)typeof(ChartWorkspaceControl)
            .GetField("SignalItemsControl", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;
        var item = (ChartSignalValueItem)items.Items.Cast<object>().Single();
        var expectedTime = online
            ? 12.345.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture) + " s"
            : ChartTimeFormatter.FormatTimestamp(12.345);
        Assert.Multiple(() =>
        {
            Assert.That(item.TimeText, Is.EqualTo(expectedTime));
            Assert.That(item.EnumText, Is.EqualTo(" = Ready"));
        });

        Invoke(control, "UpdateMeasurementCursor", 12.345);
        Invoke(control, "UpdateMeasurementCursor", 14d);
        Invoke(control, "RefreshMeasurementCursorValues", false);
        var status = (System.Windows.Controls.TextBlock)typeof(ChartWorkspaceControl)
            .GetField("MeasurementCursorStatusText", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;
        Assert.That(status.Text, Does.StartWith("A: " + expectedTime + "   B: "));
        if (online)
        {
            Assert.That(status.Text, Does.Not.Contain("1970"));
            control.SetSources(new[] { source });
            Invoke(control, "UpdateCursorValues", (object)new[] { sample });
            Assert.That(((ChartSignalValueItem)items.Items.Cast<object>().Single()).TimeText,
                Is.EqualTo(ChartTimeFormatter.FormatTimestamp(12.345)));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void OnlineStartedBeforeLoadedKeepsSecondsAxisOnFirstLoadAndReload(bool hasSample)
    {
        var control = new ChartWorkspaceControl();
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard,
            "Status", "Value", "A", "#2563EB", true);
        var sources = hasSample
            ? new[] { new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 12d }, new[] { 2d })) }
            : Array.Empty<ChartSeriesSource>();
        var samples = hasSample
            ? new[] { new OnlineSignalSample(signal, 1, 12, 2, 2) }
            : Array.Empty<OnlineSignalSample>();
        control.StartOnlineSources(sources, samples, () => (sources, samples));
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        var adapter = GetAdapter(control);
        Assert.That(adapter.Plots.Single().Axes.Bottom.Label.Text, Is.EqualTo("s"));
        adapter.Plots.Single().Axes.SetLimitsX(10, 20);
        Invoke(control, "ChartWorkspaceControl_Unloaded", control, new RoutedEventArgs());
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());

        var plot = GetAdapter(control).Plots.Single();
        Assert.Multiple(() =>
        {
            Assert.That(GetAdapter(control), Is.SameAs(adapter));
            Assert.That(plot.Axes.Bottom.Label.Text, Is.EqualTo("s"));
            Assert.That(((ScottPlot.TickGenerators.NumericAutomatic)plot.Axes.Bottom.TickGenerator)
                .LabelFormatter(12.5), Is.EqualTo("12.5"));
            Assert.That(plot.Axes.GetLimits().Left, Is.EqualTo(10));
        });
    }

    [TestCase(ChartDisplayMode.Overlay)]
    [TestCase(ChartDisplayMode.StackedSignals)]
    public void YOnlyDragKeepsFollowAndManualRangeAcrossAppendAndSelectionRebuild(ChartDisplayMode mode)
    {
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard,
            "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 100d }, new[] { 2d }));
        var samples = new[] { new OnlineSignalSample(signal, 1, 100, 2, 2) };
        var control = new ChartWorkspaceControl();
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        control.StartOnlineSources(new[] { source }, samples, () => (new[] { source }, samples));
        control.SetMode(mode);
        var adapter = GetAdapter(control);
        var line = adapter.Plots.Single().GetPlottables<DataLogger>().Single(logger => logger.LineWidth > 0);
        var pauses = 0;
        control.UserViewportChanged += (_, _) => pauses++;
        Invoke(control, "TrackUserPointerDown", new Point(100, 100));
        line.Axes.YAxis.Range.Set(-10, 10);
        Invoke(control, "TryNotifyUserViewportDrag", new Point(100, 140));
        control.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

        control.AppendOnlineSamples(new[] { new OnlineSignalSample(signal, 2, 101, 50, 50) }, null, true);
        Assert.Multiple(() =>
        {
            Assert.That(pauses, Is.Zero, "A Y-only gesture must not pause latest following.");
            Assert.That(line.Axes.YAxis.Range.Min, Is.EqualTo(-10));
            Assert.That(line.Axes.YAxis.Range.Max, Is.EqualTo(10));
            Assert.That(adapter.GetCurrentViewport(800).EndSeconds, Is.EqualTo(101));
        });

        control.StartOnlineSources(new[] { source }, samples, () => (new[] { source }, samples), true);
        var rebuilt = adapter.Plots.Single().GetPlottables<DataLogger>().Single(logger => logger.LineWidth > 0);
        Assert.Multiple(() =>
        {
            Assert.That(rebuilt.Axes.YAxis.Range.Min, Is.EqualTo(-10));
            Assert.That(rebuilt.Axes.YAxis.Range.Max, Is.EqualTo(10));
        });
    }

    [Test]
    public void XDragStillPausesOnlineFollowing()
    {
        var control = new ChartWorkspaceControl();
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        control.StartOnlineSources(Array.Empty<ChartSeriesSource>(), Array.Empty<OnlineSignalSample>(),
            () => (Array.Empty<ChartSeriesSource>(), Array.Empty<OnlineSignalSample>()));
        var pauses = 0;
        control.UserViewportChanged += (_, _) => pauses++;
        Invoke(control, "TrackUserPointerDown", new Point(100, 100));
        GetAdapter(control).Plots.Single().Axes.SetLimitsX(10, 20);
        Invoke(control, "TryNotifyUserViewportDrag", new Point(140, 100));
        control.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        Assert.That(pauses, Is.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PendingXGestureIsNotOverwrittenByNextOnlineBatch(bool rebuild)
    {
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard,
            "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 100d }, new[] { 2d }));
        var samples = new[] { new OnlineSignalSample(signal, 1, 100, 2, 2) };
        var control = new ChartWorkspaceControl();
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        control.StartOnlineSources(new[] { source }, samples, () => (new[] { source }, samples));
        Invoke(control, "TrackUserPointerDown", new Point(100, 100));
        GetAdapter(control).Plots.Single().Axes.SetLimitsX(10, 20);
        Invoke(control, "TryNotifyUserViewportDrag", new Point(140, 100));

        if (rebuild)
            control.StartOnlineSources(new[] { source }, samples, () => (new[] { source }, samples), true);
        else
            control.AppendOnlineSamples(new[] { new OnlineSignalSample(signal, 2, 101, 3, 3) }, null, true);

        Assert.That(GetAdapter(control).GetCurrentViewport(800).EndSeconds, Is.EqualTo(20));
        control.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
    }

    [TestCase(ChartDisplayMode.Overlay)]
    [TestCase(ChartDisplayMode.StackedSignals)]
    public void MainWindowResumeMovesOnlyXWithoutRebuildingOrChangingY(ChartDisplayMode mode)
    {
        var window = new MainWindow();
        var control = (ChartWorkspaceControl)typeof(AnalysisWorkspaceControl)
            .GetField("ChartWorkspace", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window.AnalysisWorkspace)!;
        var signal = new SelectedSignal(0x123, CanFrameFormat.Standard,
            "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 100d }, new[] { 2d }));
        var samples = new[] { new OnlineSignalSample(signal, 1, 100, 2, 2) };
        var snapshotReads = 0;
        Invoke(control, "ChartWorkspaceControl_Loaded", control, new RoutedEventArgs());
        control.StartOnlineSources(new[] { source }, samples, () =>
        {
            snapshotReads++;
            return (new[] { source }, samples);
        });
        control.SetMode(mode);
        var readsBeforeResume = snapshotReads;
        var adapter = GetAdapter(control);
        var plot = adapter.Plots.Single();
        var line = plot.GetPlottables<DataLogger>().Single(logger => logger.LineWidth > 0);
        line.Axes.YAxis.Range.Set(-20, 30);
        plot.Axes.SetLimitsX(10, 20);

        typeof(AnalysisWorkspaceControl).GetMethod("ResumeOnlineChart_Click",
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window.AnalysisWorkspace,
            new object[] { window, new RoutedEventArgs() });
        plot.RenderInMemory(800, 400);

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.Single(), Is.SameAs(plot));
            Assert.That(plot.GetPlottables<DataLogger>().Single(logger => logger.LineWidth > 0), Is.SameAs(line));
            Assert.That(snapshotReads, Is.EqualTo(readsBeforeResume));
            Assert.That(line.Axes.YAxis.Range.Min, Is.EqualTo(-20));
            Assert.That(line.Axes.YAxis.Range.Max, Is.EqualTo(30));
            Assert.That(plot.Axes.GetLimits().Right, Is.EqualTo(100));
            Assert.That(plot.Axes.Bottom.TickGenerator.Ticks
                .Any(tick => tick.Label.Contains("1970")), Is.False);
        });
    }

    private static object? Invoke(ChartWorkspaceControl control, string method, params object?[] args) =>
        typeof(ChartWorkspaceControl).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, args);

    private static ScottPlotChartAdapter GetAdapter(ChartWorkspaceControl control) =>
        (ScottPlotChartAdapter)typeof(ChartWorkspaceControl)
            .GetField("_adapter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;

    [Test]
    public void EmptyOnlineChartKeepsRelativeSecondsAxisBeforeFirstSignalSample()
    {
        var controller = new ChartWorkspaceController();
        var viewport = new ChartWorkspaceViewport(0, 60, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true);

        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);

        var plot = adapter.Plots.Single();
        var ticks = (ScottPlot.TickGenerators.NumericAutomatic)plot.Axes.Bottom.TickGenerator;
        Assert.Multiple(() =>
        {
            Assert.That(plot.Axes.Bottom.Label.Text, Is.EqualTo("s"));
            Assert.That(ticks.LabelFormatter(0), Is.EqualTo("0"));
            Assert.That(plot.Axes.GetLimits().Left, Is.EqualTo(0).Within(0.001));
        });
    }

    [Test]
    public void OnlineWorkspaceKeepsSecondsAxisFromEmptyStateThroughFirstSample()
    {
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetMethod("ChartWorkspaceControl_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });
        control.StartOnlineSources(
            Array.Empty<ChartSeriesSource>(), Array.Empty<OnlineSignalSample>(),
            () => (Array.Empty<ChartSeriesSource>(), Array.Empty<OnlineSignalSample>()));
        var adapter = (ScottPlotChartAdapter)typeof(ChartWorkspaceControl)
            .GetField("_adapter", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;
        var emptyPlot = adapter.Plots.Single();
        Assert.That(emptyPlot.Axes.Bottom.Label.Text, Is.EqualTo("s"));

        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var sample = new OnlineSignalSample(signal, 1, 0.2, 7, 7);
        var source = new ChartSeriesSource(new SignalTimeSeries(
            signal, new[] { sample.TimeSeconds }, new[] { sample.Value }));
        control.StartOnlineSources(new[] { source }, new[] { sample },
            () => (new[] { source }, new[] { sample }));

        var plot = adapter.Plots.Single();
        var ticks = (ScottPlot.TickGenerators.NumericAutomatic)plot.Axes.Bottom.TickGenerator;
        Assert.Multiple(() =>
        {
            Assert.That(plot.Axes.Bottom.Label.Text, Is.EqualTo("s"));
            Assert.That(ticks.LabelFormatter(0.2), Is.EqualTo("0.2"));
            Assert.That(plot.GetPlottables<DataLogger>()
                .Single(logger => logger.LineWidth > 0).Data.Coordinates[0].X,
                Is.EqualTo(0.2));
        });
    }


    [Test]
    public void SessionFramesReachPersistentScottPlotCoordinatesWithoutLogReplay()
    {
        var sessionId = Guid.NewGuid();
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var definition = new CanSignalDefinition("Value", 0, 8, SignalByteOrder.Intel,
            false, 1, 0, null, null, "A", Array.Empty<string>(),
            Array.Empty<CanValueDescription>());
        var database = new CanDatabase(new[]
        {
            new CanMessageDefinition(0x123, CanFrameFormat.Standard, "Status", 8,
                "ECU", new[] { definition })
        });
        using var hub = new OnlineCanFrameHub(_ => Assert.Fail("Chart display must not fault recording."));
        var pump = new OnlineChartFramePump(hub);
        try
        {
            pump.Model.SetSource(new OnlineDisplaySource(sessionId, 0, 0));
            pump.Model.SetSelectionAsync(database, new[] { signal }).GetAwaiter().GetResult();
            hub.Publish(Frame(1, channel: 1, value: 99, seconds: 0.1));
            hub.Publish(Frame(2, channel: 0, value: 7, seconds: 0.2));
            OnlineChartUpdate? initial = null;
            Assert.That(SpinWait.SpinUntil(() =>
            {
                initial = pump.Model.Drain(-1, 8);
                return initial.Samples.Count == 1;
            }, TimeSpan.FromSeconds(5)), Is.True);

            var source = new ChartSeriesSource(new SignalTimeSeries(signal,
                new[] { initial!.Samples[0].TimeSeconds },
                new[] { initial.Samples[0].Value }));
            var controller = new ChartWorkspaceController();
            controller.SetSources(new[] { source });
            var viewport = new ChartWorkspaceViewport(0, 1, 800);
            var adapter = new ScottPlotChartAdapter(new WpfPlot());
            adapter.SetOnlineRelativeTime(true);
            adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
            adapter.ResetOnlineSamples(initial.Samples);
            var line = adapter.Plots.Single().GetPlottables<DataLogger>()
                .Single(logger => logger.LineWidth > 0);

            hub.Publish(Frame(3, channel: 0, value: 8, seconds: 0.3));
            OnlineChartUpdate? next = null;
            Assert.That(SpinWait.SpinUntil(() =>
            {
                next = pump.Model.Drain(initial.Revision, 8);
                return next.Samples.Count == 1;
            }, TimeSpan.FromSeconds(5)), Is.True);
            adapter.AppendOnlineSamples(next!.Samples, followLatest: false);

            Assert.Multiple(() =>
            {
                Assert.That(line.Data.Coordinates.Select(point => point.X),
                    Is.EqualTo(new[] { 0.2d, 0.3d }));
                Assert.That(line.Data.Coordinates.Select(point => point.Y),
                    Is.EqualTo(new[] { 7d, 8d }));
                Assert.That(pump.RejectedCount, Is.Zero);
            });
        }
        finally
        {
            pump.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        OnlineCanFrame Frame(long sequence, int channel, byte value, double seconds) => new(
            sessionId, "virtual", "device", channel, CanFrameDirection.Receive,
            DateTimeOffset.UnixEpoch, sequence, (ulong)sequence, "device-time", 0,
            seconds, 0.1, 1, 0, sequence,
            CanFrame.CreateClassicDataFrame(double.NaN, 0x123,
                CanFrameFormat.Standard, new[] { value }));
    }

    [Test]
    public void AppendsWithoutRebuildingAndRemovesOldGapSegments()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d }));
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] { source });
        var viewport = new ChartWorkspaceViewport(0, 4, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true);
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        var plot = adapter.Plots.Single();
        adapter.ResetOnlineSamples(new[] { new OnlineSignalSample(signal, 1, 0, 1, 1) });
        var originalLine = plot.GetPlottables<DataLogger>().Single(logger => logger.LineWidth > 0);

        adapter.AppendOnlineSamples(new[]
        {
            new OnlineSignalSample(signal, 2, 0.5, 2, 2),
            new OnlineSignalSample(signal, 3, 3, 3, 3)
        }, followLatest: false);
        var lines = plot.GetPlottables<DataLogger>()
            .Where(logger => logger.LineWidth > 0).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.Single(), Is.SameAs(plot));
            Assert.That(lines, Has.Length.EqualTo(2));
            Assert.That(lines[0], Is.SameAs(originalLine));
            Assert.That(lines[0].Data.Coordinates.Select(point => point.X),
                Is.EqualTo(new[] { 0d, 0.5, 2.5 }));
            Assert.That(lines[1].Data.Coordinates.Select(point => point.X),
                Is.EqualTo(new[] { 3d }));
            Assert.That(plot.Axes.Bottom.Label.Text, Is.EqualTo("s"));
        });

        adapter.TrimOnlineBefore(3);
        Assert.That(plot.GetPlottables<DataLogger>()
            .Where(logger => logger.LineWidth > 0).SelectMany(logger => logger.Data.Coordinates)
            .Select(point => point.X), Is.EqualTo(new[] { 3d }));
    }

    [Test]
    public void ControlRefreshTimerKeepsIncrementalLoggerInsteadOfRebuildingOfflineSnapshot()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var initial = new OnlineSignalSample(signal, 1, 0, 1, 1);
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetMethod("ChartWorkspaceControl_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });
        control.StartOnlineSources(
            new[] { new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d })) },
            new[] { initial },
            () => throw new AssertionException("A viewport refresh must not reconstruct all online sources."));
        var adapter = (ScottPlotChartAdapter)typeof(ChartWorkspaceControl)
            .GetField("_adapter", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;
        var plot = adapter.Plots.Single();
        var line = plot.GetPlottables<DataLogger>().Single(logger => logger.LineWidth > 0);

        control.AppendOnlineSamples(new[] { new OnlineSignalSample(signal, 2, 0.5, 2, 2) }, 1, true);
        typeof(ChartWorkspaceControl)
            .GetMethod("RefreshTimer_Tick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object?[] { null, EventArgs.Empty });

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.Single(), Is.SameAs(plot));
            Assert.That(plot.GetPlottables<DataLogger>().Single(logger => logger.LineWidth > 0),
                Is.SameAs(line));
            Assert.That(line.Data.Coordinates.Select(point => point.X), Is.EqualTo(new[] { 0d, 0.5 }));
        });
    }

    [Test]
    public void CurrentValueCardNotifiesOncePerSignalForAnOnlineBatch()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var initial = new OnlineSignalSample(signal, 1, 0, 1, 1);
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetMethod("ChartWorkspaceControl_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });
        control.StartOnlineSources(
            new[] { new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d })) },
            new[] { initial },
            () => throw new AssertionException("The online batch must not replay history."));
        var items = (Dictionary<ChartSeriesKey, ChartSignalValueItem>)
            typeof(ChartWorkspaceControl)
                .GetField("_signalItemsByKey", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(control)!;
        var item = items.Values.Single();
        var notifications = 0;
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChartSignalValueItem.ValueText))
                notifications++;
        };
        var batch = Enumerable.Range(2, 1_000)
            .Select(sequence => new OnlineSignalSample(
                signal, sequence, sequence / 1_000d, sequence, sequence))
            .ToArray();

        control.AppendOnlineSamples(batch, 1, followLatest: true);

        Assert.Multiple(() =>
        {
            Assert.That(item.ValueText, Is.EqualTo("1001"));
            Assert.That(notifications, Is.EqualTo(1));
        });
    }

    [Test]
    public void ExactlyTwoSecondsStaysConnectedButLongerGapStartsNewLine()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d }));
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] { source });
        var viewport = new ChartWorkspaceViewport(0, 5, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true);
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        adapter.ResetOnlineSamples(new[] { new OnlineSignalSample(signal, 1, 0, 1, 1) });

        adapter.AppendOnlineSamples(new[]
        {
            new OnlineSignalSample(signal, 2, 2, 2, 2),
            new OnlineSignalSample(signal, 3, 4.001, 3, 3)
        }, followLatest: false);

        var lines = adapter.Plots.Single().GetPlottables<DataLogger>()
            .Where(logger => logger.LineWidth > 0).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(lines, Has.Length.EqualTo(2));
            Assert.That(lines[0].Data.Coordinates.Select(point => point.X),
                Is.EqualTo(new[] { 0d, 2d, 4d }));
            Assert.That(lines[1].Data.Coordinates.Select(point => point.X),
                Is.EqualTo(new[] { 4.001d }));
        });
    }

    [Test]
    public void EvictingPreviousChunkAlsoRemovesItsSyntheticBridgePoint()
    {
        const int chunkSize = 262_144;
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d }));
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] { source });
        var viewport = new ChartWorkspaceViewport(0, 70, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true);
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        adapter.ResetOnlineSamples(new[] { new OnlineSignalSample(signal, 1, 0, 1, 1) });
        var rest = Enumerable.Range(2, chunkSize)
            .Select(index => new OnlineSignalSample(signal, index, index / 1000d, index, index))
            .ToArray();
        adapter.AppendOnlineSamples(rest, followLatest: false, refresh: false);

        adapter.TrimOnlineBefore(chunkSize + 1);

        var lines = adapter.Plots.Single().GetPlottables<DataLogger>()
            .Where(logger => logger.LineWidth > 0).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0].Data.Coordinates.Select(point => point.X),
                Is.EqualTo(new[] { (chunkSize + 1) / 1000d }));
        });
    }

    [Test]
    public void ZoomChangesOnlyMarkerVisibilityAndKeepsRealPointData()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d }));
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] { source });
        var viewport = new ChartWorkspaceViewport(0, 1, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true);
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        adapter.ResetOnlineSamples(new[]
        {
            new OnlineSignalSample(signal, 1, 0, 1, 1),
            new OnlineSignalSample(signal, 2, 1, 2, 2)
        });
        var plot = adapter.Plots.Single();
        var marker = plot.GetPlottables<DataLogger>().Single(logger => logger.LineWidth == 0);
        var coordinates = marker.Data.Coordinates;
        var updateVisibility = typeof(ScottPlotChartAdapter).GetMethod(
            "UpdateOnlineMarkerVisibility", BindingFlags.Instance | BindingFlags.NonPublic)!;

        updateVisibility.Invoke(adapter, new object[] { viewport });
        Assert.That(marker.IsVisible, Is.True);
        updateVisibility.Invoke(adapter,
            new object[] { new ChartWorkspaceViewport(0, 1, 12) });

        Assert.Multiple(() =>
        {
            Assert.That(marker.IsVisible, Is.False);
            Assert.That(marker.Data.Coordinates, Is.SameAs(coordinates));
            Assert.That(coordinates.Select(point => point.X), Is.EqualTo(new[] { 0d, 1d }));
        });
    }

    [Test]
    public void ReturningToOfflineModeReleasesOnlineSegmentReferences()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d }));
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] { source });
        var viewport = new ChartWorkspaceViewport(0, 5, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true);
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        adapter.ResetOnlineSamples(new[] { new OnlineSignalSample(signal, 1, 0, 1, 1) });
        var segments = (System.Collections.IDictionary)typeof(ScottPlotChartAdapter)
            .GetField("_onlineSeries", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(adapter)!;
        Assert.That(segments.Count, Is.EqualTo(1));

        adapter.SetOnlineRelativeTime(false);

        Assert.That(segments.Count, Is.Zero);
    }

    [Test]
    public void FitXAxisUsesRetainedOnlineHistoryInsteadOfRepresentativeSourcePoint()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 100d }, new[] { 2d }));
        var samples = new[]
        {
            new OnlineSignalSample(signal, 1, 0, 1, 1),
            new OnlineSignalSample(signal, 2, 100, 2, 2)
        };
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetMethod("ChartWorkspaceControl_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });
        control.StartOnlineSources(new[] { source }, samples,
            () => (new[] { source }, samples));
        var pauses = 0;
        control.UserViewportChanged += (_, _) => pauses++;
        var adapter = (ScottPlotChartAdapter)typeof(ChartWorkspaceControl)
            .GetField("_adapter", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;
        typeof(ChartWorkspaceControl)
            .GetMethod("FitXAxis_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });

        var viewport = adapter.GetCurrentViewport(800);
        Assert.Multiple(() =>
        {
            Assert.That(viewport.StartSeconds, Is.EqualTo(0).Within(0.001));
            Assert.That(viewport.EndSeconds, Is.EqualTo(100).Within(0.001));
            Assert.That(pauses, Is.EqualTo(1), "Fitting X must pause follow-latest before another batch arrives.");
        });
    }

    [Test]
    public void HistoricalReplayDoesNotExpandManualYAxisRange()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 0d }));
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] { source });
        controller.SetManualYAxisRange(source.Key, -1, 1);
        var viewport = new ChartWorkspaceViewport(0, 1, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true);
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);

        adapter.ResetOnlineSamples(
            new[] { new OnlineSignalSample(signal, 1, 0, 100, 100) },
            key => !controller.HasManualYAxisRange(key));

        var line = adapter.Plots.Single().GetPlottables<DataLogger>()
            .Single(logger => logger.LineWidth > 0);
        Assert.Multiple(() =>
        {
            Assert.That(line.Axes.YAxis.Range.Min, Is.EqualTo(-1));
            Assert.That(line.Axes.YAxis.Range.Max, Is.EqualTo(1));
        });
    }

    [Test]
    public void HidingOnlineSignalHidesEveryHistoricalSegment()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d }));
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] { source });
        var viewport = new ChartWorkspaceViewport(0, 5, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true);
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        adapter.ResetOnlineSamples(new[]
        {
            new OnlineSignalSample(signal, 1, 0, 1, 1),
            new OnlineSignalSample(signal, 2, 3, 2, 2)
        });
        var lines = adapter.Plots.Single().GetPlottables<DataLogger>()
            .Where(logger => logger.LineWidth > 0).ToArray();
        Assert.That(lines, Has.Length.EqualTo(2));

        adapter.SetSeriesVisibility(source.Key, false);
        Assert.That(lines.All(line => !line.IsVisible), Is.True);
        adapter.SetSeriesVisibility(source.Key, true);
        Assert.That(lines.All(line => line.IsVisible), Is.True);
    }

    [Test]
    public void OffscreenOnlineSegmentsAreCulledAndReappearWhenPannedIntoView()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d }));
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] { source });
        var viewport = new ChartWorkspaceViewport(0, 10, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true);
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        adapter.ResetOnlineSamples(new[]
        {
            new OnlineSignalSample(signal, 1, 0, 1, 1),
            new OnlineSignalSample(signal, 2, 100, 2, 2)
        });
        var plot = adapter.Plots.Single();
        var lines = plot.GetPlottables<DataLogger>()
            .Where(logger => logger.LineWidth > 0).ToArray();
        Assert.That(lines.Select(line => line.IsVisible), Is.EqualTo(new[] { true, false }));

        plot.Axes.SetLimitsX(95, 105);
        adapter.RefreshOnlineViewport();

        Assert.That(lines.Select(line => line.IsVisible), Is.EqualTo(new[] { false, true }));
    }

    [Test]
    public void RebuildingSelectionDoesNotStealPausedOnlineViewport()
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 100d }, new[] { 2d }));
        var samples = new[]
        {
            new OnlineSignalSample(signal, 1, 0, 1, 1),
            new OnlineSignalSample(signal, 2, 100, 2, 2)
        };
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetMethod("ChartWorkspaceControl_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });
        control.StartOnlineSources(new[] { source }, samples,
            () => (new[] { source }, samples));
        var adapter = (ScottPlotChartAdapter)typeof(ChartWorkspaceControl)
            .GetField("_adapter", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;
        adapter.Plots.Single().Axes.SetLimitsX(10, 20);

        control.StartOnlineSources(new[] { source }, samples,
            () => (new[] { source }, samples), followLatest: false);

        var viewport = adapter.GetCurrentViewport(800);
        Assert.Multiple(() =>
        {
            Assert.That(viewport.StartSeconds, Is.EqualTo(10).Within(0.001));
            Assert.That(viewport.EndSeconds, Is.EqualTo(20).Within(0.001));
        });
    }

    [TestCase(200_000)]
    [TestCase(1_000_000)]
    [Explicit("Measures the cost of rebuilding large online sample histories on the UI thread.")]
    [Category("M23Performance")]
    public void MeasureLargeOnlineStructureRebuild(int sampleCount)
    {
        var signal = new SelectedSignal(
            0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#2563EB", true);
        var source = new ChartSeriesSource(new SignalTimeSeries(signal, new[] { 0d }, new[] { 1d }));
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] { source });
        var viewport = new ChartWorkspaceViewport(0, 200, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.SetOnlineRelativeTime(true);
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        var samples = Enumerable.Range(1, sampleCount)
            .Select(index => new OnlineSignalSample(signal, index, index / 1000d, index % 100, index % 100))
            .ToArray();
        var timer = Stopwatch.StartNew();

        adapter.ResetOnlineSamples(samples);

        timer.Stop();
        var renderTimer = Stopwatch.StartNew();
        adapter.Plots.Single().RenderInMemory(1280, 720);
        renderTimer.Stop();
        TestContext.WriteLine($"{sampleCount} online points rebuild: {timer.ElapsedMilliseconds} ms; " +
                              $"render: {renderTimer.ElapsedMilliseconds} ms; " +
                              $"working set: {Process.GetCurrentProcess().WorkingSet64 / 1024d / 1024d:0.0} MiB");
        Assert.That(adapter.Plots.Single().GetPlottables<DataLogger>()
            .Where(logger => logger.LineWidth > 0)
            .Sum(logger => logger.Data.Coordinates.Count) - (sampleCount - 1) / 262_144,
            Is.EqualTo(sampleCount));
    }
}
