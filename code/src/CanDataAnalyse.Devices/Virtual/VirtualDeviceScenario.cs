using System.Threading.Channels;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;

namespace CanDataAnalyse.Devices.Virtual;

public sealed class VirtualDeviceScenario
{
    private readonly Dictionary<int, Channel<VirtualReceiveEvent>> _receiveEvents;
    private readonly Dictionary<int, CanOperationResult> _sendResults = new();
    private readonly Dictionary<int, TimeSpan> _sendDelays = new();
    private readonly Dictionary<int, CanOperationResult> _startResults = new();

    public VirtualDeviceScenario(
        string deviceInstanceId,
        CanDeviceCapabilities capabilities,
        string? displayName = null,
        FakeHostClock? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceInstanceId);
        Capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
        DeviceInstanceId = deviceInstanceId;
        DisplayName = displayName ?? deviceInstanceId;
        Clock = clock ?? new FakeHostClock();
        _receiveEvents = Enumerable.Range(0, capabilities.ChannelCount)
            .ToDictionary(
                channel => channel,
                _ => Channel.CreateUnbounded<VirtualReceiveEvent>(
                    new UnboundedChannelOptions
                    {
                        SingleReader = true,
                        SingleWriter = false,
                    }));
    }

    public string DeviceInstanceId { get; }

    public string DisplayName { get; }

    public CanDeviceCapabilities Capabilities { get; }

    public FakeHostClock Clock { get; }

    public int ConfigureCallCount { get; internal set; }

    public int SendCallCount { get; internal set; }

    public int StartCallCount { get; internal set; }

    public VirtualDeviceScenario EnqueueReceiveBatch(
        int channelIndex,
        IEnumerable<CanDeviceFrame> frames,
        TimeSpan? delay = null,
        int? devicePendingFrames = null,
        long knownDeviceDrops = 0,
        long knownDeviceOverflows = 0)
    {
        var channel = GetChannel(channelIndex);
        channel.Writer.TryWrite(new VirtualReceiveEvent(
            frames.ToArray(),
            delay ?? TimeSpan.Zero,
            devicePendingFrames,
            knownDeviceDrops,
            knownDeviceOverflows,
            null));
        return this;
    }

    public VirtualDeviceScenario Disconnect(int channelIndex)
    {
        EnqueueError(channelIndex, new CanDeviceError(
            CanDeviceErrorCode.DeviceDisconnected,
            "VIRTUAL_DISCONNECT",
            "The virtual device disconnected.",
            false));
        return this;
    }

    public VirtualDeviceScenario FaultChannel(
        int channelIndex,
        CanDeviceError? error = null)
    {
        EnqueueError(channelIndex, error ?? new CanDeviceError(
            CanDeviceErrorCode.ReceiveFailed,
            "VIRTUAL_CHANNEL_FAULT",
            "The virtual channel receive operation failed.",
            true));
        return this;
    }

    public VirtualDeviceScenario SetSendResult(int channelIndex, CanOperationResult result)
    {
        ValidateChannel(channelIndex);
        _sendResults[channelIndex] = result ?? throw new ArgumentNullException(nameof(result));
        return this;
    }

    public VirtualDeviceScenario SetSendDelay(int channelIndex, TimeSpan delay)
    {
        ValidateChannel(channelIndex);
        if (delay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delay));
        }

        _sendDelays[channelIndex] = delay;
        return this;
    }

    public VirtualDeviceScenario SetStartResult(int channelIndex, CanOperationResult result)
    {
        ValidateChannel(channelIndex);
        _startResults[channelIndex] = result ?? throw new ArgumentNullException(nameof(result));
        return this;
    }

    internal ChannelReader<VirtualReceiveEvent> GetReader(int channelIndex) =>
        GetChannel(channelIndex).Reader;

    internal CanOperationResult GetSendResult(int channelIndex) =>
        _sendResults.TryGetValue(channelIndex, out var result)
            ? result
            : CanOperationResult.Success();

    internal TimeSpan GetSendDelay(int channelIndex) =>
        _sendDelays.TryGetValue(channelIndex, out var delay)
            ? delay
            : TimeSpan.Zero;

    internal CanOperationResult GetStartResult(int channelIndex) =>
        _startResults.TryGetValue(channelIndex, out var result)
            ? result
            : CanOperationResult.Success();

    private void EnqueueError(int channelIndex, CanDeviceError error)
    {
        GetChannel(channelIndex).Writer.TryWrite(new VirtualReceiveEvent(
            Array.Empty<CanDeviceFrame>(),
            TimeSpan.Zero,
            null,
            0,
            0,
            error));
    }

    private Channel<VirtualReceiveEvent> GetChannel(int channelIndex)
    {
        ValidateChannel(channelIndex);
        return _receiveEvents[channelIndex];
    }

    private void ValidateChannel(int channelIndex)
    {
        if (!_receiveEvents.ContainsKey(channelIndex))
        {
            throw new ArgumentOutOfRangeException(nameof(channelIndex));
        }
    }

    internal sealed record VirtualReceiveEvent(
        IReadOnlyList<CanDeviceFrame> Frames,
        TimeSpan Delay,
        int? DevicePendingFrames,
        long KnownDeviceDrops,
        long KnownDeviceOverflows,
        CanDeviceError? Error);
}
