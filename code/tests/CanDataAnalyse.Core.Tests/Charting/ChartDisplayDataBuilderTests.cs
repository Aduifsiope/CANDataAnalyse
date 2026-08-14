using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.Core.Tests.Charting;

public sealed class ChartDisplayDataBuilderTests
{
    [Test]
    public void EmptySeriesReturnsDiagnosticWithoutDisplaySeries()
    {
        var source = Source("Empty", Array.Empty<double>(), Array.Empty<double>());

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, 10, 800));

        Assert.Multiple(() =>
        {
            Assert.That(result.Series, Is.Empty);
            Assert.That(result.Diagnostics, Has.Count.EqualTo(1));
            Assert.That(result.Diagnostics[0].Code, Is.EqualTo(ChartSeriesDiagnosticCode.EmptySeries));
            Assert.That(result.Diagnostics[0].Signal, Is.EqualTo(source.Series.Signal));
        });
    }

    [Test]
    public void SinglePointSeriesProducesDisplayAndRealPoint()
    {
        var source = Source("Single", new[] { 2d }, new[] { 7d });

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, 10, 800));

        Assert.Multiple(() =>
        {
            Assert.That(result.Diagnostics, Is.Empty);
            Assert.That(result.Series, Has.Count.EqualTo(1));
            Assert.That(result.Series[0].LineTimes, Is.EqualTo(new[] { 2d }));
            Assert.That(result.Series[0].LineValues, Is.EqualTo(new[] { 7d }));
            Assert.That(result.Series[0].RealTimes, Is.EqualTo(new[] { 2d }));
            Assert.That(result.Series[0].RealValues, Is.EqualTo(new[] { 7d }));
            Assert.That(result.Series[0].ShowMarkers, Is.True);
        });
    }

    [Test]
    public void DisplaySeriesReusesInputArraysForRenderer()
    {
        var source = Source("Arrays", new[] { 0d }, new[] { 1d });
        var lineTimes = new[] { 0d, 1d };
        var lineValues = new[] { 10d, 20d };
        var realTimes = new[] { 0d };
        var realValues = new[] { 10d };

        var series = new ChartDisplaySeries(
            source,
            lineTimes,
            lineValues,
            realTimes,
            realValues,
            showMarkers: true);

        Assert.Multiple(() =>
        {
            Assert.That(series.LineTimesArray, Is.SameAs(lineTimes));
            Assert.That(series.LineValuesArray, Is.SameAs(lineValues));
            Assert.That(series.RealTimesArray, Is.SameAs(realTimes));
            Assert.That(series.RealValuesArray, Is.SameAs(realValues));
        });
    }

    [Test]
    public void RepeatedTimestampsAreAllowed()
    {
        var source = Source("Repeated", new[] { 1d, 1d, 2d }, new[] { 10d, 11d, 12d });

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, 3, 800));

        Assert.Multiple(() =>
        {
            Assert.That(result.Diagnostics, Is.Empty);
            Assert.That(result.Series, Has.Count.EqualTo(1));
            Assert.That(result.Series[0].RealTimes, Is.EqualTo(new[] { 1d, 1d, 2d }));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public void NonFiniteInputReturnsDiagnostic(bool invalidTimestamp)
    {
        var timestamps = invalidTimestamp ? new[] { 0d, double.NaN } : new[] { 0d, 1d };
        var values = invalidTimestamp ? new[] { 1d, 2d } : new[] { 1d, double.PositiveInfinity };
        var source = Source("Invalid", timestamps, values);

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, 3, 800));

        Assert.Multiple(() =>
        {
            Assert.That(result.Series, Is.Empty);
            Assert.That(result.Diagnostics.Single().Code, Is.EqualTo(
                invalidTimestamp
                    ? ChartSeriesDiagnosticCode.NonFiniteTimestamp
                    : ChartSeriesDiagnosticCode.NonFiniteValue));
            Assert.That(result.Diagnostics.Single().Index, Is.EqualTo(1));
        });
    }

    [Test]
    public void DescendingTimeRejectsOnlyInvalidSeries()
    {
        var invalid = Source("Descending", new[] { 0d, 2d, 1d }, new[] { 1d, 2d, 3d });
        var valid = Source("Valid", new[] { 0d, 1d }, new[] { 4d, 5d });

        var result = new ChartDisplayDataBuilder().Build(
            new[] { invalid, valid },
            new ChartViewport(0, 3, 800));

        Assert.Multiple(() =>
        {
            Assert.That(result.Series.Select(series => series.Source), Is.EqualTo(new[] { valid }));
            Assert.That(result.Diagnostics.Single().Code, Is.EqualTo(
                ChartSeriesDiagnosticCode.TimeOutOfOrder));
            Assert.That(result.Diagnostics.Single().Index, Is.EqualTo(2));
        });
    }

    [Test]
    public void ViewportIncludesVisiblePointsAndOneNeighborOnEachSide()
    {
        var source = Source(
            "Viewport",
            new[] { 0d, 1d, 2d, 3d, 4d },
            new[] { 10d, 11d, 12d, 13d, 14d });

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(1.5, 2.5, 800));

        Assert.Multiple(() =>
        {
            Assert.That(result.Diagnostics, Is.Empty);
            Assert.That(result.Series[0].RealTimes, Is.EqualTo(new[] { 1d, 2d, 3d }));
            Assert.That(result.Series[0].RealValues, Is.EqualTo(new[] { 11d, 12d, 13d }));
        });
    }

    [Test]
    public void DenseSeriesIsDecimatedByPixelBucketsAndPreservesSpike()
    {
        var timestamps = Enumerable.Range(0, 1_000).Select(index => (double)index).ToArray();
        var values = Enumerable.Repeat(0d, timestamps.Length).ToArray();
        values[500] = 100;
        var source = Source("Dense", timestamps, values);

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, 999, 20));

        Assert.Multiple(() =>
        {
            Assert.That(result.Diagnostics, Is.Empty);
            Assert.That(result.Series[0].RealTimes.Count, Is.LessThanOrEqualTo(80));
            Assert.That(result.Series[0].RealValues, Does.Contain(100d));
            Assert.That(result.Series[0].RealTimes[0], Is.EqualTo(0d));
            Assert.That(result.Series[0].RealTimes[^1], Is.EqualTo(999d));
            Assert.That(result.Series[0].ShowMarkers, Is.False);
        });
    }

    [TestCase(100, true)]
    [TestCase(101, false)]
    public void MarkersRequireAboutTwelvePixelsPerVisibleSample(
        int pointCount,
        bool expected)
    {
        var timestamps = Enumerable.Range(0, pointCount)
            .Select(index => (double)index)
            .ToArray();
        var source = Source(
            "MarkerDensity",
            timestamps,
            timestamps);

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, pointCount - 1, 1200));

        Assert.That(result.Series.Single().ShowMarkers, Is.EqualTo(expected));
    }

    [Test]
    public void MillionPointDisplayOutputScalesWithPixelWidth()
    {
        var count = 1_000_000;
        var timestamps = Enumerable.Range(0, count).Select(index => index / 10d).ToArray();
        var values = timestamps.Select(time => Math.Sin(time)).ToArray();
        var source = Source("Large", timestamps, values);

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, timestamps[^1], 500));

        Assert.Multiple(() =>
        {
            Assert.That(result.Diagnostics, Is.Empty);
            Assert.That(result.Series[0].RealTimes.Count, Is.LessThanOrEqualTo(2_000));
            Assert.That(result.Series[0].ShowMarkers, Is.False);
        });
    }

    [Test]
    public void MillionPointGappedSeriesDisplayOutputScalesWithPixelWidth()
    {
        const int count = 1_000_000;
        var timestamps = Enumerable.Range(0, count)
            .Select(index => index * 3d)
            .ToArray();
        var values = Enumerable.Range(0, count)
            .Select(index => (double)(index % 100))
            .ToArray();
        var source = Source("Gapped", timestamps, values);

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, timestamps[^1], 500));

        Assert.Multiple(() =>
        {
            Assert.That(result.Diagnostics, Is.Empty);
            Assert.That(result.Series[0].RealTimes.Count, Is.LessThanOrEqualTo(2_000));
            Assert.That(result.Series[0].LineTimes.Count, Is.LessThanOrEqualTo(8_000));
            Assert.That(result.Series[0].ShowMarkers, Is.False);
        });
    }

    [TestCase(1.5)]
    [TestCase(2.0)]
    public void GapAtMostTwoSecondsUsesPreviousValueHold(double nextTime)
    {
        var source = Source("Hold", new[] { 0d, nextTime }, new[] { 10d, 20d });

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, nextTime, 800));

        Assert.Multiple(() =>
        {
            Assert.That(result.Series[0].LineTimes, Is.EqualTo(
                new[] { 0d, nextTime }));
            Assert.That(result.Series[0].LineValues, Is.EqualTo(
                new[] { 10d, 20d }));
            Assert.That(result.Series[0].RealTimes, Is.EqualTo(
                new[] { 0d, nextTime }));
        });
    }

    [Test]
    public void DenseUngappedSeriesDoesNotExpandIntoSyntheticStepPoints()
    {
        var timestamps = Enumerable.Range(0, 100_000)
            .Select(index => (double)index)
            .ToArray();
        var source = Source("Dense", timestamps, timestamps);

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, timestamps[^1], timestamps.Length));

        Assert.That(result.Series.Single().LineTimes, Has.Count.EqualTo(timestamps.Length));
    }

    [Test]
    public void GapOverTwoSecondsEndsHoldAndInsertsBreak()
    {
        var source = Source("Gap", new[] { 0d, 3d }, new[] { 10d, 20d });

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, 3, 800));

        Assert.Multiple(() =>
        {
            Assert.That(result.Series[0].LineTimes.Count, Is.EqualTo(4));
            Assert.That(result.Series[0].LineTimes[0], Is.EqualTo(0d));
            Assert.That(result.Series[0].LineTimes[1], Is.EqualTo(2d));
            Assert.That(result.Series[0].LineTimes[2], Is.EqualTo(2d));
            Assert.That(result.Series[0].LineTimes.All(double.IsFinite), Is.True);
            Assert.That(result.Series[0].LineTimes[3], Is.EqualTo(3d));
            Assert.That(result.Series[0].LineValues[0], Is.EqualTo(10d));
            Assert.That(result.Series[0].LineValues[1], Is.EqualTo(10d));
            Assert.That(double.IsNaN(result.Series[0].LineValues[2]), Is.True);
            Assert.That(result.Series[0].LineValues[3], Is.EqualTo(20d));
            Assert.That(result.Series[0].RealTimes, Is.EqualTo(new[] { 0d, 3d }));
        });
    }

    [Test]
    public void DecimatedGapUsesActualSamplesAroundGap()
    {
        var source = Source(
            "DecimatedGap",
            new[] { 0d, 1d, 100d, 101d, 102d },
            new[] { 10d, 11d, 20d, 21d, 22d });

        var result = new ChartDisplayDataBuilder().Build(
            new[] { source },
            new ChartViewport(0, 102, 1));

        var series = result.Series.Single();
        var breakIndex = series.LineValues
            .Select((value, index) => (value, index))
            .Single(item => double.IsNaN(item.value))
            .index;

        Assert.Multiple(() =>
        {
            Assert.That(series.RealTimes, Is.EqualTo(new[] { 0d, 102d }));
            Assert.That(series.LineTimes[breakIndex - 1], Is.EqualTo(3d));
            Assert.That(series.LineValues[breakIndex - 1], Is.EqualTo(11d));
            Assert.That(series.LineTimes[breakIndex + 1], Is.EqualTo(100d));
            Assert.That(series.LineValues[breakIndex + 1], Is.EqualTo(20d));
        });
    }

    [Test]
    public void SourceCachesValidationDiagnosticForCursorQueries()
    {
        var source = Source(
            "Descending",
            new[] { 0d, 2d, 1d },
            new[] { 10d, 20d, 30d });

        Assert.Multiple(() =>
        {
            Assert.That(source.ValidationDiagnostic, Is.Not.Null);
            Assert.That(
                source.ValidationDiagnostic!.Code,
                Is.EqualTo(ChartSeriesDiagnosticCode.TimeOutOfOrder));
            Assert.That(
                new ChartDisplayDataBuilder().FindNearestSample(source, 1d),
                Is.Null);
        });
    }

    [Test]
    public void CursorUsesOriginalSamplesAndChoosesEarlierPointOnTie()
    {
        var source = Source("Cursor", new[] { 1d, 3d }, new[] { 10d, 30d });
        var builder = new ChartDisplayDataBuilder();

        var sample = builder.FindNearestSample(source, 2d);

        Assert.Multiple(() =>
        {
            Assert.That(sample, Is.Not.Null);
            Assert.That(sample!.TimestampSeconds, Is.EqualTo(1d));
            Assert.That(sample.Value, Is.EqualTo(10d));
            Assert.That(sample.TimeText, Is.EqualTo(ChartTimeFormatter.FormatTimestamp(1)));
            Assert.That(sample.ValueText, Is.EqualTo("10"));
            Assert.That(sample.EnumText, Is.Null);
        });
    }

    [Test]
    public void SourceStatisticsUseOnlyRealSamples()
    {
        var source = Source(
            "Statistics",
            new[] { 0d, 1d, 5d },
            new[] { 2d, 4d, 9d });

        Assert.Multiple(() =>
        {
            Assert.That(source.Statistics.Count, Is.EqualTo(3));
            Assert.That(source.Statistics.Minimum, Is.EqualTo(2d));
            Assert.That(source.Statistics.Maximum, Is.EqualTo(9d));
            Assert.That(source.Statistics.Average, Is.EqualTo(5d));
        });
    }

    [Test]
    public void EmptySourceStatisticsHaveNoNumericValues()
    {
        var source = Source(
            "EmptyStatistics",
            Array.Empty<double>(),
            Array.Empty<double>());

        Assert.Multiple(() =>
        {
            Assert.That(source.Statistics.Count, Is.Zero);
            Assert.That(source.Statistics.Minimum, Is.Null);
            Assert.That(source.Statistics.Maximum, Is.Null);
            Assert.That(source.Statistics.Average, Is.Null);
        });
    }

    [Test]
    public void CursorAddsValueTableTextForIntegerValue()
    {
        var selected = Selected("State", "state");
        var source = new ChartSeriesSource(
            new SignalTimeSeries(selected, new[] { 0d }, new[] { 1d }),
            new[] { new CanValueDescription(1, "Charging") });

        var sample = new ChartDisplayDataBuilder().FindNearestSample(source, 0d);

        Assert.Multiple(() =>
        {
            Assert.That(sample, Is.Not.Null);
            Assert.That(sample!.ValueText, Is.EqualTo("1"));
            Assert.That(sample.EnumText, Is.EqualTo("Charging"));
        });
    }

    [Test]
    public void CursorUsesRawValueForValueTableWhenPhysicalValueIsScaled()
    {
        var selected = Selected("State", "state");
        var source = new ChartSeriesSource(
            new SignalTimeSeries(
                selected,
                new[] { 0d },
                new[] { 12d },
                new long?[] { 1 }),
            new[] { new CanValueDescription(1, "Charging") });

        var sample = new ChartDisplayDataBuilder().FindNearestSample(source, 0d);

        Assert.Multiple(() =>
        {
            Assert.That(sample, Is.Not.Null);
            Assert.That(sample!.ValueText, Is.EqualTo("12"));
            Assert.That(sample.EnumText, Is.EqualTo("Charging"));
        });
    }

    [Test]
    public void CursorDoesNotMatchPhysicalValueWhenDecodedRawValueIsUnavailable()
    {
        var selected = Selected("State", "state");
        var source = new ChartSeriesSource(
            new SignalTimeSeries(
                selected,
                new[] { 0d },
                new[] { 1d },
                new long?[] { null }),
            new[] { new CanValueDescription(1, "Charging") });

        var sample = new ChartDisplayDataBuilder().FindNearestSample(source, 0d);

        Assert.That(sample!.EnumText, Is.Null);
    }

    [TestCase(12.345, "00:00:12.345")]
    [TestCase(90061.234, "1d 01:01:01.234")]
    public void FormatsRelativeTimeWithMilliseconds(double seconds, string expected)
    {
        Assert.That(ChartTimeFormatter.Format(seconds), Is.EqualTo(expected));
    }

    [Test]
    public void FormatsAbsoluteTimestampAndSingleDayAxis()
    {
        var local = new DateTime(2026, 8, 14, 12, 34, 56, 789, DateTimeKind.Local);
        var timestamp = CanDataAnalyse.Core.LogParsing.LogTimestampResolver.ToUnixSeconds(
            new DateTimeOffset(local));

        Assert.Multiple(() =>
        {
            Assert.That(
                ChartTimeFormatter.FormatTimestamp(timestamp),
                Is.EqualTo("2026-08-14 12:34:56.789"));
            Assert.That(
                ChartTimeFormatter.FormatAxisTick(timestamp, crossesDate: false),
                Is.EqualTo("12:34:56.789"));
            Assert.That(
                ChartTimeFormatter.GetAxisDateTitle(timestamp, timestamp + 1),
                Is.EqualTo("2026-08-14"));
        });
    }

    [Test]
    public void CrossDayAxisUsesTwoLineLabelsAndNoSingleDateTitle()
    {
        var startLocal = new DateTime(2026, 8, 14, 23, 59, 59, DateTimeKind.Local);
        var start = CanDataAnalyse.Core.LogParsing.LogTimestampResolver.ToUnixSeconds(
            new DateTimeOffset(startLocal));

        Assert.Multiple(() =>
        {
            Assert.That(
                ChartTimeFormatter.FormatAxisTick(start + 2, crossesDate: true),
                Is.EqualTo("08-15\n00:00:01.000"));
            Assert.That(
                ChartTimeFormatter.GetAxisDateTitle(start, start + 2),
                Is.Null);
        });
    }

    private static ChartSeriesSource Source(
        string signalName,
        IEnumerable<double> timestamps,
        IEnumerable<double> values)
    {
        var selected = Selected(signalName);

        return new ChartSeriesSource(new SignalTimeSeries(selected, timestamps, values));
    }

    private static SelectedSignal Selected(string signalName, string unit = "") =>
        new(
            0x100,
            CanFrameFormat.Standard,
            "Message",
            signalName,
            unit,
            "#1f77b4",
            true);
}
