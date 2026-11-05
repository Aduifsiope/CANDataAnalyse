using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.ZlgUsbCanII;

internal sealed class ZlgUsbCanIIDeviceConnection : ICanDeviceConnection
{
    private const int ReceiveBatchCapacity = 2500;
    private const int EmptyPollDelayMilliseconds = 2;
    private const uint ExtendedFrameFlag = 0x80000000;
    private const uint RemoteFrameFlag = 0x40000000;
    private const uint ErrorFrameFlag = 0x20000000;
    private const uint IdentifierMask = 0x1FFFFFFF;
    private readonly object _gate = new();
    private readonly IZlgUsbCanNativeApi _native;
    private readonly ZlgUsbCanDeviceProfile _profile;
    private readonly int _deviceIndex;
    private readonly nint _deviceHandle;
    private readonly IHostClock _clock;
    private readonly Action<uint, int> _onClosed;
    private readonly Dictionary<int, CanChannelConfiguration> _configurations = new();
    private readonly Dictionary<int, nint> _channelHandles = new();
    private readonly HashSet<int> _runningChannels = new();
    private readonly long[] _batchSequences;
    private bool _closed;
    private bool _closeFailed;

    public ZlgUsbCanIIDeviceConnection(
        IZlgUsbCanNativeApi native,
        ZlgUsbCanDeviceProfile profile,
        int deviceIndex,
        nint deviceHandle,
        CanDeviceDescriptor device,
        IHostClock clock,
        Action<uint, int> onClosed)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _deviceIndex = deviceIndex;
        _deviceHandle = deviceHandle != 0
            ? deviceHandle
            : throw new ArgumentOutOfRangeException(nameof(deviceHandle));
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

            var acceptanceFilter = configuration.AcceptanceFilter ??
                CanAcceptanceFilter.AcceptAll;
            if (acceptanceFilter.Mode != CanAcceptanceFilterMode.AllFrameFormats)
            {
                return ValueTask.FromResult(CanOperationResult.Failure(
                    CanDeviceErrorCode.ConfigurationNotSupported,
                    $"ZLG {_profile.ModelName} does not expose a verified standard-only or extended-only filter.",
                    "ZLG_FILTER_MODE_NOT_VERIFIED"));
            }

            var bitrateResult = _native.SetBaudRate(
                _deviceHandle,
                _profile,
                configuration.ChannelIndex,
                configuration.ArbitrationBitrate);
            if (bitrateResult != ZlgUsbCanNativeLibrary.StatusOk)
            {
                return ValueTask.FromResult(NativeFailure(
                    bitrateResult,
                    "SET_BAUD_RATE",
                    CanDeviceErrorCode.ConfigurationNotSupported));
            }

            var channelHandle = _native.InitializeChannel(
                _deviceHandle,
                _profile,
                configuration.ChannelIndex,
                new ZlgUsbCanInitConfiguration(
                    acceptanceFilter.AcceptanceCode,
                    acceptanceFilter.AcceptanceMask,
                    Filter: 0,
                    MapMode(configuration.Mode)));
            if (channelHandle == 0)
            {
                return ValueTask.FromResult(CanOperationResult.Failure(
                    CanDeviceErrorCode.ConfigurationNotSupported,
                    $"ZLG {_profile.ModelName} channel initialization returned an invalid handle.",
                    "ZLG_INIT_INVALID_HANDLE"));
            }

            _channelHandles[configuration.ChannelIndex] = channelHandle;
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
                !_channelHandles.TryGetValue(channelIndex, out var channelHandle) ||
                _runningChannels.Contains(channelIndex))
            {
                return ValueTask.FromResult(ChannelStateInvalid());
            }

            var clearResult = _native.ClearBuffer(channelHandle);
            if (clearResult != ZlgUsbCanNativeLibrary.StatusOk)
            {
                return ValueTask.FromResult(NativeFailure(
                    clearResult,
                    "CLEAR_BUFFER",
                    CanDeviceErrorCode.ChannelStateInvalid));
            }

            var startResult = _native.StartChannel(channelHandle);
            if (startResult != ZlgUsbCanNativeLibrary.StatusOk)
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

            if (!_runningChannels.Contains(channelIndex) ||
                !_channelHandles.TryGetValue(channelIndex, out var channelHandle))
            {
                return ValueTask.FromResult(ChannelStateInvalid());
            }

            var result = _native.ResetChannel(channelHandle);
            if (result != ZlgUsbCanNativeLibrary.StatusOk)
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
        var channelHandle = GetRunningChannelHandle(channelIndex);
        cancellationToken.ThrowIfCancellationRequested();

        var pending = _native.GetReceiveCount(channelHandle);
        ThrowIfReceiveFailed(pending, "GET_RECEIVE_COUNT");
        if (pending == 0)
        {
            ThrowIfOffline("EMPTY_POLL");
            await Task.Delay(EmptyPollDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            return CanReceiveBatch.Empty(channelIndex);
        }

        var capacity = checked((int)Math.Min(pending, ReceiveBatchCapacity));
        var received = _native.Receive(channelHandle, capacity, 0);
        ThrowIfReceiveFailed(received.NativeResult, "RECEIVE");
        if (received.NativeResult == 0)
        {
            ThrowIfOffline("RECEIVE_EMPTY");
            return CanReceiveBatch.Empty(channelIndex);
        }

        if (received.NativeResult != received.Frames.Count)
        {
            throw CreateException(
                CanDeviceErrorCode.ReceiveFailed,
                $"ZLG_RECEIVE_COUNT_{received.NativeResult}_{received.Frames.Count}",
                $"ZLG {_profile.ModelName} returned an inconsistent receive count.",
                false);
        }

        List<CanDeviceFrame> frames = new(received.Frames.Count);
        var errorFrameCount = 0;
        try
        {
            foreach (var nativeFrame in received.Frames)
            {
                if ((nativeFrame.CanId & ErrorFrameFlag) != 0)
                {
                    errorFrameCount++;
                    continue;
                }

                frames.Add(ToDeviceFrame(nativeFrame));
            }
        }
        catch (Exception exception) when (exception is ArgumentException or
            ArgumentOutOfRangeException or InvalidOperationException)
        {
            throw CreateException(
                CanDeviceErrorCode.ReceiveFailed,
                "ZLG_INVALID_RECEIVE_FRAME",
                exception.Message,
                false);
        }

        var arrivalTime = _clock.Capture();
        var remaining = _native.GetReceiveCount(channelHandle);
        ThrowIfReceiveFailed(remaining, "GET_RECEIVE_COUNT_AFTER_RECEIVE");
        return CreateBatch(
            channelIndex,
            arrivalTime,
            frames,
            checked((int)Math.Min(remaining, int.MaxValue)),
            errorFrameCount);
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
                !_channelHandles.TryGetValue(request.ChannelIndex, out var channelHandle) ||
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
                        $"ZLG {_profile.ModelName} is limited to Classic CAN transmission in M22B.",
                        "ZLG_CAN_FD_NOT_SUPPORTED").Error!));
            }

            var submissionTime = _clock.Capture();
            request.ReportSubmission(submissionTime);
            var result = _native.Transmit(
                channelHandle,
                new[] { ToNativeFrame(request.Frame) });
            if (result == 1)
            {
                return ValueTask.FromResult(CanSendConfirmation.Succeeded(
                    submissionTime,
                    _clock.Capture()));
            }

            if (_native.IsDeviceOnline(_deviceHandle) != ZlgUsbCanNativeLibrary.StatusOnline)
            {
                return ValueTask.FromResult(CanSendConfirmation.Failed(
                    CreateError(
                        CanDeviceErrorCode.DeviceDisconnected,
                        "ZLG_TRANSMIT_OFFLINE",
                        $"ZLG {_profile.ModelName} is disconnected.",
                        false),
                    submissionTime));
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

            if (_native.IsDeviceOnline(_deviceHandle) != ZlgUsbCanNativeLibrary.StatusOnline)
            {
                return ValueTask.FromResult(new CanDeviceRuntimeStatus(
                    false,
                    channels,
                    CreateError(
                        CanDeviceErrorCode.DeviceDisconnected,
                        "ZLG_STATUS_OFFLINE",
                        $"ZLG {_profile.ModelName} is disconnected.",
                        false)));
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
                    if (_channelHandles.TryGetValue(channelIndex, out var channelHandle))
                    {
                        _ = _native.ResetChannel(channelHandle);
                    }
                }
            }

            var result = _native.CloseDevice(_deviceHandle);
            if (result != ZlgUsbCanNativeLibrary.StatusOk)
            {
                _runningChannels.Clear();
                _configurations.Clear();
                _channelHandles.Clear();
                _closeFailed = true;
                return ValueTask.FromResult(CloseFailedState(result));
            }

            _runningChannels.Clear();
            _configurations.Clear();
            _channelHandles.Clear();
            _closeFailed = false;
            _closed = true;
            _onClosed(_profile.DeviceType, _deviceIndex);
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
        int pendingFrames,
        int errorFrameCount) =>
        new(
            channelIndex,
            Interlocked.Increment(ref _batchSequences[channelIndex]),
            arrivalTime,
            frames,
            pendingFrames,
            reportedErrorFrames: errorFrameCount);

    private nint GetRunningChannelHandle(int channelIndex)
    {
        lock (_gate)
        {
            if (_closed)
            {
                throw CreateException(
                    CanDeviceErrorCode.DeviceNotOpen,
                    "ZLG_DEVICE_CLOSED",
                    $"ZLG {_profile.ModelName} is closed.",
                    false);
            }

            if (_closeFailed)
            {
                throw new CanDeviceOperationException(CloseFailedState().Error!);
            }

            if (!_runningChannels.Contains(channelIndex) ||
                !_channelHandles.TryGetValue(channelIndex, out var channelHandle))
            {
                throw CreateException(
                    CanDeviceErrorCode.ChannelStateInvalid,
                    "ZLG_CHANNEL_NOT_RUNNING",
                    $"The ZLG {_profile.ModelName} channel is not running.",
                    true);
            }

            return channelHandle;
        }
    }

    private void ThrowIfReceiveFailed(uint result, string operation)
    {
        if (result != ZlgUsbCanNativeLibrary.InvalidReceiveCount)
        {
            return;
        }

        if (_native.IsDeviceOnline(_deviceHandle) != ZlgUsbCanNativeLibrary.StatusOnline)
        {
            throw CreateException(
                CanDeviceErrorCode.DeviceDisconnected,
                $"ZLG_{operation}_OFFLINE",
                $"ZLG {_profile.ModelName} is disconnected.",
                false);
        }

        throw CreateException(
            CanDeviceErrorCode.ReceiveFailed,
            $"ZLG_{operation}_FFFFFFFF",
            $"ZLG {_profile.ModelName} returned an invalid receive count.",
            true);
    }

    private void ThrowIfOffline(string operation)
    {
        if (_native.IsDeviceOnline(_deviceHandle) == ZlgUsbCanNativeLibrary.StatusOnline)
        {
            return;
        }

        throw CreateException(
            CanDeviceErrorCode.DeviceDisconnected,
            $"ZLG_{operation}_OFFLINE",
            $"ZLG {_profile.ModelName} is disconnected.",
            false);
    }

    private CanDeviceFrame ToDeviceFrame(ZlgUsbCanObject frame)
    {
        var isExtended = (frame.CanId & ExtendedFrameFlag) != 0;
        var isRemote = (frame.CanId & RemoteFrameFlag) != 0;
        var isError = (frame.CanId & ErrorFrameFlag) != 0;
        var id = frame.CanId & IdentifierMask;
        if (isError)
        {
            throw new ArgumentException(
                $"ZLG {_profile.ModelName} returned an unsupported error frame.");
        }

        if (frame.DataLength is < 0 or > 8 ||
            (!isRemote && frame.Data.Count != frame.DataLength) ||
            (!isExtended && id > 0x7FF))
        {
            throw new ArgumentException(
                $"ZLG {_profile.ModelName} returned an invalid Classic CAN frame.");
        }

        var format = isExtended ? CanFrameFormat.Extended : CanFrameFormat.Standard;
        return isRemote
            ? CanDeviceFrame.CreateClassicRemoteFrame(
                id,
                format,
                frame.DataLength,
                frame.Timestamp)
            : CanDeviceFrame.CreateClassicDataFrame(
                id,
                format,
                frame.Data.ToArray(),
                frame.Timestamp);
    }

    private static ZlgUsbCanObject ToNativeFrame(CanDeviceFrame frame)
    {
        var canId = frame.Id;
        if (frame.Format == CanFrameFormat.Extended)
        {
            canId |= ExtendedFrameFlag;
        }

        if (frame.Kind == CanFrameKind.Remote)
        {
            canId |= RemoteFrameFlag;
        }

        return new ZlgUsbCanObject(
            canId,
            frame.DlcCode,
            frame.Data.ToArray(),
            Timestamp: 0);
    }

    private static byte MapMode(CanChannelMode mode) => mode switch
    {
        CanChannelMode.Normal => 0,
        CanChannelMode.ListenOnly => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private CanOperationResult NativeFailure(
        uint result,
        string operation,
        CanDeviceErrorCode fallbackCode) =>
        new(false, CreateError(
            fallbackCode,
            $"ZLG_{operation}_{result:X8}",
            $"ZLG {_profile.ModelName} {operation} failed.",
            true));

    private CanOperationResult DeviceNotOpen() =>
        CanOperationResult.Failure(
            CanDeviceErrorCode.DeviceNotOpen,
            $"ZLG {_profile.ModelName} is closed.",
            "ZLG_DEVICE_CLOSED");

    private CanOperationResult CloseFailedState(uint? nativeResult = null) =>
        CanOperationResult.Failure(
            CanDeviceErrorCode.CloseFailed,
            $"ZLG {_profile.ModelName} close failed; only another close attempt is allowed.",
            nativeResult is null
                ? "ZLG_CLOSE_FAILED_STATE"
                : $"ZLG_CLOSE_{nativeResult.Value:X8}");

    private CanOperationResult ChannelStateInvalid() =>
        CanOperationResult.Failure(
            CanDeviceErrorCode.ChannelStateInvalid,
            $"The ZLG {_profile.ModelName} channel state does not allow this operation.",
            "ZLG_CHANNEL_STATE",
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
