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
    ulong? DeviceTimestampRaw,
    string? DeviceTimeDomainId,
    long DeviceTimeEpoch,
    double? DeviceRelativeTimeSeconds,
    double? DeviceTimestampResolutionSeconds,
    long AdapterBatchSequence,
    int BatchIndex,
    long SessionSequence,
    CanFrame Frame,
    ulong? DeviceTimeZeroRaw = null,
    long DeviceTimeWrapCount = 0,
    long HostCaptureSequence = 0);
