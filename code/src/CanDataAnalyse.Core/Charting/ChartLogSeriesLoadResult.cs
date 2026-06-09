using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.Core.Charting;

public sealed record ChartLogSeriesLoadResult
{
    public ChartLogSeriesLoadResult(
        IEnumerable<ChartSeriesSource> sources,
        LogParseSummary parseSummary,
        SignalDecodingSummary decodingSummary)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(parseSummary);
        ArgumentNullException.ThrowIfNull(decodingSummary);

        Sources = Array.AsReadOnly(sources.ToArray());
        ParseSummary = parseSummary;
        DecodingSummary = decodingSummary;
    }

    public IReadOnlyList<ChartSeriesSource> Sources { get; }

    public LogParseSummary ParseSummary { get; }

    public SignalDecodingSummary DecodingSummary { get; }
}
