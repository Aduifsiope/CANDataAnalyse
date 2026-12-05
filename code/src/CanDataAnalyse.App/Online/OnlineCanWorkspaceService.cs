using System.IO;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Transmission;

namespace CanDataAnalyse.App.Online;

internal sealed record OnlineIntegrityAlertSnapshot(
    long Revision, CanSessionDiagnostic? Diagnostic, DateTimeOffset? AcknowledgedAt)
{
    public bool RequiresAcknowledgement => Diagnostic is not null && AcknowledgedAt is null;
}

internal sealed class OnlineCanWorkspaceService
{
    internal const int DisplaySubscriptionCapacity = 50_000;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly CancellationTokenSource _shutdownCancellation = new();
    private readonly CanDeviceSessionManager _sessionManager;
    private OnlineCanFrameSubscription? _displaySubscription;
    private OnlineDisplaySource? _displaySource;
    private int _selectedDisplayChannelIndex;
    private TaskCompletionSource _displaySourceChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private OnlineCanTransmitCoordinator? _transmitter;
    private OnlineAscRecorder? _recorder;
    private OnlineCanDisplayPump? _displayPump;
    private bool _shuttingDown;
    private bool _shutdownCompleted;
    internal bool IsShuttingDown { get { lock (_gate) return _shuttingDown; } }
    private OnlineCanSession? _alertSession;
    private long _observedAlertVersion;
    private OnlineIntegrityAlertSnapshot _integrityAlert = new(0, null, null);

    public OnlineCanWorkspaceService(CanDeviceSessionManager sessionManager)
    {
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
    }

    public event EventHandler? StateChanged;

    public OnlineCanSession? ActiveSession => _sessionManager.ActiveSession;

    public IReadOnlyList<CanSupportedDeviceType> SupportedDeviceTypes =>
        _sessionManager.SupportedDeviceTypes;

    public OnlineCanDisplayPump DisplayPump
    {
        get
        {
            lock (_gate) return _displayPump ??= new OnlineCanDisplayPump(
                DrainDisplayFrames, WaitForDisplayFramesAsync, _displaySource,
                () => _displaySubscription?.RejectedCount ?? 0);
        }
    }

    public long? FirstRejectedDisplaySequence { get { lock (_gate) return _displaySubscription?.FirstRejectedSequence; } }
    public long? LastRejectedDisplaySequence { get { lock (_gate) return _displaySubscription?.LastRejectedSequence; } }

    public int SelectedDisplayChannelIndex
    {
        get { lock (_gate) return _selectedDisplayChannelIndex; }
    }

    public OnlineDisplaySource? DisplaySource
    {
        get { lock (_gate) return _displaySource; }
    }

    public OnlineAscRecordingSnapshot? RecordingSnapshot
    {
        get
        {
            OnlineAscRecorder? recorder;
            lock (_gate) recorder = _recorder;
            return recorder?.GetSnapshot();
        }
    }

    public OnlineIntegrityAlertSnapshot IntegrityAlert
    {
        get { lock (_gate) { ObserveIntegrityAlertLocked(); return _integrityAlert; } }
    }

    public bool AcknowledgeIntegrityAlert(long displayedRevision)
    {
        lock (_gate)
        {
            ObserveIntegrityAlertLocked();
            if (!_integrityAlert.RequiresAcknowledgement || _integrityAlert.Revision != displayedRevision)
                return false;
            _integrityAlert = _integrityAlert with { AcknowledgedAt = DateTimeOffset.Now };
        }
        OnStateChanged();
        return true;
    }

    private void ObserveIntegrityAlertLocked()
    {
        var snapshot = _alertSession?.GetSnapshot();
        if (snapshot is null || snapshot.IntegrityAlertVersion <= _observedAlertVersion) return;
        _observedAlertVersion = snapshot.IntegrityAlertVersion;
        _integrityAlert = new(_integrityAlert.Revision + 1, snapshot.LatestIntegrityAlert, null);
    }

    public IReadOnlyList<CanDeviceError> LastEnumerationErrors =>
        _sessionManager.LastEnumerationErrors;

    public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
        CancellationToken cancellationToken = default) =>
        RunBlockingDeviceOperationAsync(
            () => _sessionManager.EnumerateAsync(cancellationToken));

    public async ValueTask<CanSessionOpenResult> ConnectAsync(
        CanDeviceDescriptor device,
        CancellationToken cancellationToken = default)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsShuttingDown)
            {
                return CanSessionOpenResult.Failure(new CanDeviceError(
                    CanDeviceErrorCode.Canceled,
                    string.Empty,
                    "The online CAN workspace is shutting down.",
                    false));
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdownCancellation.Token);
            var result = await RunBlockingDeviceOperationAsync(
                    () => _sessionManager.OpenAsync(device, linked.Token))
                .ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return result;
            }
            if (IsShuttingDown)
                return CanSessionOpenResult.Failure(new CanDeviceError(CanDeviceErrorCode.Canceled, string.Empty,
                    "Opening completed after application shutdown began; the connection will be closed.", false));

            var subscription = result.Session!.Frames.Subscribe(
                "online-console-display",
                DisplaySubscriptionCapacity,
                OnlineFrameDeliveryClass.Display);
            var transmitter = new OnlineCanTransmitCoordinator(
                result.Session,
                result.Session.Device.Capabilities.SoftwarePeriodicTransmit);
            transmitter.Changed += Transmitter_Changed;
            lock (_gate)
            {
                _displaySubscription = subscription;
                _displaySource = null;
                _selectedDisplayChannelIndex = 0;
                _transmitter = transmitter;
                _recorder = null;
                ObserveIntegrityAlertLocked();
                _alertSession = result.Session;
                _observedAlertVersion = 0;
                SignalDisplaySourceChangedLocked();
            }

            OnStateChanged();
            return result;
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async ValueTask<CanOperationResult> ConfigureAndStartChannelAsync(
        CanChannelConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsShuttingDown) return CanOperationResult.Failure(CanDeviceErrorCode.Canceled);
            var session = ActiveSession;
            var transmitter = GetTransmitter();
            if (session is null || transmitter is null)
            {
                return CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen);
            }

            await transmitter.StopChannelAsync(configuration.ChannelIndex)
                .ConfigureAwait(false);
            var configured = await RunBlockingDeviceOperationAsync(
                    () => session.ConfigureChannelAsync(configuration, cancellationToken))
                .ConfigureAwait(false);
            if (!configured.Succeeded)
            {
                return configured;
            }

            var displayStartSequence = session.LastAssignedSequence;
            var started = await RunBlockingDeviceOperationAsync(
                    () => session.StartChannelAsync(configuration.ChannelIndex, cancellationToken))
                .ConfigureAwait(false);
            if (started.Succeeded)
            {
                if (configuration.Mode == CanChannelMode.Normal)
                {
                    var enabled = transmitter.UnlockChannel(configuration.ChannelIndex);
                    if (!enabled.Succeeded) return enabled;
                }
                ActivateSelectedDisplaySource(
                    session,
                    configuration.ChannelIndex,
                    displayStartSequence);
            }

            return started;
        }
        finally
        {
            _commandGate.Release();
            OnStateChanged();
        }
    }

    public async ValueTask<CanOperationResult> StopChannelAsync(
        int channelIndex,
        CancellationToken cancellationToken = default)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = ActiveSession;
            var transmitter = GetTransmitter();
            if (session is null || transmitter is null)
            {
                return CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen);
            }

            await transmitter.StopChannelAsync(channelIndex).ConfigureAwait(false);
            var stopped = await RunBlockingDeviceOperationAsync(
                    () => session.StopChannelAsync(channelIndex, cancellationToken))
                .ConfigureAwait(false);
            if (stopped.Succeeded)
            {
                ClearDisplaySourceForChannel(channelIndex);
            }

            return stopped;
        }
        finally
        {
            _commandGate.Release();
            OnStateChanged();
        }
    }

    public CanOperationResult UnlockChannel(int channelIndex)
    {
        var result = GetTransmitter()?.UnlockChannel(channelIndex) ??
            CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen);
        OnStateChanged();
        return result;
    }

    public void LockChannel(int channelIndex)
    {
        GetTransmitter()?.LockChannel(channelIndex);
        OnStateChanged();
    }

    public ValueTask<CanOperationResult> SendOnceAsync(
        CanSendRequest request,
        CancellationToken cancellationToken = default)
    {
        var transmitter = GetTransmitter();
        return transmitter is null
            ? ValueTask.FromResult(CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen))
            : RunBlockingDeviceOperationAsync(
                () => transmitter.SendOnceAsync(request, cancellationToken));
    }

    public PeriodicTransmitStartResult StartPeriodic(PeriodicTransmitDefinition definition)
    {
        var result = GetTransmitter()?.Start(definition) ?? new PeriodicTransmitStartResult(
            false,
            null,
            CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen).Error);
        OnStateChanged();
        return result;
    }

    public ValueTask StopPeriodicAsync(Guid definitionId) =>
        GetTransmitter()?.StopAsync(definitionId) ?? ValueTask.CompletedTask;

    public ValueTask<TransmitStopResult> StopAllSendingAsync() =>
        GetTransmitter()?.StopAllAsync() ?? ValueTask.FromResult(new TransmitStopResult(
            DateTimeOffset.Now,
            TimeSpan.Zero,
            0,
            true,
            string.Empty));

    public IReadOnlyList<PeriodicTransmitRunSnapshot> GetTransmitRuns() =>
        GetTransmitter()?.GetSnapshots() ?? Array.Empty<PeriodicTransmitRunSnapshot>();

    public PeriodicTransmitAuditPage? GetTransmitAuditPage(
        Guid definitionId,
        long startAttemptNumber,
        int maximumEntries) =>
        GetTransmitter()?.GetTransmitAuditPage(
            definitionId,
            startAttemptNumber,
            maximumEntries);

    public CanOperationResult ReleaseCompletedTransmitRun(Guid definitionId) =>
        GetTransmitter()?.ReleaseCompletedRun(definitionId) ??
        CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen);

    public int ReleaseCompletedTransmitRuns() =>
        GetTransmitter()?.ReleaseCompletedRuns() ?? 0;

    public async ValueTask<CanOperationResult> StartRecordingAsync(
        OnlineAscRecordingOptions options,
        CancellationToken cancellationToken = default)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await StartRecordingCoreAsync(options, OnlineRecordingOwnerKind.Manual, null)
                .ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
            OnStateChanged();
        }
    }

    private async ValueTask<CanOperationResult> StartRecordingCoreAsync(
        OnlineAscRecordingOptions options, OnlineRecordingOwnerKind ownerKind, Guid? testRunId)
    {
        var session = ActiveSession;
        if (session is null || session.GetSnapshot().DeviceState != CanDeviceSessionState.Open)
            return CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen);

        if (RecordingSnapshot?.IsRecording == true)
            return CanOperationResult.Failure(CanDeviceErrorCode.DeviceBusy, "An ASC recording is already running.");

        var header = new OnlineAscV1Header(
            Guid.NewGuid(), session.SessionId, session.Device.AdapterType,
            session.Device.DeviceInstanceId, 1,
            OnlineAscV1TimestampCapability.From(session.Device.Capabilities.DeviceTimestamp),
            ownerKind, testRunId);
        try
        {
            var recorder = await OnlineAscRecorder.StartAsync(
                session.Frames, header, options, session.GetSnapshot,
                session.ReportRecordingDiagnostic).ConfigureAwait(false);
            lock (_gate) _recorder = recorder;
            return CanOperationResult.Success();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                         ArgumentException or NotSupportedException)
        {
            session.ReportRecordingFailure(new CanSessionDiagnostic(
                CanSessionDiagnosticCode.RecordingFailed, exception.Message,
                DateTimeOffset.Now, header.RecordingId, MissingRange: "Unknown; recording did not start."));
            return CanOperationResult.Failure(CanDeviceErrorCode.InternalError, exception.Message);
        }
    }

    public async ValueTask<OnlineRecordingAcquireResult> AcquireTestRecordingAsync(
        Guid testRunId, OnlineAscRecordingOptions options, CancellationToken cancellationToken = default)
    {
        if (testRunId == Guid.Empty) throw new ArgumentException("A test run ID is required.", nameof(testRunId));
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = ActiveSession;
            if (session is null || session.GetSnapshot().DeviceState != CanDeviceSessionState.Open)
                return new(CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotOpen), null);
            var snapshot = RecordingSnapshot;
            if (snapshot is { IsRecording: true })
            {
                if (!snapshot.IsComplete)
                    return new(CanOperationResult.Failure(CanDeviceErrorCode.ChannelStateInvalid,
                        "Incomplete recording cannot be acquired as test evidence."), null);
                if (snapshot.OwnerKind == OnlineRecordingOwnerKind.ProtocolTest && snapshot.OwnerTestRunId != testRunId)
                    return new(CanOperationResult.Failure(CanDeviceErrorCode.DeviceBusy,
                        "The ASC recording belongs to another test run."), null);
                return new(CanOperationResult.Success(), new(snapshot.RecordingId, testRunId,
                    snapshot.OwnerKind == OnlineRecordingOwnerKind.ProtocolTest));
            }
            var result = await StartRecordingCoreAsync(options, OnlineRecordingOwnerKind.ProtocolTest, testRunId)
                .ConfigureAwait(false);
            return new(result, result.Succeeded ? new(RecordingSnapshot!.RecordingId, testRunId, true) : null);
        }
        finally
        {
            _commandGate.Release();
            OnStateChanged();
        }
    }

    public ValueTask<OnlineRecordingStopResult> StopRecordingAsync(Guid recordingId) =>
        StopOwnedRecordingAsync(recordingId, OnlineRecordingOwnerKind.Manual, null);

    public ValueTask<OnlineRecordingStopResult> ReleaseTestRecordingAsync(OnlineRecordingLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        return StopOwnedRecordingAsync(lease.RecordingId,
            lease.OwnsRecording ? OnlineRecordingOwnerKind.ProtocolTest : OnlineRecordingOwnerKind.Manual,
            lease.OwnsRecording ? lease.TestRunId : null, stop: lease.OwnsRecording);
    }

    public Task<OnlineAscRecordingCheckpoint> CreateTestRecordingCheckpointAsync(
        OnlineRecordingLease lease, long throughSequence, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        OnlineAscRecorder? recorder;
        lock (_gate) recorder = _recorder;
        var snapshot = recorder?.GetSnapshot();
        if (snapshot is null || snapshot.RecordingId != lease.RecordingId ||
            (lease.OwnsRecording
                ? snapshot.OwnerKind != OnlineRecordingOwnerKind.ProtocolTest || snapshot.OwnerTestRunId != lease.TestRunId
                : snapshot.OwnerKind != OnlineRecordingOwnerKind.Manual))
            throw new InvalidOperationException("RECORDING_LEASE_CHANGED");
        return recorder!.CreateCheckpointAsync(throughSequence, cancellationToken);
    }

    private async ValueTask<OnlineRecordingStopResult> StopOwnedRecordingAsync(
        Guid recordingId, OnlineRecordingOwnerKind ownerKind, Guid? testRunId, bool stop = true)
    {
        await _commandGate.WaitAsync().ConfigureAwait(false);
        try
        {
            OnlineAscRecorder? recorder;
            lock (_gate) recorder = _recorder;
            var snapshot = recorder?.GetSnapshot();
            if (snapshot is null || snapshot.RecordingId != recordingId ||
                snapshot.OwnerKind != ownerKind || snapshot.OwnerTestRunId != testRunId)
                return new(CanOperationResult.Failure(CanDeviceErrorCode.ChannelStateInvalid,
                    "The caller does not own the current ASC recording."), null);
            return new(CanOperationResult.Success(), stop
                ? await recorder!.StopAsync().ConfigureAwait(false) : snapshot);
        }
        finally
        {
            _commandGate.Release();
            OnStateChanged();
        }
    }

    public bool SelectDisplayChannel(int channelIndex)
    {
        var session = ActiveSession;
        if (channelIndex < 0 ||
            (session is not null && channelIndex >= session.Device.Capabilities.ChannelCount))
        {
            return false;
        }

        lock (_gate)
        {
            if (_selectedDisplayChannelIndex == channelIndex)
            {
                return true;
            }

            _selectedDisplayChannelIndex = channelIndex;
            _displaySource = null;
        }

        if (session is not null)
        {
            ActivateSelectedDisplaySource(session, channelIndex);
        }

        OnStateChanged();
        return true;
    }

    public IReadOnlyList<OnlineCanFrame> DrainDisplayFrames(int maximumCount)
    {
        if (maximumCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumCount));
        }

        OnlineCanFrameSubscription? subscription;
        lock (_gate)
        {
            subscription = _displaySubscription;
        }

        if (subscription is null || !subscription.Reader.TryRead(out var first))
        {
            return Array.Empty<OnlineCanFrame>();
        }

        var available = subscription.Reader.CanCount ? subscription.Reader.Count : 15;
        var frames = new List<OnlineCanFrame>(Math.Min(maximumCount, Math.Max(16, available + 1))) { first };
        while (frames.Count < maximumCount && subscription.Reader.TryRead(out var frame))
        {
            frames.Add(frame);
        }

        return frames;
    }

    public IReadOnlyList<OnlineCanFrame> DrainAvailableDisplayFrames() =>
        DrainDisplayFrames(DisplaySubscriptionCapacity);

    public async ValueTask WaitForDisplayFramesAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            OnlineCanFrameSubscription? subscription;
            Task changed;
            lock (_gate)
            {
                subscription = _displaySubscription;
                changed = _displaySourceChanged.Task;
            }
            if (subscription is null)
            {
                await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }
            using var pendingRead = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var readable = subscription.Reader.WaitToReadAsync(pendingRead.Token).AsTask();
            try
            {
                var ready = await Task.WhenAny(readable, changed).WaitAsync(cancellationToken).ConfigureAwait(false);
                if (ready == readable && await readable.ConfigureAwait(false)) return;
                if (ready == readable) await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                pendingRead.Cancel();
                try { await readable.ConfigureAwait(false); }
                catch (OperationCanceledException) when (pendingRead.IsCancellationRequested) { }
            }
        }
    }

    private void SignalDisplaySourceChangedLocked()
    {
        var previous = _displaySourceChanged;
        _displaySourceChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        previous.TrySetResult();
    }

    internal int PendingDisplayFrameCount
    {
        get
        {
            lock (_gate)
            {
                return _displaySubscription?.Reader.CanCount == true
                    ? _displaySubscription.Reader.Count
                    : 0;
            }
        }
    }

    public async ValueTask<CanOperationResult> DisconnectAsync(
        CancellationToken cancellationToken = default)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await DisconnectCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
            OnStateChanged();
        }
    }

    public async ValueTask<CanOperationResult> ShutdownAsync()
    {
        lock (_gate)
        {
            if (_shutdownCompleted) return CanOperationResult.Success();
            _shuttingDown = true;
        }
        // Start session cancellation before waiting for a workspace command such as channel initialization.
        _shutdownCancellation.Cancel();
        var closing = ActiveSession?.CloseAsync(CancellationToken.None).AsTask();
        await _commandGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var result = await DisconnectCoreAsync(CancellationToken.None, closing).ConfigureAwait(false);
            if (!result.Succeeded) return result;
            OnStateChanged();
            if (_displayPump is { } pump) await pump.DisposeAsync().ConfigureAwait(false);
            lock (_gate) _shutdownCompleted = true;
            return result;
        }
        finally
        {
            _commandGate.Release();
            OnStateChanged();
        }
    }

    private async ValueTask<CanOperationResult> DisconnectCoreAsync(
        CancellationToken cancellationToken, Task<CanOperationResult>? closing = null)
    {
        OnlineCanTransmitCoordinator? transmitter;
        OnlineCanFrameSubscription? subscription;
        OnlineAscRecorder? recorder;
        lock (_gate)
        {
            transmitter = _transmitter;
            subscription = _displaySubscription;
            recorder = _recorder;
            _displaySource = null;
            SignalDisplaySourceChangedLocked();
        }

        if (transmitter is not null)
        {
            transmitter.Changed -= Transmitter_Changed;
            await transmitter.DisposeAsync().ConfigureAwait(false);
            lock (_gate) if (ReferenceEquals(_transmitter, transmitter)) _transmitter = null;
        }

        subscription?.Dispose();
        lock (_gate) if (ReferenceEquals(_displaySubscription, subscription)) _displaySubscription = null;
        var session = ActiveSession;
        var result = closing is not null ? await closing.ConfigureAwait(false) : session is null
            ? CanOperationResult.Success()
            : await RunBlockingDeviceOperationAsync(
                    () => session.CloseAsync(cancellationToken))
                .ConfigureAwait(false);
        if (recorder is not null)
            await recorder.StopAsync().ConfigureAwait(false);
        return result;
    }

    private OnlineCanTransmitCoordinator? GetTransmitter()
    {
        lock (_gate)
        {
            return _transmitter;
        }
    }

    internal BmsInjectionClient? GetInjectionClient(Guid sessionId, int channelIndex)
    {
        var session = ActiveSession;
        if (session?.SessionId != sessionId || channelIndex < 0 || channelIndex >= session.Device.Capabilities.ChannelCount)
            return null;
        var client = GetTransmitter()?.GetBmsInjectionClient(channelIndex);
        return client?.SessionId == sessionId ? client : null;
    }

    internal bool IsInjectionChannelReserved(int channelIndex) => ActiveSession is { } session &&
        GetInjectionClient(session.SessionId, channelIndex)?.IsRunReserved == true;

    private void ClearDisplaySourceForChannel(int channelIndex)
    {
        lock (_gate)
        {
            if (_selectedDisplayChannelIndex == channelIndex)
            {
                _displaySource = null;
            }
        }
    }

    private void ActivateSelectedDisplaySource(
        OnlineCanSession session,
        int channelIndex,
        long? startAfterSequence = null)
    {
        var snapshot = session.GetSnapshot();
        if (snapshot.DeviceState != CanDeviceSessionState.Open ||
            !snapshot.Channels.Any(channel =>
                channel.ChannelIndex == channelIndex && channel.State == CanChannelState.Running))
        {
            return;
        }

        var source = new OnlineDisplaySource(
            session.SessionId,
            channelIndex,
            startAfterSequence ?? session.LastAssignedSequence);
        lock (_gate)
        {
            if (_selectedDisplayChannelIndex == channelIndex &&
                ReferenceEquals(ActiveSession, session))
            {
                _displaySource = source;
            }
        }
    }

    private void Transmitter_Changed(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(sender, _transmitter)) return;
        }
        OnStateChanged();
    }

    private void OnStateChanged()
    {
        var snapshot = ActiveSession?.GetSnapshot();
        OnlineCanDisplayPump? pump;
        OnlineDisplaySource? source;
        lock (_gate)
        {
            if (_displaySource is { } current &&
                (snapshot is null || snapshot.SessionId != current.SessionId ||
                 snapshot.DeviceState != CanDeviceSessionState.Open ||
                 !snapshot.Channels.Any(channel => channel.ChannelIndex == current.ChannelIndex &&
                     channel.State == CanChannelState.Running)))
            {
                _displaySource = null;
                SignalDisplaySourceChangedLocked();
            }
            pump = _displayPump;
            source = _displaySource;
        }
        pump?.SetSource(source);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static async ValueTask<T> RunBlockingDeviceOperationAsync<T>(
        Func<ValueTask<T>> operation) =>
        await Task.Run(async () => await operation().ConfigureAwait(false))
            .ConfigureAwait(false);
}
