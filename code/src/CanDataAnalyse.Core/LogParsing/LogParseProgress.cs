namespace CanDataAnalyse.Core.LogParsing;

public sealed record LogParseProgress(
    string Stage,
    long ProcessedBytes,
    long TotalBytes,
    long ProcessedLines,
    double Percent);
