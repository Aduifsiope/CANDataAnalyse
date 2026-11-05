using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.CanalystII;

internal sealed class CanalystIIDeviceConnection : ICanDeviceConnection
{
    private const int ReceiveBatchCapacity = 2500;
    private const int EmptyPollDelayMilliseconds = 2;
    private readonly object _gate = new();
    private readonly ICanalystNativeApi _native;
    private readonly int _deviceIndex;
    private readonly IHostClock _clock;
    private readonly Action<int> _onClosed;
    private readonly Dictionary<int, CanChannelConfiguration> _configurations = new();
    private readonly HashSet<int> _runningChannels = new();
    private readonly long[] _batchSequences;
    private bool _closed;
    private bool _closeFailed;

    public CanalystIIDeviceConnection(
        ICanalystNativeApi native,
        int deviceIndex,
        CanDeviceDescriptor device,
        IHostClock clock,
        Action<int> onClosed)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _deviceIndex = deviceIndex;
        Device = device ?? throw new ArgumentNullException(nameof(device));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _onClosed = onClosed ?? throw new ArgumentNullException(nameof(onClosed));
        _batchSequences = new long[device.Capabilities.ChannelCount];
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
                return ValueTask.FromResult(DeviceNotOpen());
            }

            if (_closeFailed)
            {
                return ValueTask.FromResult(CloseFailedState());
            }

            var validation = Device.Capabilities.Validate(configuration);
            if (!validation.Succeeded)
            {
                return ValueTask.FromResult(validation);
            }

            if (_runningChannels.Contains(configuration.ChannelIndex))
            {
                return ValueTask.FromResult(ChannelStateInvalid());
            }

            var timing = CanalystIIBitrateTable.Get(configuration.ArbitrationBitrate);
            var acceptanceFilter = configuration.AcceptanceFilter ??
                CanAcceptanceFilter.AcceptAll;
            var nativeConfiguration = new CanalystInitConfiguration(
                acceptanceFilter.AcceptanceCode,
                acceptanceFilter.AcceptanceMask,
                (byte)acceptanceFilter.Mode,
                timing.Timing0,
                timing.Timing1,
                MapMode(configuration.Mode));
            var result = _native.InitializeChannel(
                _deviceIndex,
                configuration.ChannelIndex,
                nativeConfiguration);
            if (result != 1)
            {
                return ValueTask.FromResult(NativeFailure(
                    result,
                    "INIT",
                    CanDeviceErrorCode.ConfigurationNotSupported));
            }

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
                return ValueTask.FromResult(DeviceNotOpen());
            }

            if (_closeFailed)
            {
                return ValueTask.FromResult(CloseFailedState());
            }

            if (!_configurations.ContainsKey(channelIndex) ||
                _runningChannels.Contains(channelIndex))
            {
                return ValueTask.FromResult(ChannelStateInvalid());
            }

            var clearResult = _native.ClearBuffer(_deviceIndex, channelIndex);
            if (clearResult != 1)
            {
                return ValueTask.FromResult(NativeFailure(
                    clearResult,
                    "CLEAR_BUFFER",
                    CanDeviceErrorCode.ChannelStateInvalid));
            }

            var startResult = _native.StartChannel(_deviceIndex, channelIndex);
            if (startResult != 1)
            {
                return ValueTask.FromResult(NativeFailure(
                    startResult,
                    "START",
                    CanDeviceErrorCode.ChannelStateInvalid));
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
                return ValueTask.FromResult(DeviceNotOpen());
            }

            if (_closeFailed)
            {
                return ValueTask.FromResult(CloseFailedState());
            }

            if (!_runningChannels.Contains(channelIndex))
            {
                return ValueTask.FromResult(ChannelStateInvalid());
            }

            var result = _native.ResetChannel(_deviceIndex, channelIndex);
            if (result != 1)
            {
                return ValueTask.FromResult(NativeFailure(
                    result,
                    "RESET",
                    CanDeviceErrorCode.ChannelStateInvalid));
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
        cancellationToken.ThrowIfCancellationRequested();

        var pending = _native.GetReceiveCount(_deviceIndex, channelIndex);
        ThrowIfDisconnected(pending, "GET_RECEIVE_COUNT");
        if (pending == 0)
        {
            await Task.Delay(EmptyPollDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            return CanReceiveBatch.Empty(channelIndex);
        }

        var capacity = checked((int)Math.Min(pending, ReceiveBatchCapacity));
        var received = _native.Receive(_deviceIndex, channelIndex, capacity, 0);
        var arrivalTime = _clock.Capture();
        ThrowIfDisconnected(received.NativeResult, "RECEIVE");
        if (received.NativeResult != received.Frames.Count)
        {
            throw CreateException(
                CanDeviceErrorCode.ReceiveFailed,
                $"CANALYST_RECEIVE_COUNT_{received.NativeResult}_{received.Frames.Count}",
                "CANalyst-II returned an inconsistent receive count.",
                false);
        }

        CanDeviceFrame[] frames;
        try
        {
            frames = received.Frames.Select(ToDeviceFrame).ToArray();
        }
        catch (Exception exception) when (exception is ArgumentException or
            ArgumentOutOfRangeException or InvalidOperationException)
        {
            throw CreateException(
                CanDeviceErrorCode.ReceiveFailed,
                "CANALYST_INVALID_RECEIVE_FRAME",
                exception.Message,
                false);
        }

        var remaining = _native.GetReceiveCount(_deviceIndex, channelIndex);
        ThrowIfDisconnected(remaining, "GET_RECEIVE_COUNT_AFTER_RECEIVE");
        return CreateBatch(
            channelIndex,
            arrivalTime,
            frames,
            checked((int)Math.Min(remaining, int.MaxValue)));
    }

    public ValueTask<CanSendConfirmation> SendAsync(
        CanSendRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_closed)
            {
                return ValueTask.FromResult(CanSendConfirmation.Failed(DeviceNotOpen().Error!));
            }

            if (_closeFailed)
            {
                return ValueTask.FromResult(CanSendConfirmation.Failed(
                    CloseFailedState().Error!));
            }

            if (!_runningChannels.Contains(request.ChannelIndex) ||
                !_configurations.TryGetValue(request.ChannelIndex, out var configuration) ||
                configuration.Mode == CanChannelMode.ListenOnly)
            {
                return ValueTask.FromResult(CanSendConfirmation.Failed(
                    ChannelStateInvalid().Error!));
            }

            if (request.Frame.Protocol != CanProtocolType.ClassicCan)
            {
                return ValueTask.FromResult(CanSendConfirmation.Failed(
                    CanOperationResult.Failure(
                        CanDeviceErrorCode.ConfigurationNotSupported,
                        "CANalyst-II supports Classic CAN transmission only.",
                        "CANALYST_CAN_FD_NOT_SUPPORTED").Error!));
            }

            var submissionTime = _clock.Capture();
            request.ReportSubmission(submissionTime);
            var result = _native.Transmit(
                _deviceIndex,
                request.ChannelIndex,
                new[] { ToNativeFrame(request.Frame) });
            if (result == 1)
            {
                return ValueTask.FromResult(CanSendConfirmation.Succeeded(
                    submissionTime,
                    _clock.Capture()));
            }

            return ValueTask.FromResult(CanSendConfirmation.Failed(
                NativeFailure(result, "TRANSMIT", CanDeviceErrorCode.SendFailed).Error!,
                submissionTime));
        }
    }

    public ValueTask<CanDeviceRuntimeStatus> GetStatusAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var channels = Enumerable.Range(0, Device.Capabilities.ChannelCount)
                .ToDictionary(index => index, index => _runningChannels.Contains(index));
            if (_closed)
            {
                return ValueTask.FromResult(new CanDeviceRuntimeStatus(false, channels));
            }

            if (_closeFailed)
            {
                return ValueTask.FromResult(new CanDeviceRuntimeStatus(
                    false,
                    channels,
                    CloseFailedState().Error));
            }

            foreach (var channelIndex in _runningChannels)
            {
                if (_native.GetReceiveCount(_deviceIndex, channelIndex) == uint.MaxValue)
                {
                    return ValueTask.FromResult(new CanDeviceRuntimeStatus(
                        false,
                        channels,
                        CreateError(
                            CanDeviceErrorCode.DeviceDisconnected,
                            "CANALYST_STATUS_FFFFFFFF",
                            "CANalyst-II is disconnected.",
                            false)));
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
                foreach (var channelIndex in _runningChannels.ToArray())
                {
                    _ = _native.ResetChannel(_deviceIndex, channelIndex);
                }
            }

            var result = _native.CloseDevice(_deviceIndex);
            if (result != 1)
            {
                _runningChannels.Clear();
                _configurations.Clear();
                _closeFailed = true;
                return ValueTask.FromResult(CloseFailedState(result));
            }

            _runningChannels.Clear();
            _configurations.Clear();
            _closeFailed = false;
            _closed = true;
            _onClosed(_deviceIndex);
            return ValueTask.FromResult(CanOperationResult.Success());
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await CloseAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private CanReceiveBatch CreateBatch(
        int channelIndex,
        HostTimeSample arrivalTime,
        IReadOnlyList<CanDeviceFrame> frames,
        int pendingFrames) =>
        new(
            channelIndex,
            Interlocked.Increment(ref _batchSequences[channelIndex]),
            arrivalTime,
            frames,
            pendingFrames);

    private void EnsureRunning(int channelIndex)
    {
        lock (_gate)
        {
            if (_closed)
            {
                throw CreateException(
                    CanDeviceErrorCode.DeviceNotOpen,
                    "CANALYST_DEVICE_CLOSED",
                    "CANalyst-II is closed.",
                    false);
            }

            if (_closeFailed)
            {
                throw new CanDeviceOperationException(CloseFailedState().Error!);
            }

            if (!_runningChannels.Contains(channelIndex))
            {
                throw CreateException(
                    CanDeviceErrorCode.ChannelStateInvalid,
                    "CANALYST_CHANNEL_NOT_RUNNING",
                    "The CANalyst-II channel is not running.",
                    true);
            }
        }
    }

    private static CanDeviceFrame ToDeviceFrame(CanalystCanObject frame)
    {
        if (frame.DataLength is < 0 or > 8 ||
            (!frame.IsRemote && frame.Data.Count != frame.DataLength))
        {
            throw new ArgumentException("CANalyst-II returned an invalid Classic CAN length.");
        }

        var format = frame.IsExtended ? CanFrameFormat.Extended : CanFrameFormat.Standard;
        ulong? deviceTimestampRaw = frame.HasTimestamp ? frame.Timestamp : null;
        return frame.IsRemote
            ? CanDeviceFrame.CreateClassicRemoteFrame(
                frame.Id,
                format,
                frame.DataLength,
                deviceTimestampRaw)
            : CanDeviceFrame.CreateClassicDataFrame(
                frame.Id,
                format,
                frame.Data.ToArray(),
                deviceTimestampRaw);
    }

    private static CanalystCanObject ToNativeFrame(CanDeviceFrame frame) =>
        new(
            frame.Id,
            0,
            false,
            0,
            frame.Kind == CanFrameKind.Remote,
            frame.Format == CanFrameFormat.Extended,
            frame.DlcCode,
            frame.Data.ToArray());

    private static byte MapMode(CanChannelMode mode) => mode switch
    {
        CanChannelMode.Normal => 0,
        CanChannelMode.ListenOnly => 1,
        CanChannelMode.SelfReception => 2,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private static void ThrowIfDisconnected(uint result, string operation)
    {
        if (result == uint.MaxValue)
        {
            throw CreateException(
                CanDeviceErrorCode.DeviceDisconnected,
                $"CANALYST_{operation}_FFFFFFFF",
                "CANalyst-II is disconnected.",
                false);
        }
    }

    private static CanOperationResult NativeFailure(
        uint result,
        string operation,
        CanDeviceErrorCode fallbackCode) =>
        new(false, CreateError(
            result == uint.MaxValue ? CanDeviceErrorCode.DeviceDisconnected : fallbackCode,
            $"CANALYST_{operation}_{result:X8}",
            result == uint.MaxValue
                ? "CANalyst-II is disconnected."
                : $"CANalyst-II {operation} failed.",
            result != uint.MaxValue));

    private static CanOperationResult DeviceNotOpen() =>
        CanOperationResult.Failure(
            CanDeviceErrorCode.DeviceNotOpen,
            "CANalyst-II is closed.",
            "CANALYST_DEVICE_CLOSED");

    private static CanOperationResult CloseFailedState(uint? nativeResult = null) =>
        CanOperationResult.Failure(
            CanDeviceErrorCode.CloseFailed,
            "CANalyst-II close failed; only another close attempt is allowed.",
            nativeResult is null
                ? "CANALYST_CLOSE_FAILED_STATE"
                : $"CANALYST_CLOSE_{nativeResult.Value:X8}");

    private static CanOperationResult ChannelStateInvalid() =>
        CanOperationResult.Failure(
            CanDeviceErrorCode.ChannelStateInvalid,
            "The CANalyst-II channel state does not allow this operation.",
            "CANALYST_CHANNEL_STATE",
            true);

    private static CanDeviceError CreateError(
        CanDeviceErrorCode code,
        string adapterCode,
        string message,
        bool recoverable) =>
        new(code, adapterCode, message, recoverable);

    private static CanDeviceOperationException CreateException(
        CanDeviceErrorCode code,
        string adapterCode,
        string message,
        bool recoverable) =>
        new(CreateError(code, adapterCode, message, recoverable));
}
