using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;

namespace CanDataAnalyse.Devices.Virtual;

internal sealed class VirtualCanDeviceConnection : ICanDeviceConnection
{
    private readonly object _gate = new();
    private readonly VirtualDeviceScenario _scenario;
    private readonly Action _onClosed;
    private readonly Dictionary<int, CanChannelConfiguration> _configurations = new();
    private readonly HashSet<int> _runningChannels = new();
    private long _batchSequence;
    private bool _closed;

    public VirtualCanDeviceConnection(
        CanDeviceDescriptor device,
        VirtualDeviceScenario scenario,
        Action onClosed)
    {
        Device = device;
        _scenario = scenario;
        _onClosed = onClosed;
    }

    public CanDeviceDescriptor Device { get; }

    public ValueTask<CanOperationResult> ConfigureChannelAsync(
        CanChannelConfiguration configuration,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_closed)
            {
                return ValueTask.FromResult(CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen));
            }

            var validation = Device.Capabilities.Validate(configuration);
            if (!validation.Succeeded)
            {
                return ValueTask.FromResult(validation);
            }

            if (_runningChannels.Contains(configuration.ChannelIndex))
            {
                return ValueTask.FromResult(CanOperationResult.Failure(CanDeviceErrorCode.ChannelStateInvalid));
            }

            _scenario.ConfigureCallCount++;
            _configurations[configuration.ChannelIndex] = configuration;
            return ValueTask.FromResult(CanOperationResult.Success());
        }
    }

    public ValueTask<CanOperationResult> StartChannelAsync(
        int channelIndex,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_closed)
            {
                return ValueTask.FromResult(CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen));
            }

            if (!_configurations.ContainsKey(channelIndex))
            {
                return ValueTask.FromResult(CanOperationResult.Failure(CanDeviceErrorCode.ChannelStateInvalid));
            }

            _scenario.StartCallCount++;
            var result = _scenario.GetStartResult(channelIndex);
            if (!result.Succeeded)
            {
                return ValueTask.FromResult(result);
            }

            _runningChannels.Add(channelIndex);
            return ValueTask.FromResult(CanOperationResult.Success());
        }
    }

    public ValueTask<CanOperationResult> StopChannelAsync(
        int channelIndex,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_closed)
            {
                return ValueTask.FromResult(CanOperationResult.Success());
            }

            _runningChannels.Remove(channelIndex);
            return ValueTask.FromResult(CanOperationResult.Success());
        }
    }

    public async ValueTask<CanReceiveBatch> ReceiveAsync(
        int channelIndex,
        CancellationToken cancellationToken)
    {
        EnsureRunning(channelIndex);
        var next = await _scenario.GetReader(channelIndex).ReadAsync(cancellationToken)
            .ConfigureAwait(false);
        if (next.Delay > TimeSpan.Zero)
        {
            await Task.Delay(next.Delay, cancellationToken).ConfigureAwait(false);
            _scenario.Clock.Advance(next.Delay);
        }

        if (next.Error is not null)
        {
            throw new CanDeviceOperationException(next.Error);
        }

        return new CanReceiveBatch(
            channelIndex,
            Interlocked.Increment(ref _batchSequence),
            _scenario.Clock.Capture(),
            next.Frames,
            next.DevicePendingFrames,
            next.KnownDeviceDrops,
            next.KnownDeviceOverflows);
    }

    public async ValueTask<CanSendConfirmation> SendAsync(
        CanSendRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureRunning(request.ChannelIndex);

        CanOperationResult result;
        TimeSpan delay;
        lock (_gate)
        {
            var configuration = _configurations[request.ChannelIndex];
            if (configuration.Mode == CanChannelMode.ListenOnly)
            {
                return CanSendConfirmation.Failed(new CanDeviceError(
                    CanDeviceErrorCode.ChannelStateInvalid,
                    "VIRTUAL_LISTEN_ONLY",
                    "Cannot transmit on a listen-only channel.",
                    true));
            }

            _scenario.SendCallCount++;
            result = _scenario.GetSendResult(request.ChannelIndex);
            delay = _scenario.GetSendDelay(request.ChannelIndex);
        }

        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            _scenario.Clock.Advance(delay);
        }

        return result.Succeeded
            ? CanSendConfirmation.Succeeded(_scenario.Clock.Capture())
            : CanSendConfirmation.Failed(result.Error!);
    }

    public ValueTask<CanDeviceRuntimeStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            IReadOnlyDictionary<int, bool> states = Enumerable
                .Range(0, Device.Capabilities.ChannelCount)
                .ToDictionary(index => index, _runningChannels.Contains);
            return ValueTask.FromResult(new CanDeviceRuntimeStatus(!_closed, states));
        }
    }

    public ValueTask<CanOperationResult> CloseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var notify = false;
        lock (_gate)
        {
            if (!_closed)
            {
                _closed = true;
                _runningChannels.Clear();
                notify = true;
            }
        }

        if (notify)
        {
            _onClosed();
        }

        return ValueTask.FromResult(CanOperationResult.Success());
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private void EnsureRunning(int channelIndex)
    {
        lock (_gate)
        {
            if (_closed)
            {
                throw new CanDeviceOperationException(new CanDeviceError(
                    CanDeviceErrorCode.DeviceNotOpen,
                    "VIRTUAL_CLOSED",
                    "The virtual device is closed.",
                    false));
            }

            if (!_runningChannels.Contains(channelIndex))
            {
                throw new CanDeviceOperationException(new CanDeviceError(
                    CanDeviceErrorCode.ChannelStateInvalid,
                    "VIRTUAL_NOT_RUNNING",
                    "The virtual channel is not running.",
                    true));
            }
        }
    }
}
