using System.Threading.Channels;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Session;

public sealed class OnlineCanSession : IAsyncDisposable
{
    private const int MaximumRetainedDiagnostics = 256;

    private readonly object _stateGate = new();
    private readonly ICanDeviceConnection _connection;
    private readonly IHostClock _clock;
    private readonly HostTimeSample _sessionStartTime;
    private readonly HostClockContinuityMonitor _clockMonitor;
    private readonly Action<OnlineCanSession> _onClosed;
    private readonly Channel<CanReceiveBatch> _ingress;
    private readonly CancellationTokenSource _receiveLifetimeCancellation = new();
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly SemaphoreSlim _dispatchGate = new(1, 1);
    private readonly Dictionary<int, ChannelRuntime> _channels;
    private readonly List<CanSessionDiagnostic> _diagnostics = new();
    private readonly Task _dispatcherTask;
    private readonly OnlineCanFrameHub _frames;
    private CanDeviceSessionState _deviceState = CanDeviceSessionState.Open;
    private CanSessionIntegrity _integrity = CanSessionIntegrity.Complete;
    private CanDeviceError? _lastError;
    private long _sessionSequence;
    private long _completeSubscriptionOverflows;
    private int _closedNotificationSent;
    private readonly TaskCompletionSource<CanOperationResult> _closeCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal OnlineCanSession(
        ICanDeviceConnection connection,
        IHostClock clock,
        OnlineCanSessionOptions options,
        Action<OnlineCanSession> onClosed)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _onClosed = onClosed ?? throw new ArgumentNullException(nameof(onClosed));
        _sessionStartTime = clock.Capture();
        _clockMonitor = new HostClockContinuityMonitor(clock.MonotonicFrequency);
        _clockMonitor.Observe(_sessionStartTime);
        _channels = Enumerable.Range(0, connection.Device.Capabilities.ChannelCount)
            .ToDictionary(index => index, index => new ChannelRuntime(index));
        _ingress = Channel.CreateBounded<CanReceiveBatch>(new BoundedChannelOptions(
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

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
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
            }

            var result = await _connection.ConfigureChannelAsync(configuration, cancellationToken)
                .ConfigureAwait(false);
            lock (_stateGate)
            {
                if (result.Succeeded)
                {
                    var channel = _channels[configuration.ChannelIndex];
                    channel.Configuration = configuration;
                    channel.State = CanChannelState.Configured;
                }
                else
                {
                    RecordErrorLocked(result.Error!);
                }
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            return CanceledResult();
        }
        catch (CanDeviceOperationException exception)
        {
            RecordError(exception.Error);
            return new CanOperationResult(false, exception.Error);
        }
        finally
        {
            _commandGate.Release();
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

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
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

                channel.State = CanChannelState.Starting;
            }

            var result = await _connection.StartChannelAsync(channelIndex, cancellationToken)
                .ConfigureAwait(false);
            lock (_stateGate)
            {
                var channel = _channels[channelIndex];
                if (!result.Succeeded)
                {
                    channel.State = CanChannelState.Configured;
                    RecordErrorLocked(result.Error!);
                    return result;
                }

                channel.ReceiveCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    _receiveLifetimeCancellation.Token);
                channel.State = CanChannelState.Running;
                channel.ReceiveTask = RunReceivePumpAsync(
                    channelIndex,
                    channel.ReceiveCancellation.Token);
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
            RecordError(exception.Error);
            return new CanOperationResult(false, exception.Error);
        }
        finally
        {
            _commandGate.Release();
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

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await StopChannelCoreAsync(channelIndex, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async ValueTask<CanOperationResult> SendAsync(
        CanSendRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _receiveLifetimeCancellation.Token);
        try
        {
            await _commandGate.WaitAsync(linkedCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return CanceledResult();
        }

        try
        {
            CanChannelConfiguration configuration;
            lock (_stateGate)
            {
                if (_deviceState != CanDeviceSessionState.Open ||
                    !_channels.TryGetValue(request.ChannelIndex, out var channel) ||
                    channel.State != CanChannelState.Running ||
                    channel.Configuration is null)
                {
                    return StateFailure();
                }

                configuration = channel.Configuration;
                if (configuration.Mode == CanChannelMode.ListenOnly ||
                    configuration.Protocol != request.Frame.Protocol)
                {
                    return CanOperationResult.Failure(CanDeviceErrorCode.ConfigurationNotSupported);
                }
            }

            var confirmation = await _connection.SendAsync(request, linkedCancellation.Token)
                .ConfigureAwait(false);
            if (!confirmation.Result.Succeeded)
            {
                RecordError(confirmation.Result.Error!);
                return confirmation.Result;
            }

            if (confirmation.ConfirmationTime is null)
            {
                var error = new CanDeviceError(
                    CanDeviceErrorCode.InternalError,
                    string.Empty,
                    "The adapter reported a successful send without a confirmation time.",
                    false);
                RecordError(error);
                return new CanOperationResult(false, error);
            }

            await PublishTransmitAsync(request, confirmation.ConfirmationTime, linkedCancellation.Token)
                .ConfigureAwait(false);
            return confirmation.Result;
        }
        catch (OperationCanceledException)
        {
            return CanceledResult();
        }
        catch (CanDeviceOperationException exception)
        {
            RecordError(exception.Error);
            return new CanOperationResult(false, exception.Error);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public OnlineCanSessionSnapshot GetSnapshot()
    {
        var now = _clock.Capture();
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
                _clock.MonotonicFrequency,
                channels.Sum(channel => channel.TotalReceivedFrames),
                channels.Sum(channel => channel.TotalTransmittedFrames),
                Interlocked.Read(ref _completeSubscriptionOverflows),
                channels,
                _lastError,
                _diagnostics.ToArray());
        }
    }

    public void ReportTimeContinuityLost()
    {
        var now = _clock.Capture();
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

        Task<CanOperationResult>? existingClose = null;
        lock (_stateGate)
        {
            if (_deviceState == CanDeviceSessionState.Closed)
            {
                return CanOperationResult.Success();
            }

            if (_deviceState == CanDeviceSessionState.Closing)
            {
                existingClose = _closeCompletion.Task;
            }
            else
            {
                _deviceState = CanDeviceSessionState.Closing;
            }
        }

        if (existingClose is not null)
        {
            try
            {
                return await existingClose.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return CanceledResult();
            }
        }

        _receiveLifetimeCancellation.Cancel();
        await _commandGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);

        try
        {
            int[] channelsToStop;
            lock (_stateGate)
            {
                channelsToStop = _channels.Values
                    .Where(channel => channel.State is CanChannelState.Running or
                        CanChannelState.Starting or
                        CanChannelState.Stopping or
                        CanChannelState.Faulted)
                    .Select(channel => channel.ChannelIndex)
                    .ToArray();
            }

            var closeResult = CanOperationResult.Success();
            foreach (var channelIndex in channelsToStop)
            {
                var stopResult = await StopChannelCoreAsync(channelIndex, CancellationToken.None)
                    .ConfigureAwait(false);
                if (!stopResult.Succeeded && closeResult.Succeeded)
                {
                    closeResult = stopResult;
                }
            }

            try
            {
                var adapterCloseResult = await _connection.CloseAsync(CancellationToken.None)
                    .ConfigureAwait(false);
                if (!adapterCloseResult.Succeeded && closeResult.Succeeded)
                {
                    closeResult = adapterCloseResult;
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

            try
            {
                await _connection.DisposeAsync().ConfigureAwait(false);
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

            lock (_stateGate)
            {
                if (!closeResult.Succeeded)
                {
                    RecordErrorLocked(closeResult.Error!);
                }

                _deviceState = CanDeviceSessionState.Closed;
            }

            NotifyClosedOnce();
            _closeCompletion.TrySetResult(closeResult);
            return closeResult;
        }
        catch (Exception exception)
        {
            var failure = CanOperationResult.Failure(
                CanDeviceErrorCode.InternalError,
                exception.Message,
                exception.GetType().Name);
            lock (_stateGate)
            {
                RecordErrorLocked(failure.Error!);
                _deviceState = CanDeviceSessionState.Closed;
            }

            _ingress.Writer.TryComplete(exception);
            _frames.Complete(exception);
            NotifyClosedOnce();
            _closeCompletion.TrySetResult(failure);
            return failure;
        }
        finally
        {
            _commandGate.Release();
        }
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
                if (batch.ChannelIndex != channelIndex)
                {
                    throw new CanDeviceOperationException(new CanDeviceError(
                        CanDeviceErrorCode.ReceiveFailed,
                        string.Empty,
                        "The adapter returned a batch for a different channel.",
                        false));
                }

                lock (_stateGate)
                {
                    var channel = _channels[channelIndex];
                    channel.TotalReceivedFrames += batch.Frames.Count;
                    channel.LastReceiveTime = batch.ArrivalTime.LocalTimestamp;
                    channel.DevicePendingFrames = batch.DevicePendingFrames;
                    channel.KnownDeviceDrops += batch.KnownDeviceDrops;
                    channel.KnownDeviceOverflows += batch.KnownDeviceOverflows;
                    channel.AddRateSample(batch.ArrivalTime.MonotonicTicks, batch.Frames.Count);
                    if (batch.KnownDeviceDrops > 0)
                    {
                        LatchIncompleteLocked(new CanSessionDiagnostic(
                            CanSessionDiagnosticCode.DeviceDropsReported,
                            "The adapter reported dropped frames.",
                            batch.ArrivalTime.LocalTimestamp));
                    }

                    if (batch.KnownDeviceOverflows > 0)
                    {
                        LatchIncompleteLocked(new CanSessionDiagnostic(
                            CanSessionDiagnosticCode.DriverOverflowReported,
                            "The adapter reported a device or driver buffer overflow.",
                            batch.ArrivalTime.LocalTimestamp));
                    }
                }

                if (!_ingress.Writer.TryWrite(batch))
                {
                    lock (_stateGate)
                    {
                        var channel = _channels[channelIndex];
                        channel.ApplicationQueueOverflows += batch.Frames.Count;
                        LatchIncompleteLocked(new CanSessionDiagnostic(
                            CanSessionDiagnosticCode.ApplicationQueueOverflow,
                            $"The complete receive batch of {batch.Frames.Count} frames was dropped.",
                            batch.ArrivalTime.LocalTimestamp));
                    }
                }
                else
                {
                    lock (_stateGate)
                    {
                        _channels[channelIndex].IngressQueueDepth++;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (CanDeviceOperationException exception)
        {
            HandleReceiveFault(channelIndex, exception.Error);
        }
        catch (Exception exception)
        {
            HandleReceiveFault(channelIndex, new CanDeviceError(
                CanDeviceErrorCode.ReceiveFailed,
                exception.GetType().Name,
                exception.Message,
                false));
        }
    }

    private async Task DispatchBatchesAsync()
    {
        await foreach (var batch in _ingress.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            lock (_stateGate)
            {
                if (_channels[batch.ChannelIndex].IngressQueueDepth > 0)
                {
                    _channels[batch.ChannelIndex].IngressQueueDepth--;
                }
            }
            foreach (var diagnostic in _clockMonitor.Observe(batch.ArrivalTime))
            {
                lock (_stateGate)
                {
                    AddDiagnosticLocked(diagnostic);
                    if (_clockMonitor.TimeContinuityLost)
                    {
                        _integrity = CanSessionIntegrity.TimeContinuityLost;
                    }
                }
            }

            await _dispatchGate.WaitAsync().ConfigureAwait(false);
            try
            {
                for (var index = 0; index < batch.Frames.Count; index++)
                {
                    _frames.Publish(CreateOnlineFrame(
                        batch.Frames[index],
                        batch.ChannelIndex,
                        CanFrameDirection.Receive,
                        batch.ArrivalTime,
                        batch.AdapterBatchSequence,
                        index));
                }
            }
            finally
            {
                _dispatchGate.Release();
            }
        }
    }

    private async ValueTask PublishTransmitAsync(
        CanSendRequest request,
        HostTimeSample confirmationTime,
        CancellationToken cancellationToken)
    {
        foreach (var diagnostic in _clockMonitor.Observe(confirmationTime))
        {
            lock (_stateGate)
            {
                AddDiagnosticLocked(diagnostic);
                if (_clockMonitor.TimeContinuityLost)
                {
                    _integrity = CanSessionIntegrity.TimeContinuityLost;
                }
            }
        }

        await _dispatchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _frames.Publish(CreateOnlineFrame(
                request.Frame,
                request.ChannelIndex,
                CanFrameDirection.Transmit,
                confirmationTime,
                adapterBatchSequence: 0,
                batchIndex: 0));
            lock (_stateGate)
            {
                _channels[request.ChannelIndex].TotalTransmittedFrames++;
            }
        }
        finally
        {
            _dispatchGate.Release();
        }
    }

    private OnlineCanFrame CreateOnlineFrame(
        CanDeviceFrame deviceFrame,
        int channelIndex,
        CanFrameDirection direction,
        HostTimeSample time,
        long adapterBatchSequence,
        int batchIndex)
    {
        var relativeSeconds = (double)(time.MonotonicTicks - _sessionStartTime.MonotonicTicks) /
            _clock.MonotonicFrequency;
        var coreFrame = deviceFrame.ToCoreFrame(relativeSeconds, channelIndex, direction);
        return new OnlineCanFrame(
            SessionId,
            Device.AdapterType,
            Device.DeviceInstanceId,
            channelIndex,
            direction,
            time.LocalTimestamp,
            time.MonotonicTicks,
            deviceFrame.DeviceTimestampTicks,
            adapterBatchSequence,
            batchIndex,
            ++_sessionSequence,
            coreFrame);
    }

    private async ValueTask<CanOperationResult> StopChannelCoreAsync(
        int channelIndex,
        CancellationToken cancellationToken)
    {
        Task? receiveTask;
        CancellationTokenSource? receiveCancellation;
        lock (_stateGate)
        {
            var channel = _channels[channelIndex];
            if (channel.State is CanChannelState.Unconfigured or CanChannelState.Configured)
            {
                return CanOperationResult.Success();
            }

            channel.State = CanChannelState.Stopping;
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
            result = await _connection.StopChannelAsync(channelIndex, cancellationToken)
                .ConfigureAwait(false);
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

    private void HandleReceiveFault(int channelIndex, CanDeviceError error)
    {
        lock (_stateGate)
        {
            RecordErrorLocked(error);
            var diagnosticCode = error.Code == CanDeviceErrorCode.DeviceDisconnected
                ? CanSessionDiagnosticCode.DeviceDisconnected
                : CanSessionDiagnosticCode.ChannelFaulted;
            AddDiagnosticLocked(new CanSessionDiagnostic(
                diagnosticCode,
                error.DiagnosticMessage,
                _clock.Capture().LocalTimestamp));
            _channels[channelIndex].State = CanChannelState.Faulted;

            if (error.Code == CanDeviceErrorCode.DeviceDisconnected)
            {
                _deviceState = CanDeviceSessionState.Faulted;
                foreach (var channel in _channels.Values.Where(
                    channel => channel.State == CanChannelState.Running))
                {
                    channel.State = CanChannelState.Faulted;
                }

                _receiveLifetimeCancellation.Cancel();
            }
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
                _clock.Capture().LocalTimestamp));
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

    private void NotifyClosedOnce()
    {
        if (Interlocked.Exchange(ref _closedNotificationSent, 1) == 0)
        {
            _onClosed(this);
        }
    }

    private sealed class ChannelRuntime
    {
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

        public int? DevicePendingFrames { get; set; }

        public long KnownDeviceDrops { get; set; }

        public long KnownDeviceOverflows { get; set; }

        public long ApplicationQueueOverflows { get; set; }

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
                _rateSamples.Sum(sample => sample.Count),
                TotalReceivedFrames,
                TotalTransmittedFrames,
                LastReceiveTime,
                IngressQueueDepth,
                DevicePendingFrames,
                KnownDeviceDrops,
                KnownDeviceOverflows,
                ApplicationQueueOverflows);
        }

        private sealed record RateSample(long MonotonicTicks, int Count);
    }
}
