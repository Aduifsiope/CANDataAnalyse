using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.CsvTemplates;

internal sealed record CsvParsedRow(
    double TimestampSeconds,
    uint Id,
    CanFrameFormat Format,
    bool InferredFrameFormat,
    CanFrameKind Kind,
    IReadOnlyList<byte> Data,
    string? Channel,
    string? Direction,
    decimal? ExactTimestampSeconds = null,
    string? TimestampText = null);

internal readonly record struct CsvParsedTimestamp(double Seconds, decimal? ExactSeconds)
{
    public static implicit operator CsvParsedTimestamp(double seconds) => new(seconds, null);
    public static implicit operator double(CsvParsedTimestamp value) => value.Seconds;
    public static CsvParsedTimestamp FromSpan(TimeSpan span) => new(span.TotalSeconds, span.Ticks / (decimal)TimeSpan.TicksPerSecond);
    public static CsvParsedTimestamp FromDate(DateTimeOffset date) => new(
        LogParsing.LogTimestampResolver.ToUnixSeconds(date),
        (date.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / (decimal)TimeSpan.TicksPerSecond);
}
