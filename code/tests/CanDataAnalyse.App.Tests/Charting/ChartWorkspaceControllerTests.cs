using CanDataAnalyse.App.Charting;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;
using ScottPlot;

namespace CanDataAnalyse.App.Tests.Charting;

public sealed class ChartWorkspaceControllerTests
{
    [Test]
    public void DefaultTickAlignmentScalesValueAndStepToSubUnitRange()
    {
        var controller = new ChartWorkspaceController();
        var voltage = Source(
            "CellVoltage",
            "V",
            new[] { 0d, 1d, 2d },
            new[] { 3.5d, 3.61d, 3.7d });
        controller.SetSources(new[] { voltage });

        controller.SetYAxisTickReference(voltage.Key);
        var alignment = controller
            .BuildSnapshot(new ChartWorkspaceViewport(0d, 2d, 800))
            .YAxisTickAlignments[voltage.Key];

        Assert.Multiple(() =>
        {
            Assert.That(alignment.Value, Is.EqualTo(3.6d).Within(1e-12));
            Assert.That(alignment.Step, Is.EqualTo(0.025d).Within(1e-12));
        });
    }

    [Test]
    public void TickAlignmentRejectsInvalidValues()
    {
        var key = Source("Voltage", "V", new[] { 0d }, new[] { 12.5d }).Key;

        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentException>(
                () => new ChartYAxisTickAlignment(key, double.NaN, 0.5d, true, true));
            Assert.Throws<ArgumentException>(
                () => new ChartYAxisTickAlignment(key, 12.5d, double.PositiveInfinity, true, true));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => new ChartYAxisTickAlignment(key, 12.5d, 0d, true, true));
        });
    }

    [Test]
    public void RenderSnapshotCarriesTickAlignmentState()
    {
        var key = Source("Voltage", "V", new[] { 0d }, new[] { 12.5d }).Key;
        var alignment = new ChartYAxisTickAlignment(key, 12.5d, 0.5d, true, true);

        var snapshot = new ChartRenderSnapshot(
            ChartDisplayMode.Overlay,
            Array.Empty<ChartDisplaySeries>(),
            Array.Empty<ChartSeriesDiagnostic>(),
            0,
            sharedXAxis: false,
            hasInconsistentUnits: false,
            yAxisTickAlignments: new Dictionary<ChartSeriesKey, ChartYAxisTickAlignment>
            {
                [key] = alignment
            });

        Assert.That(snapshot.YAxisTickAlignments[key], Is.EqualTo(alignment));
    }

    [Test]
    public void TickAlignmentCanChooseReferenceAndParticipants()
    {
        var controller = new ChartWorkspaceController();
        var voltage = Source("Voltage", "V", new[] { 0d, 1d }, new[] { 12d, 13d });
        var current = Source(
            "Current",
            "A",
            new[] { 0d, 1d },
            new[] { -1d, 1d },
            messageId: 0x200,
            messageName: "CurrentMessage");
        controller.SetSources(new[] { voltage, current });

        controller.SetYAxisTickReference(voltage.Key);
        controller.SetYAxisTickAlignment(voltage.Key, 12.5d, 0.5d, true);
        controller.SetYAxisTickAlignment(current.Key, 0d, 10d, true);

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 1d, 800));

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.YAxisTickAlignments[voltage.Key].IsReference, Is.True);
            Assert.That(snapshot.YAxisTickAlignments[voltage.Key].IsParticipant, Is.True);
            Assert.That(snapshot.YAxisTickAlignments[current.Key].Value, Is.EqualTo(0d));
            Assert.That(snapshot.YAxisTickAlignments[current.Key].Step, Is.EqualTo(10d));
            Assert.That(snapshot.YAxisTickAlignments[current.Key].IsParticipant, Is.True);
        });
    }

    [Test]
    public void TickReferenceSelectionDoesNotParticipateUntilApplied()
    {
        var controller = new ChartWorkspaceController();
        var voltage = Source("Voltage", "V", new[] { 0d, 1d }, new[] { 12d, 13d });
        controller.SetSources(new[] { voltage });

        controller.SetYAxisTickReference(voltage.Key);
        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 1d, 800));

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.YAxisTickAlignments[voltage.Key].IsReference, Is.True);
            Assert.That(snapshot.YAxisTickAlignments[voltage.Key].IsParticipant, Is.False);
        });
    }

    [Test]
    public void TickAlignmentIsOverlayOnly()
    {
        var controller = new ChartWorkspaceController();
        var voltage = Source("Voltage", "V", new[] { 0d, 1d }, new[] { 12d, 13d });
        controller.SetSources(new[] { voltage });

        controller.SetYAxisTickReference(voltage.Key);
        controller.SetYAxisTickAlignment(voltage.Key, 12.5d, 0.5d, true);
        controller.SetMode(ChartDisplayMode.StackedSignals);

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 1d, 800));

        Assert.That(snapshot.YAxisTickAlignments, Is.Empty);
    }

    [Test]
    public void ResetAllYAxisRangesClearsTickAlignment()
    {
        var controller = new ChartWorkspaceController();
        var voltage = Source("Voltage", "V", new[] { 0d, 1d }, new[] { 12d, 13d });
        controller.SetSources(new[] { voltage });

        controller.SetYAxisTickReference(voltage.Key);
        controller.SetYAxisTickAlignment(voltage.Key, 12.5d, 0.5d, true);
        controller.ResetAllYAxisRanges();

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 1d, 800));

        Assert.That(snapshot.YAxisTickAlignments.Values.Any(item => item.IsParticipant), Is.False);
    }

    [Test]
    public void PreservedMouseYRangeRemovesSignalFromTickAlignment()
    {
        var controller = new ChartWorkspaceController();
        var voltage = Source("Voltage", "V", new[] { 0d, 1d }, new[] { 12d, 13d });
        controller.SetSources(new[] { voltage });

        controller.SetYAxisTickReference(voltage.Key);
        controller.SetYAxisTickAlignment(voltage.Key, 12.5d, 0.5d, true);
        controller.ApplyPreservedYAxisRanges(new Dictionary<ChartPlotKey, CoordinateRange>
        {
            [ChartPlotKey.ForSeries(voltage.Key)] = new(10d, 20d)
        });

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 1d, 800));

        Assert.That(snapshot.YAxisTickAlignments[voltage.Key].IsParticipant, Is.False);
    }

    [Test]
    public void FitYAxisToViewportRemovesVisibleSignalFromTickAlignment()
    {
        var controller = new ChartWorkspaceController();
        var voltage = Source("Voltage", "V", new[] { 0d, 1d, 2d }, new[] { 10d, 12.5d, 20d });
        controller.SetSources(new[] { voltage });

        controller.SetYAxisTickReference(voltage.Key);
        controller.SetYAxisTickAlignment(voltage.Key, 12.5d, 0.5d, true);
        controller.FitYAxisToViewport(new ChartWorkspaceViewport(0d, 2d, 800));

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 2d, 800));

        Assert.That(snapshot.YAxisTickAlignments[voltage.Key].IsParticipant, Is.False);
    }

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
    public void FollowLatestViewportUsesSelectedWindowAtSeriesEnd()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source("Speed", "km/h", new[] { 0d, 50d, 100d }, new[] { 1d, 2d, 3d })
        });

        var viewport = controller.GetFollowLatestViewport(
            TimeSpan.FromSeconds(60),
            pixelWidth: 640);

        Assert.Multiple(() =>
        {
            Assert.That(viewport.StartSeconds, Is.EqualTo(40d));
            Assert.That(viewport.EndSeconds, Is.EqualTo(100d));
            Assert.That(viewport.PixelWidth, Is.EqualTo(640));
        });
    }

    [Test]
    public void FollowLatestViewportUsesFullRangeUntilSeriesExceedsSelectedWindow()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source("Speed", "km/h", new[] { 0d, 4d, 11.8d }, new[] { 1d, 2d, 3d })
        });

        var viewport = controller.GetFollowLatestViewport(
            TimeSpan.FromSeconds(60),
            pixelWidth: 640);

        Assert.Multiple(() =>
        {
            Assert.That(viewport.StartSeconds, Is.EqualTo(0d));
            Assert.That(viewport.EndSeconds, Is.EqualTo(11.8d));
            Assert.That(viewport.PixelWidth, Is.EqualTo(640));
        });
    }

    [Test]
    public void SnapshotKeepsFullSeriesDataWhenViewportIsNarrow()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(
                "Speed",
                "km/h",
                new[] { 0d, 10d, 20d, 30d },
                new[] { 0d, 10d, 20d, 30d })
        });

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(12, 18, 800));

        Assert.That(
            snapshot.Series.Single().RealTimes,
            Is.EqualTo(new[] { 0d, 10d, 20d, 30d }));
    }

    [Test]
    public void SnapshotKeepsDenseSeriesDataForScottPlotRendering()
    {
        var timestamps = Enumerable.Range(0, 1_000)
            .Select(index => (double)index)
            .ToArray();
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(
                "Speed",
                "km/h",
                timestamps,
                timestamps)
        });

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(400, 410, 100));

        Assert.That(snapshot.Series.Single().RealTimes, Has.Count.EqualTo(1_000));
    }

    [Test]
    public void SnapshotKeepsSeriesBeyondLegacyDisplayCap()
    {
        const int count = 500_001;
        var timestamps = Enumerable.Range(0, count)
            .Select(index => (double)index)
            .ToArray();
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(
                "Speed",
                "km/h",
                timestamps,
                timestamps)
        });

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, count - 1, 800));

        Assert.That(snapshot.Series.Single().RealTimes, Has.Count.EqualTo(count));
    }

    [Test]
    public void SnapshotDoesNotExpandDenseSeriesIntoSyntheticStepPoints()
    {
        var timestamps = Enumerable.Range(0, 100_000)
            .Select(index => (double)index)
            .ToArray();
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(
                "Speed",
                "km/h",
                timestamps,
                timestamps)
        });

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 100_000, 800));

        Assert.That(snapshot.Series.Single().LineTimes, Has.Count.EqualTo(100_000));
    }

    [Test]
    public void SnapshotKeepsLongGapBrokenAcrossViewportChanges()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[]
        {
            Source(
                "Intermittent",
                "V",
                new[] { 0d, 1d, 10d, 11d },
                new[] { 10d, 11d, 20d, 21d })
        });

        var wide = controller.BuildSnapshot(new ChartWorkspaceViewport(0d, 11d, 800));
        var zoomed = controller.BuildSnapshot(new ChartWorkspaceViewport(2d, 9d, 800));

        Assert.Multiple(() =>
        {
            Assert.That(wide.Series.Single().LineValues.Any(double.IsNaN), Is.True);
            Assert.That(zoomed.Series.Single().LineValues.Any(double.IsNaN), Is.True);
            Assert.That(wide.Series.Single().LineTimes.All(double.IsFinite), Is.True);
            Assert.That(zoomed.Series.Single().LineTimes.All(double.IsFinite), Is.True);
            Assert.That(IsNonDecreasing(wide.Series.Single().LineTimes), Is.True);
            Assert.That(IsNonDecreasing(zoomed.Series.Single().LineTimes), Is.True);
        });
    }

    [Test]
    public void LatestSamplesUseLatestVisibleRealPoint()
    {
        var controller = new ChartWorkspaceController();
        var visible = Source("Voltage", "V", new[] { 0d, 1d, 2d }, new[] { 10d, 11d, 12d });
        var hidden = Source("Current", "A", new[] { 0d, 1d }, new[] { 3d, 4d });
        controller.SetSources(new[] { visible, hidden });
        controller.ToggleVisibility(hidden.Key);

        var samples = controller.GetLatestSamples();

        Assert.Multiple(() =>
        {
            Assert.That(samples, Has.Count.EqualTo(1));
            Assert.That(samples[0].Source.Key, Is.EqualTo(visible.Key));
            Assert.That(samples[0].TimestampSeconds, Is.EqualTo(2d));
            Assert.That(samples[0].Value, Is.EqualTo(12d));
            Assert.That(samples[0].ValueText, Is.EqualTo("12"));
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

    [Test]
    public void ManualYAxisRangeIsStoredPerSignalKeyAndValidated()
    {
        var controller = new ChartWorkspaceController();
        var first = Source(
            "State",
            "state",
            new[] { 0d, 1d },
            new[] { 1d, 2d },
            messageId: 0x100,
            messageName: "First");
        var second = Source(
            "State",
            "state",
            new[] { 0d, 1d },
            new[] { 10d, 20d },
            messageId: 0x200,
            messageName: "Second");
        controller.SetSources(new[] { first, second });

        controller.SetManualYAxisRange(first.Key, -5, 5);

        Assert.Multiple(() =>
        {
            Assert.That(
                controller.GetYAxisRange(first.Key).Mode,
                Is.EqualTo(ChartYAxisRangeMode.Manual));
            Assert.That(controller.GetYAxisRange(first.Key).Minimum, Is.EqualTo(-5));
            Assert.That(controller.GetYAxisRange(first.Key).Maximum, Is.EqualTo(5));
            Assert.That(
                controller.GetYAxisRange(second.Key).Mode,
                Is.EqualTo(ChartYAxisRangeMode.Auto));
            Assert.That(() => controller.SetManualYAxisRange(first.Key, 5, 5), Throws.ArgumentException);
            Assert.That(() => controller.SetManualYAxisRange(first.Key, double.NaN, 5), Throws.ArgumentException);
        });
    }

    [Test]
    public void FitYAxisToViewportUsesOnlyVisibleSamplesInsideCurrentXRange()
    {
        var controller = new ChartWorkspaceController();
        var source = Source(
            "Voltage",
            "V",
            new[] { 0d, 1d, 2d, 3d },
            new[] { -100d, 10d, 20d, 100d });
        controller.SetSources(new[] { source });
        controller.SetManualYAxisRange(source.Key, -200, 200);

        controller.FitYAxisToViewport(new ChartWorkspaceViewport(0.5, 2.5, 800));

        var range = controller.GetYAxisRange(source.Key);
        Assert.Multiple(() =>
        {
            Assert.That(range.Mode, Is.EqualTo(ChartYAxisRangeMode.Manual));
            Assert.That(range.Minimum, Is.EqualTo(10d));
            Assert.That(range.Maximum, Is.EqualTo(20d));
        });
    }

    [Test]
    public void FitYAxisToViewportUsesRetainedOnlineSamplesInsteadOfRepresentativePoint()
    {
        var controller = new ChartWorkspaceController();
        var representative = Source("Voltage", "V", new[] { 100d }, new[] { 20d });
        var retained = Source(
            "Voltage",
            "V",
            new[] { 0d, 50d, 100d },
            new[] { -100d, 100d, 20d });
        controller.SetSources(new[] { representative });
        controller.ReadSourceProvider = _ => retained;

        controller.FitYAxisToViewport(new ChartWorkspaceViewport(0d, 100d, 800));

        var range = controller.GetYAxisRange(representative.Key);
        Assert.Multiple(() =>
        {
            Assert.That(range.Minimum, Is.EqualTo(-100d));
            Assert.That(range.Maximum, Is.EqualTo(100d));
        });
    }

    [Test]
    public void CursorSamplesDoNotReuseNearestRetainedPointOutsideRetainedRange()
    {
        var controller = new ChartWorkspaceController();
        var representative = Source("Voltage", "V", new[] { 20d }, new[] { 2d });
        var retained = Source("Voltage", "V", new[] { 10d, 20d }, new[] { 1d, 2d });
        controller.SetSources(new[] { representative });
        controller.ReadSourceProvider = _ => retained;

        var measurement = controller.GetDualCursorMeasurement(5d, 15d);

        Assert.Multiple(() =>
        {
            Assert.That(measurement.Series.Single().CursorA, Is.Null);
            Assert.That(measurement.Series.Single().CursorB, Is.Not.Null);
            Assert.That(controller.GetCursorSamples(5d), Has.Count.EqualTo(1),
                "Hover readout keeps its existing nearest-sample behavior.");
        });
    }

    [Test]
    public void FollowSnapshotCanUseViewportAutomaticYAxisWithoutChangingManualState()
    {
        var controller = new ChartWorkspaceController();
        var autoSource = Source(
            "Voltage",
            "V",
            new[] { 0d, 80d, 100d },
            new[] { -100d, 10d, 20d });
        var manualSource = Source(
            "Current",
            "A",
            new[] { 0d, 80d, 100d },
            new[] { -100d, 10d, 20d },
            messageId: 0x200,
            messageName: "CurrentMessage");
        controller.SetSources(new[] { autoSource, manualSource });
        controller.SetManualYAxisRange(manualSource.Key, -5, 5);

        var snapshot = controller.BuildSnapshot(
            new ChartWorkspaceViewport(70d, 100d, 800),
            fitAutoYAxisToViewport: true);

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.YAxisRanges[autoSource.Key].Mode, Is.EqualTo(ChartYAxisRangeMode.Auto));
            Assert.That(snapshot.YAxisRanges[autoSource.Key].Minimum, Is.EqualTo(10d));
            Assert.That(snapshot.YAxisRanges[autoSource.Key].Maximum, Is.EqualTo(20d));
            Assert.That(snapshot.YAxisRanges[manualSource.Key].Mode, Is.EqualTo(ChartYAxisRangeMode.Manual));
            Assert.That(snapshot.YAxisRanges[manualSource.Key].Minimum, Is.EqualTo(-5d));
            Assert.That(snapshot.YAxisRanges[manualSource.Key].Maximum, Is.EqualTo(5d));
            Assert.That(controller.GetYAxisRange(autoSource.Key).Minimum, Is.EqualTo(-100d));
        });
    }

    [Test]
    public void FollowSnapshotCanOverrideManualYAxisRangeForCurrentWindow()
    {
        var controller = new ChartWorkspaceController();
        var source = Source(
            "Voltage",
            "V",
            new[] { 0d, 80d, 100d },
            new[] { -100d, 10d, 20d });
        controller.SetSources(new[] { source });
        controller.SetManualYAxisRange(source.Key, -200, 200);

        var snapshot = controller.BuildSnapshot(
            new ChartWorkspaceViewport(70d, 100d, 800),
            fitAutoYAxisToViewport: true,
            overrideManualYAxisRanges: true);

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.YAxisRanges[source.Key].Mode, Is.EqualTo(ChartYAxisRangeMode.Auto));
            Assert.That(snapshot.YAxisRanges[source.Key].Minimum, Is.EqualTo(10d));
            Assert.That(snapshot.YAxisRanges[source.Key].Maximum, Is.EqualTo(20d));
            Assert.That(controller.GetYAxisRange(source.Key).Mode, Is.EqualTo(ChartYAxisRangeMode.Manual));
        });
    }

    [Test]
    public void ResetAllYAxisRangesRestoresAutomaticFullDataRanges()
    {
        var controller = new ChartWorkspaceController();
        var source = Source(
            "Voltage",
            "V",
            new[] { 0d, 1d },
            new[] { 10d, 20d });
        controller.SetSources(new[] { source });
        controller.SetManualYAxisRange(source.Key, 0, 1);

        controller.ResetAllYAxisRanges();
        var range = controller.GetYAxisRange(source.Key);

        Assert.Multiple(() =>
        {
            Assert.That(range.Mode, Is.EqualTo(ChartYAxisRangeMode.Auto));
            Assert.That(range.Minimum, Is.EqualTo(10d));
            Assert.That(range.Maximum, Is.EqualTo(20d));
        });
    }

    [Test]
    public void PreservedYAxisRangesMarkChangedRangesAsManual()
    {
        var controller = new ChartWorkspaceController();
        var voltage = Source("Voltage", "V", new[] { 0d, 1d }, new[] { 60d, 80d });
        var current = Source(
            "Current",
            "A",
            new[] { 0d, 1d },
            new[] { -10d, 0d },
            messageId: 0x101);
        controller.SetSources(new[] { voltage, current });

        controller.ApplyPreservedYAxisRanges(new Dictionary<ChartPlotKey, CoordinateRange>
        {
            [ChartPlotKey.ForSeries(voltage.Key)] = new(60d, 80d),
            [ChartPlotKey.ForSeries(current.Key)] = new(-20d, 5d)
        });

        Assert.Multiple(() =>
        {
            Assert.That(controller.GetYAxisRange(voltage.Key).Mode, Is.EqualTo(ChartYAxisRangeMode.Auto));
            Assert.That(controller.GetYAxisRange(current.Key).Mode, Is.EqualTo(ChartYAxisRangeMode.Manual));
            Assert.That(controller.GetYAxisRange(current.Key).Minimum, Is.EqualTo(-20d));
            Assert.That(controller.GetYAxisRange(current.Key).Maximum, Is.EqualTo(5d));
        });
    }

    [Test]
    public void OverlaySnapshotCarriesPerSeriesYAxisRangesAndVisibleAxes()
    {
        var controller = new ChartWorkspaceController();
        var first = Source("Voltage", "V", new[] { 0d, 1d }, new[] { 10d, 20d });
        var second = Source("Current", "A", new[] { 0d, 1d }, new[] { -2d, 2d });
        controller.SetSources(new[] { first, second });
        controller.SetManualYAxisRange(second.Key, -5, 5);
        var toggled = controller.ToggleDedicatedYAxis(second.Key);

        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        Assert.Multiple(() =>
        {
            Assert.That(toggled, Is.True);
            Assert.That(snapshot.YAxisRanges[first.Key].Minimum, Is.EqualTo(10d));
            Assert.That(snapshot.YAxisRanges[first.Key].Maximum, Is.EqualTo(20d));
            Assert.That(snapshot.YAxisRanges[second.Key].Minimum, Is.EqualTo(-5d));
            Assert.That(snapshot.YAxisRanges[second.Key].Maximum, Is.EqualTo(5d));
            Assert.That(snapshot.VisibleYAxisKeys, Is.EqualTo(new[] { second.Key }));
        });
    }

    [Test]
    public void DedicatedYAxisToggleMaintainsMultipleAxesAndRejectsFifthAxis()
    {
        var controller = new ChartWorkspaceController();
        var sources = Enumerable.Range(0, 5)
            .Select(index => Source(
                $"S{index}",
                "V",
                new[] { 0d, 1d },
                new[] { index + 1d, index + 2d },
                messageId: (uint)(0x100 + index)))
            .ToArray();
        controller.SetSources(sources);

        var firstFourResults = sources.Take(4)
            .Select(source => controller.ToggleDedicatedYAxis(source.Key))
            .ToArray();
        var rejected = controller.ToggleDedicatedYAxis(sources[4].Key);
        var rejectedMessage = controller.LastYAxisToggleError;
        var rejectedSnapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        var removed = controller.ToggleDedicatedYAxis(sources[1].Key);
        var addedAfterRemoval = controller.ToggleDedicatedYAxis(sources[4].Key);
        var finalSnapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        Assert.Multiple(() =>
        {
            Assert.That(firstFourResults, Is.All.True);
            Assert.That(rejected, Is.False);
            Assert.That(rejectedMessage, Does.Contain("最多显示 4 根 Y 轴"));
            Assert.That(
                rejectedSnapshot.VisibleYAxisKeys,
                Is.EqualTo(sources.Take(4).Select(source => source.Key).ToArray()));
            Assert.That(removed, Is.True);
            Assert.That(addedAfterRemoval, Is.True);
            Assert.That(finalSnapshot.VisibleYAxisKeys, Does.Not.Contain(sources[1].Key));
            Assert.That(finalSnapshot.VisibleYAxisKeys, Does.Contain(sources[4].Key));
        });
    }

    [Test]
    public void HiddenSeriesYAxisDoesNotConsumeVisibleAxisQuota()
    {
        var controller = new ChartWorkspaceController();
        var sources = Enumerable.Range(0, 5)
            .Select(index => Source(
                $"S{index}",
                "V",
                new[] { 0d, 1d },
                new[] { index + 1d, index + 2d },
                messageId: (uint)(0x100 + index)))
            .ToArray();
        controller.SetSources(sources);
        foreach (var source in sources.Take(4))
        {
            Assert.That(controller.ToggleDedicatedYAxis(source.Key), Is.True);
        }

        controller.ToggleVisibility(sources[1].Key);
        var addedVisibleAxis = controller.ToggleDedicatedYAxis(sources[4].Key);
        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        Assert.Multiple(() =>
        {
            Assert.That(addedVisibleAxis, Is.True);
            Assert.That(snapshot.VisibleYAxisKeys, Has.Count.EqualTo(4));
            Assert.That(snapshot.VisibleYAxisKeys, Does.Not.Contain(sources[1].Key));
            Assert.That(snapshot.VisibleYAxisKeys, Does.Contain(sources[4].Key));
        });
    }

    [Test]
    public void LineWidthIsStoredPerSignalAndResetsWithSources()
    {
        var controller = new ChartWorkspaceController();
        var first = Source("Voltage", "V", new[] { 0d, 1d }, new[] { 10d, 20d });
        var second = Source(
            "Current",
            "A",
            new[] { 0d, 1d },
            new[] { -1d, 1d },
            messageId: 0x200,
            messageName: "CurrentMessage");
        controller.SetSources(new[] { first, second });

        controller.SetLineWidth(first.Key, 3d);
        controller.ToggleVisibility(first.Key);
        controller.ToggleVisibility(first.Key);
        var snapshot = controller.BuildSnapshot(new ChartWorkspaceViewport(0, 1, 800));

        controller.SetSources(new[] { first, second });

        Assert.Multiple(() =>
        {
            Assert.That(controller.GetLineWidth(first.Key), Is.EqualTo(1.5d));
            Assert.That(controller.GetLineWidth(second.Key), Is.EqualTo(1.5d));
            Assert.That(snapshot.LineWidths[first.Key], Is.EqualTo(3d));
            Assert.That(snapshot.LineWidths[second.Key], Is.EqualTo(1.5d));
            Assert.That(() => controller.SetLineWidth(first.Key, 0.49d), Throws.ArgumentException);
            Assert.That(() => controller.SetLineWidth(first.Key, 6.01d), Throws.ArgumentException);
            Assert.That(() => controller.SetLineWidth(first.Key, double.NaN), Throws.ArgumentException);
        });
    }

    [Test]
    public void DualCursorMeasurementUsesUnifiedTimesAndPerSeriesNearestSamples()
    {
        var controller = new ChartWorkspaceController();
        controller.SetSources(new[] {
            Source("Voltage", "V", new[] { 0d, 10d }, new[] { 1d, 4d }),
            Source("Current", "A", new[] { 2d, 8d }, new[] { 10d, 14d })
        });

        var measurement = controller.GetDualCursorMeasurement(3d, 7d);

        Assert.Multiple(() =>
        {
            Assert.That(measurement.HasBothCursors, Is.True);
            Assert.That(measurement.DeltaTimeSeconds, Is.EqualTo(4d));
            Assert.That(measurement.DeltaTimeText, Is.EqualTo("00:00:04.000"));
            Assert.That(measurement.Series, Has.Count.EqualTo(2));
            Assert.That(measurement.Series[0].DeltaValue, Is.EqualTo(3d));
            Assert.That(measurement.Series[1].DeltaValue, Is.EqualTo(4d));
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

    private static bool IsNonDecreasing(IReadOnlyList<double> values)
    {
        for (var index = 1; index < values.Count; index++)
        {
            if (values[index] < values[index - 1])
            {
                return false;
            }
        }

        return true;
    }
}
