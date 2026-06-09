namespace CanDataAnalyse.Core.Charting;

public sealed record ChartDisplayBuildResult
{
    public ChartDisplayBuildResult(
        IEnumerable<ChartDisplaySeries> series,
        IEnumerable<ChartSeriesDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(diagnostics);

        Series = Array.AsReadOnly(series.ToArray());
        Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }

    public IReadOnlyList<ChartDisplaySeries> Series { get; }

    public IReadOnlyList<ChartSeriesDiagnostic> Diagnostics { get; }
}
