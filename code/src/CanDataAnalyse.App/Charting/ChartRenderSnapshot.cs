using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Charting;

public sealed record ChartRenderSnapshot
{
    public ChartRenderSnapshot(
        ChartDisplayMode mode,
        IEnumerable<ChartDisplaySeries> series,
        IEnumerable<ChartSeriesDiagnostic> diagnostics,
        int plotCount,
        bool sharedXAxis,
        bool hasInconsistentUnits,
        IReadOnlyDictionary<ChartSeriesKey, ChartYAxisRange>? yAxisRanges = null,
        IEnumerable<ChartSeriesKey>? visibleYAxisKeys = null,
        IReadOnlyDictionary<ChartSeriesKey, double>? lineWidths = null,
        IReadOnlyDictionary<ChartSeriesKey, bool>? seriesVisibility = null,
        IReadOnlyDictionary<ChartSeriesKey, ChartYAxisTickAlignment>? yAxisTickAlignments = null)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(diagnostics);

        Mode = mode;
        Series = Array.AsReadOnly(series.ToArray());
        Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
        PlotCount = plotCount;
        SharedXAxis = sharedXAxis;
        HasInconsistentUnits = hasInconsistentUnits;
        YAxisRanges = yAxisRanges is null
            ? new Dictionary<ChartSeriesKey, ChartYAxisRange>()
            : new Dictionary<ChartSeriesKey, ChartYAxisRange>(yAxisRanges);
        VisibleYAxisKeys = Array.AsReadOnly((visibleYAxisKeys ?? Array.Empty<ChartSeriesKey>()).ToArray());
        LineWidths = lineWidths is null
            ? new Dictionary<ChartSeriesKey, double>()
            : new Dictionary<ChartSeriesKey, double>(lineWidths);
        SeriesVisibility = seriesVisibility is null
            ? Series.ToDictionary(series => series.Source.Key, _ => true)
            : new Dictionary<ChartSeriesKey, bool>(seriesVisibility);
        YAxisTickAlignments = yAxisTickAlignments is null
            ? new Dictionary<ChartSeriesKey, ChartYAxisTickAlignment>()
            : new Dictionary<ChartSeriesKey, ChartYAxisTickAlignment>(yAxisTickAlignments);
    }

    public ChartDisplayMode Mode { get; }

    public IReadOnlyList<ChartDisplaySeries> Series { get; }

    public IReadOnlyList<ChartSeriesDiagnostic> Diagnostics { get; }

    public int PlotCount { get; }

    public bool SharedXAxis { get; }

    public bool HasInconsistentUnits { get; }

    public IReadOnlyDictionary<ChartSeriesKey, ChartYAxisRange> YAxisRanges { get; }

    public IReadOnlyList<ChartSeriesKey> VisibleYAxisKeys { get; }

    public IReadOnlyDictionary<ChartSeriesKey, double> LineWidths { get; }

    public IReadOnlyDictionary<ChartSeriesKey, bool> SeriesVisibility { get; }

    public IReadOnlyDictionary<ChartSeriesKey, ChartYAxisTickAlignment> YAxisTickAlignments { get; }
}
