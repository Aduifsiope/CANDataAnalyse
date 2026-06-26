using System.Reflection;
using System.Threading;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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

    [Test]
    public void AdapterCanToggleRealPointMarkersWithoutRebuildingPlot()
    {
        var plotControl = new WpfPlot();
        var adapter = new ScottPlotChartAdapter(plotControl);
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(
                0x100,
                "Message",
                "Signal",
                Enumerable.Range(0, 100)
                    .Select(index => (double)index)
                    .ToArray())
        });
        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 99, 800));
        adapter.Render(snapshot, new ChartWorkspaceViewport(0, 99, 800));
        var plot = adapter.Plots.Single();
        var marker = plot.GetPlottables<Scatter>().Single(plottable => plottable.MarkerSize > 0);
        Assert.That(marker.IsVisible, Is.False);

        adapter.UpdateMarkerVisibility(new ChartWorkspaceViewport(10, 12, 800));

        Assert.Multiple(() =>
        {
            Assert.That(marker.IsVisible, Is.True);
            Assert.That(plot.GetPlottables<Scatter>().Single(plottable => plottable.MarkerSize > 0), Is.SameAs(marker));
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
            Assert.That(ReadProperty(item, "TimeText"), Is.EqualTo("00:00:10.000"));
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
                    .All(line => line.IsVisible),
                Is.True);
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
            Assert.That(ReadProperty(item, "TimeText"), Is.EqualTo("00:00:00.000"));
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
