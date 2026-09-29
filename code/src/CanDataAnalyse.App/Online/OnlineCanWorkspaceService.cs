using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Transmission;

namespace CanDataAnalyse.App.Online;

internal sealed class OnlineCanWorkspaceService
{
    internal const int DisplaySubscriptionCapacity = 50_000;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly CanDeviceSessionManager _sessionManager;
    private OnlineCanFrameSubscription? _displaySubscription;
    private TaskCompletionSource _displaySourceChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private OnlineCanTransmitCoordinator? _transmitter;
    private bool _shuttingDown;

    public OnlineCanWorkspaceService(CanDeviceSessionManager sessionManager)
    {
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
    }

    public event EventHandler? StateChanged;

    public OnlineCanSession? ActiveSession => _sessionManager.ActiveSession;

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
            if (_shuttingDown)
            {
                return CanSessionOpenResult.Failure(new CanDeviceError(
                    CanDeviceErrorCode.Canceled,
                    string.Empty,
                    "The online CAN workspace is shutting down.",
                    false));
            }

            var result = await RunBlockingDeviceOperationAsync(
                    () => _sessionManager.OpenAsync(device, cancellationToken))
                .ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return result;
            }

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
                _transmitter = transmitter;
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

            return await RunBlockingDeviceOperationAsync(
                    () => session.StartChannelAsync(configuration.ChannelIndex, cancellationToken))
                .ConfigureAwait(false);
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
            return await RunBlockingDeviceOperationAsync(
                    () => session.StopChannelAsync(channelIndex, cancellationToken))
                .ConfigureAwait(false);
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

    public async ValueTask ShutdownAsync()
    {
        await _commandGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            _shuttingDown = true;
            await DisconnectCoreAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    private async ValueTask<CanOperationResult> DisconnectCoreAsync(
        CancellationToken cancellationToken)
    {
        OnlineCanTransmitCoordinator? transmitter;
        OnlineCanFrameSubscription? subscription;
        lock (_gate)
        {
            transmitter = _transmitter;
            subscription = _displaySubscription;
            _transmitter = null;
            _displaySubscription = null;
            SignalDisplaySourceChangedLocked();
        }

        if (transmitter is not null)
        {
            transmitter.Changed -= Transmitter_Changed;
            await transmitter.DisposeAsync().ConfigureAwait(false);
        }

        subscription?.Dispose();
        var session = ActiveSession;
        return session is null
            ? CanOperationResult.Success()
            : await RunBlockingDeviceOperationAsync(
                    () => session.CloseAsync(cancellationToken))
                .ConfigureAwait(false);
    }

    private OnlineCanTransmitCoordinator? GetTransmitter()
    {
        lock (_gate)
        {
            return _transmitter;
        }
    }

    private void Transmitter_Changed(object? sender, EventArgs e) => OnStateChanged();

    private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private static async ValueTask<T> RunBlockingDeviceOperationAsync<T>(
        Func<ValueTask<T>> operation) =>
        await Task.Run(async () => await operation().ConfigureAwait(false))
            .ConfigureAwait(false);
}
