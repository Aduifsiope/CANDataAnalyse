using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.SignalDecoding;

public sealed record SignalDecodingSummary
{
    public SignalDecodingSummary(
        long totalFrames,
        long unknownFrameCount,
        IEnumerable<uint> unknownCanIds,
        long decodeFailureCount,
        IEnumerable<SelectedSignal> missingSignals,
        IEnumerable<ObservedMessageKey>? observedMessages = null,
        long protocolMismatchFrameCount = 0,
        long compatibleProtocolMatchCount = 0)
    {
        ArgumentNullException.ThrowIfNull(unknownCanIds);
        ArgumentNullException.ThrowIfNull(missingSignals);

        TotalFrames = totalFrames;
        UnknownFrameCount = unknownFrameCount;
        UnknownCanIds = Array.AsReadOnly(
            unknownCanIds.Distinct().Order().ToArray());
        DecodeFailureCount = decodeFailureCount;
        MissingSignals = Array.AsReadOnly(missingSignals.ToArray());
        ObservedMessages = Array.AsReadOnly(
            (observedMessages ?? Array.Empty<ObservedMessageKey>())
                .Distinct()
                .OrderBy(message => message.MessageId)
                .ThenBy(message => message.MessageFormat)
                .ToArray());
        ProtocolMismatchFrameCount = protocolMismatchFrameCount;
        CompatibleProtocolMatchCount = compatibleProtocolMatchCount;
    }

    public long TotalFrames { get; }

    public long UnknownFrameCount { get; }

    public IReadOnlyList<uint> UnknownCanIds { get; }

    public long DecodeFailureCount { get; }

    public IReadOnlyList<SelectedSignal> MissingSignals { get; }

    public IReadOnlyList<ObservedMessageKey> ObservedMessages { get; }

    public long ProtocolMismatchFrameCount { get; }

    public long CompatibleProtocolMatchCount { get; }
}
