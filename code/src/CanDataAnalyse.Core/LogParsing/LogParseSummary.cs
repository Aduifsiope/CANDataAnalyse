namespace CanDataAnalyse.Core.LogParsing;

public sealed record LogParseSummary(
    LogParseStatus Status,
    long TotalLines,
    long DataFrames,
    long ErrorLines,
    long IgnoredLines,
    long RemoteFrames,
    long ErrorFrames,
    long TimestampRegressions,
    long InferredFrameFormats,
    bool IsPossiblyOutOfOrder);
