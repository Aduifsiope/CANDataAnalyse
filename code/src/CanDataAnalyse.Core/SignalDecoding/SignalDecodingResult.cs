namespace CanDataAnalyse.Core.SignalDecoding;

public sealed record SignalDecodingResult
{
    public SignalDecodingResult(
        IEnumerable<SignalTimeSeries> series,
        SignalDecodingSummary summary)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(summary);

        Series = Array.AsReadOnly(series.ToArray());
        Summary = summary;
    }

    public IReadOnlyList<SignalTimeSeries> Series { get; }

    public SignalDecodingSummary Summary { get; }
}
