using CanDataAnalyse.Devices.Errors;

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

public sealed record OnlineCanSessionOptions(int IngressBatchCapacity = 256)
{
    public int ValidatedIngressBatchCapacity => IngressBatchCapacity > 0
        ? IngressBatchCapacity
        : throw new ArgumentOutOfRangeException(nameof(IngressBatchCapacity));
}

public sealed record CanChannelStatusSnapshot(
    int ChannelIndex,
    CanChannelState State,
    double ReceiveFramesPerSecond,
    long TotalReceivedFrames,
    long TotalTransmittedFrames,
    DateTimeOffset? LastReceiveTime,
    long IngressQueueDepth,
    int? DevicePendingFrames,
    long KnownDeviceDrops,
    long KnownDeviceOverflows,
    long ApplicationQueueOverflows);

public sealed record OnlineCanSessionSnapshot(
    Guid SessionId,
    CanDeviceSessionState DeviceState,
    CanSessionIntegrity Integrity,
    long MonotonicFrequency,
    long TotalReceivedFrames,
    long TotalTransmittedFrames,
    long CompleteSubscriptionOverflows,
    IReadOnlyList<CanChannelStatusSnapshot> Channels,
    CanDeviceError? LastError,
    IReadOnlyList<CanSessionDiagnostic> Diagnostics);

public sealed record CanSessionOpenResult(
    bool Succeeded,
    OnlineCanSession? Session,
    CanDeviceError? Error)
{
    public static CanSessionOpenResult Success(OnlineCanSession session) => new(true, session, null);

    public static CanSessionOpenResult Failure(CanDeviceError error) => new(false, null, error);
}
