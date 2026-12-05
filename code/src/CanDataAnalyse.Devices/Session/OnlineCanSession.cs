using System.Threading.Channels;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.Devices.Session;

internal sealed record CanSessionSendResult(
    CanOperationResult Result,
    HostTimeSample? SubmissionTime);

internal sealed class OnlineCanSessionFaultedEventArgs : EventArgs
{
    public OnlineCanSessionFaultedEventArgs(int? channelIndex, CanDeviceError error)
    {
        ChannelIndex = channelIndex;
        Error = error ?? throw new ArgumentNullException(nameof(error));
    }

    public int? ChannelIndex { get; }

    public CanDeviceError Error { get; }
}

public sealed class OnlineCanSession : IAsyncDisposable
{
    private const int MaximumRetainedDiagnostics = 256;

    private readonly object _stateGate = new();
    private readonly ICanDeviceConnection _connection;
    private readonly IHostClock _clock;
    private readonly HostTimeSample _sessionStartTime;
    private readonly HostClockContinuityMonitor _clockMonitor;
    private readonly DeviceTimestampDomainTracker _deviceTimestampTracker;
    private readonly bool _requireExplicitTransmitUnlock;
    private readonly Action<OnlineCanSession> _onClosed;
    private readonly Channel<SessionIngressEvent> _ingress;
    private readonly CancellationTokenSource _receiveLifetimeCancellation = new();
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly SemaphoreSlim _bufferDrainGate = new(1, 1);
    private readonly Dictionary<int, ChannelRuntime> _channels;
    private readonly List<CanSessionDiagnostic> _diagnostics = new();
    private long _integrityAlertVersion;
    private CanSessionDiagnostic? _latestIntegrityAlert;
    private readonly Task _dispatcherTask;
    private readonly OnlineCanFrameHub _frames;
    private CanDeviceSessionState _deviceState = CanDeviceSessionState.Open;
    private CanSessionIntegrity _integrity = CanSessionIntegrity.Complete;
    private CanDeviceError? _lastError;
    private long _sessionSequence;
    private long _completeSubscriptionOverflows;
    private int _closedNotificationSent;
    private int _faultedFrameCompletionStarted;
    private readonly TaskCompletionSource _faultedFrameCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<CanOperationResult>? _closeTask;
    private bool _adapterClosed, _connectionDisposed, _streamsStopped;

    internal OnlineCanSession(
        ICanDeviceConnection connection,
        IHostClock clock,
        OnlineCanSessionOptions options,
        Action<OnlineCanSession> onClosed)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _onClosed = onClosed ?? throw new ArgumentNullException(nameof(onClosed));
        _clockMonitor = new HostClockContinuityMonitor(clock.MonotonicFrequency);
        _deviceTimestampTracker = new DeviceTimestampDomainTracker(
            connection.Device.DeviceInstanceId,
            connection.Device.Capabilities.DeviceTimestamp);
        _requireExplicitTransmitUnlock = options.RequireExplicitTransmitUnlock;
        _sessionStartTime = clock.Capture();
        _clockMonitor.Observe(_sessionStartTime);
        _channels = Enumerable.Range(0, connection.Device.Capabilities.ChannelCount)
            .ToDictionary(index => index, index => new ChannelRuntime(index));
        _ingress = Channel.CreateBounded<SessionIngressEvent>(new BoundedChannelOptions(
            options.ValidatedIngressBatchCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _frames = new OnlineCanFrameHub(OnCompleteSubscriptionOverflow);
        SessionId = Guid.NewGuid();
        _dispatcherTask = Task.Run(DispatchBatchesAsync);
    }

    public Guid SessionId { get; }

    public CanDeviceDescriptor Device => _connection.Device;

    public IOnlineCanFrameSource Frames => _frames;

    public long LastAssignedSequence => Interlocked.Read(ref _sessionSequence);

    internal event EventHandler<OnlineCanSessionFaultedEventArgs>? Faulted;

    internal CancellationToken LifetimeCancellationToken =>
        _receiveLifetimeCancellation.Token;

    internal IHostClock HostClock => _clock;

    internal BmsInjectionChannelState GetInjectionState(int channelIndex)
    {
        lock (_stateGate) return _channels[channelIndex].InjectionState;
    }

    public async Task FlushIngressAsync(CancellationToken cancellationToken)
    {
        var barrier = new IngressBarrier(CaptureAndObserveHostTime());
        await _ingress.Writer.WriteAsync(barrier, cancellationToken).ConfigureAwait(false);
        await barrier.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<CanOperationResult> ConfigureChannelAsync(
        CanChannelConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var validation = Device.Capabilities.Validate(configuration);
        if (!validation.Succeeded)
        {
            return validation;
        }

        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _receiveLifetimeCancellation.Token);
        var commandAcquired = false;
        try
        {
            await _commandGate.WaitAsync(linkedCancellation.Token).ConfigureAwait(false);
            commandAcquired = true;
            bool requiresStop;
            lock (_stateGate)
            {
                if (_deviceState != CanDeviceSessionState.Open)
                {
                    return StateFailure();
                }

                var channel = _channels[configuration.ChannelIndex];
                if (channel.State is CanChannelState.Running or
                    CanChannelState.Starting or
                    CanChannelState.Stopping)
                {
                    return StateFailure();
                }

                requiresStop = channel.RequiresStopBeforeConfigure;
            }

            if (requiresStop)
            {
                var stopped = await StopChannelCoreAsync(configuration.ChannelIndex, linkedCancellation.Token)
                    .ConfigureAwait(false);
                if (!stopped.Succeeded) return stopped;
                lock (_stateGate)
                {
                    if (_deviceState != CanDeviceSessionState.Open)
                        return CurrentStateFailureLocked();
                }
            }

            var result = await _connection.ConfigureChannelAsync(
                    configuration,
                    linkedCancellation.Token)
                .ConfigureAwait(false);
            if (result.Succeeded)
            {
                lock (_stateGate)
                {
                    if (_deviceState != CanDeviceSessionState.Open)
                    {
                        return CurrentStateFailureLocked();
                    }

                    var channel = _channels[configuration.ChannelIndex];
                    channel.Configuration = configuration;
                    channel.IsTransmitUnlocked = false;
                    channel.State = CanChannelState.Configured;
                }
            }
            else
            {
                lock (_stateGate)
                {
                    if (_deviceState != CanDeviceSessionState.Open)
                    {
                        return CurrentStateFailureLocked();
                    }
                }

                HandleOperationError(result.Error!, configuration.ChannelIndex);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            return CanceledResult();
        }
        catch (CanDeviceOperationException exception)
        {
            HandleOperationError(exception.Error, configuration.ChannelIndex);
            return new CanOperationResult(false, exception.Error);
        }
        catch (Exception exception)
        {
            var error = CreateInternalError(exception);
            HandleOperationError(error, configuration.ChannelIndex);
            return new CanOperationResult(false, error);
        }
        finally
        {
            if (commandAcquired)
            {
                _commandGate.Release();
            }
        }
    }

    public async ValueTask<CanOperationResult> StartChannelAsync(
        int channelIndex,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetChannel(channelIndex, out _))
        {
            return CanOperationResult.Failure(CanDeviceErrorCode.ChannelOutOfRange);
        }

        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _receiveLifetimeCancellation.Token);
        var commandAcquired = false;
        try
        {
            await _commandGate.WaitAsync(linkedCancellation.Token).ConfigureAwait(false);
            commandAcquired = true;
            lock (_stateGate)
            {
                if (_deviceState != CanDeviceSessionState.Open)
                {
                    return StateFailure();
                }

                var channel = _channels[channelIndex];
                if (channel.State == CanChannelState.Running)
                {
                    return CanOperationResult.Success();
                }

                if (channel.State != CanChannelState.Configured)
                {
                    return StateFailure();
                }

                channel.IsTransmitUnlocked = false;
                channel.State = CanChannelState.Starting;
            }

            var result = await _connection.StartChannelAsync(channelIndex, linkedCancellation.Token)
                .ConfigureAwait(false);
            if (!result.Succeeded)
            {
                lock (_stateGate)
                {
                    if (_deviceState != CanDeviceSessionState.Open ||
                        _channels[channelIndex].State != CanChannelState.Starting)
                    {
                        return CurrentStateFailureLocked();
                    }

                    _channels[channelIndex].State = CanChannelState.Configured;
                }

                HandleOperationError(result.Error!, channelIndex);
                return result;
            }

            lock (_stateGate)
            {
                _channels[channelIndex].RequiresStopBeforeConfigure = true;
                if (_deviceState != CanDeviceSessionState.Open ||
                    _channels[channelIndex].State != CanChannelState.Starting)
                {
                    return CurrentStateFailureLocked();
                }

                var channel = _channels[channelIndex];
                channel.IsTransmitUnlocked = false;
                if (Device.Capabilities.DeviceTimestamp.ResetBehavior ==
                    CanDeviceTimestampResetBehavior.ChannelStart)
                {
                    _deviceTimestampTracker.StartNewEpoch(channelIndex);
                }

                var receiveCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    _receiveLifetimeCancellation.Token);
                channel.ReceiveCancellation = receiveCancellation;
                channel.State = CanChannelState.Running;
                channel.ReceiveTask = Task.Run(
                    () => RunReceivePumpAsync(
                        channelIndex,
                        receiveCancellation.Token),
                    CancellationToken.None);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            lock (_stateGate)
            {
                if (_channels[channelIndex].State == CanChannelState.Starting)
                {
                    _channels[channelIndex].State = CanChannelState.Configured;
                }
            }

            return CanceledResult();
        }
        catch (CanDeviceOperationException exception)
        {
            lock (_stateGate)
            {
                if (_channels[channelIndex].State == CanChannelState.Starting)
                {
                    _channels[channelIndex].State = CanChannelState.Configured;
                }
            }

            HandleOperationError(exception.Error, channelIndex);
            return new CanOperationResult(false, exception.Error);
        }
        catch (Exception exception)
        {
            lock (_stateGate)
            {
                if (_channels[channelIndex].State == CanChannelState.Starting)
                {
                    _channels[channelIndex].State = CanChannelState.Configured;
                }
            }

            var error = CreateInternalError(exception);
            HandleOperationError(error, channelIndex);
            return new CanOperationResult(false, error);
        }
        finally
        {
            if (commandAcquired)
            {
                _commandGate.Release();
            }
        }
    }

    public async ValueTask<CanOperationResult> StopChannelAsync(
        int channelIndex,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetChannel(channelIndex, out _))
        {
            return CanOperationResult.Failure(CanDeviceErrorCode.ChannelOutOfRange);
        }

        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _receiveLifetimeCancellation.Token);
        var commandAcquired = false;
        try
        {
            await _commandGate.WaitAsync(linkedCancellation.Token).ConfigureAwait(false);
            commandAcquired = true;
            return await StopChannelCoreAsync(channelIndex, linkedCancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return CanceledResult();
        }
        finally
        {
            if (commandAcquired)
            {
                _commandGate.Release();
            }
        }
    }

    public async ValueTask<CanOperationResult> SendAsync(
        CanSendRequest request,
        CancellationToken cancellationToken = default) =>
        (await SendWithTimingAsync(request, cancellationToken).ConfigureAwait(false)).Result;

    internal async ValueTask<CanSessionSendResult> SendWithTimingAsync(
        CanSendRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryGetChannel(request.ChannelIndex, out _)) return new(StateFailure(), null);
        var ownership = GetInjectionState(request.ChannelIndex);
        if (!ownership.TryAdmit(request.InjectionOwner, out var admission))
            return new(CanOperationResult.Failure(CanDeviceErrorCode.DeviceBusy), null);
        using var admitted = admission;
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _receiveLifetimeCancellation.Token);
        try
        {
            await _commandGate.WaitAsync(linkedCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new CanSessionSendResult(CanceledResult(), null);
        }

        try
        {
            CanChannelConfiguration configuration;
            lock (_stateGate)
            {
                if (!ownership.IsAuthorized(request.InjectionOwner))
                    return new(CanOperationResult.Failure(CanDeviceErrorCode.DeviceBusy), null);
                if (_deviceState != CanDeviceSessionState.Open ||
                    !_channels.TryGetValue(request.ChannelIndex, out var channel) ||
                    channel.State != CanChannelState.Running ||
                    channel.Configuration is null ||
                    (_requireExplicitTransmitUnlock && !channel.IsTransmitUnlocked))
                {
                    return new CanSessionSendResult(StateFailure(), null);
                }

                configuration = channel.Configuration;
                if (configuration.Mode == CanChannelMode.ListenOnly ||
                    configuration.Protocol != request.Frame.Protocol)
                {
                    return new CanSessionSendResult(
                        CanOperationResult.Failure(
                            CanDeviceErrorCode.ConfigurationNotSupported),
                        null);
                }
            }

            var confirmation = await _connection.SendAsync(request, linkedCancellation.Token)
                .ConfigureAwait(false);
            if (!confirmation.Result.Succeeded)
            {
                HandleSendFailure(request.ChannelIndex, confirmation.Result.Error!);
                return new CanSessionSendResult(
                    confirmation.Result,
                    confirmation.SubmissionTime);
            }

            if (confirmation.ConfirmationTime is null)
            {
                var error = new CanDeviceError(
                    CanDeviceErrorCode.InternalError,
                    string.Empty,
                    "The adapter reported a successful send without a confirmation time.",
                    false);
                HandleChannelFault(request.ChannelIndex, error);
                return new CanSessionSendResult(
                    new CanOperationResult(false, error),
                    confirmation.SubmissionTime);
            }

            await EnqueueTransmitAsync(
                    request,
                    confirmation.ConfirmationTime,
                    confirmation.DeviceTimestampRaw)
                .ConfigureAwait(false);
            return new CanSessionSendResult(
                confirmation.Result,
                confirmation.SubmissionTime);
        }
        catch (OperationCanceledException)
        {
            return new CanSessionSendResult(CanceledResult(), null);
        }
        catch (CanDeviceOperationException exception)
        {
            HandleSendFailure(request.ChannelIndex, exception.Error);
            return new CanSessionSendResult(
                new CanOperationResult(false, exception.Error),
                null);
        }
        catch (Exception exception)
        {
            var error = CreateInternalError(exception);
            HandleChannelFault(request.ChannelIndex, error);
            return new CanSessionSendResult(
                new CanOperationResult(false, error),
                null);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public OnlineCanSessionSnapshot GetSnapshot()
    {
        var now = CaptureAndObserveHostTime();
        lock (_stateGate)
        {
            var channels = _channels.Values
                .OrderBy(channel => channel.ChannelIndex)
                .Select(channel => channel.CreateSnapshot(
                    now.MonotonicTicks,
                    _clock.MonotonicFrequency))
                .ToArray();
            return new OnlineCanSessionSnapshot(
                SessionId,
                _deviceState,
                _integrity,
                CanSessionPrimaryTimeSource.DeviceRelativeTime,
                Device.Capabilities.DeviceTimestamp,
                _deviceTimestampTracker.GetSnapshots(),
                _clock.MonotonicFrequency,
                channels.Sum(channel => channel.TotalReceivedFrames),
                channels.Sum(channel => channel.TotalTransmittedFrames),
                Interlocked.Read(ref _completeSubscriptionOverflows),
                channels,
                _lastError,
                _diagnostics.ToArray(), _integrityAlertVersion, _latestIntegrityAlert);
        }
    }

    public CanOperationResult UnlockTransmission(int channelIndex)
    {
        lock (_stateGate)
        {
            if (!_channels.TryGetValue(channelIndex, out var channel))
            {
                return CanOperationResult.Failure(CanDeviceErrorCode.ChannelOutOfRange);
            }

            if (_deviceState != CanDeviceSessionState.Open ||
                channel.State != CanChannelState.Running ||
                channel.Configuration?.Mode != CanChannelMode.Normal)
            {
                return StateFailure();
            }

            channel.IsTransmitUnlocked = true;
            return CanOperationResult.Success();
        }
    }

    public void LockTransmission(int channelIndex)
    {
        lock (_stateGate)
        {
            if (_channels.TryGetValue(channelIndex, out var channel))
            {
                channel.IsTransmitUnlocked = false;
            }
        }
    }

    public void ReportRecordingFailure(CanSessionDiagnostic diagnostic)
    {
        if (diagnostic.Code != CanSessionDiagnosticCode.RecordingFailed)
            throw new ArgumentException("Expected a recording diagnostic.", nameof(diagnostic));
        lock (_stateGate) LatchIncompleteLocked(diagnostic);
    }

    public void ReportRecordingDiagnostic(CanSessionDiagnostic diagnostic)
    {
        if (diagnostic.Code == CanSessionDiagnosticCode.RecordingFailed)
        {
            ReportRecordingFailure(diagnostic);
            return;
        }
        if (diagnostic.Code is not (CanSessionDiagnosticCode.RecordingBacklog or
            CanSessionDiagnosticCode.RecordingBacklogRecovered))
            throw new ArgumentException("Expected a recording diagnostic.", nameof(diagnostic));
        lock (_stateGate) AddDiagnosticLocked(diagnostic);
    }

    public void ReportTimeContinuityLost()
    {
        var now = CaptureAndObserveHostTime();
        var diagnostic = _clockMonitor.ReportTimeContinuityLost(
            CanSessionDiagnosticCode.SystemSuspendOrResume,
            now.LocalTimestamp);
        lock (_stateGate)
        {
            AddDiagnosticLocked(diagnostic);
            _integrity = CanSessionIntegrity.TimeContinuityLost;
        }
    }

    public async ValueTask<CanOperationResult> CloseAsync(
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return CanceledResult();
        }

        Task<CanOperationResult> closeTask;
        lock (_stateGate)
        {
            if (_deviceState == CanDeviceSessionState.Closed)
            {
                return CanOperationResult.Success();
            }

            if (_deviceState != CanDeviceSessionState.Closing)
            {
                _deviceState = CanDeviceSessionState.Closing;
                _closeTask = Task.Run(CloseCoreAsync);
            }
            closeTask = _closeTask!;
        }
        try
        {
            return await closeTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return CanceledResult(); }
    }

    private async Task<CanOperationResult> CloseCoreAsync()
    {
        var entered = false;
        try
        {
            _receiveLifetimeCancellation.Cancel();
            await _commandGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            entered = true;
            if (Volatile.Read(ref _faultedFrameCompletionStarted) != 0)
                await _faultedFrameCompletion.Task.ConfigureAwait(false);
            int[] channelsToStop;
            lock (_stateGate)
            {
                channelsToStop = _channels.Values
                    .Where(channel => !_streamsStopped &&
                        (channel.State is CanChannelState.Running or
                            CanChannelState.Starting or
                            CanChannelState.Stopping ||
                         channel.State == CanChannelState.Faulted &&
                            (channel.ReceiveTask is not null || channel.RequiresStopBeforeConfigure)))
                    .Select(channel => channel.ChannelIndex)
                    .ToArray();
            }

            var closeResult = CanOperationResult.Success();
            foreach (var channelIndex in channelsToStop)
            {
                var stopResult = await StopChannelCoreAsync(
                        channelIndex, CancellationToken.None, closingSession: true)
                    .ConfigureAwait(false);
                if (!stopResult.Succeeded && closeResult.Succeeded)
                {
                    closeResult = stopResult;
                }
            }

            try
            {
                if (!_adapterClosed)
                {
                    var adapterCloseResult = await _connection.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                    _adapterClosed = adapterCloseResult.Succeeded;
                    if (!adapterCloseResult.Succeeded) closeResult = adapterCloseResult;
                }
            }
            catch (CanDeviceOperationException exception)
            {
                closeResult = new CanOperationResult(false, exception.Error);
            }
            catch (Exception exception)
            {
                closeResult = CanOperationResult.Failure(
                    CanDeviceErrorCode.InternalError,
                    exception.Message,
                    exception.GetType().Name);
            }

            _ingress.Writer.TryComplete();
            try
            {
                await _dispatcherTask.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                if (closeResult.Succeeded)
                {
                    closeResult = CanOperationResult.Failure(
                        CanDeviceErrorCode.InternalError,
                        exception.Message,
                        exception.GetType().Name);
                }
            }

            _streamsStopped = true;
            try
            {
                if (_adapterClosed && !_connectionDisposed)
                {
                    await _connection.DisposeAsync().ConfigureAwait(false);
                    _connectionDisposed = true;
                }
            }
            catch (Exception exception)
            {
                if (closeResult.Succeeded)
                {
                    closeResult = CanOperationResult.Failure(
                        CanDeviceErrorCode.InternalError,
                        exception.Message,
                        exception.GetType().Name);
                }
            }

            _frames.Complete(closeResult.Succeeded
                ? null
                : new CanDeviceOperationException(closeResult.Error!));

            FinishCloseAttempt(closeResult);
            return closeResult;
        }
        catch (Exception exception)
        {
            var failure = CanOperationResult.Failure(
                CanDeviceErrorCode.InternalError,
                exception.Message,
                exception.GetType().Name);
            _ingress.Writer.TryComplete(exception);
            _frames.Complete(exception);
            FinishCloseAttempt(failure);
            return failure;
        }
        finally
        {
            if (entered) _commandGate.Release();
        }
    }

    private void FinishCloseAttempt(CanOperationResult result)
    {
        var released = _adapterClosed && _connectionDisposed;
        lock (_stateGate)
        {
            if (!result.Succeeded) RecordErrorLocked(result.Error!);
            _deviceState = released ? CanDeviceSessionState.Closed : CanDeviceSessionState.Faulted;
            if (!released)
                foreach (var channel in _channels.Values) channel.State = CanChannelState.Faulted;
        }
        if (released) NotifyClosedOnce();
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
    }

    private async Task RunReceivePumpAsync(int channelIndex, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var batch = await _connection.ReceiveAsync(channelIndex, cancellationToken)
                    .ConfigureAwait(false);
                AcceptReceiveBatch(channelIndex, batch);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (CanDeviceOperationException exception)
        {
            HandleChannelFault(channelIndex, exception.Error);
        }
        catch (Exception exception)
        {
            HandleChannelFault(channelIndex, new CanDeviceError(
                CanDeviceErrorCode.ReceiveFailed,
                exception.GetType().Name,
                exception.Message,
                false));
        }
    }

    private void AcceptReceiveBatch(int channelIndex, CanReceiveBatch batch)
    {
        var ingress = PrepareReceiveBatch(channelIndex, batch);
        if (ingress is null || _ingress.Writer.TryWrite(ingress))
            return;

        RejectPreparedReceiveBatch(
            batch,
            CanSessionDiagnosticCode.ApplicationQueueOverflow,
            $"The complete receive batch of {batch.Frames.Count} frames was dropped.",
            countAsApplicationOverflow: true);
    }

    private ReceiveIngressEvent? PrepareReceiveBatch(int channelIndex, CanReceiveBatch batch)
    {
        if (batch.ChannelIndex != channelIndex)
        {
            throw new CanDeviceOperationException(new CanDeviceError(
                CanDeviceErrorCode.ReceiveFailed,
                string.Empty,
                "The adapter returned a batch for a different channel.",
                false));
        }

        if (batch.Frames.Count == 0)
        {
            lock (_stateGate)
            {
                var channel = _channels[channelIndex];
                channel.DevicePendingFrames = batch.DevicePendingFrames;
                channel.KnownDeviceDrops += batch.KnownDeviceDrops;
                channel.KnownDeviceOverflows += batch.KnownDeviceOverflows;
                var observedAt = batch.ArrivalTime?.LocalTimestamp ??
                    _sessionStartTime.LocalTimestamp;
                if (batch.ReportedErrorFrames > 0)
                {
                    AddDiagnosticLocked(new CanSessionDiagnostic(
                        CanSessionDiagnosticCode.DeviceErrorFrameReported,
                        $"The adapter reported {batch.ReportedErrorFrames} CAN error frame(s) on channel {channelIndex}.",
                        observedAt));
                }

                if (batch.KnownDeviceDrops > 0)
                {
                    LatchIncompleteLocked(new CanSessionDiagnostic(
                        CanSessionDiagnosticCode.DeviceDropsReported,
                        "The adapter reported dropped frames.",
                        observedAt));
                }

                if (batch.KnownDeviceOverflows > 0)
                {
                    LatchIncompleteLocked(new CanSessionDiagnostic(
                        CanSessionDiagnosticCode.DriverOverflowReported,
                        "The adapter reported a device or driver buffer overflow.",
                        observedAt));
                }
            }

            return null;
        }

        var arrivalTime = batch.ArrivalTime ?? throw new CanDeviceOperationException(
            new CanDeviceError(
                CanDeviceErrorCode.ReceiveFailed,
                string.Empty,
                "A non-empty receive batch did not contain an arrival timestamp.",
                false));
        ObserveHostTime(arrivalTime);

        lock (_stateGate)
        {
            var channel = _channels[channelIndex];
            channel.DevicePendingFrames = batch.DevicePendingFrames;
            channel.KnownDeviceDrops += batch.KnownDeviceDrops;
            channel.KnownDeviceOverflows += batch.KnownDeviceOverflows;
            channel.TotalReceivedFrames += batch.Frames.Count;
            channel.LastReceiveTime = arrivalTime.LocalTimestamp;
            channel.AddRateSample(arrivalTime.MonotonicTicks, batch.Frames.Count);

            if (batch.ReportedErrorFrames > 0)
            {
                AddDiagnosticLocked(new CanSessionDiagnostic(
                    CanSessionDiagnosticCode.DeviceErrorFrameReported,
                    $"The adapter reported {batch.ReportedErrorFrames} CAN error frame(s) on channel {channelIndex}.",
                    arrivalTime.LocalTimestamp));
            }

            if (batch.KnownDeviceDrops > 0)
            {
                LatchIncompleteLocked(new CanSessionDiagnostic(
                    CanSessionDiagnosticCode.DeviceDropsReported,
                    "The adapter reported dropped frames.",
                    arrivalTime.LocalTimestamp));
            }

            if (batch.KnownDeviceOverflows > 0)
            {
                LatchIncompleteLocked(new CanSessionDiagnostic(
                    CanSessionDiagnosticCode.DriverOverflowReported,
                    "The adapter reported a device or driver buffer overflow.",
                    arrivalTime.LocalTimestamp));
            }
            // A received-frame watermark must not become visible before its ingress
            // event. Deadline barriers may run as soon as these counters are observed.
            _channels[channelIndex].IngressQueueDepth++;
        }

        return new ReceiveIngressEvent(batch);
    }

    private async ValueTask AcceptBufferedReceiveBatchAfterDisconnectAsync(CanReceiveBatch batch)
    {
        var ingress = PrepareReceiveBatch(batch.ChannelIndex, batch);
        if (ingress is null)
            return;

        try
        {
            await _ingress.Writer.WriteAsync(ingress, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            RejectPreparedReceiveBatch(
                batch,
                CanSessionDiagnosticCode.BufferedFramesDiscardedAfterDisconnect,
                $"{batch.Frames.Count} adapter-buffered frame(s) could not be delivered after " +
                $"the device disconnected: {exception.Message}",
                countAsApplicationOverflow: false);
        }
    }

    private void RejectPreparedReceiveBatch(
        CanReceiveBatch batch,
        CanSessionDiagnosticCode code,
        string message,
        bool countAsApplicationOverflow)
    {
        lock (_stateGate)
        {
            var channel = _channels[batch.ChannelIndex];
            if (channel.IngressQueueDepth > 0)
                channel.IngressQueueDepth--;
            if (countAsApplicationOverflow)
                channel.ApplicationQueueOverflows += batch.Frames.Count;
            LatchIncompleteLocked(new CanSessionDiagnostic(
                code,
                message,
                batch.ArrivalTime?.LocalTimestamp ?? CaptureAndObserveHostTime().LocalTimestamp));
        }
    }

    private async Task DispatchBatchesAsync()
    {
        await foreach (var ingressEvent in _ingress.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            switch (ingressEvent)
            {
                case IngressBarrier barrier:
                    barrier.Completion.TrySetResult();
                    break;
                case ReceiveIngressEvent receive:
                    var batch = receive.Batch;
                    lock (_stateGate)
                    {
                        if (_channels[batch.ChannelIndex].IngressQueueDepth > 0)
                        {
                            _channels[batch.ChannelIndex].IngressQueueDepth--;
                        }
                    }

                    for (var index = 0; index < batch.Frames.Count; index++)
                    {
                        var onlineFrame = CreateOnlineFrame(
                            batch.Frames[index],
                            batch.ChannelIndex,
                            CanFrameDirection.Receive,
                            batch.ArrivalTime!,
                            batch.AdapterBatchSequence,
                            index,
                            batch.Frames[index].DeviceTimestampRaw);
                        if (onlineFrame is null)
                        {
                            continue;
                        }
                        lock (_stateGate)
                        {
                            _channels[batch.ChannelIndex]
                                .LastReceiveDeviceRelativeTimeSeconds =
                                onlineFrame.DeviceRelativeTimeSeconds;
                        }

                        _frames.Publish(onlineFrame);
                    }

                    break;
                case TransmitIngressEvent transmit:
                    var transmitted = CreateOnlineFrame(
                        transmit.Request.Frame,
                        transmit.Request.ChannelIndex,
                        CanFrameDirection.Transmit,
                        transmit.ConfirmationTime,
                        adapterBatchSequence: 0,
                        batchIndex: 0,
                        transmit.DeviceTimestampRaw);
                    if (transmitted is not null)
                    {
                        _frames.Publish(transmitted);
                    }
                    lock (_stateGate)
                    {
                        _channels[transmit.Request.ChannelIndex].TotalTransmittedFrames++;
                    }

                    transmit.Completion.TrySetResult();
                    break;
            }
        }
    }

    private async ValueTask EnqueueTransmitAsync(
        CanSendRequest request,
        HostTimeSample confirmationTime,
        ulong? deviceTimestampRaw)
    {
        ObserveHostTime(confirmationTime);
        var ingressEvent = new TransmitIngressEvent(
            request,
            confirmationTime,
            deviceTimestampRaw);
        await _ingress.Writer.WriteAsync(ingressEvent, CancellationToken.None)
            .ConfigureAwait(false);
        await ingressEvent.Completion.Task.ConfigureAwait(false);
    }

    private OnlineCanFrame? CreateOnlineFrame(
        CanDeviceFrame deviceFrame,
        int channelIndex,
        CanFrameDirection direction,
        HostTimeSample time,
        long adapterBatchSequence,
        int batchIndex,
        ulong? deviceTimestampRaw)
    {
        var timestamp = _deviceTimestampTracker.Resolve(
            channelIndex,
            direction,
            deviceTimestampRaw,
            time.LocalTimestamp);
        if (timestamp.Diagnostic is { } diagnostic)
        {
            lock (_stateGate)
            {
                AddDiagnosticLocked(diagnostic);
                if (diagnostic.Code ==
                    CanSessionDiagnosticCode.DeviceTimestampContinuityLost)
                {
                    _integrity = CanSessionIntegrity.TimeContinuityLost;
                }
            }
        }
        if (timestamp.DiscardFrame)
        {
            return null;
        }

        var coreFrame = deviceFrame.ToCoreFrame(
            timestamp.RelativeTimeSeconds ?? double.NaN,
            channelIndex,
            direction);
        return new OnlineCanFrame(
            SessionId,
            Device.AdapterType,
            Device.DeviceInstanceId,
            channelIndex,
            direction,
            time.LocalTimestamp,
            time.MonotonicTicks,
            deviceTimestampRaw,
            timestamp.DomainId,
            timestamp.Epoch,
            timestamp.RelativeTimeSeconds,
            timestamp.ResolutionSeconds,
            adapterBatchSequence,
            batchIndex,
            ++_sessionSequence,
            coreFrame,
            timestamp.ZeroRawTimestamp,
            timestamp.WrapCount,
            time.CaptureSequence);
    }

    private HostTimeSample CaptureAndObserveHostTime()
    {
        var sample = _clock.Capture();
        ObserveHostTime(sample);
        return sample;
    }

    private void ObserveHostTime(HostTimeSample sample)
    {
        var diagnostics = _clockMonitor.Observe(sample);
        if (diagnostics.Count == 0)
        {
            return;
        }

        lock (_stateGate)
        {
            foreach (var diagnostic in diagnostics)
            {
                AddDiagnosticLocked(diagnostic);
            }

            if (_clockMonitor.TimeContinuityLost)
            {
                _integrity = CanSessionIntegrity.TimeContinuityLost;
            }
        }
    }

    private async ValueTask<CanOperationResult> StopChannelCoreAsync(
        int channelIndex,
        CancellationToken cancellationToken,
        bool closingSession = false)
    {
        Task? receiveTask;
        CancellationTokenSource? receiveCancellation;
        lock (_stateGate)
        {
            var channel = _channels[channelIndex];
            if ((channel.State is CanChannelState.Unconfigured or CanChannelState.Configured) &&
                !channel.RequiresStopBeforeConfigure)
            {
                return CanOperationResult.Success();
            }

            channel.State = CanChannelState.Stopping;
            channel.IsTransmitUnlocked = false;
            receiveTask = channel.ReceiveTask;
            receiveCancellation = channel.ReceiveCancellation;
        }

        receiveCancellation?.Cancel();
        if (receiveTask is not null)
        {
            try
            {
                await receiveTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        CanOperationResult result;
        try
        {
            if (_connection is IBufferedCanDeviceConnection bufferedConnection)
            {
                var drainedFrameCount = 0;
                await _bufferDrainGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (Volatile.Read(ref _faultedFrameCompletionStarted) == 0)
                    {
                        while (true)
                        {
                            var bufferedBatch = await bufferedConnection
                                .DrainBufferedReceiveAsync(channelIndex, cancellationToken)
                                .ConfigureAwait(false);
                            AcceptReceiveBatch(channelIndex, bufferedBatch);
                            drainedFrameCount += bufferedBatch.Frames.Count;
                            if (bufferedBatch.Frames.Count == 0)
                                break;
                        }

                        if (drainedFrameCount > 0)
                            await FlushIngressAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _bufferDrainGate.Release();
                }
            }

            if (Volatile.Read(ref _faultedFrameCompletionStarted) != 0)
            {
                await _faultedFrameCompletion.Task.ConfigureAwait(false);
                if (closingSession)
                    result = CanOperationResult.Success();
                else
                {
                    lock (_stateGate)
                        result = CurrentStateFailureLocked();
                }
            }
            else
            {
                result = await _connection.StopChannelAsync(channelIndex, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            result = CanceledResult();
        }
        catch (CanDeviceOperationException exception)
        {
            result = new CanOperationResult(false, exception.Error);
        }
        catch (Exception exception)
        {
            result = CanOperationResult.Failure(
                CanDeviceErrorCode.InternalError,
                exception.Message,
                exception.GetType().Name);
        }

        lock (_stateGate)
        {
            var channel = _channels[channelIndex];
            channel.ReceiveCancellation?.Dispose();
            channel.ReceiveCancellation = null;
            channel.ReceiveTask = null;
            if (result.Succeeded) channel.RequiresStopBeforeConfigure = false;
            channel.State = result.Succeeded
                ? channel.Configuration is null
                    ? CanChannelState.Unconfigured
                    : CanChannelState.Configured
                : CanChannelState.Faulted;
            if (!result.Succeeded)
            {
                RecordErrorLocked(result.Error!);
            }
        }

        return result;
    }

    private void HandleSendFailure(int channelIndex, CanDeviceError error)
    {
        if (error.Code == CanDeviceErrorCode.SendFailed)
        {
            // A rejected transmit is not evidence that the receive channel has failed.
            lock (_stateGate)
            {
                RecordErrorLocked(error);
            }

            return;
        }

        HandleChannelFault(channelIndex, error);
    }

    private void HandleChannelFault(int channelIndex, CanDeviceError error)
    {
        if (error.Code == CanDeviceErrorCode.DeviceDisconnected)
        {
            HandleOperationError(error, channelIndex);
            return;
        }

        CancellationTokenSource? receiveCancellation;
        lock (_stateGate)
        {
            RecordErrorLocked(error);
            AddDiagnosticLocked(new CanSessionDiagnostic(
                CanSessionDiagnosticCode.ChannelFaulted,
                error.DiagnosticMessage,
                CaptureAndObserveHostTime().LocalTimestamp));
            _channels[channelIndex].State = CanChannelState.Faulted;
            _channels[channelIndex].IsTransmitUnlocked = false;
            receiveCancellation = _channels[channelIndex].ReceiveCancellation;
        }

        receiveCancellation?.Cancel();

        Faulted?.Invoke(this, new OnlineCanSessionFaultedEventArgs(channelIndex, error));
    }

    private void HandleOperationError(CanDeviceError error, int? channelIndex)
    {
        var cancelReceivers = false;
        int? faultedChannel = null;
        lock (_stateGate)
        {
            RecordErrorLocked(error);
            if (error.Code == CanDeviceErrorCode.DeviceDisconnected)
            {
                _deviceState = CanDeviceSessionState.Faulted;
                foreach (var channel in _channels.Values)
                {
                    channel.State = CanChannelState.Faulted;
                    channel.IsTransmitUnlocked = false;
                }

                AddDiagnosticLocked(new CanSessionDiagnostic(
                    CanSessionDiagnosticCode.DeviceDisconnected,
                    error.DiagnosticMessage,
                    CaptureAndObserveHostTime().LocalTimestamp));
                cancelReceivers = true;
            }
            else if (channelIndex is int index &&
                _channels[index].State == CanChannelState.Starting)
            {
                _channels[index].State = CanChannelState.Faulted;
                _channels[index].IsTransmitUnlocked = false;
                faultedChannel = index;
            }
        }

        if (cancelReceivers)
        {
            _receiveLifetimeCancellation.Cancel();
            CompleteFrameStreamAfterDeviceDisconnect(error);
        }

        if (cancelReceivers || faultedChannel is not null)
        {
            Faulted?.Invoke(
                this,
                new OnlineCanSessionFaultedEventArgs(faultedChannel, error));
        }
    }

    private void CompleteFrameStreamAfterDeviceDisconnect(CanDeviceError error)
    {
        if (Interlocked.Exchange(ref _faultedFrameCompletionStarted, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                Task[] receivers;
                int[] startedChannels;
                lock (_stateGate)
                {
                    var started = _channels.Values
                        .Where(channel => channel.ReceiveTask is not null)
                        .ToArray();
                    receivers = started.Select(channel => channel.ReceiveTask!).ToArray();
                    startedChannels = started.Select(channel => channel.ChannelIndex).ToArray();
                }

                await Task.WhenAll(receivers).ConfigureAwait(false);
                await DrainBufferedFramesAfterDisconnectAsync(startedChannels).ConfigureAwait(false);
                _ingress.Writer.TryComplete();
                await _dispatcherTask.ConfigureAwait(false);
                _streamsStopped = true;
                _frames.Complete(new CanDeviceOperationException(error));
            }
            catch (Exception exception)
            {
                _ingress.Writer.TryComplete(exception);
                _frames.Complete(exception);
            }
            finally
            {
                _faultedFrameCompletion.TrySetResult();
            }
        });
    }

    private async Task DrainBufferedFramesAfterDisconnectAsync(IEnumerable<int> channelIndices)
    {
        if (_connection is not IBufferedCanDeviceConnection bufferedConnection)
            return;

        await _bufferDrainGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            foreach (var channelIndex in channelIndices)
            {
                try
                {
                    while (true)
                    {
                        var batch = await bufferedConnection
                            .DrainBufferedReceiveAsync(channelIndex, CancellationToken.None)
                            .ConfigureAwait(false);
                        await AcceptBufferedReceiveBatchAfterDisconnectAsync(batch)
                            .ConfigureAwait(false);
                        if (batch.Frames.Count == 0)
                            break;
                    }
                }
                catch (Exception exception)
                {
                    lock (_stateGate)
                    {
                        LatchIncompleteLocked(new CanSessionDiagnostic(
                            CanSessionDiagnosticCode.BufferedFramesDiscardedAfterDisconnect,
                            $"Adapter-buffered frames on channel {channelIndex} could not be read after " +
                            $"the device disconnected: {exception.Message}",
                            CaptureAndObserveHostTime().LocalTimestamp));
                    }
                }
            }
        }
        finally
        {
            _bufferDrainGate.Release();
        }
    }

    private void OnCompleteSubscriptionOverflow(long count)
    {
        Interlocked.Add(ref _completeSubscriptionOverflows, count);
        lock (_stateGate)
        {
            LatchIncompleteLocked(new CanSessionDiagnostic(
                CanSessionDiagnosticCode.CompleteSubscriptionOverflow,
                $"A complete frame subscriber rejected {count} frame(s).",
                CaptureAndObserveHostTime().LocalTimestamp));
        }
    }

    private void LatchIncompleteLocked(CanSessionDiagnostic diagnostic)
    {
        if (_integrity == CanSessionIntegrity.Complete)
        {
            _integrity = CanSessionIntegrity.Incomplete;
        }

        AddDiagnosticLocked(diagnostic);
    }

    private void AddDiagnosticLocked(CanSessionDiagnostic diagnostic)
    {
        if (diagnostic.RequiresAcknowledgement)
        {
            _integrityAlertVersion++;
            _latestIntegrityAlert = diagnostic;
        }
        if (_diagnostics.Count == MaximumRetainedDiagnostics)
        {
            _diagnostics.RemoveAt(0);
        }

        _diagnostics.Add(diagnostic);
    }

    private void RecordError(CanDeviceError error)
    {
        lock (_stateGate)
        {
            RecordErrorLocked(error);
        }
    }

    private void RecordErrorLocked(CanDeviceError error) => _lastError = error;

    private bool TryGetChannel(int channelIndex, out ChannelRuntime? channel)
    {
        lock (_stateGate)
        {
            return _channels.TryGetValue(channelIndex, out channel);
        }
    }

    private static CanOperationResult StateFailure() =>
        CanOperationResult.Failure(CanDeviceErrorCode.ChannelStateInvalid);

    private static CanOperationResult CanceledResult() =>
        CanOperationResult.Failure(CanDeviceErrorCode.Canceled, isRecoverable: true);

    private CanOperationResult CurrentStateFailureLocked() =>
        _lastError?.Code == CanDeviceErrorCode.DeviceDisconnected
            ? new CanOperationResult(false, _lastError)
            : StateFailure();

    private static CanDeviceError CreateInternalError(Exception exception) =>
        new(
            CanDeviceErrorCode.InternalError,
            exception.GetType().Name,
            exception.Message,
            false);

    private void NotifyClosedOnce()
    {
        if (Interlocked.Exchange(ref _closedNotificationSent, 1) == 0)
        {
            _onClosed(this);
        }
    }

    private abstract record SessionIngressEvent(HostTimeSample Time);

    private sealed record IngressBarrier(HostTimeSample CapturedTime) : SessionIngressEvent(CapturedTime)
    {
        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record ReceiveIngressEvent(CanReceiveBatch Batch)
        : SessionIngressEvent(
            Batch.ArrivalTime ?? throw new ArgumentException(
                "A receive ingress event requires an arrival timestamp.",
                nameof(Batch)));

    private sealed record TransmitIngressEvent(
        CanSendRequest Request,
        HostTimeSample ConfirmationTime,
        ulong? DeviceTimestampRaw)
        : SessionIngressEvent(ConfirmationTime)
    {
        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ChannelRuntime
    {
        public BmsInjectionChannelState InjectionState { get; } = new();

        private readonly Queue<RateSample> _rateSamples = new();

        public ChannelRuntime(int channelIndex)
        {
            ChannelIndex = channelIndex;
        }

        public int ChannelIndex { get; }

        public CanChannelState State { get; set; }

        public CanChannelConfiguration? Configuration { get; set; }

        public CancellationTokenSource? ReceiveCancellation { get; set; }

        public Task? ReceiveTask { get; set; }

        public long TotalReceivedFrames { get; set; }

        public long TotalTransmittedFrames { get; set; }

        public DateTimeOffset? LastReceiveTime { get; set; }

        public double? LastReceiveDeviceRelativeTimeSeconds { get; set; }

        public int? DevicePendingFrames { get; set; }

        public long KnownDeviceDrops { get; set; }

        public long KnownDeviceOverflows { get; set; }

        public long ApplicationQueueOverflows { get; set; }

        public bool IsTransmitUnlocked { get; set; }

        // A logical fault does not reset the adapter's physical running state.
        public bool RequiresStopBeforeConfigure { get; set; }

        public long IngressQueueDepth { get; set; }

        public void AddRateSample(long monotonicTicks, int count)
        {
            if (count > 0)
            {
                _rateSamples.Enqueue(new RateSample(monotonicTicks, count));
            }
        }

        public CanChannelStatusSnapshot CreateSnapshot(
            long nowTicks,
            long frequency)
        {
            var oldestAllowed = nowTicks - frequency;
            while (_rateSamples.TryPeek(out var sample) && sample.MonotonicTicks < oldestAllowed)
            {
                _rateSamples.Dequeue();
            }

            return new CanChannelStatusSnapshot(
                ChannelIndex,
                State,
                Configuration,
                IsTransmitUnlocked,
                _rateSamples.Sum(sample => sample.Count),
                TotalReceivedFrames,
                TotalTransmittedFrames,
                LastReceiveTime,
                LastReceiveDeviceRelativeTimeSeconds,
                IngressQueueDepth,
                DevicePendingFrames,
                KnownDeviceDrops,
                KnownDeviceOverflows,
                ApplicationQueueOverflows);
        }

        private sealed record RateSample(long MonotonicTicks, int Count);
    }
}
