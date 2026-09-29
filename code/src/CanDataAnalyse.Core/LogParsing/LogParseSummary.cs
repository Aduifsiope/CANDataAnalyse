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
    bool IsPossiblyOutOfOrder,
    long ClassicDataFrames = 0,
    long CanFdDataFrames = 0,
    long CanFdBitRateSwitchFrames = 0,
    long CanFdErrorStateIndicatorFrames = 0,
    long CorrectedTimestampAnomalies = 0);
