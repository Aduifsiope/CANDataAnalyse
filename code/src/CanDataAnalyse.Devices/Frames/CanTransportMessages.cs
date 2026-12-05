using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Time;
using System.Collections.ObjectModel;

namespace CanDataAnalyse.Devices.Frames;

public sealed record CanReceiveBatch
{
    public CanReceiveBatch(
        int channelIndex,
        long adapterBatchSequence,
        HostTimeSample arrivalTime,
        IEnumerable<CanDeviceFrame> frames,
        int? devicePendingFrames = null,
        long knownDeviceDrops = 0,
        long knownDeviceOverflows = 0,
        long reportedErrorFrames = 0)
    {
        if (channelIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channelIndex));
        }

        if (adapterBatchSequence <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(adapterBatchSequence));
        }

        if (devicePendingFrames < 0 || knownDeviceDrops < 0 ||
            knownDeviceOverflows < 0 || reportedErrorFrames < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(devicePendingFrames));
        }

        ArgumentNullException.ThrowIfNull(frames);
        ChannelIndex = channelIndex;
        AdapterBatchSequence = adapterBatchSequence;
        ArrivalTime = arrivalTime ?? throw new ArgumentNullException(nameof(arrivalTime));
        Frames = new ReadOnlyCollection<CanDeviceFrame>(frames.ToArray());
        DevicePendingFrames = devicePendingFrames;
        KnownDeviceDrops = knownDeviceDrops;
        KnownDeviceOverflows = knownDeviceOverflows;
        ReportedErrorFrames = reportedErrorFrames;
    }

    private CanReceiveBatch(int channelIndex, int? devicePendingFrames)
    {
        if (channelIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channelIndex));
        }

        if (devicePendingFrames < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(devicePendingFrames));
        }

        ChannelIndex = channelIndex;
        AdapterBatchSequence = 0;
        ArrivalTime = null;
        Frames = Array.Empty<CanDeviceFrame>();
        DevicePendingFrames = devicePendingFrames;
    }

    public static CanReceiveBatch Empty(int channelIndex, int? devicePendingFrames = 0) =>
        new(channelIndex, devicePendingFrames);

    public int ChannelIndex { get; }

    public long AdapterBatchSequence { get; }

    public HostTimeSample? ArrivalTime { get; }

    public IReadOnlyList<CanDeviceFrame> Frames { get; }

    public int? DevicePendingFrames { get; }

    public long KnownDeviceDrops { get; }

    public long KnownDeviceOverflows { get; }

    public long ReportedErrorFrames { get; }
}

public sealed record CanSendRequest
{
    private readonly Action<HostTimeSample>? _submissionObserver;

    public CanSendRequest(int channelIndex, CanDeviceFrame frame)
        : this(channelIndex, frame, null)
    {
    }

    internal CanSendRequest(int channelIndex, CanDeviceFrame frame, Action<HostTimeSample>? submissionObserver)
    {
        if (channelIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channelIndex));
        }

        ChannelIndex = channelIndex;
        Frame = frame ?? throw new ArgumentNullException(nameof(frame));
        _submissionObserver = submissionObserver;
    }

    public int ChannelIndex { get; }

    public CanDeviceFrame Frame { get; }

    internal Guid? InjectionOwner { get; init; }

    // Adapters report their original SDK-boundary capture before invoking the SDK.
    public void ReportSubmission(HostTimeSample submissionTime)
    {
        ArgumentNullException.ThrowIfNull(submissionTime);
        _submissionObserver?.Invoke(submissionTime);
    }
}

public sealed record CanSendConfirmation(
    CanOperationResult Result,
    HostTimeSample? SubmissionTime,
    HostTimeSample? ConfirmationTime,
    ulong? DeviceTimestampRaw = null)
{
    public static CanSendConfirmation Succeeded(
        HostTimeSample confirmationTime,
        ulong? deviceTimestampRaw = null) =>
        new(
            CanOperationResult.Success(),
            confirmationTime,
            confirmationTime,
            deviceTimestampRaw);

    public static CanSendConfirmation Succeeded(
        HostTimeSample submissionTime,
        HostTimeSample confirmationTime,
        ulong? deviceTimestampRaw = null) =>
        new(
            CanOperationResult.Success(),
            submissionTime,
            confirmationTime,
            deviceTimestampRaw);

    public static CanSendConfirmation Failed(
        CanDeviceError error,
        HostTimeSample? submissionTime = null) =>
        new(new CanOperationResult(false, error), submissionTime, null, null);
}
