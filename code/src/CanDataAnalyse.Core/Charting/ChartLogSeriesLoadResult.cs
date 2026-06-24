using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;

namespace CanDataAnalyse.Core.Charting;

public sealed record ChartLogSeriesLoadResult
{
    public ChartLogSeriesLoadResult(
        IEnumerable<ChartSeriesSource> sources,
        LogParseSummary parseSummary,
        SignalDecodingSummary decodingSummary,
        long tailPosition = 0,
        string pendingTailText = "",
        IReadOnlyList<byte>? pendingTailBytes = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(parseSummary);
        ArgumentNullException.ThrowIfNull(decodingSummary);
        ArgumentNullException.ThrowIfNull(pendingTailText);

        Sources = Array.AsReadOnly(sources.ToArray());
        ParseSummary = parseSummary;
        DecodingSummary = decodingSummary;
        TailPosition = tailPosition;
        PendingTailText = pendingTailText;
        PendingTailBytes = Array.AsReadOnly(
            (pendingTailBytes ?? Array.Empty<byte>()).ToArray());
    }

    public IReadOnlyList<ChartSeriesSource> Sources { get; }

    public LogParseSummary ParseSummary { get; }

    public SignalDecodingSummary DecodingSummary { get; }

    public long TailPosition { get; }

    public string PendingTailText { get; }

    public IReadOnlyList<byte> PendingTailBytes { get; }
}
