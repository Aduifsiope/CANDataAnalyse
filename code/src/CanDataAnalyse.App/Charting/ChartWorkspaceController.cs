using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Charting;

public sealed class ChartWorkspaceController
{
    private readonly ChartDisplayDataBuilder _builder = new();
    private readonly Dictionary<ChartSeriesKey, bool> _visibilityByKey = new();
    private IReadOnlyList<ChartSeriesSource> _sources = Array.Empty<ChartSeriesSource>();

    public ChartDisplayMode Mode { get; private set; } = ChartDisplayMode.Overlay;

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

    }

    public void SetMode(ChartDisplayMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        Mode = mode;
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
            HasInconsistentUnits(visibleSources));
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

    private IEnumerable<ChartSeriesSource> GetVisibleSources() =>
        _sources.Where(source => IsVisible(source.Key));

    private bool IsVisible(ChartSeriesKey key) =>
        _visibilityByKey.TryGetValue(key, out var isVisible) && isVisible;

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
}
