using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Devices.Session;

public sealed record OnlineCanFrame(
    Guid SessionId,
    string AdapterType,
    string DeviceInstanceId,
    int ChannelIndex,
    CanFrameDirection Direction,
    DateTimeOffset HostTimestamp,
    long HostMonotonicTicks,
    long? DeviceTimestampTicks,
    long AdapterBatchSequence,
    int BatchIndex,
    long SessionSequence,
    CanFrame Frame);
