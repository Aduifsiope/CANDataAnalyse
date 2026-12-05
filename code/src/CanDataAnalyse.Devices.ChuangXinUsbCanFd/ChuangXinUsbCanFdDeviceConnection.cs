using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.ChuangXinUsbCanFd;

internal sealed class ChuangXinUsbCanFdDeviceConnection : ICanDeviceConnection, IBufferedCanDeviceConnection
{
    private const int ReceiveBatchCapacity = 2500;
    private const int EmptyPollDelayMilliseconds = 2;
    private const uint ExtendedFrameFlag = 0x80000000;
    private const uint RemoteFrameFlag = 0x40000000;
    private const uint ErrorFrameFlag = 0x20000000;
    private const uint IdentifierMask = 0x1FFFFFFF;
    private const byte CanFdBitRateSwitch = 0x01;
    private const byte CanFdErrorStateIndicator = 0x02;
    private readonly object _gate = new();
    private readonly IChuangXinUsbCanFdNativeApi _native;
    private readonly ChuangXinUsbCanFdDeviceProfile _profile;
    private readonly int _deviceIndex;
    private readonly nint _deviceHandle;
    private readonly IHostClock _clock;
    private readonly Action<uint, int> _onClosed;
    private readonly Dictionary<int, CanChannelConfiguration> _configurations = new();
    private readonly Dictionary<int, nint> _channelHandles = new();
    private readonly HashSet<int> _runningChannels = new();
    private readonly long[] _batchSequences;
    private readonly List<CanDeviceFrame>[] _receiveBuffers;
    private bool _closed;
    private bool _closeFailed;

    public ChuangXinUsbCanFdDeviceConnection(
        IChuangXinUsbCanFdNativeApi native,
        ChuangXinUsbCanFdDeviceProfile profile,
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
        _receiveBuffers = Enumerable.Range(0, device.Capabilities.ChannelCount)
            .Select(_ => new List<CanDeviceFrame>())
            .ToArray();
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
                    $"CHUANGXIN {_profile.ModelName} does not expose a verified standard-only or extended-only filter.",
                    "CHUANGXIN_FILTER_MODE_NOT_VERIFIED"));
            }

            if (_profile.SupportsCanFd)
            {
                var protocolResult = _native.SetProtocol(
                    _deviceHandle,
                    _profile,
                    configuration.ChannelIndex,
                    configuration.Protocol);
                if (protocolResult != ChuangXinUsbCanFdNativeLibrary.StatusOk)
                {
                    return ValueTask.FromResult(NativeFailure(
                        protocolResult,
                        "SET_PROTOCOL",
                        CanDeviceErrorCode.ConfigurationNotSupported));
                }
            }

            var bitrateResult = _native.SetBaudRate(
                _deviceHandle,
                _profile,
                configuration.ChannelIndex,
                configuration.ArbitrationBitrate);
            if (bitrateResult != ChuangXinUsbCanFdNativeLibrary.StatusOk)
            {
                return ValueTask.FromResult(NativeFailure(
                    bitrateResult,
                    "SET_BAUD_RATE",
                    CanDeviceErrorCode.ConfigurationNotSupported));
            }

            if (configuration.Protocol == CanProtocolType.CanFd)
            {
                var dataBitrateResult = _native.SetDataBitrate(
                    _deviceHandle,
                    _profile,
                    configuration.ChannelIndex,
                    configuration.DataBitrate!.Value);
                if (dataBitrateResult != ChuangXinUsbCanFdNativeLibrary.StatusOk)
                {
                    return ValueTask.FromResult(NativeFailure(
                        dataBitrateResult,
                        "SET_DATA_BAUD_RATE",
                        CanDeviceErrorCode.ConfigurationNotSupported));
                }
            }

            // ControlCANFD requires termination to be configured before ZCAN_InitCAN.
            if (configuration.TerminationEnabled is { } terminationEnabled)
            {
                var terminationResult = _native.SetTermination(
                    _deviceHandle,
                    _profile,
                    configuration.ChannelIndex,
                    terminationEnabled);
                if (terminationResult != ChuangXinUsbCanFdNativeLibrary.StatusOk)
                {
                    return ValueTask.FromResult(NativeFailure(
                        terminationResult,
                        "SET_TERMINATION",
                        CanDeviceErrorCode.ConfigurationNotSupported));
                }
            }

            var channelHandle = _native.InitializeChannel(
                _deviceHandle,
                _profile,
                configuration.ChannelIndex,
                new ChuangXinUsbCanFdInitConfiguration(
                    acceptanceFilter.AcceptanceCode,
                    acceptanceFilter.AcceptanceMask,
                    Filter: 0,
                    MapMode(configuration.Mode),
                    configuration.Protocol));
            if (channelHandle == 0)
            {
                return ValueTask.FromResult(CanOperationResult.Failure(
                    CanDeviceErrorCode.ConfigurationNotSupported,
                    $"CHUANGXIN {_profile.ModelName} channel initialization returned an invalid handle.",
                    "CHUANGXIN_INIT_INVALID_HANDLE"));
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
            if (clearResult != ChuangXinUsbCanFdNativeLibrary.StatusOk)
            {
                return ValueTask.FromResult(NativeFailure(
                    clearResult,
                    "CLEAR_BUFFER",
                    CanDeviceErrorCode.ChannelStateInvalid));
            }

            var startResult = _native.StartChannel(channelHandle);
            if (startResult != ChuangXinUsbCanFdNativeLibrary.StatusOk)
            {
                return ValueTask.FromResult(NativeFailure(
                    startResult,
                    "START",
                    CanDeviceErrorCode.ChannelStateInvalid));
            }

            _receiveBuffers[channelIndex].Clear();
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

            var bufferedFrameCount = _receiveBuffers[channelIndex].Count;
            if (bufferedFrameCount > 0)
            {
                return ValueTask.FromResult(CanOperationResult.Failure(
                    CanDeviceErrorCode.DeviceBusy,
                    $"CHUANGXIN {_profile.ModelName} still has {bufferedFrameCount} received frame(s) waiting for delivery.",
                    "CHUANGXIN_RECEIVE_BUFFER_NOT_DRAINED",
                    true));
            }

            var result = _native.ResetChannel(channelHandle);
            if (result != ChuangXinUsbCanFdNativeLibrary.StatusOk)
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

    public ValueTask<CanReceiveBatch> DrainBufferedReceiveAsync(
        int channelIndex,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_closed)
            {
                throw new CanDeviceOperationException(DeviceNotOpen().Error!);
            }

            if (!_runningChannels.Contains(channelIndex))
            {
                throw new CanDeviceOperationException(ChannelStateInvalid().Error!);
            }

            var bufferedFrames = _receiveBuffers[channelIndex];
            if (bufferedFrames.Count == 0)
            {
                return ValueTask.FromResult(CanReceiveBatch.Empty(channelIndex));
            }

            var count = Math.Min(bufferedFrames.Count, ReceiveBatchCapacity);
            var drainedFrames = bufferedFrames.GetRange(0, count);
            bufferedFrames.RemoveRange(0, count);
            return ValueTask.FromResult(CreateBatch(
                channelIndex,
                _clock.Capture(),
                drainedFrames,
                bufferedFrames.Count,
                0));
        }
    }

    public async ValueTask<CanReceiveBatch> ReceiveAsync(
        int channelIndex,
        CancellationToken cancellationToken)
    {
        var channelHandle = GetRunningChannelHandle(channelIndex);
        cancellationToken.ThrowIfCancellationRequested();

        var configuration = GetConfiguration(channelIndex);
        var classicPending = _native.GetReceiveCount(channelHandle, CanProtocolType.ClassicCan);
        ThrowIfReceiveFailed(classicPending, "GET_RECEIVE_COUNT");
        var canFdPending = configuration.Protocol == CanProtocolType.CanFd
            ? _native.GetReceiveCount(channelHandle, CanProtocolType.CanFd)
            : 0;
        ThrowIfReceiveFailed(canFdPending, "GET_RECEIVE_FD_COUNT");
        var bufferedFrames = _receiveBuffers[channelIndex];
        if (classicPending == 0 && canFdPending == 0 && bufferedFrames.Count == 0)
        {
            ThrowIfOffline("EMPTY_POLL");
            await Task.Delay(EmptyPollDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            return CanReceiveBatch.Empty(channelIndex);
        }

        var classicCapacity = checked((int)Math.Min(
            classicPending,
            canFdPending > 0 ? ReceiveBatchCapacity / 2 : ReceiveBatchCapacity));
        var fdCapacity = checked((int)Math.Min(
            canFdPending,
            classicPending > 0 ? ReceiveBatchCapacity / 2 : ReceiveBatchCapacity));
        var unusedCapacity = ReceiveBatchCapacity - classicCapacity - fdCapacity;
        if (unusedCapacity > 0)
        {
            var additionalClassic = checked((int)Math.Min(
                classicPending - (uint)classicCapacity,
                unusedCapacity));
            classicCapacity += additionalClassic;
            unusedCapacity -= additionalClassic;
            fdCapacity += checked((int)Math.Min(
                canFdPending - (uint)fdCapacity,
                unusedCapacity));
        }
        var received = classicCapacity > 0
            ? _native.Receive(channelHandle, classicCapacity, 0)
            : new ChuangXinUsbCanFdReceiveResult(0, Array.Empty<ChuangXinUsbCanFdObject>());
        var receivedCanFd = fdCapacity > 0
            ? _native.ReceiveCanFd(channelHandle, fdCapacity, 0)
            : new ChuangXinCanFdReceiveResult(0, Array.Empty<ChuangXinCanFdObject>());
        ThrowIfReceiveFailed(received.NativeResult, "RECEIVE");
        ThrowIfReceiveFailed(receivedCanFd.NativeResult, "RECEIVE_FD");
        if (received.NativeResult != received.Frames.Count ||
            receivedCanFd.NativeResult != receivedCanFd.Frames.Count)
        {
            throw CreateException(
                CanDeviceErrorCode.ReceiveFailed,
                $"CHUANGXIN_RECEIVE_COUNT_{received.NativeResult}_{received.Frames.Count}_" +
                $"{receivedCanFd.NativeResult}_{receivedCanFd.Frames.Count}",
                $"CHUANGXIN {_profile.ModelName} returned an inconsistent receive count.",
                false);
        }

        var classicReadThrough = received.Frames.Count > 0
            ? received.Frames[^1].Timestamp
            : (ulong?)null;
        var canFdReadThrough = receivedCanFd.Frames.Count > 0
            ? receivedCanFd.Frames[^1].Timestamp
            : (ulong?)null;

        List<CanDeviceFrame> frames = new(received.Frames.Count + receivedCanFd.Frames.Count);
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
            foreach (var nativeFrame in receivedCanFd.Frames)
            {
                if ((nativeFrame.CanId & ErrorFrameFlag) != 0)
                {
                    errorFrameCount++;
                    continue;
                }

                frames.Add(ToCanFdDeviceFrame(nativeFrame));
            }
        }
        catch (Exception exception) when (exception is ArgumentException or
            ArgumentOutOfRangeException or InvalidOperationException)
        {
            throw CreateException(
                CanDeviceErrorCode.ReceiveFailed,
                "CHUANGXIN_INVALID_RECEIVE_FRAME",
                exception.Message,
                false);
        }

        var arrivalTime = _clock.Capture();
        frames.Sort((left, right) => Nullable.Compare(left.DeviceTimestampRaw, right.DeviceTimestampRaw));
        var remaining = _native.GetReceiveCount(channelHandle, CanProtocolType.ClassicCan);
        ThrowIfReceiveFailed(remaining, "GET_RECEIVE_COUNT_AFTER_RECEIVE");
        var remainingCanFd = configuration.Protocol == CanProtocolType.CanFd
            ? _native.GetReceiveCount(channelHandle, CanProtocolType.CanFd)
            : 0;
        ThrowIfReceiveFailed(remainingCanFd, "GET_RECEIVE_FD_COUNT_AFTER_RECEIVE");
        bufferedFrames.AddRange(frames);
        bufferedFrames.Sort((left, right) => Nullable.Compare(left.DeviceTimestampRaw, right.DeviceTimestampRaw));

        var missingClassicWatermark = remaining > 0 && classicReadThrough is null;
        var missingCanFdWatermark = remainingCanFd > 0 && canFdReadThrough is null;
        ulong? safeThrough = missingClassicWatermark || missingCanFdWatermark
            ? null
            : remaining > 0 && remainingCanFd > 0
                ? Math.Min(classicReadThrough!.Value, canFdReadThrough!.Value)
                : remaining > 0 ? classicReadThrough
                : remainingCanFd > 0 ? canFdReadThrough
                : null;

        var releaseCount = safeThrough is { } watermark
            ? bufferedFrames.TakeWhile(frame => frame.DeviceTimestampRaw <= watermark).Count()
            : remaining == 0 && remainingCanFd == 0 ? bufferedFrames.Count : 0;
        releaseCount = Math.Min(releaseCount, ReceiveBatchCapacity);
        var releasedFrames = bufferedFrames.GetRange(0, releaseCount);
        bufferedFrames.RemoveRange(0, releaseCount);
        return CreateBatch(
            channelIndex,
            arrivalTime,
            releasedFrames,
            checked((int)Math.Min((ulong)remaining + remainingCanFd + (ulong)bufferedFrames.Count, int.MaxValue)),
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

            if (request.Frame.Protocol == CanProtocolType.CanFd &&
                configuration.Protocol != CanProtocolType.CanFd)
            {
                return ValueTask.FromResult(CanSendConfirmation.Failed(
                    CanOperationResult.Failure(
                        CanDeviceErrorCode.ConfigurationNotSupported,
                        $"CHUANGXIN {_profile.ModelName} channel is not configured for CAN FD.",
                        "CHUANGXIN_CAN_FD_CHANNEL_NOT_CONFIGURED").Error!));
            }

            var submissionTime = _clock.Capture();
            request.ReportSubmission(submissionTime);
            var result = request.Frame.Protocol == CanProtocolType.CanFd
                ? _native.TransmitCanFd(
                    channelHandle,
                    new[] { ToNativeCanFdFrame(request.Frame) })
                : _native.Transmit(
                    channelHandle,
                    new[] { ToNativeFrame(request.Frame) });
            if (result == 1)
            {
                return ValueTask.FromResult(CanSendConfirmation.Succeeded(
                    submissionTime,
                    _clock.Capture()));
            }

            if (_native.IsDeviceOnline(_deviceHandle) != ChuangXinUsbCanFdNativeLibrary.StatusOnline)
            {
                return ValueTask.FromResult(CanSendConfirmation.Failed(
                    CreateError(
                        CanDeviceErrorCode.DeviceDisconnected,
                        "CHUANGXIN_TRANSMIT_OFFLINE",
                        $"CHUANGXIN {_profile.ModelName} is disconnected.",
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

            if (_native.IsDeviceOnline(_deviceHandle) != ChuangXinUsbCanFdNativeLibrary.StatusOnline)
            {
                return ValueTask.FromResult(new CanDeviceRuntimeStatus(
                    false,
                    channels,
                    CreateError(
                        CanDeviceErrorCode.DeviceDisconnected,
                        "CHUANGXIN_STATUS_OFFLINE",
                        $"CHUANGXIN {_profile.ModelName} is disconnected.",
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
            if (result != ChuangXinUsbCanFdNativeLibrary.StatusOk)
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
                    "CHUANGXIN_DEVICE_CLOSED",
                    $"CHUANGXIN {_profile.ModelName} is closed.",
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
                    "CHUANGXIN_CHANNEL_NOT_RUNNING",
                    $"The CHUANGXIN {_profile.ModelName} channel is not running.",
                    true);
            }

            return channelHandle;
        }
    }

    private CanChannelConfiguration GetConfiguration(int channelIndex)
    {
        lock (_gate)
        {
            if (_configurations.TryGetValue(channelIndex, out var configuration))
            {
                return configuration;
            }
        }

        throw CreateException(
            CanDeviceErrorCode.ChannelStateInvalid,
            "CHUANGXIN_CHANNEL_NOT_CONFIGURED",
            $"The CHUANGXIN {_profile.ModelName} channel is not configured.",
            true);
    }

    private void ThrowIfReceiveFailed(uint result, string operation)
    {
        if (result != ChuangXinUsbCanFdNativeLibrary.InvalidReceiveCount)
        {
            return;
        }

        if (_native.IsDeviceOnline(_deviceHandle) != ChuangXinUsbCanFdNativeLibrary.StatusOnline)
        {
            throw CreateException(
                CanDeviceErrorCode.DeviceDisconnected,
                $"CHUANGXIN_{operation}_OFFLINE",
                $"CHUANGXIN {_profile.ModelName} is disconnected.",
                false);
        }

        throw CreateException(
            CanDeviceErrorCode.ReceiveFailed,
            $"CHUANGXIN_{operation}_FFFFFFFF",
            $"CHUANGXIN {_profile.ModelName} returned an invalid receive count.",
            true);
    }

    private void ThrowIfOffline(string operation)
    {
        if (_native.IsDeviceOnline(_deviceHandle) == ChuangXinUsbCanFdNativeLibrary.StatusOnline)
        {
            return;
        }

        throw CreateException(
            CanDeviceErrorCode.DeviceDisconnected,
            $"CHUANGXIN_{operation}_OFFLINE",
            $"CHUANGXIN {_profile.ModelName} is disconnected.",
            false);
    }

    private CanDeviceFrame ToDeviceFrame(ChuangXinUsbCanFdObject frame)
    {
        var isExtended = (frame.CanId & ExtendedFrameFlag) != 0;
        var isRemote = (frame.CanId & RemoteFrameFlag) != 0;
        var isError = (frame.CanId & ErrorFrameFlag) != 0;
        var id = frame.CanId & IdentifierMask;
        if (isError)
        {
            throw new ArgumentException(
                $"CHUANGXIN {_profile.ModelName} returned an unsupported error frame.");
        }

        if (frame.DataLength is < 0 or > 8 ||
            (!isRemote && frame.Data.Count != frame.DataLength) ||
            (!isExtended && id > 0x7FF))
        {
            throw new ArgumentException(
                $"CHUANGXIN {_profile.ModelName} returned an invalid Classic CAN frame.");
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

    private CanDeviceFrame ToCanFdDeviceFrame(ChuangXinCanFdObject frame)
    {
        var isExtended = (frame.CanId & ExtendedFrameFlag) != 0;
        var isRemote = (frame.CanId & RemoteFrameFlag) != 0;
        var id = frame.CanId & IdentifierMask;
        if (isRemote || frame.DataLength is < 0 or > 64 ||
            frame.Data.Count != frame.DataLength ||
            (!isExtended && id > 0x7FF))
        {
            throw new ArgumentException(
                $"CHUANGXIN {_profile.ModelName} returned an invalid CAN FD frame.");
        }

        return CanDeviceFrame.CreateCanFdDataFrame(
            id,
            isExtended ? CanFrameFormat.Extended : CanFrameFormat.Standard,
            ToCanFdDlc(frame.DataLength),
            frame.Data.ToArray(),
            bitRateSwitch: (frame.Flags & CanFdBitRateSwitch) != 0,
            errorStateIndicator: (frame.Flags & CanFdErrorStateIndicator) != 0,
            deviceTimestampRaw: frame.Timestamp);
    }

    private static ChuangXinUsbCanFdObject ToNativeFrame(CanDeviceFrame frame)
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

        return new ChuangXinUsbCanFdObject(
            canId,
            frame.DlcCode,
            frame.Data.ToArray(),
            Timestamp: 0);
    }

    private static ChuangXinCanFdObject ToNativeCanFdFrame(CanDeviceFrame frame)
    {
        var canId = frame.Id;
        if (frame.Format == CanFrameFormat.Extended)
        {
            canId |= ExtendedFrameFlag;
        }

        var flags = (byte)0;
        if (frame.BitRateSwitch) flags |= CanFdBitRateSwitch;
        if (frame.ErrorStateIndicator) flags |= CanFdErrorStateIndicator;
        return new ChuangXinCanFdObject(
            canId,
            frame.Data.Count,
            frame.Data.ToArray(),
            flags,
            Timestamp: 0);
    }

    private static int ToCanFdDlc(int dataLength) => dataLength switch
    {
        >= 0 and <= 8 => dataLength,
        12 => 9,
        16 => 10,
        20 => 11,
        24 => 12,
        32 => 13,
        48 => 14,
        64 => 15,
        _ => throw new ArgumentOutOfRangeException(nameof(dataLength)),
    };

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
            $"CHUANGXIN_{operation}_{result:X8}",
            $"CHUANGXIN {_profile.ModelName} {operation} failed.",
            true));

    private CanOperationResult DeviceNotOpen() =>
        CanOperationResult.Failure(
            CanDeviceErrorCode.DeviceNotOpen,
            $"CHUANGXIN {_profile.ModelName} is closed.",
            "CHUANGXIN_DEVICE_CLOSED");

    private CanOperationResult CloseFailedState(uint? nativeResult = null) =>
        CanOperationResult.Failure(
            CanDeviceErrorCode.CloseFailed,
            $"CHUANGXIN {_profile.ModelName} close failed; only another close attempt is allowed.",
            nativeResult is null
                ? "CHUANGXIN_CLOSE_FAILED_STATE"
                : $"CHUANGXIN_CLOSE_{nativeResult.Value:X8}");

    private CanOperationResult ChannelStateInvalid() =>
        CanOperationResult.Failure(
            CanDeviceErrorCode.ChannelStateInvalid,
            $"The CHUANGXIN {_profile.ModelName} channel state does not allow this operation.",
            "CHUANGXIN_CHANNEL_STATE",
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
