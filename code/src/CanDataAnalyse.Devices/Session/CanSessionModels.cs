using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Capabilities;

namespace CanDataAnalyse.Devices.Session;

public enum CanDeviceSessionState
{
    Open,
    Closing,
    Closed,
    Faulted,
}

public enum CanChannelState
{
    Unconfigured,
    Configured,
    Starting,
    Running,
    Stopping,
    Faulted,
}

public enum CanSessionIntegrity
{
    Complete,
    Incomplete,
    TimeContinuityLost,
}

public enum CanSessionPrimaryTimeSource
{
    DeviceRelativeTime,
}

public enum CanDeviceTimeDomainContinuity
{
    AwaitingFirstTimestamp,
    Continuous,
    ContinuityLost,
}

public sealed record CanDeviceTimeDomainSnapshot(
    string DomainId,
    long Epoch,
    ulong? ZeroRawTimestamp,
    long WrapCount,
    CanDeviceTimeDomainContinuity Continuity,
    double TimestampResolutionSeconds);

public sealed record OnlineCanSessionOptions(
    int IngressBatchCapacity = 256,
    bool RequireExplicitTransmitUnlock = false)
{
    public int ValidatedIngressBatchCapacity => IngressBatchCapacity > 0
        ? IngressBatchCapacity
        : throw new ArgumentOutOfRangeException(nameof(IngressBatchCapacity));
}

public sealed record CanChannelStatusSnapshot(
    int ChannelIndex,
    CanChannelState State,
    CanChannelConfiguration? Configuration,
    bool IsTransmitUnlocked,
    double ReceiveFramesPerSecond,
    long TotalReceivedFrames,
    long TotalTransmittedFrames,
    DateTimeOffset? LastReceiveTime,
    double? LastReceiveDeviceRelativeTimeSeconds,
    long IngressQueueDepth,
    int? DevicePendingFrames,
    long KnownDeviceDrops,
    long KnownDeviceOverflows,
    long ApplicationQueueOverflows);

public sealed record OnlineCanSessionSnapshot(
    Guid SessionId,
    CanDeviceSessionState DeviceState,
    CanSessionIntegrity Integrity,
    CanSessionPrimaryTimeSource PrimaryTimeSource,
    CanDeviceTimestampCapability DeviceTimestampCapability,
    IReadOnlyList<CanDeviceTimeDomainSnapshot> DeviceTimeDomains,
    long MonotonicFrequency,
    long TotalReceivedFrames,
    long TotalTransmittedFrames,
    long CompleteSubscriptionOverflows,
    IReadOnlyList<CanChannelStatusSnapshot> Channels,
    CanDeviceError? LastError,
    IReadOnlyList<CanSessionDiagnostic> Diagnostics,
    long IntegrityAlertVersion = 0,
    CanSessionDiagnostic? LatestIntegrityAlert = null);

public sealed record CanSessionOpenResult(
    bool Succeeded,
    OnlineCanSession? Session,
    CanDeviceError? Error)
{
    public static CanSessionOpenResult Success(OnlineCanSession session) => new(true, session, null);

    public static CanSessionOpenResult Failure(CanDeviceError error) => new(false, null, error);
}
