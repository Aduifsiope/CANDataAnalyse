using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.GcUsbCan;

internal sealed class GcUsbCanDeviceConnection : ICanDeviceConnection
{
    private const int ReceiveCapacity = 2500;
    private readonly object _gate = new();
    private readonly IGcUsbCanNativeApi _native;
    private readonly uint _type;
    private readonly int _index;
    private readonly IHostClock _clock;
    private readonly Action<uint, int> _onClosed;
    private readonly Dictionary<int, CanChannelConfiguration> _configurations = new();
    private readonly HashSet<int> _running = new();
    private readonly long[] _batchSequences;
    private bool _closed;
    private bool _closeFailed;

    public GcUsbCanDeviceConnection(IGcUsbCanNativeApi native, uint type, int index,
        CanDeviceDescriptor device, IHostClock clock, Action<uint, int> onClosed)
    {
        _native = native;
        _type = type;
        _index = index;
        Device = device;
        _clock = clock;
        _onClosed = onClosed;
        _batchSequences = new long[device.Capabilities.ChannelCount];
    }

    public CanDeviceDescriptor Device { get; }

    public ValueTask<CanOperationResult> ConfigureChannelAsync(
        CanChannelConfiguration configuration, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (Unavailable() is { } unavailable)
            {
                return ValueTask.FromResult(unavailable);
            }

            var validation = Device.Capabilities.Validate(configuration);
            if (!validation.Succeeded)
            {
                return ValueTask.FromResult(validation);
            }

            if (_running.Contains(configuration.ChannelIndex))
            {
                return ValueTask.FromResult(InvalidState());
            }

            var filter = configuration.AcceptanceFilter ?? CanAcceptanceFilter.AcceptAll;
            if (filter.Mode != CanAcceptanceFilterMode.AllFrameFormats)
            {
                return ValueTask.FromResult(CanOperationResult.Failure(
                    CanDeviceErrorCode.ConfigurationNotSupported,
                    "GC USBCAN cannot select standard-only or extended-only acceptance.",
                    "GC_FILTER_MODE_UNSUPPORTED"));
            }

            var timing = GcUsbCanBitrateTable.Get(configuration.ArbitrationBitrate);
            var nativeConfig = new GcUsbCanInitNative
            {
                AcceptanceCode = filter.AcceptanceCode,
                AcceptanceMask = filter.AcceptanceMask,
                Filter = filter == CanAcceptanceFilter.AcceptAll ? (byte)0 : (byte)1,
                Timing0 = timing.Timing0,
                Timing1 = timing.Timing1,
                Mode = configuration.Mode switch
                {
                    CanChannelMode.Normal => 0,
                    CanChannelMode.ListenOnly => 1,
                    CanChannelMode.SelfReception => 2,
                    _ => throw new ArgumentOutOfRangeException(nameof(configuration)),
                },
            };
            var result = _native.Initialize(_type, _index,
                configuration.ChannelIndex, nativeConfig);
            if (result != 1)
            {
                return ValueTask.FromResult(NativeFailure(result, "INIT",
                    CanDeviceErrorCode.ConfigurationNotSupported));
            }

            _configurations[configuration.ChannelIndex] = configuration;
            return ValueTask.FromResult(CanOperationResult.Success());
        }
    }

    public ValueTask<CanOperationResult> StartChannelAsync(
        int channelIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (Unavailable() is { } unavailable)
            {
                return ValueTask.FromResult(unavailable);
            }

            if (!_configurations.ContainsKey(channelIndex) || _running.Contains(channelIndex))
            {
                return ValueTask.FromResult(InvalidState());
            }

            var cleared = _native.ClearBuffer(_type, _index, channelIndex);
            if (cleared != 1)
            {
                return ValueTask.FromResult(NativeFailure(cleared, "CLEAR_BUFFER",
                    CanDeviceErrorCode.ChannelStateInvalid));
            }

            var result = _native.Start(_type, _index, channelIndex);
            if (result != 1)
            {
                return ValueTask.FromResult(NativeFailure(result, "START",
                    CanDeviceErrorCode.ChannelStateInvalid));
            }

            _running.Add(channelIndex);
            return ValueTask.FromResult(CanOperationResult.Success());
        }
    }

    public ValueTask<CanOperationResult> StopChannelAsync(
        int channelIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (Unavailable() is { } unavailable)
            {
                return ValueTask.FromResult(unavailable);
            }

            if (!_running.Contains(channelIndex))
            {
                return ValueTask.FromResult(InvalidState());
            }

            var result = _native.Reset(_type, _index, channelIndex);
            if (result != 1)
            {
                return ValueTask.FromResult(NativeFailure(result, "RESET",
                    CanDeviceErrorCode.ChannelStateInvalid));
            }

            _running.Remove(channelIndex);
            return ValueTask.FromResult(CanOperationResult.Success());
        }
    }

    public async ValueTask<CanReceiveBatch> ReceiveAsync(
        int channelIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GcUsbCanReceiveResult received;
        HostTimeSample arrival;
        uint remaining;
        lock (_gate)
        {
            EnsureRunning(channelIndex);
            var pending = _native.GetReceiveCount(_type, _index, channelIndex);
            ThrowIfDisconnected(pending, "GET_RECEIVE_COUNT");
            if (pending == 0)
            {
                received = new GcUsbCanReceiveResult(0, Array.Empty<GcUsbCanFrame>());
                arrival = null!;
                remaining = 0;
            }
            else
            {
                received = _native.Receive(_type, _index, channelIndex,
                    checked((int)Math.Min(pending, ReceiveCapacity)));
                arrival = received.NativeResult == 0 ? null! : _clock.Capture();
                ThrowIfDisconnected(received.NativeResult, "RECEIVE");
                remaining = _native.GetReceiveCount(_type, _index, channelIndex);
                ThrowIfDisconnected(remaining, "GET_RECEIVE_COUNT_AFTER_RECEIVE");
            }
        }

        if (received.NativeResult == 0)
        {
            await Task.Delay(2, cancellationToken).ConfigureAwait(false);
            return CanReceiveBatch.Empty(channelIndex, checked((int)Math.Min(remaining, int.MaxValue)));
        }

        if (received.NativeResult != received.Frames.Count)
        {
            throw Error(CanDeviceErrorCode.ReceiveFailed, "GC_RECEIVE_COUNT_INVALID",
                "GC USBCAN returned an inconsistent receive count.");
        }

        CanDeviceFrame[] frames;
        try
        {
            frames = received.Frames.Select(ToDeviceFrame).ToArray();
        }
        catch (Exception exception) when (exception is ArgumentException or
            ArgumentOutOfRangeException or InvalidOperationException)
        {
            throw Error(CanDeviceErrorCode.ReceiveFailed, "GC_RECEIVE_FRAME_INVALID",
                exception.Message);
        }

        return new CanReceiveBatch(channelIndex,
            Interlocked.Increment(ref _batchSequences[channelIndex]),
            arrival, frames,
            checked((int)Math.Min(remaining, int.MaxValue)));
    }

    public ValueTask<CanSendConfirmation> SendAsync(
        CanSendRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (Unavailable() is { } unavailable)
            {
                return ValueTask.FromResult(CanSendConfirmation.Failed(unavailable.Error!));
            }

            if (!_running.Contains(request.ChannelIndex) ||
                !_configurations.TryGetValue(request.ChannelIndex, out var configuration) ||
                configuration.Mode == CanChannelMode.ListenOnly)
            {
                return ValueTask.FromResult(CanSendConfirmation.Failed(InvalidState().Error!));
            }

            if (request.Frame.Protocol != CanProtocolType.ClassicCan)
            {
                return ValueTask.FromResult(CanSendConfirmation.Failed(
                    CanOperationResult.Failure(CanDeviceErrorCode.ConfigurationNotSupported,
                        "GC USBCAN supports Classic CAN only.", "GC_CAN_FD_UNSUPPORTED").Error!));
            }

            var frame = new GcUsbCanFrame(
                request.Frame.Id, 0, false,
                request.Frame.Kind == CanFrameKind.Remote,
                request.Frame.Format == CanFrameFormat.Extended,
                checked((byte)request.Frame.DlcCode), request.Frame.Data.ToArray());
            var submission = _clock.Capture();
            request.ReportSubmission(submission);
            var result = _native.Transmit(_type, _index, request.ChannelIndex, frame);
            return ValueTask.FromResult(result == 1
                ? CanSendConfirmation.Succeeded(submission, _clock.Capture())
                : CanSendConfirmation.Failed(
                    NativeFailure(result, "TRANSMIT", CanDeviceErrorCode.SendFailed).Error!,
                    submission));
        }
    }

    public ValueTask<CanDeviceRuntimeStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var channels = Enumerable.Range(0, Device.Capabilities.ChannelCount)
                .ToDictionary(channel => channel, channel => _running.Contains(channel));
            if (_closed || _closeFailed)
            {
                return ValueTask.FromResult(new CanDeviceRuntimeStatus(false, channels,
                    _closeFailed ? CloseFailed().Error : null));
            }

            foreach (var channel in _running)
            {
                if (_native.GetReceiveCount(_type, _index, channel) == uint.MaxValue)
                {
                    return ValueTask.FromResult(new CanDeviceRuntimeStatus(false, channels,
                        NativeFailure(uint.MaxValue, "STATUS",
                            CanDeviceErrorCode.DeviceDisconnected).Error));
                }
            }

            return ValueTask.FromResult(new CanDeviceRuntimeStatus(true, channels));
        }
    }

    public ValueTask<CanOperationResult> CloseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_closed)
            {
                return ValueTask.FromResult(CanOperationResult.Success());
            }

            if (!_closeFailed)
            {
                foreach (var channel in _running)
                {
                    _ = _native.Reset(_type, _index, channel);
                }
            }

            var result = _native.Close(_type, _index);
            if (result != 1)
            {
                _running.Clear();
                _configurations.Clear();
                _closeFailed = true;
                return ValueTask.FromResult(CloseFailed());
            }

            _running.Clear();
            _configurations.Clear();
            _closed = true;
            _closeFailed = false;
            _onClosed(_type, _index);
            return ValueTask.FromResult(CanOperationResult.Success());
        }
    }

    public async ValueTask DisposeAsync() =>
        _ = await CloseAsync(CancellationToken.None).ConfigureAwait(false);

    private void EnsureRunning(int channelIndex)
    {
        if (Unavailable() is { } unavailable)
        {
            throw new CanDeviceOperationException(unavailable.Error!);
        }

        if (!_running.Contains(channelIndex))
        {
            throw new CanDeviceOperationException(InvalidState().Error!);
        }
    }

    private CanOperationResult? Unavailable() => _closed
        ? CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen,
            "GC USBCAN is closed.", "GC_DEVICE_CLOSED")
        : _closeFailed ? CloseFailed() : null;

    private static CanDeviceFrame ToDeviceFrame(GcUsbCanFrame frame)
    {
        if (frame.DataLength > 8 || (!frame.IsRemote && frame.Data.Count != frame.DataLength))
        {
            throw new ArgumentException("GC USBCAN returned an invalid Classic CAN length.");
        }

        var format = frame.IsExtended ? CanFrameFormat.Extended : CanFrameFormat.Standard;
        ulong? timestamp = frame.HasTimestamp ? frame.Timestamp : null;
        return frame.IsRemote
            ? CanDeviceFrame.CreateClassicRemoteFrame(frame.Id, format,
                frame.DataLength, timestamp)
            : CanDeviceFrame.CreateClassicDataFrame(frame.Id, format,
                frame.Data.ToArray(), timestamp);
    }

    private static void ThrowIfDisconnected(uint result, string operation)
    {
        if (result == uint.MaxValue)
        {
            throw new CanDeviceOperationException(
                NativeFailure(result, operation, CanDeviceErrorCode.DeviceDisconnected).Error!);
        }
    }

    private static CanOperationResult NativeFailure(uint result, string operation,
        CanDeviceErrorCode fallback) => CanOperationResult.Failure(
            result == uint.MaxValue ? CanDeviceErrorCode.DeviceDisconnected : fallback,
            result == uint.MaxValue ? "GC USBCAN is disconnected." : $"GC USBCAN {operation} failed.",
            $"GC_{operation}_{result:X8}",
            result != uint.MaxValue);

    private static CanOperationResult InvalidState() => CanOperationResult.Failure(
        CanDeviceErrorCode.ChannelStateInvalid,
        "GC USBCAN channel state does not allow this operation.",
        "GC_CHANNEL_STATE", true);

    private static CanOperationResult CloseFailed() => CanOperationResult.Failure(
        CanDeviceErrorCode.CloseFailed,
        "GC USBCAN close failed; only another close attempt is allowed.",
        "GC_CLOSE_FAILED");

    private static CanDeviceOperationException Error(CanDeviceErrorCode code,
        string adapterCode, string message) =>
        new(new CanDeviceError(code, adapterCode, message, false));
}
