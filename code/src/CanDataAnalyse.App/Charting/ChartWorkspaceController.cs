using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using ScottPlot;

namespace CanDataAnalyse.App.Charting;

public sealed class ChartWorkspaceController
{
    public const int MaxVisibleYAxes = 4;

    private readonly ChartDisplayDataBuilder _builder = new();
    private readonly Dictionary<ChartSeriesKey, bool> _visibilityByKey = new();
    private readonly Dictionary<ChartSeriesKey, ChartYAxisRange> _yRangesByKey = new();
    private readonly List<ChartSeriesKey> _visibleYAxisKeys = new();
    private IReadOnlyList<ChartSeriesSource> _sources = Array.Empty<ChartSeriesSource>();

    public ChartDisplayMode Mode { get; private set; } = ChartDisplayMode.Overlay;

    public IReadOnlyList<ChartSeriesKey> VisibleYAxisKeys => _visibleYAxisKeys.AsReadOnly();

    public string? LastYAxisToggleError { get; private set; }

    public bool HasVisibleSeries =>
        _sources.Any(source =>
            IsVisible(source.Key) &&
            source.ValidationDiagnostic is null);

    public IReadOnlyList<ChartLegendItem> LegendItems
    {
        get
        {
            var duplicateNames = _sources
                .GroupBy(
                    source => source.Series.Signal.SignalName,
                    StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.Ordinal);

            return _sources
                .Select(source =>
                {
                    var signal = source.Series.Signal;
                    var displayName = duplicateNames.Contains(signal.SignalName)
                        ? $"{signal.MessageName}.{signal.SignalName}"
                        : signal.SignalName;
                    return new ChartLegendItem(
                        source.Key,
                        displayName,
                        signal.SignalName,
                        signal.Unit,
                        signal.Color,
                        IsVisible(source.Key),
                        FormatStatistics(source.Statistics));
                })
                .ToArray();
        }
    }

    public void SetSources(IEnumerable<ChartSeriesSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);

        _sources = sources.ToArray();
        var activeKeys = _sources
            .Select(source => source.Key)
            .ToHashSet();

        foreach (var key in activeKeys)
        {
            _visibilityByKey.TryAdd(key, true);
        }

        foreach (var key in _visibilityByKey.Keys.ToArray())
        {
            if (!activeKeys.Contains(key))
            {
                _visibilityByKey.Remove(key);
            }
        }

        foreach (var key in _yRangesByKey.Keys.ToArray())
        {
            if (!activeKeys.Contains(key))
            {
                _yRangesByKey.Remove(key);
            }
        }

        for (var index = _visibleYAxisKeys.Count - 1; index >= 0; index--)
        {
            if (!activeKeys.Contains(_visibleYAxisKeys[index]))
            {
                _visibleYAxisKeys.RemoveAt(index);
            }
        }
    }

    public void SetMode(ChartDisplayMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        Mode = mode;
    }

    public bool ToggleDedicatedYAxis(ChartSeriesKey key)
    {
        EnsureKnownKey(key);
        LastYAxisToggleError = null;

        var existingIndex = _visibleYAxisKeys.IndexOf(key);
        if (existingIndex >= 0)
        {
            _visibleYAxisKeys.RemoveAt(existingIndex);
            return true;
        }

        if (_visibleYAxisKeys.Count >= MaxVisibleYAxes)
        {
            LastYAxisToggleError = $"最多显示 {MaxVisibleYAxes} 根 Y 轴，请先关闭部分 Y 轴。";
            return false;
        }

        _visibleYAxisKeys.Add(key);
        return true;
    }

    public void ToggleVisibility(ChartSeriesKey key)
    {
        if (!_visibilityByKey.ContainsKey(key))
        {
            throw new ArgumentException(
                $"Unknown signal '{key.SignalName}'.",
                nameof(key));
        }

        _visibilityByKey[key] = !_visibilityByKey[key];
        if (!_visibilityByKey[key])
        {
            _visibleYAxisKeys.Remove(key);
        }
    }

    public ChartRenderSnapshot BuildSnapshot(ChartWorkspaceViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);

        var visibleSources = GetVisibleSources().ToArray();
        var result = _builder.Build(
            visibleSources,
            new ChartViewport(
                viewport.StartSeconds,
                viewport.EndSeconds,
                viewport.PixelWidth));
        var plotCount = Mode == ChartDisplayMode.Overlay
            ? result.Series.Count > 0 ? 1 : 0
            : result.Series.Count;

        return new ChartRenderSnapshot(
            Mode,
            result.Series,
            result.Diagnostics,
            plotCount,
            Mode == ChartDisplayMode.StackedSignals && plotCount > 1,
            HasInconsistentUnits(visibleSources),
            result.Series.ToDictionary(
                series => series.Source.Key,
                series => GetYAxisRange(series.Source.Key)),
            _visibleYAxisKeys.Where(key => result.Series.Any(series => series.Source.Key == key)));
    }

    public ChartWorkspaceViewport GetResetViewport(int pixelWidth)
    {
        if (pixelWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pixelWidth));
        }

        var validVisibleSources = GetVisibleSources()
            .Where(source => _builder.ValidateSource(source) is null)
            .ToArray();
        if (validVisibleSources.Length == 0)
        {
            return new ChartWorkspaceViewport(0, 1, pixelWidth);
        }

        var start = validVisibleSources.Min(source => source.Series.Timestamps[0]);
        var end = validVisibleSources.Max(source => source.Series.Timestamps[^1]);
        if (end <= start)
        {
            end = start + 1;
        }

        return new ChartWorkspaceViewport(start, end, pixelWidth);
    }

    public ChartWorkspaceViewport GetFullTimeViewport(int pixelWidth)
    {
        if (pixelWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pixelWidth));
        }

        var validSources = _sources
            .Where(source => _builder.ValidateSource(source) is null)
            .ToArray();
        if (validSources.Length == 0)
        {
            return new ChartWorkspaceViewport(0, 1, pixelWidth);
        }

        var start = validSources.Min(source => source.Series.Timestamps[0]);
        var end = validSources.Max(source => source.Series.Timestamps[^1]);
        if (end <= start)
        {
            end = start + 1;
        }

        return new ChartWorkspaceViewport(start, end, pixelWidth);
    }

    public IReadOnlyList<ChartCursorSample> GetCursorSamples(double timestampSeconds)
    {
        return GetVisibleSources()
            .Select(source => _builder.FindNearestSample(source, timestampSeconds))
            .Where(sample => sample is not null)
            .Select(sample => sample!)
            .ToArray();
    }

    public ChartDualCursorState GetDualCursorMeasurement(
        double? cursorASeconds,
        double? cursorBSeconds)
    {
        var samplesA = cursorASeconds.HasValue
            ? GetCursorSamples(cursorASeconds.Value).ToDictionary(sample => sample.Source.Key)
            : new Dictionary<ChartSeriesKey, ChartCursorSample>();
        var samplesB = cursorBSeconds.HasValue
            ? GetCursorSamples(cursorBSeconds.Value).ToDictionary(sample => sample.Source.Key)
            : new Dictionary<ChartSeriesKey, ChartCursorSample>();
        var series = GetVisibleSources()
            .Select(source => new ChartDualCursorSeriesMeasurement(
                source.Key,
                samplesA.GetValueOrDefault(source.Key),
                samplesB.GetValueOrDefault(source.Key)))
            .ToArray();

        return new ChartDualCursorState(cursorASeconds, cursorBSeconds, series);
    }

    public ChartYAxisRange GetYAxisRange(ChartSeriesKey key)
    {
        if (_yRangesByKey.TryGetValue(key, out var range))
        {
            return range;
        }

        var source = GetSource(key);
        return CalculateFullAutoRange(source);
    }

    public void SetManualYAxisRange(
        ChartSeriesKey key,
        double minimum,
        double maximum)
    {
        EnsureKnownKey(key);
        _yRangesByKey[key] = ChartYAxisRange.Manual(minimum, maximum);
    }

    public void SetAutoYAxisRange(ChartSeriesKey key)
    {
        EnsureKnownKey(key);
        _yRangesByKey.Remove(key);
    }

    public void FitYAxisToViewport(ChartWorkspaceViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);

        foreach (var source in GetVisibleSources())
        {
            if (_builder.ValidateSource(source) is not null)
            {
                continue;
            }

            var range = CalculateRange(
                source,
                (timestamp, _) =>
                    timestamp >= viewport.StartSeconds &&
                    timestamp <= viewport.EndSeconds);
            if (range is not null)
            {
                _yRangesByKey[source.Key] = ChartYAxisRange.Manual(
                    range.Minimum,
                    range.Maximum);
            }
        }
    }

    public void ResetAllYAxisRanges()
    {
        _yRangesByKey.Clear();
    }

    public void ApplyPreservedYAxisRanges(
        IReadOnlyDictionary<ChartPlotKey, CoordinateRange>? preservedYRanges)
    {
        if (preservedYRanges is null)
        {
            return;
        }

        foreach (var source in GetVisibleSources())
        {
            if (!preservedYRanges.TryGetValue(
                    ChartPlotKey.ForSeries(source.Key),
                    out var preserved) ||
                preserved.Span <= 0 ||
                !double.IsFinite(preserved.Min) ||
                !double.IsFinite(preserved.Max))
            {
                continue;
            }

            var autoRange = CalculateFullAutoRange(source);
            var hadManualRange =
                _yRangesByKey.TryGetValue(source.Key, out var existingRange) &&
                existingRange.Mode == ChartYAxisRangeMode.Manual;
            if (hadManualRange ||
                !ApproximatelyEquals(preserved.Min, autoRange.Minimum) ||
                !ApproximatelyEquals(preserved.Max, autoRange.Maximum))
            {
                _yRangesByKey[source.Key] =
                    ChartYAxisRange.Manual(preserved.Min, preserved.Max);
            }
        }
    }

    private IEnumerable<ChartSeriesSource> GetVisibleSources() =>
        _sources.Where(source => IsVisible(source.Key));

    private bool IsVisible(ChartSeriesKey key) =>
        _visibilityByKey.TryGetValue(key, out var isVisible) && isVisible;

    private ChartSeriesSource GetSource(ChartSeriesKey key)
    {
        var source = _sources.FirstOrDefault(source => source.Key.Equals(key));
        return source ?? throw new ArgumentException(
            $"Unknown signal '{key.SignalName}'.",
            nameof(key));
    }

    private void EnsureKnownKey(ChartSeriesKey key)
    {
        _ = GetSource(key);
    }

    private static ChartYAxisRange CalculateFullAutoRange(ChartSeriesSource source)
    {
        return CalculateRange(source, (_, _) => true) ??
            ChartYAxisRange.Auto(-1, 1);
    }

    private static ChartYAxisRange? CalculateRange(
        ChartSeriesSource source,
        Func<double, double, bool> include)
    {
        var minimum = double.PositiveInfinity;
        var maximum = double.NegativeInfinity;
        var hasValue = false;

        for (var index = 0; index < source.Series.Timestamps.Count; index++)
        {
            var timestamp = source.Series.Timestamps[index];
            var value = source.Series.Values[index];
            if (!double.IsFinite(timestamp) ||
                !double.IsFinite(value) ||
                !include(timestamp, value))
            {
                continue;
            }

            hasValue = true;
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
        }

        if (!hasValue)
        {
            return null;
        }

        if (maximum <= minimum)
        {
            var padding = Math.Max(1, Math.Abs(minimum) * 0.05);
            minimum -= padding;
            maximum += padding;
        }

        return ChartYAxisRange.Auto(minimum, maximum);
    }

    private static bool HasInconsistentUnits(IEnumerable<ChartSeriesSource> sources)
    {
        return sources
            .Select(source => source.Series.Signal.Unit)
            .Where(unit => !string.IsNullOrWhiteSpace(unit))
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .Count() > 1;
    }

    private static string FormatStatistics(ChartSeriesStatistics statistics)
    {
        if (statistics.Count == 0)
        {
            return "点数: 0";
        }

        return $"点数: {statistics.Count:N0}\n" +
            $"最小值: {statistics.Minimum:0.###}\n" +
            $"最大值: {statistics.Maximum:0.###}\n" +
            $"平均值: {statistics.Average:0.###}";
    }

    private static bool ApproximatelyEquals(double left, double right)
    {
        var tolerance = Math.Max(1d, Math.Max(Math.Abs(left), Math.Abs(right))) * 1e-9;
        return Math.Abs(left - right) <= tolerance;
    }
}
