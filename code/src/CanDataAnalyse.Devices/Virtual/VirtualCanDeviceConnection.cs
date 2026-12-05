using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Time;
using System.Numerics;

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

    public async ValueTask<CanOperationResult> ConfigureChannelAsync(
        CanChannelConfiguration configuration,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TimeSpan delay;
        CanOperationResult result;
        lock (_gate)
        {
            if (_closed)
            {
                return CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen);
            }

            var validation = Device.Capabilities.Validate(configuration);
            if (!validation.Succeeded)
            {
                return validation;
            }

            if (_runningChannels.Contains(configuration.ChannelIndex))
            {
                return CanOperationResult.Failure(CanDeviceErrorCode.ChannelStateInvalid);
            }

            _scenario.ConfigureCallCount++;
            delay = _scenario.GetConfigureDelay(configuration.ChannelIndex);
            result = _scenario.GetConfigureResult(configuration.ChannelIndex);
        }

        if (delay > TimeSpan.Zero)
        {
            var delayCancellation = _scenario.ConfigureDelayIgnoresCancellation(
                configuration.ChannelIndex)
                ? CancellationToken.None
                : cancellationToken;
            await Task.Delay(delay, delayCancellation).ConfigureAwait(false);
            _scenario.Clock.Advance(delay);
        }

        if (result.Succeeded)
        {
            lock (_gate)
            {
                if (_closed)
                {
                    return CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen);
                }

                _configurations[configuration.ChannelIndex] = configuration;
            }
        }

        return result;
    }

    public async ValueTask<CanOperationResult> StartChannelAsync(
        int channelIndex,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TimeSpan delay;
        CanOperationResult result;
        Exception? exceptionToThrow;
        lock (_gate)
        {
            if (_closed)
            {
                return CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen);
            }

            if (!_configurations.ContainsKey(channelIndex))
            {
                return CanOperationResult.Failure(CanDeviceErrorCode.ChannelStateInvalid);
            }

            _scenario.StartCallCount++;
            delay = _scenario.GetStartDelay(channelIndex);
            result = _scenario.GetStartResult(channelIndex);
            exceptionToThrow = _scenario.GetStartException(channelIndex);
        }

        if (delay > TimeSpan.Zero)
        {
            var delayCancellation = _scenario.StartDelayIgnoresCancellation(channelIndex)
                ? CancellationToken.None
                : cancellationToken;
            await Task.Delay(delay, delayCancellation).ConfigureAwait(false);
            _scenario.Clock.Advance(delay);
        }

        if (exceptionToThrow is not null)
        {
            throw exceptionToThrow;
        }

        if (!result.Succeeded)
        {
            return result;
        }

        lock (_gate)
        {
            if (_closed)
            {
                return CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen);
            }

            _runningChannels.Add(channelIndex);
        }

        return CanOperationResult.Success();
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

            var result = _scenario.GetStopResult(channelIndex);
            if (result.Succeeded) _runningChannels.Remove(channelIndex);
            return ValueTask.FromResult(result);
        }
    }

    public async ValueTask<CanReceiveBatch> ReceiveAsync(
        int channelIndex,
        CancellationToken cancellationToken)
    {
        EnsureRunning(channelIndex);
        cancellationToken.ThrowIfCancellationRequested();
        if (_scenario.TryCreateContinuousReceive(channelIndex, out var continuousFrames))
        {
            _scenario.RecordReceiveCall(channelIndex);
            var continuousArrivalTime = _scenario.Clock.Capture();
            return new CanReceiveBatch(
                channelIndex,
                Interlocked.Increment(ref _batchSequence),
                continuousArrivalTime,
                StampReceiveFrames(continuousFrames!, continuousArrivalTime));
        }

        var next = await _scenario.GetReader(channelIndex).ReadAsync(cancellationToken)
            .ConfigureAwait(false);
        _scenario.RecordReceiveCall(channelIndex);
        if (next.Delay > TimeSpan.Zero)
        {
            await Task.Delay(next.Delay, cancellationToken).ConfigureAwait(false);
            _scenario.Clock.Advance(next.Delay);
        }

        if (next.Error is not null)
        {
            throw new CanDeviceOperationException(next.Error);
        }

        var batchArrivalTime = _scenario.Clock.Capture();
        return new CanReceiveBatch(
            channelIndex,
            Interlocked.Increment(ref _batchSequence),
            batchArrivalTime,
            StampReceiveFrames(next.Frames, batchArrivalTime),
            next.DevicePendingFrames,
            next.KnownDeviceDrops,
            next.KnownDeviceOverflows,
            next.ReportedErrorFrames);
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

        var submissionTime = _scenario.Clock.Capture();
        request.ReportSubmission(submissionTime);
        _scenario.SendSubmitted?.Invoke(request, submissionTime);
        _scenario.RecordSendStarted();
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                _scenario.Clock.Advance(delay);
            }

            if (!result.Succeeded)
            {
                return CanSendConfirmation.Failed(result.Error!, submissionTime);
            }

            var confirmationTime = _scenario.Clock.Capture();
            ulong? deviceTimestampRaw =
                Device.Capabilities.DeviceTimestamp.SendConfirmationTimestampAvailable
                    ? CaptureDeviceTimestamp(confirmationTime)
                    : null;
            _scenario.Clock.Advance(
                _scenario.GetPostSendCaptureClockAdvance(request.ChannelIndex));
            return CanSendConfirmation.Succeeded(
                submissionTime,
                confirmationTime,
                deviceTimestampRaw);
        }
        finally
        {
            _scenario.RecordSendCompleted();
        }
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

    public async ValueTask<CanOperationResult> CloseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_closed) return CanOperationResult.Success();
            _scenario.CloseCallCount++;
        }
        if (_scenario.CloseDelay > TimeSpan.Zero) await Task.Delay(_scenario.CloseDelay, cancellationToken).ConfigureAwait(false);
        if (!_scenario.CloseResult.Succeeded) return _scenario.CloseResult;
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

        return CanOperationResult.Success();
    }

    public async ValueTask DisposeAsync()
    {
        _scenario.DisposeCallCount++;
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

    private IReadOnlyList<CanDeviceFrame> StampReceiveFrames(
        IReadOnlyList<CanDeviceFrame> frames,
        HostTimeSample arrivalTime)
    {
        if (!Device.Capabilities.DeviceTimestamp.ReceiveTimestampAvailable)
        {
            return frames;
        }

        var deviceTimestampRaw = CaptureDeviceTimestamp(arrivalTime);
        return frames
            .Select(frame => frame.DeviceTimestampRaw is null
                ? frame.WithDeviceTimestamp(deviceTimestampRaw)
                : frame)
            .ToArray();
    }

    private ulong CaptureDeviceTimestamp(HostTimeSample sample)
    {
        var capability = Device.Capabilities.DeviceTimestamp;
        var raw = new BigInteger(sample.MonotonicTicks) * capability.TickDurationDenominator /
            (new BigInteger(_scenario.Clock.MonotonicFrequency) *
                capability.TickDurationNumerator);
        var modulus = capability.CounterModulus is { } explicitModulus
            ? new BigInteger(explicitModulus)
            : BigInteger.One << capability.CounterBitWidth;
        raw %= modulus;
        if (raw < BigInteger.Zero)
        {
            raw += modulus;
        }

        return (ulong)raw;
    }
}
