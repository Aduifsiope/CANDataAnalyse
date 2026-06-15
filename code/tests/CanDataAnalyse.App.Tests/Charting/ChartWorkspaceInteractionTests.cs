using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;
using ScottPlot;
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
    public void LeftButtonReleaseSchedulesViewportRefresh()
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

        Assert.That(timer.IsEnabled, Is.True);
        timer.Stop();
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
        var selected = new SelectedSignal(
            messageId,
            CanFrameFormat.Standard,
            messageName,
            signalName,
            "state",
            "#2563EB",
            true);
        var timestamps = values.Count == 1
            ? new[] { 0d }
            : Enumerable.Range(0, values.Count)
                .Select(index => index * 10d / (values.Count - 1))
                .ToArray();
        return new ChartSeriesSource(
            new SignalTimeSeries(selected, timestamps, values));
    }
}
