using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public sealed record IncrementalLogLineParseResult(
    IncrementalLogLineParseKind Kind,
    CanFrame? Frame = null,
    decimal? SourceTimestampSeconds = null,
    string? SourceTimestampText = null,
    string? EvidenceIssueCode = null)
{
    public static IncrementalLogLineParseResult DataFrame(CanFrame frame) =>
        new(IncrementalLogLineParseKind.DataFrame, frame);

    internal static IncrementalLogLineParseResult DataFrameWithoutPayload { get; } =
        new(IncrementalLogLineParseKind.DataFrame);

    public static IncrementalLogLineParseResult ErrorLine { get; } =
        new(IncrementalLogLineParseKind.ErrorLine);

    public static IncrementalLogLineParseResult IgnoredLine { get; } =
        new(IncrementalLogLineParseKind.IgnoredLine);

    public static IncrementalLogLineParseResult RemoteFrame { get; } =
        new(IncrementalLogLineParseKind.RemoteFrame);

    public static IncrementalLogLineParseResult ErrorFrame { get; } =
        new(IncrementalLogLineParseKind.ErrorFrame);
}
