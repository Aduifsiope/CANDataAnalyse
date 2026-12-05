using System.Globalization;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Domain;
using ScottPlot;

namespace CanDataAnalyse.App.Charting;

public sealed class ChartWorkspaceController
{
    public const int MaxVisibleYAxes = 4;

    private readonly ChartDisplayDataBuilder _builder = new();
    private readonly Dictionary<ChartSeriesKey, bool> _visibilityByKey = new();
    private readonly Dictionary<ChartSeriesKey, ChartYAxisRange> _yRangesByKey = new();
    private readonly Dictionary<ChartSeriesKey, double> _lineWidthsByKey = new();
    private readonly Dictionary<ChartSeriesKey, ChartYAxisTickAlignment> _yAxisTickAlignmentsByKey = new();
    private readonly List<ChartSeriesKey> _visibleYAxisKeys = new();
    private ChartSeriesKey? _yAxisTickReferenceKey;
    private IReadOnlyList<ChartSeriesSource> _sources = Array.Empty<ChartSeriesSource>();

    public ChartDisplayMode Mode { get; private set; } = ChartDisplayMode.Overlay;

    public IReadOnlyList<ChartSeriesKey> VisibleYAxisKeys => _visibleYAxisKeys.AsReadOnly();

    public string? LastYAxisToggleError { get; private set; }
    internal Func<ChartSeriesSource, ChartSeriesSource>? ReadSourceProvider { get; set; }
    private ChartSeriesSource ReadSource(ChartSeriesSource source) => ReadSourceProvider?.Invoke(source) ?? source;
    internal string ReadStatistics(ChartSeriesKey key) => FormatStatistics(ReadSource(GetSource(key)).Statistics);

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
                        FormatStatistics(ReadSource(source).Statistics),
                        GetYAxisTickAlignmentOrDefault(source.Key));
                })
                .ToArray();
        }
    }

    public void SetSources(
        IEnumerable<ChartSeriesSource> sources,
        bool resetLineWidths = true)
    {
        ArgumentNullException.ThrowIfNull(sources);

        _sources = sources.ToArray();
        var activeKeys = _sources
            .Select(source => source.Key)
            .ToHashSet();

        foreach (var key in activeKeys)
        {
            _visibilityByKey.TryAdd(key, true);
            if (resetLineWidths || !_lineWidthsByKey.ContainsKey(key))
            {
                _lineWidthsByKey[key] = 1.5d;
            }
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

        foreach (var key in _lineWidthsByKey.Keys.ToArray())
        {
            if (!activeKeys.Contains(key))
            {
                _lineWidthsByKey.Remove(key);
            }
        }

        foreach (var key in _yAxisTickAlignmentsByKey.Keys.ToArray())
        {
            if (!activeKeys.Contains(key))
            {
                _yAxisTickAlignmentsByKey.Remove(key);
            }
        }

        if (_yAxisTickReferenceKey.HasValue &&
            !activeKeys.Contains(_yAxisTickReferenceKey.Value))
        {
            _yAxisTickReferenceKey = null;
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
            LastYAxisToggleError = F(
                "Chart.YAxis.LimitFormat",
                "最多显示 {0} 根 Y 轴，请先关闭部分 Y 轴。",
                MaxVisibleYAxes);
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

    public ChartRenderSnapshot BuildSnapshot(
        ChartWorkspaceViewport viewport,
        bool fitAutoYAxisToViewport = false,
        bool overrideManualYAxisRanges = false,
        bool includeHiddenSeries = false)
    {
        ArgumentNullException.ThrowIfNull(viewport);

        var visibleSources = GetVisibleSources().ToArray();
        var renderSources = includeHiddenSeries
            ? _sources.ToArray()
            : visibleSources;
        var displayViewport = GetDisplayDataViewport(renderSources, viewport);
        var result = _builder.Build(
            renderSources,
            new ChartViewport(
                displayViewport.StartSeconds,
                displayViewport.EndSeconds,
                displayViewport.PixelWidth));
        var displaySeriesArray = result.Series.ToArray();
        var plotCount = Mode == ChartDisplayMode.Overlay
            ? displaySeriesArray.Length > 0 ? 1 : 0
            : displaySeriesArray.Length;

        return new ChartRenderSnapshot(
            Mode,
            displaySeriesArray,
            result.Diagnostics,
            plotCount,
            Mode == ChartDisplayMode.StackedSignals && plotCount > 1,
            HasInconsistentUnits(visibleSources),
            displaySeriesArray.ToDictionary(
                series => series.Source.Key,
                series => GetYAxisRangeForSnapshot(
                    series.Source,
                    viewport,
                    fitAutoYAxisToViewport,
                    overrideManualYAxisRanges)),
            _visibleYAxisKeys.Where(key => displaySeriesArray.Any(series => series.Source.Key == key)),
            displaySeriesArray.ToDictionary(
                series => series.Source.Key,
                series => GetLineWidth(series.Source.Key)),
            displaySeriesArray.ToDictionary(
                series => series.Source.Key,
                series => IsVisible(series.Source.Key)),
            Mode == ChartDisplayMode.Overlay
                ? displaySeriesArray.ToDictionary(
                    series => series.Source.Key,
                    series => GetYAxisTickAlignmentForSnapshot(series.Source.Key))
                : new Dictionary<ChartSeriesKey, ChartYAxisTickAlignment>());
    }

    public void SetYAxisTickReference(ChartSeriesKey key)
    {
        EnsureKnownKey(key);
        _yAxisTickReferenceKey = key;

        foreach (var itemKey in _yAxisTickAlignmentsByKey.Keys.ToArray())
        {
            var item = _yAxisTickAlignmentsByKey[itemKey];
            _yAxisTickAlignmentsByKey[itemKey] = item with { IsReference = itemKey.Equals(key) };
        }

        var current = GetYAxisTickAlignmentOrDefault(key);
        _yAxisTickAlignmentsByKey[key] = current with
        {
            IsReference = true,
            IsParticipant = current.IsParticipant && IsVisible(key)
        };
    }

    public void SetYAxisTickAlignment(
        ChartSeriesKey key,
        double value,
        double step,
        bool isParticipant)
    {
        EnsureKnownKey(key);
        var isReference = _yAxisTickReferenceKey.HasValue &&
            _yAxisTickReferenceKey.Value.Equals(key);
        _yAxisTickAlignmentsByKey[key] = new ChartYAxisTickAlignment(
            key,
            value,
            step,
            isReference,
            isParticipant && IsVisible(key));
    }

    public void ClearYAxisTickAlignments()
    {
        _yAxisTickAlignmentsByKey.Clear();
        _yAxisTickReferenceKey = null;
    }

    public void RemoveYAxisTickAlignment(ChartSeriesKey key)
    {
        EnsureKnownKey(key);
        var current = GetYAxisTickAlignmentOrDefault(key);
        _yAxisTickAlignmentsByKey[key] = current with { IsParticipant = false };
    }

    public double GetLineWidth(ChartSeriesKey key)
    {
        EnsureKnownKey(key);
        return _lineWidthsByKey.TryGetValue(key, out var lineWidth)
            ? lineWidth
            : 1.5d;
    }

    public void SetLineWidth(ChartSeriesKey key, double lineWidth)
    {
        EnsureKnownKey(key);
        if (!double.IsFinite(lineWidth) ||
            lineWidth < 0.5d ||
            lineWidth > 6d)
        {
            throw new ArgumentException(
                T("Chart.LineWidthRange", "线宽必须在 0.5 到 6 之间。"),
                nameof(lineWidth));
        }

        _lineWidthsByKey[key] = lineWidth;
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);

    private static string F(string key, string fallback, params object?[] arguments) =>
        LocalizationRuntime.FormatOrFallback(key, fallback, arguments);

    public void ResetLineWidthsForSources()
    {
        foreach (var source in _sources)
        {
            _lineWidthsByKey[source.Key] = 1.5d;
        }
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

    public ChartWorkspaceViewport GetFollowLatestViewport(
        TimeSpan? window,
        int pixelWidth)
    {
        var full = GetFullTimeViewport(pixelWidth);
        if (window is null)
        {
            return full;
        }

        var duration = Math.Max(0, window.Value.TotalSeconds);
        if (duration <= 0 || full.EndSeconds - full.StartSeconds <= duration)
        {
            return full;
        }

        return new ChartWorkspaceViewport(
            full.EndSeconds - duration,
            full.EndSeconds,
            pixelWidth);
    }

    public IReadOnlyList<ChartCursorSample> GetCursorSamples(double timestampSeconds)
    {
        return GetVisibleSources()
            .Select(source => ReadSource(source))
            .Select(source => _builder.FindNearestSample(source, timestampSeconds))
            .Where(sample => sample is not null)
            .Select(sample => sample!)
            .ToArray();
    }

    private IReadOnlyList<ChartCursorSample> GetRetainedCursorSamples(double timestampSeconds)
    {
        return GetVisibleSources()
            .Select(source => ReadSource(source))
            .Select(source => source.Series.Timestamps.Count == 0 ||
                timestampSeconds < source.Series.Timestamps[0] ||
                timestampSeconds > source.Series.Timestamps[^1]
                    ? null
                    : _builder.FindNearestSample(source, timestampSeconds))
            .Where(sample => sample is not null)
            .Select(sample => sample!)
            .ToArray();
    }

    public IReadOnlyList<ChartCursorSample> GetLatestSamples()
    {
        return GetVisibleSources()
            .Select(source => CreateLatestSample(ReadSource(source)))
            .Where(sample => sample is not null)
            .Select(sample => sample!)
            .ToArray();
    }

    public ChartDualCursorState GetDualCursorMeasurement(
        double? cursorASeconds,
        double? cursorBSeconds)
    {
        var samplesA = cursorASeconds.HasValue
            ? GetRetainedCursorSamples(cursorASeconds.Value).ToDictionary(sample => sample.Source.Key)
            : new Dictionary<ChartSeriesKey, ChartCursorSample>();
        var samplesB = cursorBSeconds.HasValue
            ? GetRetainedCursorSamples(cursorBSeconds.Value).ToDictionary(sample => sample.Source.Key)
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

    public bool HasManualYAxisRange(ChartSeriesKey key) =>
        _yRangesByKey.TryGetValue(key, out var range) &&
        range.Mode == ChartYAxisRangeMode.Manual;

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
            var readSource = ReadSource(source);
            if (_builder.ValidateSource(readSource) is not null)
            {
                continue;
            }

            var range = CalculateRange(
                readSource,
                (timestamp, _) =>
                    timestamp >= viewport.StartSeconds &&
                    timestamp <= viewport.EndSeconds);
            if (range is not null)
            {
                _yRangesByKey[source.Key] = ChartYAxisRange.Manual(
                    range.Minimum,
                    range.Maximum);
                RemoveYAxisTickAlignment(source.Key);
            }
        }
    }

    public void ResetAllYAxisRanges()
    {
        _yRangesByKey.Clear();
        ClearYAxisTickAlignments();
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
                RemoveYAxisTickAlignment(source.Key);
            }
        }
    }

    private ChartYAxisTickAlignment GetYAxisTickAlignmentForSnapshot(ChartSeriesKey key)
    {
        var alignment = GetYAxisTickAlignmentOrDefault(key);
        return alignment with { IsParticipant = alignment.IsParticipant && IsVisible(key) };
    }

    private ChartYAxisTickAlignment GetYAxisTickAlignmentOrDefault(ChartSeriesKey key)
    {
        if (_yAxisTickAlignmentsByKey.TryGetValue(key, out var alignment))
        {
            return alignment;
        }

        var range = GetYAxisRange(key);
        var span = range.Maximum - range.Minimum;
        if (!double.IsFinite(span) || span <= 0d)
        {
            span = 1d;
        }

        var value = range.Minimum + span / 2d;
        var step = Math.Max(span / 8d, double.Epsilon);
        var isReference = _yAxisTickReferenceKey.HasValue &&
            _yAxisTickReferenceKey.Value.Equals(key);
        return new ChartYAxisTickAlignment(
            key,
            value,
            step,
            isReference,
            false);
    }

    private IEnumerable<ChartSeriesSource> GetVisibleSources() =>
        _sources.Where(source => IsVisible(source.Key));

    private ChartWorkspaceViewport GetDisplayDataViewport(
        IReadOnlyList<ChartSeriesSource> sources,
        ChartWorkspaceViewport fallback)
    {
        var validSources = sources
            .Where(source => _builder.ValidateSource(source) is null)
            .ToArray();
        if (validSources.Length == 0)
        {
            return fallback;
        }

        var start = validSources.Min(source => source.Series.Timestamps[0]);
        var end = validSources.Max(source => source.Series.Timestamps[^1]);
        if (end <= start)
        {
            end = start + 1;
        }

        var displayPixelWidth = Math.Max(
            fallback.PixelWidth,
            validSources.Max(source => source.Series.Timestamps.Count));
        return new ChartWorkspaceViewport(start, end, displayPixelWidth);
    }

    private bool IsVisible(ChartSeriesKey key) =>
        _visibilityByKey.TryGetValue(key, out var isVisible) && isVisible;

    private ChartSeriesSource GetSource(ChartSeriesKey key)
    {
        var source = _sources.FirstOrDefault(source => source.Key.Equals(key));
        return source ?? throw new ArgumentException(
            $"Unknown signal '{key.SignalName}'.",
            nameof(key));
    }

    private ChartYAxisRange GetYAxisRangeForSnapshot(
        ChartSeriesSource source,
        ChartWorkspaceViewport viewport,
        bool fitAutoYAxisToViewport,
        bool overrideManualYAxisRanges)
    {
        if (_yRangesByKey.TryGetValue(source.Key, out var storedRange) &&
            storedRange.Mode == ChartYAxisRangeMode.Manual &&
            !overrideManualYAxisRanges)
        {
            return storedRange;
        }

        if (fitAutoYAxisToViewport)
        {
            return CalculateRange(
                    source,
                    (timestamp, _) =>
                        timestamp >= viewport.StartSeconds &&
                        timestamp <= viewport.EndSeconds) ??
                CalculateFullAutoRange(source);
        }

        return CalculateFullAutoRange(source);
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

    private static ChartCursorSample? CreateLatestSample(ChartSeriesSource source)
    {
        if (source.ValidationDiagnostic is not null ||
            source.Series.Timestamps.Count == 0 ||
            source.Series.Values.Count == 0)
        {
            return null;
        }

        var sampleIndex = source.Series.Timestamps.Count - 1;
        var timestamp = source.Series.Timestamps[sampleIndex];
        var value = source.Series.Values[sampleIndex];
        if (!double.IsFinite(timestamp) || !double.IsFinite(value))
        {
            return null;
        }

        return new ChartCursorSample(
            source,
            timestamp,
            value,
            ChartTimeFormatter.FormatTimestamp(timestamp),
            value.ToString("0.###", CultureInfo.InvariantCulture),
            TryGetEnumText(source, sampleIndex, value));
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

    private static string FormatStatistics(ChartSeriesStatistics statistics)
    {
        if (statistics.Count == 0)
        {
            return T("Chart.Statistics.Empty", "点数: 0");
        }

        return F(
            "Chart.Statistics.Format",
            "点数: {0:N0}\n最小值: {1:0.###}\n最大值: {2:0.###}\n平均值: {3:0.###}",
            statistics.Count,
            statistics.Minimum,
            statistics.Maximum,
            statistics.Average);
    }

    private static bool ApproximatelyEquals(double left, double right)
    {
        var tolerance = Math.Max(1d, Math.Max(Math.Abs(left), Math.Abs(right))) * 1e-9;
        return Math.Abs(left - right) <= tolerance;
    }
}
