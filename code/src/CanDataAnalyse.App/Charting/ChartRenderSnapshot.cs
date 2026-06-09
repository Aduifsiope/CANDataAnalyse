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
        bool hasInconsistentUnits)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(diagnostics);

        Mode = mode;
        Series = Array.AsReadOnly(series.ToArray());
        Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
        PlotCount = plotCount;
        SharedXAxis = sharedXAxis;
        HasInconsistentUnits = hasInconsistentUnits;
    }

    public ChartDisplayMode Mode { get; }

    public IReadOnlyList<ChartDisplaySeries> Series { get; }

    public IReadOnlyList<ChartSeriesDiagnostic> Diagnostics { get; }

    public int PlotCount { get; }

    public bool SharedXAxis { get; }

    public bool HasInconsistentUnits { get; }
}
