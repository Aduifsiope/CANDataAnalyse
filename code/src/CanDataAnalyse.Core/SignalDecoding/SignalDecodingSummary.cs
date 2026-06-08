using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.SignalDecoding;

public sealed record SignalDecodingSummary
{
    public SignalDecodingSummary(
        long totalFrames,
        long unknownFrameCount,
        IEnumerable<uint> unknownCanIds,
        long decodeFailureCount,
        IEnumerable<SelectedSignal> missingSignals)
    {
        ArgumentNullException.ThrowIfNull(unknownCanIds);
        ArgumentNullException.ThrowIfNull(missingSignals);

        TotalFrames = totalFrames;
        UnknownFrameCount = unknownFrameCount;
        UnknownCanIds = Array.AsReadOnly(
            unknownCanIds.Distinct().Order().ToArray());
        DecodeFailureCount = decodeFailureCount;
        MissingSignals = Array.AsReadOnly(missingSignals.ToArray());
    }

    public long TotalFrames { get; }

    public long UnknownFrameCount { get; }

    public IReadOnlyList<uint> UnknownCanIds { get; }

    public long DecodeFailureCount { get; }

    public IReadOnlyList<SelectedSignal> MissingSignals { get; }
}
