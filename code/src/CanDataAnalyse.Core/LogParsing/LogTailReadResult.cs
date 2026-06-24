namespace CanDataAnalyse.Core.LogParsing;

public sealed record LogTailReadResult(
    IReadOnlyList<string> Lines,
    long Position,
    bool IsTruncated = false,
    string? Message = null);
