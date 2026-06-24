namespace CanDataAnalyse.Core.LogParsing;

public sealed record LogFollowProgress(
    LogFollowStatus Status,
    long ProcessedBytes,
    long ProcessedLines,
    long AppendedLines,
    long AppendedFrames,
    string Message);
