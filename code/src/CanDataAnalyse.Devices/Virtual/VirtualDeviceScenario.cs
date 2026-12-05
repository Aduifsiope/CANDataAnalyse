using System.Threading.Channels;
using System.Collections.Concurrent;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Virtual;

public sealed class VirtualDeviceScenario
{
    private readonly Dictionary<int, Channel<VirtualReceiveEvent>> _receiveEvents;
    private readonly Dictionary<int, CanOperationResult> _sendResults = new();
    private readonly Dictionary<int, TimeSpan> _sendDelays = new();
    private readonly Dictionary<int, TimeSpan> _postSendCaptureClockAdvances = new();
    private readonly Dictionary<int, CanOperationResult> _configureResults = new();
    private readonly Dictionary<int, TimeSpan> _configureDelays = new();
    private readonly HashSet<int> _configureDelaysIgnoringCancellation = new();
    private readonly Dictionary<int, CanOperationResult> _startResults = new();
    private readonly Dictionary<int, CanOperationResult> _stopResults = new();
    private readonly Dictionary<int, TimeSpan> _startDelays = new();
    private readonly HashSet<int> _startDelaysIgnoringCancellation = new();
    private readonly Dictionary<int, Exception> _startExceptions = new();
    private readonly ConcurrentDictionary<int, CanDeviceFrame> _continuousReceiveFrames = new();
    private readonly long[] _receiveCallCounts;
    private int _activeSendCalls;
    private int _maximumConcurrentSendCalls;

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
        _receiveCallCounts = new long[capabilities.ChannelCount];
    }

    public string DeviceInstanceId { get; }

    public string DisplayName { get; }

    public CanDeviceCapabilities Capabilities { get; }

    public FakeHostClock Clock { get; }

    public int ConfigureCallCount { get; internal set; }

    public int SendCallCount { get; internal set; }

    internal Action<CanSendRequest, HostTimeSample>? SendSubmitted { get; set; }

    public int MaximumConcurrentSendCalls => Volatile.Read(ref _maximumConcurrentSendCalls);

    public int StartCallCount { get; internal set; }
    public int CloseCallCount { get; internal set; }
    public int DisposeCallCount { get; internal set; }
    internal CanOperationResult CloseResult { get; private set; } = CanOperationResult.Success();
    internal TimeSpan CloseDelay { get; private set; }

    public VirtualDeviceScenario SetCloseResult(CanOperationResult result)
    {
        CloseResult = result ?? throw new ArgumentNullException(nameof(result));
        return this;
    }

    public VirtualDeviceScenario SetCloseDelay(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        CloseDelay = delay;
        return this;
    }

    public long GetReceiveCallCount(int channelIndex)
    {
        ValidateChannel(channelIndex);
        return Interlocked.Read(ref _receiveCallCounts[channelIndex]);
    }

    public VirtualDeviceScenario EnqueueReceiveBatch(
        int channelIndex,
        IEnumerable<CanDeviceFrame> frames,
        TimeSpan? delay = null,
        int? devicePendingFrames = null,
        long knownDeviceDrops = 0,
        long knownDeviceOverflows = 0,
        long reportedErrorFrames = 0)
    {
        var channel = GetChannel(channelIndex);
        channel.Writer.TryWrite(new VirtualReceiveEvent(
            frames.ToArray(),
            delay ?? TimeSpan.Zero,
            devicePendingFrames,
            knownDeviceDrops,
            knownDeviceOverflows,
            null,
            reportedErrorFrames));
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

    public VirtualDeviceScenario SetPostSendCaptureClockAdvance(
        int channelIndex,
        TimeSpan advance)
    {
        ValidateDelay(channelIndex, advance);
        _postSendCaptureClockAdvances[channelIndex] = advance;
        return this;
    }

    public VirtualDeviceScenario SetConfigureResult(int channelIndex, CanOperationResult result)
    {
        ValidateChannel(channelIndex);
        _configureResults[channelIndex] = result ?? throw new ArgumentNullException(nameof(result));
        return this;
    }

    public VirtualDeviceScenario SetConfigureDelay(
        int channelIndex,
        TimeSpan delay,
        bool ignoreCancellation = false)
    {
        ValidateDelay(channelIndex, delay);
        _configureDelays[channelIndex] = delay;
        if (ignoreCancellation)
        {
            _configureDelaysIgnoringCancellation.Add(channelIndex);
        }
        else
        {
            _configureDelaysIgnoringCancellation.Remove(channelIndex);
        }

        return this;
    }

    public VirtualDeviceScenario SetStartResult(int channelIndex, CanOperationResult result)
    {
        ValidateChannel(channelIndex);
        _startResults[channelIndex] = result ?? throw new ArgumentNullException(nameof(result));
        return this;
    }

    public VirtualDeviceScenario SetStopResult(int channelIndex, CanOperationResult result)
    {
        ValidateChannel(channelIndex);
        _stopResults[channelIndex] = result ?? throw new ArgumentNullException(nameof(result));
        return this;
    }

    public VirtualDeviceScenario SetStartDelay(
        int channelIndex,
        TimeSpan delay,
        bool ignoreCancellation = false)
    {
        ValidateDelay(channelIndex, delay);
        _startDelays[channelIndex] = delay;
        if (ignoreCancellation)
        {
            _startDelaysIgnoringCancellation.Add(channelIndex);
        }
        else
        {
            _startDelaysIgnoringCancellation.Remove(channelIndex);
        }

        return this;
    }

    public VirtualDeviceScenario SetStartException(int channelIndex, CanDeviceError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return SetStartException(channelIndex, new CanDeviceOperationException(error));
    }

    public VirtualDeviceScenario SetStartException(int channelIndex, Exception exception)
    {
        ValidateChannel(channelIndex);
        _startExceptions[channelIndex] = exception ?? throw new ArgumentNullException(nameof(exception));
        return this;
    }

    public VirtualDeviceScenario SetContinuousReceive(
        int channelIndex,
        CanDeviceFrame frame)
    {
        ValidateChannel(channelIndex);
        _continuousReceiveFrames[channelIndex] = frame ?? throw new ArgumentNullException(nameof(frame));
        return this;
    }

    public VirtualDeviceScenario StopContinuousReceive(int channelIndex)
    {
        ValidateChannel(channelIndex);
        _continuousReceiveFrames.TryRemove(channelIndex, out _);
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

    internal TimeSpan GetPostSendCaptureClockAdvance(int channelIndex) =>
        _postSendCaptureClockAdvances.TryGetValue(channelIndex, out var advance)
            ? advance
            : TimeSpan.Zero;

    internal void RecordSendStarted()
    {
        var active = Interlocked.Increment(ref _activeSendCalls);
        var maximum = Volatile.Read(ref _maximumConcurrentSendCalls);
        while (active > maximum)
        {
            var observed = Interlocked.CompareExchange(
                ref _maximumConcurrentSendCalls,
                active,
                maximum);
            if (observed == maximum)
            {
                break;
            }

            maximum = observed;
        }
    }

    internal void RecordSendCompleted() => Interlocked.Decrement(ref _activeSendCalls);

    internal CanOperationResult GetConfigureResult(int channelIndex) =>
        _configureResults.TryGetValue(channelIndex, out var result)
            ? result
            : CanOperationResult.Success();

    internal TimeSpan GetConfigureDelay(int channelIndex) =>
        _configureDelays.TryGetValue(channelIndex, out var delay)
            ? delay
            : TimeSpan.Zero;

    internal bool ConfigureDelayIgnoresCancellation(int channelIndex) =>
        _configureDelaysIgnoringCancellation.Contains(channelIndex);

    internal CanOperationResult GetStartResult(int channelIndex) =>
        _startResults.TryGetValue(channelIndex, out var result)
            ? result
            : CanOperationResult.Success();

    internal CanOperationResult GetStopResult(int channelIndex) =>
        _stopResults.TryGetValue(channelIndex, out var result)
            ? result
            : CanOperationResult.Success();

    internal TimeSpan GetStartDelay(int channelIndex) =>
        _startDelays.TryGetValue(channelIndex, out var delay)
            ? delay
            : TimeSpan.Zero;

    internal bool StartDelayIgnoresCancellation(int channelIndex) =>
        _startDelaysIgnoringCancellation.Contains(channelIndex);

    internal Exception? GetStartException(int channelIndex) =>
        _startExceptions.TryGetValue(channelIndex, out var error)
            ? error
            : null;

    internal bool TryCreateContinuousReceive(
        int channelIndex,
        out IReadOnlyList<CanDeviceFrame>? frames)
    {
        if (_continuousReceiveFrames.TryGetValue(channelIndex, out var frame))
        {
            frames = new[] { frame };
            return true;
        }

        frames = null;
        return false;
    }

    internal void RecordReceiveCall(int channelIndex) =>
        Interlocked.Increment(ref _receiveCallCounts[channelIndex]);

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

    private void ValidateDelay(int channelIndex, TimeSpan delay)
    {
        ValidateChannel(channelIndex);
        if (delay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delay));
        }
    }

    internal sealed record VirtualReceiveEvent(
        IReadOnlyList<CanDeviceFrame> Frames,
        TimeSpan Delay,
        int? DevicePendingFrames,
        long KnownDeviceDrops,
        long KnownDeviceOverflows,
        CanDeviceError? Error,
        long ReportedErrorFrames = 0);
}
