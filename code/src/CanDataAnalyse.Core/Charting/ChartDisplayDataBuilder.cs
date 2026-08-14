using System.Globalization;

namespace CanDataAnalyse.Core.Charting;

public sealed class ChartDisplayDataBuilder
{
    private const double MaximumHoldSeconds = 2;
    private const int MarkerSpacingPixels = 12;

    public ChartDisplayBuildResult Build(
        IEnumerable<ChartSeriesSource> sources,
        ChartViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(viewport);

        var displaySeries = new List<ChartDisplaySeries>();
        var diagnostics = new List<ChartSeriesDiagnostic>();

        foreach (var source in sources)
        {
            ArgumentNullException.ThrowIfNull(source);

            var diagnostic = ValidateSource(source);
            if (diagnostic is not null)
            {
                diagnostics.Add(diagnostic);
                continue;
            }

            var timestamps = source.Series.Timestamps;
            var values = source.Series.Values;
            var selectedIndexes = SelectViewportIndexes(timestamps, viewport);
            var showMarkers = selectedIndexes.Count <= Math.Max(
                1,
                viewport.PixelWidth / MarkerSpacingPixels);
            var displayIndexes = selectedIndexes.Count <= 2 * viewport.PixelWidth
                ? selectedIndexes
                : DecimateIndexes(timestamps, values, selectedIndexes, viewport);
            var realTimes = CopyIndexedValues(timestamps, displayIndexes);
            var realValues = CopyIndexedValues(values, displayIndexes);
            var (lineTimes, lineValues) = BuildHoldLine(
                timestamps,
                values,
                displayIndexes);

            displaySeries.Add(new ChartDisplaySeries(
                source,
                lineTimes,
                lineValues,
                realTimes,
                realValues,
                showMarkers));
        }

        return new ChartDisplayBuildResult(displaySeries, diagnostics);
    }

    public ChartCursorSample? FindNearestSample(
        ChartSeriesSource source,
        double timestampSeconds)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!double.IsFinite(timestampSeconds) || ValidateSource(source) is not null)
        {
            return null;
        }

        var timestamps = source.Series.Timestamps;
        var insertionIndex = LowerBound(timestamps, timestampSeconds);
        int sampleIndex;
        if (insertionIndex <= 0)
        {
            sampleIndex = 0;
        }
        else if (insertionIndex >= timestamps.Count)
        {
            sampleIndex = timestamps.Count - 1;
        }
        else
        {
            var previousDistance = timestampSeconds - timestamps[insertionIndex - 1];
            var nextDistance = timestamps[insertionIndex] - timestampSeconds;
            sampleIndex = previousDistance <= nextDistance
                ? insertionIndex - 1
                : insertionIndex;
        }

        var value = source.Series.Values[sampleIndex];
        var enumText = TryGetEnumText(source, sampleIndex, value);
        return new ChartCursorSample(
            source,
            timestamps[sampleIndex],
            value,
            ChartTimeFormatter.FormatTimestamp(timestamps[sampleIndex]),
            value.ToString("0.###", CultureInfo.InvariantCulture),
            enumText);
    }

    private static IReadOnlyList<int> SelectViewportIndexes(
        IReadOnlyList<double> timestamps,
        ChartViewport viewport)
    {
        var lower = LowerBound(timestamps, viewport.StartSeconds);
        var upperExclusive = UpperBound(timestamps, viewport.EndSeconds);
        int startIndex;
        int endIndex;

        if (lower < upperExclusive)
        {
            startIndex = Math.Max(0, lower - 1);
            endIndex = Math.Min(timestamps.Count - 1, upperExclusive);
        }
        else if (lower <= 0)
        {
            startIndex = 0;
            endIndex = 0;
        }
        else if (lower >= timestamps.Count)
        {
            startIndex = timestamps.Count - 1;
            endIndex = timestamps.Count - 1;
        }
        else
        {
            startIndex = lower - 1;
            endIndex = lower;
        }

        var indexes = new int[endIndex - startIndex + 1];
        for (var index = 0; index < indexes.Length; index++)
        {
            indexes[index] = startIndex + index;
        }

        return Array.AsReadOnly(indexes);
    }

    private static IReadOnlyList<int> DecimateIndexes(
        IReadOnlyList<double> timestamps,
        IReadOnlyList<double> values,
        IReadOnlyList<int> selectedIndexes,
        ChartViewport viewport)
    {
        var buckets = new List<int>[viewport.PixelWidth];
        foreach (var index in selectedIndexes)
        {
            var bucketIndex = GetBucketIndex(timestamps[index], viewport);
            (buckets[bucketIndex] ??= new List<int>()).Add(index);
        }

        var output = new SortedSet<int>();
        foreach (var bucket in buckets)
        {
            if (bucket is null || bucket.Count == 0)
            {
                continue;
            }

            output.Add(bucket[0]);
            output.Add(bucket[^1]);

            var minIndex = bucket[0];
            var maxIndex = bucket[0];
            foreach (var index in bucket)
            {
                if (values[index] < values[minIndex])
                {
                    minIndex = index;
                }

                if (values[index] > values[maxIndex])
                {
                    maxIndex = index;
                }
            }

            output.Add(minIndex);
            output.Add(maxIndex);
        }

        return output.ToArray();
    }

    private static double[] CopyIndexedValues(
        IReadOnlyList<double> values,
        IReadOnlyList<int> indexes)
    {
        var output = new double[indexes.Count];
        for (var index = 0; index < output.Length; index++)
        {
            output[index] = values[indexes[index]];
        }

        return output;
    }

    private static (IReadOnlyList<double> Times, IReadOnlyList<double> Values) BuildHoldLine(
        IReadOnlyList<double> timestamps,
        IReadOnlyList<double> values,
        IReadOnlyList<int> displayIndexes)
    {
        var estimatedLinePointCount = Math.Max(1, Math.Min(displayIndexes.Count * 2, displayIndexes.Count + 4_096));
        var lineTimes = new List<double>(estimatedLinePointCount) { timestamps[displayIndexes[0]] };
        var lineValues = new List<double>(estimatedLinePointCount) { values[displayIndexes[0]] };

        for (var position = 1; position < displayIndexes.Count; position++)
        {
            var previousIndex = displayIndexes[position - 1];
            var currentIndex = displayIndexes[position];
            var gap = FindGapEnvelope(timestamps, previousIndex, currentIndex);
            if (gap is not null)
            {
                AppendRawSamples(
                    lineTimes,
                    lineValues,
                    timestamps,
                    values,
                    previousIndex + 1,
                    gap.Value.PreviousIndex);
                var holdEndTime =
                    timestamps[gap.Value.PreviousIndex] + MaximumHoldSeconds;
                lineTimes.Add(holdEndTime);
                lineValues.Add(values[gap.Value.PreviousIndex]);
                // SignalXY binary-searches X values while zooming, so the
                // separator must preserve finite, monotonic X coordinates.
                lineTimes.Add(holdEndTime);
                lineValues.Add(double.NaN);
                lineTimes.Add(timestamps[gap.Value.NextIndex]);
                lineValues.Add(values[gap.Value.NextIndex]);
                AppendRawSamples(
                    lineTimes,
                    lineValues,
                    timestamps,
                    values,
                    gap.Value.NextIndex + 1,
                    currentIndex);
                continue;
            }

            AppendRawSamples(
                lineTimes,
                lineValues,
                timestamps,
                values,
                previousIndex + 1,
                currentIndex);
        }

        return (
            lineTimes.ToArray(),
            lineValues.ToArray());
    }

    private static void AppendRawSamples(
        ICollection<double> lineTimes,
        ICollection<double> lineValues,
        IReadOnlyList<double> timestamps,
        IReadOnlyList<double> values,
        int startIndex,
        int endIndex)
    {
        for (var index = startIndex; index <= endIndex; index++)
        {
            lineTimes.Add(timestamps[index]);
            lineValues.Add(values[index]);
        }
    }

    private static GapEnvelope? FindGapEnvelope(
        IReadOnlyList<double> timestamps,
        int previousIndex,
        int currentIndex)
    {
        int? firstPreviousIndex = null;
        int? lastNextIndex = null;
        for (var index = previousIndex + 1; index <= currentIndex; index++)
        {
            if (timestamps[index] - timestamps[index - 1] > MaximumHoldSeconds)
            {
                firstPreviousIndex ??= index - 1;
                lastNextIndex = index;
            }
        }

        return firstPreviousIndex is null
            ? null
            : new GapEnvelope(firstPreviousIndex.Value, lastNextIndex!.Value);
    }

    private static string? TryGetEnumText(
        ChartSeriesSource source,
        int sampleIndex,
        double value)
    {
        if (source.Series.RawValues is { } rawValues)
        {
            return rawValues[sampleIndex] is { } decodedRawValue
                ? source.ValueDescriptions
                    .FirstOrDefault(description => description.RawValue == decodedRawValue)
                    ?.Text
                : null;
        }

        if (value < long.MinValue ||
            value > long.MaxValue ||
            value != Math.Truncate(value))
        {
            return null;
        }

        var rawValue = (long)value;
        return source.ValueDescriptions
            .FirstOrDefault(description => description.RawValue == rawValue)
            ?.Text;
    }

    private static int GetBucketIndex(double timestamp, ChartViewport viewport)
    {
        var duration = viewport.EndSeconds - viewport.StartSeconds;
        if (duration <= 0)
        {
            return 0;
        }

        var normalized = (timestamp - viewport.StartSeconds) / duration;
        var index = (int)Math.Floor(normalized * viewport.PixelWidth);
        return Math.Clamp(index, 0, viewport.PixelWidth - 1);
    }

    private static int LowerBound(IReadOnlyList<double> values, double target)
    {
        var low = 0;
        var high = values.Count;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (values[middle] < target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static int UpperBound(IReadOnlyList<double> values, double target)
    {
        var low = 0;
        var high = values.Count;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (values[middle] <= target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    public ChartSeriesDiagnostic? ValidateSource(ChartSeriesSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.ValidationDiagnostic;
    }

    private readonly record struct GapEnvelope(int PreviousIndex, int NextIndex);
}
