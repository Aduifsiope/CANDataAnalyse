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

    private static ChartSeriesSource Source(
        uint messageId,
        string messageName,
        string signalName,
        double value)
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
            new SignalTimeSeries(selected, new[] { 0d }, new[] { value }));
    }
}
