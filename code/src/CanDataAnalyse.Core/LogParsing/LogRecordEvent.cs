using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public sealed record LogRecordSource(string FilePath, long RecordNumber, long FirstLine, long LastLine, string RawRecord)
{
    public RecordedLogFrameMetadata? Recording { get; init; }
    public OnlineLogFrameReference? Online { get; init; }
}

public sealed record OnlineLogFrameReference(Guid RecordingId, Guid SessionId, string AdapterType,
    string DeviceInstanceId, long SessionSequence, int ChannelIndex, CanFrameDirection Direction,
    string? TimeDomainId, long Epoch, ulong? RawTimestamp, ulong? ZeroRawTimestamp, long WrapCount,
    ulong TickDurationNumerator, ulong TickDurationDenominator, int CounterBitWidth, ulong? CounterModulus);

public sealed record RecordedLogFrameMetadata(Guid RecordingId, Guid SessionId, string AdapterType,
    string DeviceInstanceId, int PartIndex, long SessionSequence, string MetadataPath, long MetadataLine,
    string? TimeDomainId, long Epoch, ulong? RawTimestamp, ulong? ZeroRawTimestamp, long WrapCount,
    ulong TickDurationNumerator, ulong TickDurationDenominator, double? ResolutionSeconds,
    int ChannelIndex, CanFrameDirection Direction, long AdapterBatchSequence, int BatchIndex)
{
    public int CounterBitWidth { get; init; }
    public ulong? CounterModulus { get; init; }
    public string TimestampScope { get; init; } = "";
}

public sealed record LogRecordEvent(
    LogRecordSource Source,
    IncrementalLogLineParseKind Kind,
    CanFrame? Frame,
    decimal? TimestampSeconds,
    string? TimestampText,
    string? IssueCode);

public interface ILogEventParser
{
    Task<LogParseSummary> ParseEventsAsync(LogParseRequest request,
        Func<LogRecordEvent, CancellationToken, ValueTask> eventConsumer,
        IProgress<LogParseProgress>? progress = null, CancellationToken cancellationToken = default);
}
