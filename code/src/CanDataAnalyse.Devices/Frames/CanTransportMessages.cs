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
        long knownDeviceOverflows = 0)
    {
        if (channelIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channelIndex));
        }

        if (adapterBatchSequence <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(adapterBatchSequence));
        }

        if (devicePendingFrames < 0 || knownDeviceDrops < 0 || knownDeviceOverflows < 0)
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
    }

    public int ChannelIndex { get; }

    public long AdapterBatchSequence { get; }

    public HostTimeSample ArrivalTime { get; }

    public IReadOnlyList<CanDeviceFrame> Frames { get; }

    public int? DevicePendingFrames { get; }

    public long KnownDeviceDrops { get; }

    public long KnownDeviceOverflows { get; }
}

public sealed record CanSendRequest
{
    public CanSendRequest(int channelIndex, CanDeviceFrame frame)
    {
        if (channelIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channelIndex));
        }

        ChannelIndex = channelIndex;
        Frame = frame ?? throw new ArgumentNullException(nameof(frame));
    }

    public int ChannelIndex { get; }

    public CanDeviceFrame Frame { get; }
}

public sealed record CanSendConfirmation(
    CanOperationResult Result,
    HostTimeSample? ConfirmationTime)
{
    public static CanSendConfirmation Succeeded(HostTimeSample confirmationTime) =>
        new(CanOperationResult.Success(), confirmationTime);

    public static CanSendConfirmation Failed(CanDeviceError error) =>
        new(new CanOperationResult(false, error), null);
}
