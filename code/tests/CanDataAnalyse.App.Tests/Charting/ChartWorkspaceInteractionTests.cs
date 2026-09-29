using System.Reflection;
using System.Collections.ObjectModel;
using System.Threading;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.WPF;

namespace CanDataAnalyse.App.Tests.Charting;

[Apartment(ApartmentState.STA)]
public sealed class ChartWorkspaceInteractionTests
{
    [Test]
    public void AdapterUsesAbsoluteSingleDayAxisLabels()
    {
        var local = new DateTime(2026, 8, 14, 12, 0, 0, DateTimeKind.Local);
        var start = CanDataAnalyse.Core.LogParsing.LogTimestampResolver.ToUnixSeconds(
            new DateTimeOffset(local));
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(
                0x100,
                "Message",
                "Value",
                new[] { start, start + 1 },
                new[] { 1d, 2d })
        });
        var viewport = new ChartWorkspaceViewport(start, start + 1, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());

        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        var plot = adapter.Plots.Single();
        var tickGenerator = (ScottPlot.TickGenerators.NumericAutomatic)
            plot.Axes.Bottom.TickGenerator;

        Assert.Multiple(() =>
        {
            Assert.That(plot.Axes.Bottom.Label.Text, Is.EqualTo("2026-08-14"));
            Assert.That(tickGenerator.LabelFormatter(start), Is.EqualTo("12:00:00.000"));
        });
    }

    [Test]
    public void AdapterKeepsDuplicateSignalNamesIndependent()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "First", "State", 1),
            Source(0x200, "Second", "State", 2)
        });
        controller.SetMode(ChartDisplayMode.StackedSignals);
        var viewport = new ChartWorkspaceViewport(0, 1, 800);
        var snapshot = controller.BuildSnapshot(viewport);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());

        adapter.Render(snapshot, viewport);
        var samples = controller.GetCursorSamples(0);

        Assert.Multiple(() =>
        {
            Assert.That(adapter.CaptureYRanges(), Has.Count.EqualTo(2));
            Assert.That(
                () => adapter.ShowCursor(0, samples, adapter.Plots[0], 1),
                Throws.Nothing);
        });
    }

    [Test]
    public void LiveOverlayUpdatesExistingLoggerWithoutReplacingPlot()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "Message", "Value", new[] { 1d, 2d })
        });
        var viewport = new ChartWorkspaceViewport(0, 10, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());

        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        var firstPlot = adapter.Plots.Single();
        var firstLogger = firstPlot.GetPlottables<DataLogger>().Single();

        controller.SetSources(new[]
        {
            Source(0x100, "Message", "Value", new[] { 1d, 2d, 3d })
        });
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.Single(), Is.SameAs(firstPlot));
            Assert.That(firstPlot.GetPlottables<DataLogger>().Single(), Is.SameAs(firstLogger));
        });
    }

    [Test]
    public void LiveSourceUpdatePreservesConfiguredLineWidth()
    {
        var control = new ChartWorkspaceControl();
        var first = Source(0x100, "Message", "Value", new[] { 1d, 2d });
        var updated = Source(0x100, "Message", "Value", new[] { 1d, 2d, 3d });
        control.SetSources(new[] { first });
        var controller = GetField<ChartWorkspaceController>(control, "_controller");
        controller.SetLineWidth(first.Key, 4d);

        control.UpdateLiveSources(new[] { updated }, TimeSpan.FromSeconds(60), followLatestActive: false);

        Assert.That(controller.GetLineWidth(first.Key), Is.EqualTo(4d));
    }

    [Test]
    public void LiveOverlayRefillsLoggerWhenFollowWindowSlidesWithSamePointCount()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "Message", "Value", new[] { 1d, 2d, 3d }, new[] { 1d, 2d, 3d })
        });
        var adapter = new ScottPlotChartAdapter(new WpfPlot());

        adapter.RenderLive(
            controller.BuildSnapshot(new ChartWorkspaceViewport(0, 10, 800)),
            new ChartWorkspaceViewport(0, 10, 800));
        var firstPlot = adapter.Plots.Single();
        var logger = firstPlot.GetPlottables<DataLogger>().Single();

        controller.SetSources(new[]
        {
            Source(0x100, "Message", "Value", new[] { 2d, 3d, 4d }, new[] { 2d, 3d, 4d })
        });
        adapter.RenderLive(
            controller.BuildSnapshot(new ChartWorkspaceViewport(0, 10, 800)),
            new ChartWorkspaceViewport(0, 10, 800));

        var stateBySeries = (System.Collections.IDictionary)typeof(ScottPlotChartAdapter)
            .GetField(
                "_liveStateBySeries",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(adapter)!;
        var state = stateBySeries.Values.Cast<object>().Single();
        var firstTimestamp = (double)state.GetType()
            .GetProperty("FirstTimestamp")!
            .GetValue(state)!;

        Assert.Multiple(() =>
        {
            Assert.That(firstPlot.GetPlottables<DataLogger>().Single(), Is.SameAs(logger));
            Assert.That(firstTimestamp, Is.EqualTo(2d));
        });
    }

    [Test]
    public void LiveStackedUpdatesExistingLoggersWithoutReplacingPlots()
    {
        var controller = new ChartWorkspaceController();
        controller.SetMode(ChartDisplayMode.StackedSignals);
        controller.SetSources(new[]
        {
            Source(0x100, "MessageA", "ValueA", new[] { 1d, 2d }),
            Source(0x101, "MessageB", "ValueB", new[] { 3d, 4d })
        });
        var viewport = new ChartWorkspaceViewport(0, 10, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());

        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        var firstPlots = adapter.Plots.ToArray();
        var firstLoggers = firstPlots
            .Select(plot => plot.GetPlottables<DataLogger>().Single())
            .ToArray();

        controller.SetSources(new[]
        {
            Source(0x100, "MessageA", "ValueA", new[] { 1d, 2d, 3d }),
            Source(0x101, "MessageB", "ValueB", new[] { 3d, 4d, 5d })
        });
        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.ToArray(), Is.EqualTo(firstPlots));
            Assert.That(
                adapter.Plots
                    .Select(plot => plot.GetPlottables<DataLogger>().Single())
                    .ToArray(),
                Is.EqualTo(firstLoggers));
        });
    }

    [Test]
    public void StackedPlotsKeepDataRectsAndCursorAlignedAcrossYLabelWidths()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "SingleDigit", "Value", new[] { 5d, 8d }),
            Source(0x101, "Negative", "Value", new[] { -987.5d, -123.25d }),
            Source(0x102, "Large", "Value", new[] { 1_000_000_000d, 9_000_000_000d }),
            Source(0x103, "Scientific", "Value", new[] { 1e-12, 9e-12 })
        });
        controller.SetMode(ChartDisplayMode.StackedSignals);
        var viewport = new ChartWorkspaceViewport(0, 10, 1200);
        var snapshot = controller.BuildSnapshot(viewport);
        var plotControl = new WpfPlot();
        var adapter = new ScottPlotChartAdapter(plotControl);

        adapter.Render(snapshot, viewport);
        AssertStackedAlignment(adapter, plotControl, controller, 5);

        adapter.SetRange(
            adapter.Plots[0],
            new CoordinateRect(2, 8, -500, 500));
        AssertStackedAlignment(adapter, plotControl, controller, 5);

        foreach (var plot in adapter.Plots)
        {
            plot.Axes.SetLimitsX(1, 9);
        }
        AssertStackedAlignment(adapter, plotControl, controller, 5);

        adapter.Render(snapshot, viewport);
        AssertStackedAlignment(adapter, plotControl, controller, 5);

        controller.SetMode(ChartDisplayMode.Overlay);
        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        controller.SetMode(ChartDisplayMode.StackedSignals);
        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        AssertStackedAlignment(adapter, plotControl, controller, 5);
    }

    [Test]
    public void PlainLeftButtonReleaseDoesNotScheduleViewportRefresh()
    {
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetField("_isLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(control, true);
        var timer = (DispatcherTimer)typeof(ChartWorkspaceControl)
            .GetField("_refreshTimer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;

        var plotControl = (WpfPlot)typeof(ChartWorkspaceControl)
            .GetField("PlotControl", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;
        plotControl.RaiseEvent(new MouseButtonEventArgs(
            Mouse.PrimaryDevice,
            Environment.TickCount,
            MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonUpEvent
        });
        Dispatcher.CurrentDispatcher.Invoke(
            () => { },
            DispatcherPriority.Background);

        Assert.That(timer.IsEnabled, Is.False);
        timer.Stop();
    }

    [TestCase(1e-8)]
    [TestCase(1d / 2147483647d)]
    [TestCase(double.Epsilon)]
    [Timeout(3000)]
    public void TinyAlignmentStepsProduceBoundedTicks(double step)
    {
        var ticks = (double[])typeof(ScottPlotChartAdapter).GetMethod("GenerateAlignedTicks", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { new CoordinateRange(0, 1), 0d, step })!;
        Assert.That(ticks.Length, Is.InRange(2, 240));
        Assert.That(ticks, Does.Contain(0d));
        Assert.That(ticks.All(double.IsFinite), Is.True);
    }

    [Test]
    public void SupplementalAlignmentTicksHaveOneRegularSpacing()
    {
        var ticks = (double[])typeof(ScottPlotChartAdapter).GetMethod("GenerateAlignedTicks", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { new CoordinateRange(0, 1), 0d, 0.4d })!;
        for (var i = 2; i < ticks.Length; i++)
            Assert.That(ticks[i] - ticks[i - 1], Is.EqualTo(ticks[1] - ticks[0]).Within(1e-12));
    }

    [Test]
    public void SmallTickLabelsRemainDistinct()
    {
        var method = typeof(ScottPlotChartAdapter).GetMethod("FormatYAxisTickLabel", BindingFlags.Static | BindingFlags.NonPublic)!;
        var labels = new[] { 0.0001, 0.0002, 0.0003 }.Select(x => (string)method.Invoke(null, new object[] { x })!).ToArray();
        Assert.That(labels.Distinct().Count(), Is.EqualTo(3));
        Assert.That(labels, Does.Not.Contain("0"));
    }

    [Test]
    public void AdapterCanToggleRealPointMarkersWithoutRebuildingPlot()
    {
        var plotControl = new WpfPlot();
        var adapter = new ScottPlotChartAdapter(plotControl);
        var controller = new ChartWorkspaceController();
        var timestamps = Enumerable.Range(0, 100)
            .Select(index => (double)index)
            .ToArray();
        controller.SetSources(new[]
        {
            Source(
                0x100,
                "Message",
                "Signal",
                timestamps,
                timestamps)
        });
        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 99, 800));
        adapter.Render(snapshot, new ChartWorkspaceViewport(0, 99, 800));
        var plot = adapter.Plots.Single();
        var marker = plot.GetPlottables<Scatter>().Single(plottable => plottable.MarkerSize > 0);
        var markerDataBeforeZoom = marker.Data;
        var markerPointsBeforeZoom = marker.Data.GetScatterPoints().ToArray();
        Assert.That(marker.IsVisible, Is.False);

        adapter.UpdateMarkerVisibility(new ChartWorkspaceViewport(10, 12, 800));
        var markerPointsAfterZoom = marker.Data.GetScatterPoints().ToArray();
        adapter.UpdateMarkerVisibility(new ChartWorkspaceViewport(80, 82, 800));
        var markerRangeAfterForwardPan = (marker.MinRenderIndex, marker.MaxRenderIndex);
        adapter.UpdateMarkerVisibility(new ChartWorkspaceViewport(2, 4, 800));

        Assert.Multiple(() =>
        {
            Assert.That(marker.IsVisible, Is.True);
            Assert.That(plot.GetPlottables<Scatter>().Single(plottable => plottable.MarkerSize > 0), Is.SameAs(marker));
            Assert.That(marker.Data, Is.SameAs(markerDataBeforeZoom));
            Assert.That(markerPointsBeforeZoom, Has.Length.EqualTo(100));
            Assert.That(markerPointsAfterZoom.Select(point => point.X), Is.EqualTo(new[] { 10d, 11d, 12d }));
            Assert.That(markerRangeAfterForwardPan, Is.EqualTo((80, 82)));
            Assert.That(marker.MinRenderIndex, Is.EqualTo(2));
            Assert.That(marker.MaxRenderIndex, Is.EqualTo(4));
        });
    }

    [Test]
    public void MarkerUsesSameYAxisAsDedicatedSeriesAxis()
    {
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "MessageA", "A", new[] { 1d, 2d }),
            Source(0x101, "MessageB", "B", new[] { 3d, 4d })
        });
        var second = controller.LegendItems.Single(item => item.SignalName == "B");
        Assert.That(controller.ToggleDedicatedYAxis(second.Key), Is.True);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);

        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        var plot = adapter.Plots.Single();
        var markerAxes = plot.GetPlottables<Scatter>()
            .Where(plottable => plottable.MarkerSize > 0)
            .Select(plottable => plottable.Axes.YAxis)
            .Distinct()
            .ToArray();

        Assert.That(markerAxes, Has.Length.EqualTo(2));
    }

    [Test]
    public void AdapterAppliesPerSeriesLineWidthToNormalAndLivePlots()
    {
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        var controller = new ChartWorkspaceController();
        var source = Source(0x100, "Message", "Signal", new[] { 1d, 2d });
        controller.SetSources(new[] { source });
        controller.SetLineWidth(source.Key, 3d);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);

        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        var normalWidth = adapter.Plots.Single()
            .GetPlottables<SignalXY>()
            .Single()
            .LineWidth;

        adapter.RenderLive(controller.BuildSnapshot(viewport), viewport);
        var liveWidth = adapter.Plots.Single()
            .GetPlottables<DataLogger>()
            .Single()
            .LineWidth;

        Assert.Multiple(() =>
        {
            Assert.That(normalWidth, Is.EqualTo(3f));
            Assert.That(liveWidth, Is.EqualTo(3f));
        });
    }

    [Test]
    public void RealPointMarkerRemainsVisibleAboveThickSeriesLine()
    {
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        var controller = new ChartWorkspaceController();
        var source = Source(
            0x100,
            "Message",
            "Signal",
            new[] { 1d, 2d, 3d });
        controller.SetSources(new[] { source });
        controller.SetLineWidth(source.Key, 6d);
        var viewport = new ChartWorkspaceViewport(0, 2, 800);

        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        adapter.UpdateMarkerVisibility(viewport);
        var plot = adapter.Plots.Single();
        var line = plot.GetPlottables<SignalXY>().Single();
        var marker = plot.GetPlottables<Scatter>()
            .Single(plottable => plottable.MarkerSize > 0);

        Assert.Multiple(() =>
        {
            Assert.That(marker.IsVisible, Is.True);
            Assert.That(marker.MarkerSize, Is.GreaterThan(line.LineWidth));
            Assert.That(
                marker.MarkerSize - line.LineWidth,
                Is.GreaterThanOrEqualTo(4f));
        });
    }

    [Test]
    public void SignalValueItemExposesLineWidthTextAndPreviewHeight()
    {
        var item = new ChartSignalValueItem(new ChartLegendItem(
            Source(0x100, "Message", "Signal", new[] { 1d, 2d }).Key,
            "Signal",
            "Signal",
            "V",
            "#2563EB",
            true,
            "2 points"));

        item.ApplyLineWidth(3d);

        Assert.Multiple(() =>
        {
            Assert.That(item.LineWidth, Is.EqualTo(3d));
            Assert.That(item.LineWidthText, Is.EqualTo("3"));
            Assert.That(item.LineWidthPreviewHeight, Is.EqualTo(3d));
        });
    }

    [Test]
    public void SignalValueItemShowsExplicitPlaceholderWhenDbcUnitIsEmpty()
    {
        var withoutUnit = new ChartSignalValueItem(new ChartLegendItem(
            Source(0x100, "Message", "NoUnit", new[] { 1d }).Key,
            "NoUnit",
            "NoUnit",
            string.Empty,
            "#2563EB",
            true,
            "1 point"));
        var withUnit = new ChartSignalValueItem(new ChartLegendItem(
            Source(0x100, "Message", "Current", new[] { 1d }).Key,
            "Current",
            "Current",
            "A",
            "#2563EB",
            true,
            "1 point"));

        Assert.Multiple(() =>
        {
            Assert.That(withoutUnit.UnitDisplayText, Is.EqualTo("--"));
            Assert.That(withUnit.UnitDisplayText, Is.EqualTo("A"));
        });
    }

    [Test]
    public void SignalValueItemExposesYAxisTickAlignmentFields()
    {
        var source = Source(0x100, "Message", "Voltage", new[] { 12.5d });
        var item = new ChartSignalValueItem(new ChartLegendItem(
            source.Key,
            "Voltage",
            "Voltage",
            "V",
            "#2563EB",
            true,
            "1 point",
            new ChartYAxisTickAlignment(source.Key, 12.5d, 0.5d, true, true)));

        Assert.Multiple(() =>
        {
            Assert.That(item.IsYAxisAlignmentReference, Is.True);
            Assert.That(item.IsYAxisAlignmentParticipant, Is.True);
            Assert.That(item.YAxisAlignmentValueText, Is.EqualTo("12.5"));
            Assert.That(item.YAxisAlignmentStepText, Is.EqualTo("0.5"));
            Assert.That(item.YAxisAlignmentStatusText, Does.Contain("12.5"));
        });
    }

    [Test]
    public void ChartWorkspaceLayoutContainsTickAlignmentPopupControls()
    {
        var control = new ChartWorkspaceControl();

        Assert.Multiple(() =>
        {
            Assert.That(GetField<Button>(control, "YAxisTickAlignmentButton"), Is.Not.Null);
            Assert.That(GetField<Popup>(control, "YAxisTickAlignmentPopup"), Is.Not.Null);
            Assert.That(GetField<Border>(control, "YAxisTickAlignmentPopupBorder").Width, Is.LessThanOrEqualTo(330));
            Assert.That(GetField<ComboBox>(control, "YAxisTickReferenceComboBox").ItemTemplate, Is.Not.Null);
            Assert.That(GetField<Button>(control, "ApplyYAxisTickAlignmentButton"), Is.Not.Null);
            Assert.That(GetField<Button>(control, "ClearYAxisTickAlignmentButton"), Is.Not.Null);
        });
    }

    [Test]
    public void TickAlignmentPopupListsOnlyVisibleSignals()
    {
        var visible = Source(0x100, "Message", "Visible", new[] { 1d, 2d });
        var hidden = Source(0x101, "Message", "Hidden", new[] { 1d, 2d });
        var control = new ChartWorkspaceControl();
        control.SetSources(new[] { visible, hidden });
        var controller = GetField<ChartWorkspaceController>(control, "_controller");

        controller.ToggleVisibility(hidden.Key);
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "RefreshSignalItems",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { false });

        var items = ((IEnumerable<object>)GetField<ListBox>(
                control,
                "YAxisTickAlignmentItemsControl").ItemsSource)
            .Cast<ChartSignalValueItem>()
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(items.Select(item => item.Key), Does.Contain(visible.Key));
            Assert.That(items.Select(item => item.Key), Does.Not.Contain(hidden.Key));
        });
    }

    [Test]
    public void TickAlignmentApplyDoesNotPartiallyCommitWhenLaterParticipantIsInvalid()
    {
        var first = Source(0x100, "Message", "First", new[] { 1d, 2d });
        var second = Source(0x101, "Message", "Second", new[] { 3d, 4d });
        var control = new ChartWorkspaceControl();
        control.SetSources(new[] { first, second });
        var controller = GetField<ChartWorkspaceController>(control, "_controller");
        controller.SetYAxisTickAlignment(first.Key, 1d, 1d, true);
        controller.SetYAxisTickAlignment(second.Key, 3d, 1d, true);
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "RefreshSignalItems",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { false });
        var items = GetTickAlignmentItems(control);
        items.Single(item => item.Key.Equals(first.Key)).YAxisAlignmentValueText = "2";
        items.Single(item => item.Key.Equals(second.Key)).YAxisAlignmentValueText = "bad";

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ApplyYAxisTickAlignmentFromSignalItems",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, Array.Empty<object>());
        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.YAxisTickAlignments[first.Key].Value, Is.EqualTo(1d));
            Assert.That(snapshot.YAxisTickAlignments[second.Key].Value, Is.EqualTo(3d));
            Assert.That(GetField<TextBlock>(control, "DiagnosticText").Text, Is.Not.Empty);
        });
    }

    [Test]
    public void TickAlignmentApplyIgnoresInvalidValuesForNonParticipants()
    {
        var active = Source(0x100, "Message", "Active", new[] { 1d, 2d });
        var inactive = Source(0x101, "Message", "Inactive", new[] { 3d, 4d });
        var control = new ChartWorkspaceControl();
        control.SetSources(new[] { active, inactive });
        var controller = GetField<ChartWorkspaceController>(control, "_controller");
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "RefreshSignalItems",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { false });
        var items = GetTickAlignmentItems(control);
        var activeItem = items.Single(item => item.Key.Equals(active.Key));
        activeItem.IsYAxisAlignmentParticipant = true;
        activeItem.YAxisAlignmentValueText = "2";
        activeItem.YAxisAlignmentStepText = "0.5";
        var inactiveItem = items.Single(item => item.Key.Equals(inactive.Key));
        inactiveItem.IsYAxisAlignmentParticipant = false;
        inactiveItem.YAxisAlignmentValueText = "bad";
        inactiveItem.YAxisAlignmentStepText = "";

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ApplyYAxisTickAlignmentFromSignalItems",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, Array.Empty<object>());
        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.YAxisTickAlignments[active.Key].Value, Is.EqualTo(2d));
            Assert.That(snapshot.YAxisTickAlignments[active.Key].Step, Is.EqualTo(0.5d));
            Assert.That(snapshot.YAxisTickAlignments[inactive.Key].IsParticipant, Is.False);
            Assert.That(GetField<TextBlock>(control, "DiagnosticText").Text, Is.Empty);
        });
    }

    [Test]
    public void HiddenSignalClearsAndHidesMeasurementValues()
    {
        var source = Source(0x100, "Message", "Signal", new[] { 1d, 2d });
        var visibleLegend = new ChartLegendItem(
            source.Key,
            "Signal",
            "Signal",
            "V",
            "#2563EB",
            true,
            "2 points");
        var item = new ChartSignalValueItem(visibleLegend);
        item.SetMeasurementVisibility(true);
        item.UpdateDualCursorValue(new ChartDualCursorSeriesMeasurement(
            source.Key,
            new ChartCursorSample(source, 0d, 1d, "0", "1", null),
            new ChartCursorSample(source, 1d, 2d, "1", "2", null)));

        item.ApplyLegend(visibleLegend with { IsVisible = false });

        Assert.Multiple(() =>
        {
            Assert.That(item.IsMeasurementVisible, Is.False);
            Assert.That(item.CursorAValueText, Is.EqualTo("--"));
            Assert.That(item.CursorBValueText, Is.EqualTo("--"));
            Assert.That(item.DeltaYText, Is.EqualTo("--"));
        });
    }

    [Test]
    public void MeasurementLayoutHasSingleDeltaValueAndCaptureRecoveryHandlers()
    {
        var root = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(
            root,
            "code",
            "src",
            "CanDataAnalyse.App",
            "Charting",
            "ChartWorkspaceControl.xaml"));

        Assert.Multiple(() =>
        {
            Assert.That(
                xaml.Split("DeltaYText", StringSplitOptions.None),
                Has.Length.EqualTo(2));
            Assert.That(xaml, Does.Contain("LostMouseCapture=\"PlotControl_LostMouseCapture\""));
            Assert.That(xaml, Does.Contain("Unloaded=\"ChartWorkspaceControl_Unloaded\""));
        });
    }

    [Test]
    public void DragGestureNotifiesViewportChangeBeforeMouseButtonRelease()
    {
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetField("_isLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(control, true);
        typeof(ChartWorkspaceControl)
            .GetField("_plotMouseDownPoint", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(control, new Point(0, 0));
        var eventCount = 0;
        control.UserViewportChanged += (_, _) => eventCount++;

        var notified = (bool)typeof(ChartWorkspaceControl)
            .GetMethod(
                "TryNotifyUserViewportDrag",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { new Point(8, 0) })!;

        Assert.Multiple(() =>
        {
            Assert.That(notified, Is.True);
            Assert.That(eventCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void RightButtonDragGestureNotifiesViewportChangeBeforeButtonRelease()
    {
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetField("_isLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(control, true);
        var eventCount = 0;
        control.UserViewportChanged += (_, _) => eventCount++;

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "TrackUserPointerDown",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { new Point(0, 0) });
        var notified = (bool)typeof(ChartWorkspaceControl)
            .GetMethod(
                "TryNotifyUserViewportDrag",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { new Point(8, 0) })!;

        Assert.Multiple(() =>
        {
            Assert.That(notified, Is.True);
            Assert.That(eventCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void SignalValuePanelExistsOnLeftWithStableInitialRows()
    {
        var control = new ChartWorkspaceControl();

        control.SetSources(new[]
        {
            Source(0x100, "Vehicle", "Speed", 63.125)
        });

        var itemsControl = GetSignalItemsControl(control);
        var item = itemsControl.Items.Cast<object>().Single();

        Assert.Multiple(() =>
        {
            Assert.That(Grid.GetColumn(itemsControl), Is.EqualTo(0));
            Assert.That(ReadProperty(item, "DisplayName"), Is.EqualTo("Speed"));
            Assert.That(ReadProperty(item, "ValueText"), Is.EqualTo("--"));
            Assert.That(
                ReadProperty(item, "StatisticsText")?.ToString(),
                Does.Contain("点数: 1"));
        });
    }

    [Test]
    public void LiveSourcesUpdateSignalValuePanelToLatestSample()
    {
        var control = new ChartWorkspaceControl();

        control.StartLiveSources(
            new[]
            {
                Source(0x100, "Vehicle", "Speed", new[] { 10d, 12d })
            },
            TimeSpan.FromSeconds(60));

        var item = GetSignalItemsControl(control).Items.Cast<object>().Single();

        Assert.Multiple(() =>
        {
            Assert.That(ReadProperty(item, "ValueText"), Is.EqualTo("12"));
            Assert.That(
                ReadProperty(item, "TimeText"),
                Is.EqualTo(ChartTimeFormatter.FormatTimestamp(10)));
        });
    }

    [Test]
    public void SignalValuePanelUsesRecyclingVirtualization()
    {
        var control = new ChartWorkspaceControl();
        var listBox = GetSignalItemsControl(control);

        Assert.Multiple(() =>
        {
            Assert.That(
                VirtualizingPanel.GetIsVirtualizing(listBox),
                Is.True);
            Assert.That(
                VirtualizingPanel.GetVirtualizationMode(listBox),
                Is.EqualTo(VirtualizationMode.Recycling));
            Assert.That(
                ScrollViewer.GetCanContentScroll(listBox),
                Is.True);
        });
    }

    [Test]
    public void ChartWorkspaceExposesM11ToolbarControls()
    {
        var control = new ChartWorkspaceControl();

        Assert.Multiple(() =>
        {
            Assert.That(FindField(control, "SingleCursorModeButton"), Is.Null);
            Assert.That(FindField(control, "DualCursorModeButton"), Is.Null);
            Assert.That(FindField(control, "YAxisSideComboBox"), Is.Null);
            Assert.That(GetField<CheckBox>(control, "MeasurementCursorToggleButton"), Is.Not.Null);
            Assert.That(GetField<TextBlock>(control, "MeasurementCursorStatusText"), Is.Not.Null);
            Assert.That(GetField<TextBlock>(control, "MeasurementCursorHelpText"), Is.Not.Null);
            Assert.That(FindField(control, "MeasurementCursorCanvas"), Is.Null);
            Assert.That(FindField(control, "CursorAHandle"), Is.Null);
            Assert.That(FindField(control, "CursorBHandle"), Is.Null);
            Assert.That(GetField<Button>(control, "FitYAxisButton"), Is.Not.Null);
            Assert.That(
                GetField<RadioButton>(control, "OverlayModeButton").GroupName,
                Is.EqualTo("ChartDisplayMode"));
            Assert.That(GetField<TextBlock>(control, "YAxisHintText"), Is.Not.Null);
        });
    }

    [Test]
    public void SignalValueItemExposesDualCursorAndYAxisRangeFields()
    {
        var control = new ChartWorkspaceControl();
        control.SetSources(new[]
        {
            Source(0x100, "Vehicle", "Speed", 63.125)
        });

        var item = GetSignalItemsControl(control).Items.Cast<object>().Single();

        Assert.Multiple(() =>
        {
            Assert.That(ReadProperty(item, "CursorAValueText"), Is.EqualTo("--"));
            Assert.That(ReadProperty(item, "CursorBValueText"), Is.EqualTo("--"));
            Assert.That(ReadProperty(item, "DeltaYText"), Is.EqualTo("--"));
            Assert.That(ReadProperty(item, "YAxisRangeText")?.ToString(), Does.Contain("自动"));
            Assert.That(ReadProperty(item, "YAxisRangeModeText"), Is.EqualTo("自动"));
            Assert.That(ReadProperty(item, "IsManualYAxisRange"), Is.EqualTo(false));
            Assert.That(ReadProperty(item, "ShowYAxisButton"), Is.EqualTo(true));
            Assert.That(ReadProperty(item, "IsMeasurementVisible"), Is.EqualTo(false));
            Assert.That(ReadProperty(item, "IsSelected"), Is.EqualTo(false));
            Assert.That(GetField<ListBox>(control, "SignalItemsControl").ItemTemplate, Is.Not.Null);
            Assert.That(
                Type.GetType("CanDataAnalyse.App.Charting.YAxisRangeWindow, CanDataAnalyse.App"),
                Is.Null);
        });
    }

    [Test]
    public void SignalValueItemsHideYAxisButtonInStackedMode()
    {
        var control = new ChartWorkspaceControl();
        control.SetSources(new[]
        {
            Source(0x100, "Vehicle", "Speed", 63.125)
        });

        control.SetMode(ChartDisplayMode.StackedSignals);
        var item = GetSignalItemsControl(control).Items.Cast<object>().Single();

        Assert.That(ReadProperty(item, "ShowYAxisButton"), Is.EqualTo(false));
    }

    [Test]
    public void ClickingSignalLegendRowTogglesSeriesVisibility()
    {
        var control = new ChartWorkspaceControl();
        control.SetSources(new[]
        {
            Source(0x100, "Vehicle", "Speed", 63.125)
        });
        var item = GetSignalItemsControl(control).Items.Cast<object>().Single();

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "SignalButton_Click",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[]
            {
                new Button { DataContext = item },
                new RoutedEventArgs()
            });

        Assert.That(ReadProperty(item, "IsVisible"), Is.EqualTo(false));
    }

    [Test]
    public void HidingSignalPreservesCurrentViewport()
    {
        var control = new ChartWorkspaceControl();
        control.SetSources(new[]
        {
            Source(0x100, "Vehicle", "Speed", new[] { 10d, 20d }),
            Source(0x101, "Vehicle", "Current", new[] { 30d, 40d })
        });
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ChartWorkspaceControl_Loaded",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });
        var adapter = GetField<ScottPlotChartAdapter>(control, "_adapter");
        var plot = adapter.Plots.Single();
        var lines = plot.GetPlottables<SignalXY>().ToArray();
        adapter.SetRange(plot, new CoordinateRect(2d, 4d, 5d, 25d));
        var item = GetSignalItemsControl(control).Items.Cast<object>().First();

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "SignalButton_Click",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[]
            {
                new Button { DataContext = item },
                new RoutedEventArgs()
            });

        var viewport = adapter.GetCurrentViewport(800);
        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.Single(), Is.SameAs(plot));
            Assert.That(
                adapter.Plots.Single().GetPlottables<SignalXY>().ToArray(),
                Is.EqualTo(lines));
            Assert.That(lines.Count(line => line.IsVisible), Is.EqualTo(1));
            Assert.That(viewport.StartSeconds, Is.EqualTo(2d).Within(0.001d));
            Assert.That(viewport.EndSeconds, Is.EqualTo(4d).Within(0.001d));
        });
    }

    [Test]
    public void PreservedRenderRangesDoNotMarkSignalRowsAsManual()
    {
        var control = new ChartWorkspaceControl();
        var source = Source(0x100, "Vehicle", "Speed", new[] { 10d, 20d });
        control.SetSources(new[] { source });
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ChartWorkspaceControl_Loaded",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "Render",
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                new[]
                {
                    typeof(ChartWorkspaceViewport),
                    typeof(IReadOnlyDictionary<ChartPlotKey, CoordinateRange>),
                    typeof(bool)
                },
                modifiers: null)!
            .Invoke(control, new object[]
            {
                new ChartWorkspaceViewport(0, 10, 800),
                new Dictionary<ChartPlotKey, CoordinateRange>
                {
                    [ChartPlotKey.ForSeries(source.Key)] = new(0d, 100d)
                },
                false
            });

        var item = GetSignalItemsControl(control).Items.Cast<object>().Single();

        Assert.Multiple(() =>
        {
            Assert.That(ReadProperty(item, "YAxisRangeModeText"), Is.EqualTo("自动"));
            Assert.That(ReadProperty(item, "IsManualYAxisRange"), Is.EqualTo(false));
        });
    }

    [Test]
    public void ExplicitYAxisCommitMarksSignalRowsAsManual()
    {
        var control = new ChartWorkspaceControl();
        var source = Source(0x100, "Vehicle", "Speed", new[] { 10d, 20d });
        control.SetSources(new[] { source });
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ChartWorkspaceControl_Loaded",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "Render",
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                new[]
                {
                    typeof(ChartWorkspaceViewport),
                    typeof(IReadOnlyDictionary<ChartPlotKey, CoordinateRange>),
                    typeof(bool)
                },
                modifiers: null)!
            .Invoke(control, new object[]
            {
                new ChartWorkspaceViewport(0, 10, 800),
                new Dictionary<ChartPlotKey, CoordinateRange>
                {
                    [ChartPlotKey.ForSeries(source.Key)] = new(0d, 100d)
                },
                true
            });

        var item = GetSignalItemsControl(control).Items.Cast<object>().Single();

        Assert.Multiple(() =>
        {
            Assert.That(ReadProperty(item, "YAxisRangeModeText"), Is.EqualTo("手动"));
            Assert.That(ReadProperty(item, "IsManualYAxisRange"), Is.EqualTo(true));
        });
    }

    [Test]
    public void StackedPreservedRangesDoNotMarkSignalRowsAsManual()
    {
        var control = new ChartWorkspaceControl();
        var source = Source(0x100, "Vehicle", "Speed", new[] { 10d, 20d });
        control.SetSources(new[] { source });
        control.SetMode(ChartDisplayMode.StackedSignals);
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ChartWorkspaceControl_Loaded",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "Render",
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                new[]
                {
                    typeof(ChartWorkspaceViewport),
                    typeof(IReadOnlyDictionary<ChartPlotKey, CoordinateRange>),
                    typeof(bool)
                },
                modifiers: null)!
            .Invoke(control, new object[]
            {
                new ChartWorkspaceViewport(0, 10, 800),
                new Dictionary<ChartPlotKey, CoordinateRange>
                {
                    [ChartPlotKey.ForSeries(source.Key)] = new(9.5d, 20.5d)
                },
                true
            });

        var item = GetSignalItemsControl(control).Items.Cast<object>().Single();

        Assert.Multiple(() =>
        {
            Assert.That(ReadProperty(item, "YAxisRangeModeText"), Is.EqualTo("自动"));
            Assert.That(ReadProperty(item, "IsManualYAxisRange"), Is.EqualTo(false));
        });
    }

    [Test]
    public void AdapterShowsMeasurementCursorsOnEveryRenderedPlot()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "Vehicle", "Speed", new[] { 1d, 2d }),
            Source(0x101, "Vehicle", "Current", new[] { 3d, 4d })
        });
        controller.SetMode(ChartDisplayMode.StackedSignals);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());

        adapter.Render(
            controller.BuildSnapshot(new ChartWorkspaceViewport(0, 10, 800)),
            new ChartWorkspaceViewport(0, 10, 800));
        adapter.ShowMeasurementCursors(2d, 8d);

        Assert.Multiple(() =>
        {
            Assert.That(
                adapter.Plots.Select(plot => plot.GetPlottables<VerticalLine>().Count()),
                Is.All.EqualTo(2));
            Assert.That(
                adapter.Plots
                    .SelectMany(plot => plot.GetPlottables<VerticalLine>())
                    .All(line =>
                        line.IsVisible &&
                        line.IsDraggable &&
                        !line.EnableAutoscale),
                Is.True);
            Assert.That(
                adapter.Plots
                    .SelectMany(plot => plot.GetPlottables<VerticalLine>())
                    .Select(line => line.Text)
                    .Distinct(),
                Is.EquivalentTo(new[] { "A", "B" }));
        });
    }

    [Test]
    public void AdapterSynchronizesDraggedMeasurementCursorAcrossSubplots()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "Vehicle", "Speed", new[] { 1d, 2d }),
            Source(0x101, "Vehicle", "Current", new[] { 3d, 4d })
        });
        controller.SetMode(ChartDisplayMode.StackedSignals);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        var viewport = new ChartWorkspaceViewport(0, 10, 800);

        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        adapter.ShowMeasurementCursors(2d, 8d);
        var sourcePlot = adapter.Plots[1];
        sourcePlot.GetPlottables<VerticalLine>().Single(line => line.Text == "A").X = 4d;

        var synchronized = adapter.TrySynchronizeMeasurementCursors(
            sourcePlot,
            out var cursorA,
            out var cursorB);

        Assert.Multiple(() =>
        {
            Assert.That(synchronized, Is.True);
            Assert.That(cursorA, Is.EqualTo(4d));
            Assert.That(cursorB, Is.EqualTo(8d));
            Assert.That(
                adapter.Plots.SelectMany(plot => plot.GetPlottables<VerticalLine>())
                    .Where(line => line.Text == "A")
                    .Select(line => line.X),
                Is.All.EqualTo(4d));
        });
    }

    [Test]
    public void AdapterDragsMeasurementCursorUsingScottPlotHitTesting()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "Vehicle", "Speed", new[] { 1d, 2d })
        });
        var plotControl = new WpfPlot();
        var adapter = new ScottPlotChartAdapter(plotControl);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);

        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        adapter.ShowMeasurementCursors(2d, 8d);
        plotControl.Multiplot.Render(900, 500);
        var plot = adapter.Plots.Single();
        var dataRect = plot.LastRender.DataRect;
        var cursorAPixel = new Pixel(
            dataRect.Left + dataRect.Width * 0.2f,
            dataRect.VerticalCenter);
        var destinationPixel = new Pixel(
            dataRect.Left + dataRect.Width * 0.4f,
            dataRect.VerticalCenter);

        var started = adapter.TryBeginMeasurementCursorDrag(cursorAPixel);
        var moved = adapter.TryDragMeasurementCursor(
            destinationPixel,
            out var cursorA,
            out var cursorB);
        adapter.EndMeasurementCursorDrag();

        Assert.Multiple(() =>
        {
            Assert.That(started, Is.True);
            Assert.That(moved, Is.True);
            Assert.That(cursorA, Is.EqualTo(4d).Within(0.05d));
            Assert.That(cursorB, Is.EqualTo(8d).Within(0.05d));
        });
    }

    [Test]
    public void SavePngRestoresMeasurementCursorVisibility()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(0x100, "Vehicle", "Speed", new[] { 1d, 2d })
        });
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.Render(
            controller.BuildSnapshot(new ChartWorkspaceViewport(0, 10, 800)),
            new ChartWorkspaceViewport(0, 10, 800));
        adapter.ShowMeasurementCursors(2d, 8d);
        var path = Path.Combine(Path.GetTempPath(), $"CanDataAnalyse-test-{Guid.NewGuid():N}.png");

        try
        {
            adapter.SavePng(path, 480, 320);

            Assert.That(
                adapter.Plots
                    .SelectMany(plot => plot.GetPlottables<VerticalLine>())
                    .All(line => line.IsVisible),
                Is.True);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Test]
    public void AdapterRendersMultipleVisiblePhysicalYAxesInOverlayMode()
    {
        var controller = new ChartWorkspaceController();
        var sources = new[]
        {
            Source(0x100, "Vehicle", "Speed", new[] { 1d, 2d }),
            Source(0x101, "Vehicle", "Current", new[] { 3d, 4d }),
            Source(0x102, "Vehicle", "Voltage", new[] { 5d, 6d })
        };
        controller.SetSources(sources);
        foreach (var source in sources)
        {
            controller.ToggleDedicatedYAxis(source.Key);
        }

        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        adapter.Render(
            controller.BuildSnapshot(new ChartWorkspaceViewport(0, 10, 800)),
            new ChartWorkspaceViewport(0, 10, 800));

        Assert.That(
            adapter.Plots.Single().Axes.GetAxes(Edge.Left).Count(axis => axis.IsVisible),
            Is.EqualTo(3));
    }

    [Test]
    public void OverlayModeShowsDefaultLeftYAxisWhenNoSeriesAxisWasToggled()
    {
        var controller = new ChartWorkspaceController();
        var first = Source(0x100, "Vehicle", "Voltage", new[] { 60d, 80d });
        var second = Source(0x101, "Vehicle", "Current", new[] { -10d, 0d });
        controller.SetSources(new[] { first, second });
        var viewport = new ChartWorkspaceViewport(0, 10, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());

        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        var ranges = adapter.CaptureYRanges();

        Assert.Multiple(() =>
        {
            Assert.That(
                adapter.Plots.Single().Axes.GetAxes(Edge.Left).Count(axis => axis.IsVisible),
                Is.EqualTo(1));
            Assert.That(ranges[ChartPlotKey.ForSeries(first.Key)].Min, Is.EqualTo(60d));
            Assert.That(ranges[ChartPlotKey.ForSeries(first.Key)].Max, Is.EqualTo(80d));
            Assert.That(ranges[ChartPlotKey.ForSeries(second.Key)].Min, Is.EqualTo(-10d));
            Assert.That(ranges[ChartPlotKey.ForSeries(second.Key)].Max, Is.EqualTo(0d));
        });
    }

    [Test]
    public void OverlayAlignedYAxesPlaceAlignmentValueAtSameRelativePosition()
    {
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        var controller = new ChartWorkspaceController();
        var first = Source(0x100, "Vehicle", "VoltageA", new[] { 10d, 12.5d, 15d });
        var second = Source(0x101, "Vehicle", "VoltageB", new[] { 0d, 12.5d, 50d });
        controller.SetSources(new[] { first, second });
        controller.ToggleDedicatedYAxis(first.Key);
        controller.ToggleDedicatedYAxis(second.Key);
        controller.SetYAxisTickReference(first.Key);
        controller.SetYAxisTickAlignment(first.Key, 12.5d, 0.5d, true);
        controller.SetYAxisTickAlignment(second.Key, 12.5d, 0.5d, true);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);

        adapter.Render(controller.BuildSnapshot(viewport), viewport);

        var ranges = adapter.CaptureYRanges();
        var firstRange = ranges[ChartPlotKey.ForSeries(first.Key)];
        var secondRange = ranges[ChartPlotKey.ForSeries(second.Key)];
        var firstFraction = (12.5d - firstRange.Min) / firstRange.Span;
        var secondFraction = (12.5d - secondRange.Min) / secondRange.Span;

        Assert.That(secondFraction, Is.EqualTo(firstFraction).Within(0.0001d));
    }

    [Test]
    public void OverlayAlignedYAxesGenerateMajorTicksAtAlignmentValues()
    {
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        var controller = new ChartWorkspaceController();
        var first = Source(0x100, "Vehicle", "VoltageA", new[] { 10d, 12.5d, 15d });
        var second = Source(0x101, "Vehicle", "Current", new[] { -10d, 0d, 10d });
        controller.SetSources(new[] { first, second });
        controller.ToggleDedicatedYAxis(first.Key);
        controller.ToggleDedicatedYAxis(second.Key);
        controller.SetYAxisTickReference(first.Key);
        controller.SetYAxisTickAlignment(first.Key, 12.5d, 0.5d, true);
        controller.SetYAxisTickAlignment(second.Key, 0d, 10d, true);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);

        adapter.Render(controller.BuildSnapshot(viewport), viewport);

        Assert.Multiple(() =>
        {
            Assert.That(GetMajorTickPositions(GetOverlayAxis(adapter, first.Key)), Does.Contain(12.5d));
            Assert.That(GetMajorTickPositions(GetOverlayAxis(adapter, second.Key)), Does.Contain(0d));
        });
    }

    [Test]
    public void MeasurementStatusConsistentlyUsesDeltaTSymbol()
    {
        var control = new ChartWorkspaceControl();
        control.SetSources(new[]
        {
            Source(0x100, "Message", "Signal", new[] { 1d, 2d })
        });
        typeof(ChartWorkspaceControl)
            .GetField("_cursorASeconds", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(control, 1d);
        typeof(ChartWorkspaceControl)
            .GetField("_cursorBSeconds", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(control, 2d);

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "RefreshMeasurementCursorValues",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { false });

        var status = GetField<TextBlock>(control, "MeasurementCursorStatusText").Text;
        Assert.That(status, Does.Contain("ΔT:").And.Not.Contain("DT:"));
    }

    [Test]
    public void ApplyingDefaultAlignmentKeepsUsefulTicksForSubUnitYAxisRange()
    {
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ChartWorkspaceControl_Loaded",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });
        var voltage = Source(
            0x100,
            "Battery",
            "CellVoltage",
            new[] { 3.5d, 3.61d, 3.7d });
        control.SetSources(new[] { voltage });
        var controller = GetField<ChartWorkspaceController>(control, "_controller");
        controller.ToggleDedicatedYAxis(voltage.Key);
        controller.SetYAxisTickReference(voltage.Key);
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "RefreshSignalItems",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { false });
        var item = GetTickAlignmentItems(control).Single();
        item.IsYAxisAlignmentParticipant = true;

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ApplyYAxisTickAlignmentFromSignalItems",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, Array.Empty<object>());

        var adapter = GetField<ScottPlotChartAdapter>(control, "_adapter");
        var axis = GetOverlayAxis(adapter, voltage.Key);
        var range = adapter.CaptureYRanges()[ChartPlotKey.ForSeries(voltage.Key)];

        Assert.Multiple(() =>
        {
            Assert.That(GetMajorTickPositions(axis), Has.Length.GreaterThanOrEqualTo(7));
            Assert.That(GetMajorTickPositions(axis), Does.Contain(3.6d));
            Assert.That(range.Span, Is.LessThanOrEqualTo(0.21d));
        });
    }

    [Test]
    public void PreservedAlignedYAxisRangeKeepsReadableMajorTickDensity()
    {
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        var controller = new ChartWorkspaceController();
        var voltage = Source(
            0x100,
            "Battery",
            "CellVoltage",
            new[] { 3.5d, 3.61d, 3.7d });
        controller.SetSources(new[] { voltage });
        controller.ToggleDedicatedYAxis(voltage.Key);
        controller.SetYAxisTickReference(voltage.Key);
        controller.SetYAxisTickAlignment(voltage.Key, 3.6d, 1d, true);
        var viewport = new ChartWorkspaceViewport(0d, 2d, 800);

        adapter.Render(
            controller.BuildSnapshot(viewport),
            viewport,
            new Dictionary<ChartPlotKey, CoordinateRange>
            {
                [ChartPlotKey.ForSeries(voltage.Key)] = new(3.5d, 3.7d)
            });

        var ticks = GetMajorTickPositions(GetOverlayAxis(adapter, voltage.Key));
        Assert.Multiple(() =>
        {
            Assert.That(ticks, Has.Length.GreaterThanOrEqualTo(7));
            Assert.That(ticks, Does.Contain(3.6d));
        });
    }

    [Test]
    public void FastVisibilityToggleHidesDedicatedOverlayYAxis()
    {
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        var controller = new ChartWorkspaceController();
        var first = Source(0x100, "Vehicle", "VoltageA", new[] { 10d, 12.5d, 15d });
        var second = Source(0x101, "Vehicle", "VoltageB", new[] { 0d, 12.5d, 50d });
        controller.SetSources(new[] { first, second });
        controller.ToggleDedicatedYAxis(first.Key);
        controller.ToggleDedicatedYAxis(second.Key);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);

        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        controller.ToggleVisibility(first.Key);
        adapter.SetSeriesVisibility(first.Key, false);

        Assert.That(
            adapter.Plots.Single().Axes.GetAxes(Edge.Left).Count(axis => axis.IsVisible),
            Is.EqualTo(1));
    }

    [Test]
    public void FastVisibilityToggleHidesOnlyItsStackedYAxisAndRestoresIt()
    {
        var adapter = new ScottPlotChartAdapter(new WpfPlot());
        var controller = new ChartWorkspaceController();
        var first = Source(0x100, "Vehicle", "Voltage", new[] { 10d, 12d });
        var second = Source(0x101, "Vehicle", "Current", new[] { 1d, 2d });
        controller.SetSources(new[] { first, second });
        controller.SetMode(ChartDisplayMode.StackedSignals);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);

        adapter.Render(controller.BuildSnapshot(viewport, includeHiddenSeries: true), viewport);
        var plots = adapter.Plots.ToArray();
        controller.ToggleVisibility(first.Key);
        adapter.SetSeriesVisibility(first.Key, false);

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.ToArray(), Is.EqualTo(new[] { plots[1] }));
            Assert.That(plots[0].Axes.Left.IsVisible, Is.False);
            Assert.That(plots[1].Axes.Left.IsVisible, Is.True);
            Assert.That(plots[0].GetPlottables<SignalXY>().Single().IsVisible, Is.False);
        });

        adapter.Render(controller.BuildSnapshot(viewport, includeHiddenSeries: true), viewport);
        Assert.That(adapter.Plots, Has.Count.EqualTo(1));

        controller.ToggleVisibility(first.Key);
        adapter.SetSeriesVisibility(first.Key, true);
        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots, Has.Count.EqualTo(2));
            Assert.That(adapter.Plots.First().Axes.Left.IsVisible, Is.True);
        });
    }

    [TestCase(1)]
    [TestCase(2)]
    public void HiddenStackedPlotReleasesHeightAndReturnsInOriginalOrder(int hiddenIndex)
    {
        var plotControl = new WpfPlot();
        var adapter = new ScottPlotChartAdapter(plotControl);
        var controller = new ChartWorkspaceController();
        var sources = new[]
        {
            Source(0x100, "Vehicle", "Voltage", new[] { 10d, 12d }),
            Source(0x101, "Vehicle", "Current", new[] { 1d, 2d }),
            Source(0x102, "Vehicle", "Soc", new[] { 90d, 91d })
        };
        controller.SetSources(sources);
        controller.SetMode(ChartDisplayMode.StackedSignals);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);

        adapter.Render(controller.BuildSnapshot(viewport, includeHiddenSeries: true), viewport);
        var originalPlots = adapter.Plots.ToArray();
        using (plotControl.Multiplot.Render(800, 600))
        {
        }
        var originalHeight = originalPlots[0].LastRender.DataRect.Height;

        controller.ToggleVisibility(sources[hiddenIndex].Key);
        adapter.SetSeriesVisibility(sources[hiddenIndex].Key, false);
        var remainingPlots = originalPlots
            .Where((_, index) => index != hiddenIndex)
            .ToArray();
        using (plotControl.Multiplot.Render(800, 600))
        {
        }

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.ToArray(), Is.EqualTo(remainingPlots));
            Assert.That(plotControl.Multiplot.GetPlots(), Is.EqualTo(remainingPlots));
            Assert.That(remainingPlots[0].LastRender.DataRect.Height, Is.GreaterThan(originalHeight));
            Assert.That(remainingPlots[^1].Axes.Bottom.TickLabelStyle.IsVisible, Is.True);
            Assert.That(adapter.GetCurrentViewport(800).StartSeconds, Is.EqualTo(0d));
            Assert.That(adapter.GetCurrentViewport(800).EndSeconds, Is.EqualTo(10d));
        });

        adapter.SetRange(remainingPlots[0], new CoordinateRect(2d, 8d, -10d, 100d));
        controller.ToggleVisibility(sources[hiddenIndex].Key);
        adapter.SetSeriesVisibility(sources[hiddenIndex].Key, true);
        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.ToArray(), Is.EqualTo(originalPlots));
            Assert.That(adapter.Plots.All(plot =>
                plot.Axes.GetLimits().Left == 2d &&
                plot.Axes.GetLimits().Right == 8d), Is.True);
        });
    }

    [Test]
    public void HidingEveryStackedSeriesKeepsAStableEmptyPlotUntilOneReturns()
    {
        var plotControl = new WpfPlot();
        var adapter = new ScottPlotChartAdapter(plotControl);
        var controller = new ChartWorkspaceController();
        var first = Source(0x100, "Vehicle", "Voltage", new[] { 10d, 12d });
        var second = Source(0x101, "Vehicle", "Current", new[] { 1d, 2d });
        controller.SetSources(new[] { first, second });
        controller.SetMode(ChartDisplayMode.StackedSignals);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);

        adapter.Render(controller.BuildSnapshot(viewport, includeHiddenSeries: true), viewport);
        var originalPlots = adapter.Plots.ToArray();
        controller.ToggleVisibility(first.Key);
        adapter.SetSeriesVisibility(first.Key, false);
        controller.ToggleVisibility(second.Key);
        adapter.SetSeriesVisibility(second.Key, false);

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots, Has.Count.EqualTo(1));
            Assert.That(adapter.Plots.Single().GetPlottables<SignalXY>().Single().IsVisible, Is.False);
            Assert.That(adapter.Plots.Single().Axes.Left.IsVisible, Is.False);
        });

        controller.ToggleVisibility(second.Key);
        adapter.SetSeriesVisibility(second.Key, true);
        Assert.That(adapter.Plots.Single(), Is.SameAs(originalPlots[1]));
    }

    [Test]
    public void StackedSignalRowToggleHidesItsYAxisWithoutReplacingPlots()
    {
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ChartWorkspaceControl_Loaded",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });
        var first = Source(0x100, "Vehicle", "Voltage", new[] { 10d, 12d });
        var second = Source(0x101, "Vehicle", "Current", new[] { 1d, 2d });
        control.SetSources(new[] { first, second });
        control.SetMode(ChartDisplayMode.StackedSignals);
        var adapter = GetField<ScottPlotChartAdapter>(control, "_adapter");
        var plots = adapter.Plots.ToArray();
        var item = GetField<ObservableCollection<ChartSignalValueItem>>(
                control,
                "_signalItems")
            .Single(signal => signal.Key.Equals(first.Key));

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ToggleSignalVisibility",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { item });

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.ToArray(), Is.EqualTo(new[] { plots[1] }));
            Assert.That(plots[0].Axes.Left.IsVisible, Is.False);
            Assert.That(plots[1].Axes.Left.IsVisible, Is.True);
        });

        item = GetField<ObservableCollection<ChartSignalValueItem>>(
                control,
                "_signalItems")
            .Single(signal => signal.Key.Equals(first.Key));
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ToggleSignalVisibility",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { item });

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.ToArray(), Is.EqualTo(plots));
            Assert.That(plots[0].Axes.Left.IsVisible, Is.True);
        });
    }

    [Test]
    public void LiveStackedUpdateKeepsHiddenYAxisInvisible()
    {
        var controller = new ChartWorkspaceController();
        var first = Source(0x100, "Vehicle", "Voltage", new[] { 10d, 12d });
        var second = Source(0x101, "Vehicle", "Current", new[] { 1d, 2d });
        controller.SetSources(new[] { first, second });
        controller.SetMode(ChartDisplayMode.StackedSignals);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());

        adapter.RenderLive(
            controller.BuildSnapshot(viewport, includeHiddenSeries: true),
            viewport);
        var plots = adapter.Plots.ToArray();
        controller.ToggleVisibility(first.Key);
        adapter.SetSeriesVisibility(first.Key, false);
        adapter.RenderLive(
            controller.BuildSnapshot(viewport, includeHiddenSeries: true),
            viewport);

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Plots.ToArray(), Is.EqualTo(new[] { plots[1] }));
            Assert.That(plots[0].Axes.Left.IsVisible, Is.False);
            Assert.That(plots[0].GetPlottables<DataLogger>().Single().IsVisible, Is.False);
            Assert.That(plots[1].Axes.Left.IsVisible, Is.True);
        });
    }

    [Test]
    public void FastVisibilityToggleRefreshesTickAlignmentWhenSeriesIsShownAgain()
    {
        var control = new ChartWorkspaceControl();
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ChartWorkspaceControl_Loaded",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { control, new RoutedEventArgs() });
        var first = Source(0x100, "Vehicle", "VoltageA", new[] { 10d, 12.5d, 15d });
        var second = Source(0x101, "Vehicle", "Current", new[] { -10d, 0d, 10d });
        control.SetSources(new[] { first, second });
        var controller = GetField<ChartWorkspaceController>(control, "_controller");
        controller.ToggleDedicatedYAxis(first.Key);
        controller.ToggleDedicatedYAxis(second.Key);
        controller.SetYAxisTickReference(first.Key);
        controller.SetYAxisTickAlignment(first.Key, 12.5d, 0.5d, true);
        controller.SetYAxisTickAlignment(second.Key, 0d, 10d, true);
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "RefreshSignalItems",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { false });
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "RenderCurrentViewport",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { false, false });
        var item = GetField<ObservableCollection<ChartSignalValueItem>>(
                control,
                "_signalItems")
            .Single(item => item.Key.Equals(first.Key));

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ToggleSignalVisibility",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { item });
        item = GetField<ObservableCollection<ChartSignalValueItem>>(
                control,
                "_signalItems")
            .Single(item => item.Key.Equals(first.Key));
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "ToggleSignalVisibility",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { item });
        var adapter = GetField<ScottPlotChartAdapter>(control, "_adapter");

        Assert.That(GetMajorTickPositions(GetOverlayAxis(adapter, first.Key)), Does.Contain(12.5d));
    }

    [Test]
    public void OverlaySeriesUsePhysicalYAxisRangesAndPreserveAdjustedRanges()
    {
        var controller = new ChartWorkspaceController();
        var first = Source(0x100, "Vehicle", "Voltage", new[] { 60d, 80d });
        var second = Source(0x101, "Vehicle", "Current", new[] { -10d, 0d });
        controller.SetSources(new[] { first, second });
        controller.ToggleDedicatedYAxis(first.Key);
        controller.ToggleDedicatedYAxis(second.Key);
        var viewport = new ChartWorkspaceViewport(0, 10, 800);
        var adapter = new ScottPlotChartAdapter(new WpfPlot());

        adapter.Render(controller.BuildSnapshot(viewport), viewport);
        var initialRanges = adapter.CaptureYRanges();
        Assert.Multiple(() =>
        {
            Assert.That(initialRanges[ChartPlotKey.ForSeries(first.Key)].Min, Is.EqualTo(60d));
            Assert.That(initialRanges[ChartPlotKey.ForSeries(first.Key)].Max, Is.EqualTo(80d));
            Assert.That(initialRanges[ChartPlotKey.ForSeries(second.Key)].Min, Is.EqualTo(-10d));
            Assert.That(initialRanges[ChartPlotKey.ForSeries(second.Key)].Max, Is.EqualTo(0d));
        });

        var adjustedRanges = new Dictionary<ChartPlotKey, CoordinateRange>
        {
            [ChartPlotKey.ForSeries(first.Key)] = new(50d, 90d),
            [ChartPlotKey.ForSeries(second.Key)] = new(-20d, 5d)
        };

        adapter.Render(controller.BuildSnapshot(viewport), viewport, adjustedRanges);
        var preservedRanges = adapter.CaptureYRanges();

        Assert.Multiple(() =>
        {
            Assert.That(preservedRanges[ChartPlotKey.ForSeries(first.Key)].Min, Is.EqualTo(50d));
            Assert.That(preservedRanges[ChartPlotKey.ForSeries(first.Key)].Max, Is.EqualTo(90d));
            Assert.That(preservedRanges[ChartPlotKey.ForSeries(second.Key)].Min, Is.EqualTo(-20d));
            Assert.That(preservedRanges[ChartPlotKey.ForSeries(second.Key)].Max, Is.EqualTo(5d));
        });
    }

    [Test]
    public void MouseLeaveKeepsLastCursorValuesInSignalPanel()
    {
        var control = new ChartWorkspaceControl();
        var source = Source(0x100, "Vehicle", "Speed", 63.125);
        control.SetSources(new[] { source });
        var sample = new ChartDisplayDataBuilder()
            .FindNearestSample(source, 0d)!;

        typeof(ChartWorkspaceControl)
            .GetMethod(
                "UpdateCursorValues",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { new[] { sample } });
        typeof(ChartWorkspaceControl)
            .GetMethod(
                "PlotControl_MouseLeave",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[]
            {
                control,
                new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            });

        var item = GetSignalItemsControl(control).Items.Cast<object>().Single();

        Assert.Multiple(() =>
        {
            Assert.That(ReadProperty(item, "ValueText"), Is.EqualTo("63.125"));
            Assert.That(
                ReadProperty(item, "TimeText"),
                Is.EqualTo(ChartTimeFormatter.FormatTimestamp(0)));
        });
    }

    private static ListBox GetSignalItemsControl(ChartWorkspaceControl control)
    {
        return (ListBox)typeof(ChartWorkspaceControl)
            .GetField(
                "SignalItemsControl",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(control)!;
    }

    private static object? ReadProperty(object target, string propertyName) =>
        target.GetType().GetProperty(propertyName)!.GetValue(target);

    private static T GetField<T>(object target, string fieldName)
        where T : class
    {
        return (T)target.GetType()
            .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(target)!;
    }

    private static IYAxis GetOverlayAxis(
        ScottPlotChartAdapter adapter,
        ChartSeriesKey key)
    {
        var axesBySeries = (System.Collections.IDictionary)typeof(ScottPlotChartAdapter)
            .GetField(
                "_overlayAxesBySeries",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(adapter)!;
        var entry = axesBySeries[key]!;
        var entryType = entry.GetType();
        var axisField =
            entryType.GetField("Axis") ??
            entryType.GetField("Item2");
        if (axisField is not null)
        {
            return (IYAxis)axisField.GetValue(entry)!;
        }

        var axisProperty =
            entryType.GetProperty("Axis") ??
            entryType.GetProperty("Item2");
        return (IYAxis)axisProperty!.GetValue(entry)!;
    }

    private static ChartSignalValueItem[] GetTickAlignmentItems(ChartWorkspaceControl control) =>
        ((System.Collections.IEnumerable)GetField<ListBox>(
                control,
                "YAxisTickAlignmentItemsControl").ItemsSource)
        .Cast<ChartSignalValueItem>()
        .ToArray();

    private static double[] GetMajorTickPositions(IAxis axis)
    {
        return axis.TickGenerator.Ticks
            .Where(tick => tick.IsMajor)
            .Select(tick => tick.Position)
            .ToArray();
    }

    private static object? FindField(object target, string fieldName)
    {
        return target.GetType()
            .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(target);
    }

    private static void AssertStackedAlignment(
        ScottPlotChartAdapter adapter,
        WpfPlot plotControl,
        ChartWorkspaceController controller,
        double cursorTime)
    {
        plotControl.Multiplot.Render(1200, 800);
        adapter.ShowCursor(
            cursorTime,
            controller.GetCursorSamples(cursorTime),
            adapter.Plots[0],
            5);
        plotControl.Multiplot.Render(1200, 800);

        var dataRects = adapter.Plots
            .Select(plot => plot.LastRender.DataRect)
            .ToArray();
        var cursorPixels = adapter.Plots
            .Select(plot =>
            {
                var crosshair = plot.GetPlottables<ScottPlot.Plottables.Crosshair>()
                    .Single();
                return plot.GetPixel(new Coordinates(crosshair.X, 0)).X;
            })
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(
                dataRects.Max(rect => rect.Left) - dataRects.Min(rect => rect.Left),
                Is.LessThanOrEqualTo(1));
            Assert.That(
                dataRects.Max(rect => rect.Right) - dataRects.Min(rect => rect.Right),
                Is.LessThanOrEqualTo(1));
            Assert.That(
                cursorPixels.Max() - cursorPixels.Min(),
                Is.LessThanOrEqualTo(1));
            Assert.That(dataRects[0].Left, Is.LessThan(100));
            Assert.That(
                adapter.Plots
                    .Take(adapter.Plots.Count - 1)
                    .All(plot => !plot.Axes.Bottom.TickLabelStyle.IsVisible),
                Is.True);
            Assert.That(
                adapter.Plots[^1].Axes.Bottom.TickLabelStyle.IsVisible,
                Is.True);
            Assert.That(
                adapter.Plots.All(plot => !plot.Axes.Title.IsVisible),
                Is.True);
        });
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(
                directory.FullName,
                "code",
                "CANDataAnalyse.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }

    private static ChartSeriesSource Source(
        uint messageId,
        string messageName,
        string signalName,
        double value)
    {
        return Source(messageId, messageName, signalName, new[] { value });
    }

    private static ChartSeriesSource Source(
        uint messageId,
        string messageName,
        string signalName,
        IReadOnlyList<double> values)
    {
        var timestamps = values.Count == 1
            ? new[] { 0d }
            : Enumerable.Range(0, values.Count)
                .Select(index => index * 10d / (values.Count - 1))
                .ToArray();
        return Source(messageId, messageName, signalName, timestamps, values);
    }

    private static ChartSeriesSource Source(
        uint messageId,
        string messageName,
        string signalName,
        IReadOnlyList<double> timestamps,
        IReadOnlyList<double> values)
    {
        var selected = new SelectedSignal(
            messageId,
            CanFrameFormat.Standard,
            messageName,
            signalName,
            "state",
            "#2563EB",
            true);
        return new ChartSeriesSource(
            new SignalTimeSeries(selected, timestamps, values));
    }
}
