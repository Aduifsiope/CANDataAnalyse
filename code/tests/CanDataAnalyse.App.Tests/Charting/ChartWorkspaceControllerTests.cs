using CanDataAnalyse.App.Charting;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.App.Tests.Charting;

public sealed class ChartWorkspaceControllerTests
{
    [Test]
    public void OverlaySnapshotUsesOnePlotAndReportsInconsistentUnits()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source("Voltage", "V", new[] { 0d, 1d }, new[] { 10d, 11d }),
            Source("Current", "A", new[] { 0d, 1d }, new[] { 1d, 2d })
        });

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Mode, Is.EqualTo(ChartDisplayMode.Overlay));
            Assert.That(snapshot.PlotCount, Is.EqualTo(1));
            Assert.That(snapshot.SharedXAxis, Is.False);
            Assert.That(snapshot.HasInconsistentUnits, Is.True);
            Assert.That(snapshot.Series, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void StackedSnapshotUsesOnePlotPerVisibleSeriesAndSharedXAxis()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source("A", "V", new[] { 0d }, new[] { 1d }),
            Source("B", "V", new[] { 0d }, new[] { 2d })
        });

        controller.SetMode(ChartDisplayMode.StackedSignals);
        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.PlotCount, Is.EqualTo(2));
            Assert.That(snapshot.SharedXAxis, Is.True);
            Assert.That(snapshot.Series.Select(series => series.Source.Series.Signal.SignalName),
                Is.EqualTo(new[] { "A", "B" }));
        });
    }

    [Test]
    public void VisibilityPersistsAcrossModeSwitches()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source("A", "V", new[] { 0d }, new[] { 1d }),
            Source("B", "V", new[] { 0d }, new[] { 2d })
        });

        controller.ToggleVisibility(controller.LegendItems.Single(item => item.SignalName == "B").Key);
        controller.SetMode(ChartDisplayMode.StackedSignals);
        controller.SetMode(ChartDisplayMode.Overlay);
        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Series, Has.Count.EqualTo(1));
            Assert.That(snapshot.Series[0].Source.Series.Signal.SignalName, Is.EqualTo("A"));
            Assert.That(controller.LegendItems.Single(item => item.SignalName == "B").IsVisible, Is.False);
        });
    }

    [Test]
    public void VisibilityUsesMessageIdentityForSignalsWithSameName()
    {
        var controller = new ChartWorkspaceController();
        var first = Source(
            "State",
            "state",
            new[] { 0d, 1d },
            new[] { 1d, 2d },
            messageId: 0x100,
            messageName: "FirstMessage");
        var second = Source(
            "State",
            "state",
            new[] { 0d, 1d },
            new[] { 3d, 4d },
            messageId: 0x200,
            messageName: "SecondMessage");
        controller.SetSources(new[] { first, second });

        controller.ToggleVisibility(controller.LegendItems[0].Key);
        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        Assert.Multiple(() =>
        {
            Assert.That(controller.LegendItems, Has.Count.EqualTo(2));
            Assert.That(
                controller.LegendItems.Select(item => item.DisplayName),
                Is.EqualTo(new[] { "FirstMessage.State", "SecondMessage.State" }));
            Assert.That(controller.LegendItems[0].IsVisible, Is.False);
            Assert.That(controller.LegendItems[1].IsVisible, Is.True);
            Assert.That(snapshot.Series, Has.Count.EqualTo(1));
            Assert.That(snapshot.Series[0].Source.Series.Signal.MessageId, Is.EqualTo(0x200));
        });
    }

    [Test]
    public void ResetViewportUsesVisibleSeriesRange()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source("Hidden", "V", new[] { -10d, -5d }, new[] { 1d, 2d }),
            Source("Visible", "V", new[] { 2d, 8d }, new[] { 3d, 4d })
        });
        controller.ToggleVisibility(
            controller.LegendItems.Single(item => item.SignalName == "Hidden").Key);

        var viewport = controller.GetResetViewport(pixelWidth: 640);

        Assert.Multiple(() =>
        {
            Assert.That(viewport.StartSeconds, Is.EqualTo(2d));
            Assert.That(viewport.EndSeconds, Is.EqualTo(8d));
            Assert.That(viewport.PixelWidth, Is.EqualTo(640));
        });
    }

    [Test]
    public void FullTimeViewportUsesAllValidSourcesIncludingHiddenSeries()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source("Hidden", "V", new[] { -10d, -5d }, new[] { 1d, 2d }),
            Source("Visible", "V", new[] { 2d, 8d }, new[] { 3d, 4d })
        });
        controller.ToggleVisibility(
            controller.LegendItems.Single(item => item.SignalName == "Hidden").Key);

        var viewport = controller.GetFullTimeViewport(pixelWidth: 640);

        Assert.Multiple(() =>
        {
            Assert.That(viewport.StartSeconds, Is.EqualTo(-10d));
            Assert.That(viewport.EndSeconds, Is.EqualTo(8d));
            Assert.That(viewport.PixelWidth, Is.EqualTo(640));
        });
    }

    [Test]
    public void ChartWorkspaceDoesNotExposeSubplotCollapseState()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                typeof(ChartWorkspaceController).GetMethod("ToggleSubplotCollapsed"),
                Is.Null);
            Assert.That(typeof(ChartLegendItem).GetProperty("IsCollapsed"), Is.Null);
        });
    }

    [Test]
    public void ResetViewportIgnoresInvalidSourcesAndBuildSnapshotReportsDiagnostics()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source("Empty", "V", Array.Empty<double>(), Array.Empty<double>()),
            Source("Invalid", "V", new[] { double.NaN }, new[] { 1d }),
            Source("Visible", "V", new[] { 2d, 8d }, new[] { 3d, 4d })
        });

        var viewport = controller.GetResetViewport(pixelWidth: 640);
        var snapshot = controller.BuildSnapshot(viewport);

        Assert.Multiple(() =>
        {
            Assert.That(viewport.StartSeconds, Is.EqualTo(2d));
            Assert.That(viewport.EndSeconds, Is.EqualTo(8d));
            Assert.That(snapshot.Series, Has.Count.EqualTo(1));
            Assert.That(snapshot.Diagnostics, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void CursorSamplesOnlyVisibleSeries()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source("Hidden", "V", new[] { 0d, 2d }, new[] { 1d, 2d }),
            Source("Visible", "V", new[] { 0d, 2d }, new[] { 3d, 4d })
        });
        controller.ToggleVisibility(
            controller.LegendItems.Single(item => item.SignalName == "Hidden").Key);

        var samples = controller.GetCursorSamples(1d);

        Assert.Multiple(() =>
        {
            Assert.That(samples, Has.Count.EqualTo(1));
            Assert.That(samples[0].Source.Series.Signal.SignalName, Is.EqualTo("Visible"));
            Assert.That(samples[0].TimestampSeconds, Is.EqualTo(0d));
        });
    }

    [Test]
    public void CursorReturnsBothSignalsWhenNamesMatchAcrossMessages()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source(
                "State",
                "state",
                new[] { 0d },
                new[] { 1d },
                messageId: 0x100,
                messageName: "First"),
            Source(
                "State",
                "state",
                new[] { 0d },
                new[] { 2d },
                messageId: 0x200,
                messageName: "Second")
        });

        var samples = controller.GetCursorSamples(0);

        Assert.Multiple(() =>
        {
            Assert.That(samples, Has.Count.EqualTo(2));
            Assert.That(
                samples.Select(sample => sample.Source.Key.MessageId),
                Is.EqualTo(new uint[] { 0x100, 0x200 }));
        });
    }

    private static ChartSeriesSource Source(
        string signalName,
        string unit,
        IEnumerable<double> timestamps,
        IEnumerable<double> values,
        uint messageId = 0x100,
        string messageName = "Message")
    {
        var selected = new SelectedSignal(
            messageId,
            CanFrameFormat.Standard,
            messageName,
            signalName,
            unit,
            "#1f77b4",
            true);

        return new ChartSeriesSource(
            new SignalTimeSeries(selected, timestamps, values));
    }
}
