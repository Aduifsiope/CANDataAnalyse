using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;
using System.Threading.Channels;

namespace CanDataAnalyse.Devices.Transmission;

public enum PeriodicTransmitEndMode
{
    Continuous,
    Count,
    Duration,
}

public enum PeriodicTransmitEndReason
{
    Running,
    Completed,
    UserStopped,
    StopAll,
    TransmissionLocked,
    ChannelStopped,
    DeviceDisconnected,
    DriverError,
    AuditPersistenceFailed,
    SendFailed,
}

public sealed record SoftwarePeriodicTransmitCapability(
    TimeSpan MinimumPeriod,
    TimeSpan MaximumPeriod,
    TimeSpan PeriodStep,
    int MaximumConcurrentTasks,
    TimeSpan? VerifiedMaximumJitter = null,
    string VerificationNote = "")
{
    public bool IsVerified => VerifiedMaximumJitter is not null;

    public CanOperationResult Validate(PeriodicTransmitDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Period < MinimumPeriod || definition.Period > MaximumPeriod)
        {
            return CanOperationResult.Failure(
                CanDeviceErrorCode.ConfigurationNotSupported,
                $"The period must be between {MinimumPeriod.TotalMilliseconds:0} and " +
                $"{MaximumPeriod.TotalMilliseconds:0} ms.");
        }

        var stepTicks = PeriodStep.Ticks;
        if (stepTicks <= 0 || (definition.Period - MinimumPeriod).Ticks % stepTicks != 0)
        {
            return CanOperationResult.Failure(
                CanDeviceErrorCode.ConfigurationNotSupported,
                $"The period must use a {PeriodStep.TotalMilliseconds:0.###} ms step.");
        }

        if (definition.StartDelay < TimeSpan.Zero ||
            (definition.EndMode == PeriodicTransmitEndMode.Count && definition.SendCount <= 0) ||
            (definition.EndMode == PeriodicTransmitEndMode.Duration &&
                definition.Duration <= TimeSpan.Zero))
        {
            return CanOperationResult.Failure(CanDeviceErrorCode.ConfigurationNotSupported);
        }

        return CanOperationResult.Success();
    }
}

public sealed record PeriodicTransmitDefinition(
    Guid Id,
    string Name,
    CanSendRequest Request,
    TimeSpan Period,
    PeriodicTransmitEndMode EndMode,
    long SendCount,
    TimeSpan Duration,
    TimeSpan StartDelay)
{
    public static PeriodicTransmitDefinition Continuous(
        string name,
        CanSendRequest request,
        TimeSpan period,
        TimeSpan? startDelay = null) =>
        new(
            Guid.NewGuid(),
            name,
            request,
            period,
            PeriodicTransmitEndMode.Continuous,
            0,
            TimeSpan.Zero,
            startDelay ?? TimeSpan.Zero);
}

public enum PeriodicTransmitAuditOutcome
{
    Succeeded,
    Failed,
    Missed,
}

public sealed record PeriodicTransmitAuditEntry(
    long AttemptNumber,
    DateTimeOffset PlannedAt,
    DateTimeOffset? SubmittedAt,
    PeriodicTransmitAuditOutcome Outcome,
    CanDeviceError? Error)
{
    public bool Succeeded => Outcome == PeriodicTransmitAuditOutcome.Succeeded;

    public bool WasMissed => Outcome == PeriodicTransmitAuditOutcome.Missed;
}

public sealed record PeriodicTransmitAuditPage(
    Guid DefinitionId,
    long StartAttemptNumber,
    long TotalEntryCount,
    IReadOnlyList<PeriodicTransmitAuditEntry> Entries,
    long DroppedEntryCount)
{
    public bool HasMore => Entries.Count > 0 &&
        Entries[^1].AttemptNumber < TotalEntryCount;

    public long NextAttemptNumber => Entries.Count == 0
        ? StartAttemptNumber
        : checked(Entries[^1].AttemptNumber + 1);
}

public sealed record PeriodicTransmitRunSnapshot(
    Guid DefinitionId,
    string Name,
    int ChannelIndex,
    TimeSpan Period,
    PeriodicTransmitEndMode EndMode,
    long RequestedSendCount,
    TimeSpan RequestedDuration,
    bool IsRunning,
    PeriodicTransmitEndReason EndReason,
    long PlannedCount,
    long SuccessfulCount,
    long FailedCount,
    long MissedCount,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    TimeSpan Elapsed,
    DateTimeOffset? LastPlannedAt,
    DateTimeOffset? LastSubmittedAt,
    bool? LastSendSucceeded,
    CanDeviceError? LastError,
    CanDeviceError? AuditPersistenceError,
    long RetainedTransmitAuditCount,
    long DroppedTransmitAuditCount);

public sealed record PeriodicTransmitStartResult(
    bool Succeeded,
    Guid? DefinitionId,
    CanDeviceError? Error);

public sealed record TransmitStopResult(
    DateTimeOffset ExecutedAt,
    TimeSpan Elapsed,
    int CanceledRequestCount,
    bool Succeeded,
    string DiagnosticMessage);

public sealed class OnlineCanTransmitCoordinator : IAsyncDisposable
{
    private static readonly TimeSpan ProgressNotificationInterval =
        TimeSpan.FromMilliseconds(100);

    private readonly object _gate = new();
    private readonly OnlineCanSession _session;
    private readonly SoftwarePeriodicTransmitCapability? _capability;
    private readonly TimeProvider _timeProvider;
    private readonly Func<Guid, IPeriodicTransmitAuditStore> _auditStoreFactory;
    private readonly Dictionary<Guid, PeriodicRun> _runs = new();
    private readonly Dictionary<int, BmsInjectionClient> _injectionClients = new();
    private readonly Channel<TransmitWorkItem> _transmitQueue;
    private readonly CancellationTokenSource _workerCancellation = new();
    private readonly Dictionary<int, CancellationTokenSource> _channelSendCancellations;
    private readonly Dictionary<long, TransmitWorkItem> _outstandingSends = new();
    private readonly HashSet<int> _blockedChannels = new();
    private readonly Task _transmitWorker;
    private Task _progressNotificationTask = Task.CompletedTask;
    private long _transmitSequence;
    private int _progressNotificationScheduled;
    private TransmitStopResult? _lastStopResult;
    private bool _disposed;
    private Task? _disposal;
    private bool _workersStopped;

    public OnlineCanTransmitCoordinator(
        OnlineCanSession session,
        SoftwarePeriodicTransmitCapability? capability,
        TimeProvider? timeProvider = null)
        : this(
            session,
            capability,
            timeProvider,
            definitionId => new PeriodicTransmitAuditStore(definitionId))
    {
    }

    internal OnlineCanTransmitCoordinator(
        OnlineCanSession session,
        SoftwarePeriodicTransmitCapability? capability,
        TimeProvider? timeProvider,
        Func<Guid, IPeriodicTransmitAuditStore> auditStoreFactory)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _capability = capability;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _auditStoreFactory = auditStoreFactory ??
            throw new ArgumentNullException(nameof(auditStoreFactory));
        _channelSendCancellations = session.GetSnapshot().Channels.ToDictionary(
            channel => channel.ChannelIndex,
            _ => new CancellationTokenSource());
        _transmitQueue = Channel.CreateBounded<TransmitWorkItem>(
            new BoundedChannelOptions(session.Device.Capabilities.TransmitQueueCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false,
            });
        _session.Faulted += Session_Faulted;
        _transmitWorker = Task.Run(ProcessTransmitQueueAsync, CancellationToken.None);
    }

    public event EventHandler? Changed;

    public TransmitStopResult? LastStopResult
    {
        get
        {
            lock (_gate)
            {
                return _lastStopResult;
            }
        }
    }

    public CanOperationResult UnlockChannel(int channelIndex)
    {
        var result = _session.UnlockTransmission(channelIndex);
        if (result.Succeeded)
        {
            lock (_gate)
            {
                _blockedChannels.Remove(channelIndex);
            }
        }

        return result;
    }

    public void LockChannel(int channelIndex)
    {
        CancellationTokenSource? retired;
        lock (_gate)
        {
            _blockedChannels.Add(channelIndex);
            RequestStopLocked(
                run => run.Definition.Request.ChannelIndex == channelIndex,
                PeriodicTransmitEndReason.TransmissionLocked);
            retired = RotateChannelCancellationLocked(channelIndex);
        }

        retired?.Cancel();
        retired?.Dispose();
        _session.LockTransmission(channelIndex);
    }

    public async ValueTask<CanOperationResult> SendOnceAsync(
        CanSendRequest request,
        CancellationToken cancellationToken = default) =>
        (await SubmitTransmitAsync(request, cancellationToken).ConfigureAwait(false)).Result;

    public BmsInjectionClient GetBmsInjectionClient(int channelIndex)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_channelSendCancellations.ContainsKey(channelIndex))
                throw new ArgumentOutOfRangeException(nameof(channelIndex));
            if (!_injectionClients.TryGetValue(channelIndex, out var client))
            {
                client = new BmsInjectionClient(_session, this, channelIndex, _timeProvider);
                _injectionClients.Add(channelIndex, client);
            }
            return client;
        }
    }

    internal CancellationTokenSource CreateInjectionCancellation(int channelIndex, CancellationToken caller)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return CancellationTokenSource.CreateLinkedTokenSource(caller,
                _channelSendCancellations[channelIndex].Token,
                _session.LifetimeCancellationToken, _workerCancellation.Token);
        }
    }

    internal bool IsInjectionTransmissionBlocked(int channelIndex)
    { lock (_gate) return _disposed || _blockedChannels.Contains(channelIndex); }

    internal Task<CanSessionSendResult> SendInjectionAsync(CanSendRequest request, CancellationToken token) =>
        SubmitTransmitAsync(request, token);

    public PeriodicTransmitStartResult Start(PeriodicTransmitDefinition definition)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(definition);
        if (_capability is null)
        {
            return Failure(CanDeviceErrorCode.ConfigurationNotSupported);
        }

        var validation = _capability.Validate(definition);
        if (!validation.Succeeded)
        {
            return new PeriodicTransmitStartResult(false, null, validation.Error);
        }

        var channel = _session.GetSnapshot().Channels
            .FirstOrDefault(item => item.ChannelIndex == definition.Request.ChannelIndex);
        if (channel?.State != CanChannelState.Running || !channel.IsTransmitUnlocked)
        {
            return Failure(CanDeviceErrorCode.ChannelStateInvalid);
        }

        PeriodicRun candidate;
        try
        {
            var auditStore = _auditStoreFactory(definition.Id);
            candidate = new PeriodicRun(
                definition,
                _timeProvider.GetUtcNow(),
                _session.LifetimeCancellationToken,
                auditStore);
        }
        catch (Exception exception) when (exception is IOException or
            UnauthorizedAccessException or NotSupportedException)
        {
            return new PeriodicTransmitStartResult(
                false,
                null,
                new CanDeviceError(
                    CanDeviceErrorCode.InternalError,
                    exception.GetType().Name,
                    "Unable to create the periodic transmit audit store.",
                    false));
        }

        PeriodicRun? retiredRun = null;
        PeriodicTransmitStartResult? raceFailure = null;
        var disposedDuringStart = false;
        lock (_gate)
        {
            if (_disposed)
            {
                disposedDuringStart = true;
            }
            else
            {
                var currentChannel = _session.GetSnapshot().Channels
                    .FirstOrDefault(item =>
                        item.ChannelIndex == definition.Request.ChannelIndex);
                if (currentChannel?.State != CanChannelState.Running ||
                    !currentChannel.IsTransmitUnlocked ||
                    _blockedChannels.Contains(definition.Request.ChannelIndex))
                {
                    raceFailure = Failure(CanDeviceErrorCode.ChannelStateInvalid);
                }
                else
                {
                    _runs.TryGetValue(definition.Id, out var existing);
                    if (_runs.Values.Count(run => run.IsRunning) >=
                            _capability.MaximumConcurrentTasks ||
                        existing?.IsRunning == true)
                    {
                        raceFailure = Failure(CanDeviceErrorCode.DeviceBusy);
                    }
                    else
                    {
                        if (!_session.GetInjectionState(definition.Request.ChannelIndex).TryAdmit(null, out var admission))
                        {
                            raceFailure = Failure(CanDeviceErrorCode.DeviceBusy);
                        }
                        else
                        {
                            candidate.TransmitAdmission = admission;
                            retiredRun = existing;
                            _runs[definition.Id] = candidate;
                            candidate.Task = Task.Run(
                                () => RunAsync(candidate),
                                CancellationToken.None);
                        }
                    }
                }
            }
        }

        if (disposedDuringStart)
        {
            candidate.Dispose();
            throw new ObjectDisposedException(nameof(OnlineCanTransmitCoordinator));
        }

        if (raceFailure is not null)
        {
            candidate.Dispose();
            return raceFailure;
        }

        retiredRun?.Dispose();
        OnChanged();
        return new PeriodicTransmitStartResult(true, definition.Id, null);
    }

    public async ValueTask StopAsync(
        Guid definitionId,
        PeriodicTransmitEndReason reason = PeriodicTransmitEndReason.UserStopped)
    {
        PeriodicRun? run;
        lock (_gate)
        {
            _runs.TryGetValue(definitionId, out run);
            run?.RequestStop(reason);
        }

        if (run?.Task is not null)
        {
            await run.Task.ConfigureAwait(false);
        }
    }

    public async ValueTask StopChannelAsync(
        int channelIndex,
        PeriodicTransmitEndReason reason = PeriodicTransmitEndReason.ChannelStopped)
    {
        PeriodicRun[] runs;
        Task<CanSessionSendResult>[] sends;
        CancellationTokenSource? retired;
        lock (_gate)
        {
            _blockedChannels.Add(channelIndex);
            runs = RequestStopLocked(
                run => run.Definition.Request.ChannelIndex == channelIndex,
                reason);
            sends = _outstandingSends.Values
                .Where(work => work.Request.ChannelIndex == channelIndex)
                .Select(work => work.Completion.Task)
                .ToArray();
            retired = RotateChannelCancellationLocked(channelIndex);
        }

        retired?.Cancel();
        await AwaitOperationsAsync(runs, sends).ConfigureAwait(false);
        retired?.Dispose();
        _session.LockTransmission(channelIndex);
        OnChanged();
    }

    public async ValueTask<TransmitStopResult> StopAllAsync()
    {
        var startedAt = _timeProvider.GetUtcNow();
        var startedTimestamp = _timeProvider.GetTimestamp();
        PeriodicRun[] runs;
        Task<CanSessionSendResult>[] sends;
        CancellationTokenSource[] retired;
        lock (_gate)
        {
            var channels = _channelSendCancellations.Keys.ToArray();
            foreach (var channelIndex in channels)
            {
                _blockedChannels.Add(channelIndex);
            }

            runs = RequestStopLocked(_ => true, PeriodicTransmitEndReason.StopAll);
            sends = _outstandingSends.Values
                .Select(work => work.Completion.Task)
                .ToArray();
            retired = channels
                .Select(RotateChannelCancellationLocked)
                .Where(cancellation => cancellation is not null)
                .Cast<CancellationTokenSource>()
                .ToArray();
        }

        foreach (var cancellation in retired)
        {
            cancellation.Cancel();
        }

        await AwaitOperationsAsync(runs, sends).ConfigureAwait(false);
        foreach (var cancellation in retired)
        {
            cancellation.Dispose();
        }

        foreach (var channel in _session.GetSnapshot().Channels)
        {
            _session.LockTransmission(channel.ChannelIndex);
        }

        var stopResult = new TransmitStopResult(
            startedAt,
            _timeProvider.GetElapsedTime(startedTimestamp),
            runs.Length + sends.Length,
            true,
            string.Empty);
        lock (_gate)
        {
            _lastStopResult = stopResult;
        }

        OnChanged();
        return stopResult;
    }

    public IReadOnlyList<PeriodicTransmitRunSnapshot> GetSnapshots()
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            return _runs.Values
                .OrderBy(run => run.StartedAt)
                .Select(run => run.CreateSnapshot(now))
                .ToArray();
        }
    }

    public PeriodicTransmitAuditPage? GetTransmitAuditPage(
        Guid definitionId,
        long startAttemptNumber,
        int maximumEntries)
    {
        if (startAttemptNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startAttemptNumber));
        }

        if (maximumEntries is <= 0 or > 5_000)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));
        }

        PeriodicRun? run;
        lock (_gate)
        {
            _runs.TryGetValue(definitionId, out run);
        }

        if (run is null)
        {
            return null;
        }

        try
        {
            var page = run.TransmitAudit.ReadPage(startAttemptNumber, maximumEntries);
            return new PeriodicTransmitAuditPage(
                definitionId,
                startAttemptNumber,
                page.TotalEntryCount,
                page.Entries,
                run.DroppedTransmitAuditCount);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    public CanOperationResult ReleaseCompletedRun(Guid definitionId)
    {
        PeriodicRun? run;
        lock (_gate)
        {
            if (!_runs.TryGetValue(definitionId, out run))
            {
                return CanOperationResult.Failure(CanDeviceErrorCode.DeviceNotFound);
            }

            if (run.IsRunning)
            {
                return CanOperationResult.Failure(CanDeviceErrorCode.DeviceBusy);
            }

            _runs.Remove(definitionId);
        }

        run.Dispose();
        OnChanged();
        return CanOperationResult.Success();
    }

    public int ReleaseCompletedRuns()
    {
        PeriodicRun[] completed;
        lock (_gate)
        {
            completed = _runs.Values.Where(run => !run.IsRunning).ToArray();
            foreach (var run in completed)
            {
                _runs.Remove(run.Definition.Id);
            }
        }

        foreach (var run in completed)
        {
            run.Dispose();
        }

        if (completed.Length > 0)
        {
            OnChanged();
        }

        return completed.Length;
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposal is null || _disposal.IsFaulted || _disposal.IsCanceled)
                _disposal = Task.Run(DisposeCoreAsync);
            return new(_disposal);
        }
    }

    private async Task DisposeCoreAsync()
    {
        if (!_disposed)
        {
            _session.Faulted -= Session_Faulted;
            _ = await StopAllAsync().ConfigureAwait(false);
            _disposed = true;
            _transmitQueue.Writer.TryComplete();
            _workerCancellation.Cancel();
        }
        try
        {
            if (!_workersStopped) await Task.WhenAll(_transmitWorker, _progressNotificationTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        _workersStopped = true;

        PeriodicRun[] runs;
        CancellationTokenSource[] channelCancellations;
        lock (_gate)
        {
            runs = _runs.Values.ToArray();
            channelCancellations = _channelSendCancellations.Values.ToArray();
        }

        foreach (var run in runs)
        {
            run.Dispose();
            lock (_gate) _runs.Remove(run.Definition.Id);
        }

        foreach (var cancellation in channelCancellations)
        {
            cancellation.Dispose();
        }
        lock (_gate) _channelSendCancellations.Clear();

        _workerCancellation.Dispose();
    }

    private async Task<CanSessionSendResult> SubmitTransmitAsync(
        CanSendRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ChannelIndex >= _session.Device.Capabilities.ChannelCount)
            return new(CanOperationResult.Failure(CanDeviceErrorCode.ChannelStateInvalid), null);
        if (!_session.GetInjectionState(request.ChannelIndex).TryAdmit(request.InjectionOwner, out var admission))
            return new(CanOperationResult.Failure(CanDeviceErrorCode.DeviceBusy), null);
        using var admitted = admission;
        TransmitWorkItem work;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_blockedChannels.Contains(request.ChannelIndex) ||
                !_channelSendCancellations.TryGetValue(
                    request.ChannelIndex,
                    out var channelCancellation))
            {
                return new CanSessionSendResult(
                    CanOperationResult.Failure(CanDeviceErrorCode.ChannelStateInvalid),
                    null);
            }

            var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                channelCancellation.Token,
                _session.LifetimeCancellationToken,
                _workerCancellation.Token);
            work = new TransmitWorkItem(
                Interlocked.Increment(ref _transmitSequence),
                request,
                linkedCancellation);
            _outstandingSends.Add(work.Sequence, work);
        }

        try
        {
            await _transmitQueue.Writer.WriteAsync(work, work.Cancellation.Token)
                .ConfigureAwait(false);
            return await work.Completion.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            var canceled = new CanSessionSendResult(
                CanOperationResult.Failure(CanDeviceErrorCode.Canceled),
                null);
            work.Completion.TrySetResult(canceled);
            return canceled;
        }
        catch (ChannelClosedException exception)
        {
            var failure = new CanSessionSendResult(
                CanOperationResult.Failure(
                    CanDeviceErrorCode.Canceled,
                    exception.Message,
                    exception.GetType().Name),
                null);
            work.Completion.TrySetResult(failure);
            return failure;
        }
        finally
        {
            lock (_gate)
            {
                _outstandingSends.Remove(work.Sequence);
            }

            work.Cancellation.Dispose();
        }
    }

    private async Task ProcessTransmitQueueAsync()
    {
        await foreach (var work in _transmitQueue.Reader.ReadAllAsync(
            _workerCancellation.Token).ConfigureAwait(false))
        {
            if (work.Cancellation.IsCancellationRequested)
            {
                work.Completion.TrySetResult(
                    new CanSessionSendResult(
                        CanOperationResult.Failure(CanDeviceErrorCode.Canceled),
                        null));
                continue;
            }

            CanSessionSendResult result;
            try
            {
                result = await _session.SendWithTimingAsync(
                        work.Request,
                        work.Cancellation.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                result = new CanSessionSendResult(
                    CanOperationResult.Failure(CanDeviceErrorCode.Canceled),
                    null);
            }
            catch (CanDeviceOperationException exception)
            {
                result = new CanSessionSendResult(
                    new CanOperationResult(false, exception.Error),
                    null);
            }
            catch (Exception exception)
            {
                result = new CanSessionSendResult(
                    CanOperationResult.Failure(
                        CanDeviceErrorCode.InternalError,
                        exception.Message,
                        exception.GetType().Name),
                    null);
            }

            work.Completion.TrySetResult(result);
        }
    }

    private async Task RunAsync(PeriodicRun run)
    {
        try
        {
            var definition = run.Definition;
            var startedTimestamp = _timeProvider.GetTimestamp();
            var nextTimestamp = Add(startedTimestamp, definition.StartDelay);
            var durationEnd = Add(nextTimestamp, definition.Duration);
            while (true)
            {
                await DelayUntilAsync(nextTimestamp, run.Cancellation.Token).ConfigureAwait(false);
                var nowTimestamp = _timeProvider.GetTimestamp();
                var missed = CountMissedPeriods(
                    nextTimestamp,
                    nowTimestamp,
                    definition.Period);
                if (definition.EndMode == PeriodicTransmitEndMode.Count)
                {
                    missed = Math.Min(
                        missed,
                        Math.Max(0, definition.SendCount - run.PlannedCount));
                }
                else if (definition.EndMode == PeriodicTransmitEndMode.Duration)
                {
                    missed = Math.Min(
                        missed,
                        CountScheduledPeriodsBefore(
                            nextTimestamp,
                            durationEnd,
                            definition.Period));
                }

                if (missed > 0)
                {
                    long firstAttemptNumber;
                    lock (_gate)
                    {
                        firstAttemptNumber = checked(run.PlannedCount + 1);
                        run.PlannedCount = checked(run.PlannedCount + missed);
                        run.MissedCount = checked(run.MissedCount + missed);
                        var lastMissedTimestamp = Add(
                            nextTimestamp,
                            Multiply(definition.Period, missed - 1));
                        run.LastPlannedAt = ToUtc(lastMissedTimestamp, nowTimestamp);
                    }

                    for (var offset = 0L; offset < missed; offset++)
                    {
                        var plannedTimestamp = Add(
                            nextTimestamp,
                            Multiply(definition.Period, offset));
                        if (!TryAddTransmitAudit(
                            run,
                            new PeriodicTransmitAuditEntry(
                                checked(firstAttemptNumber + offset),
                                ToUtc(plannedTimestamp, nowTimestamp),
                                null,
                                PeriodicTransmitAuditOutcome.Missed,
                                null),
                            missed - offset))
                        {
                            return;
                        }
                    }

                    nextTimestamp = Add(nextTimestamp, Multiply(definition.Period, missed));
                }

                if (definition.EndMode == PeriodicTransmitEndMode.Duration &&
                    nowTimestamp >= durationEnd)
                {
                    Complete(run, PeriodicTransmitEndReason.Completed);
                    return;
                }

                if (definition.EndMode == PeriodicTransmitEndMode.Count &&
                    run.PlannedCount >= definition.SendCount)
                {
                    Complete(run, PeriodicTransmitEndReason.Completed);
                    return;
                }

                var plannedAt = ToUtc(nextTimestamp, nowTimestamp);
                long attemptNumber;
                lock (_gate)
                {
                    run.PlannedCount++;
                    attemptNumber = run.PlannedCount;
                    run.LastPlannedAt = plannedAt;
                }

                var execution = await SubmitTransmitAsync(
                        definition.Request,
                        run.Cancellation.Token)
                    .ConfigureAwait(false);
                var result = execution.Result;
                PeriodicTransmitAuditEntry auditEntry;
                lock (_gate)
                {
                    run.LastSubmittedAt = execution.SubmissionTime?.LocalTimestamp;
                    run.LastSendSucceeded = result.Succeeded;
                    if (result.Succeeded)
                    {
                        run.SuccessfulCount++;
                    }
                    else
                    {
                        run.FailedCount++;
                        run.LastError = result.Error;
                    }

                    auditEntry = new PeriodicTransmitAuditEntry(
                        attemptNumber,
                        plannedAt,
                        execution.SubmissionTime?.LocalTimestamp,
                        result.Succeeded
                            ? PeriodicTransmitAuditOutcome.Succeeded
                            : PeriodicTransmitAuditOutcome.Failed,
                        result.Error);
                }

                if (!TryAddTransmitAudit(run, auditEntry, 1))
                {
                    return;
                }

                OnProgressChanged();
                if (!result.Succeeded && run.Cancellation.IsCancellationRequested)
                {
                    Complete(run, ResolveCancellationEndReason(run));
                    return;
                }

                if (!result.Succeeded && result.Error?.Code == CanDeviceErrorCode.DeviceDisconnected)
                {
                    Complete(run, PeriodicTransmitEndReason.DeviceDisconnected);
                    return;
                }

                if (!result.Succeeded)
                {
                    Complete(run, result.Error?.Code == CanDeviceErrorCode.SendFailed
                        ? PeriodicTransmitEndReason.SendFailed
                        : PeriodicTransmitEndReason.DriverError);
                    return;
                }

                if (definition.EndMode == PeriodicTransmitEndMode.Count &&
                    run.PlannedCount >= definition.SendCount)
                {
                    Complete(run, PeriodicTransmitEndReason.Completed);
                    return;
                }

                nextTimestamp = Add(nextTimestamp, definition.Period);
            }
        }
        catch (OperationCanceledException)
        {
            Complete(run, ResolveCancellationEndReason(run));
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                run.FailedCount++;
                run.LastError = new CanDeviceError(
                    CanDeviceErrorCode.InternalError,
                    exception.GetType().Name,
                    exception.Message,
                    false);
            }

            Complete(run, PeriodicTransmitEndReason.DriverError);
        }
    }

    private bool TryAddTransmitAudit(
        PeriodicRun run,
        PeriodicTransmitAuditEntry entry,
        long droppedEntryCount)
    {
        try
        {
            run.AddTransmitAudit(entry);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and
            not AccessViolationException)
        {
            lock (_gate)
            {
                run.DroppedTransmitAuditCount = checked(
                    run.DroppedTransmitAuditCount + droppedEntryCount);
                run.AuditPersistenceError ??= new CanDeviceError(
                    CanDeviceErrorCode.InternalError,
                    "TRANSMIT_AUDIT_PERSISTENCE_FAILED",
                    exception.Message,
                    false);
            }

            Complete(run, PeriodicTransmitEndReason.AuditPersistenceFailed);
            return false;
        }
    }

    private void Complete(PeriodicRun run, PeriodicTransmitEndReason reason)
    {
        lock (_gate)
        {
            if (!run.IsRunning)
            {
                return;
            }

            run.IsRunning = false;
            run.EndReason = reason;
            run.EndedAt = _timeProvider.GetUtcNow();
            run.TransmitAdmission?.Dispose();
            run.TransmitAdmission = null;
        }

        OnChanged();
    }

    private void Session_Faulted(object? sender, OnlineCanSessionFaultedEventArgs e)
    {
        CancellationTokenSource[] retired;
        int[] channels;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            channels = e.ChannelIndex is int channelIndex
                ? new[] { channelIndex }
                : _channelSendCancellations.Keys.ToArray();
            foreach (var channel in channels)
            {
                _blockedChannels.Add(channel);
            }

            var reason = e.Error.Code == CanDeviceErrorCode.DeviceDisconnected
                ? PeriodicTransmitEndReason.DeviceDisconnected
                : PeriodicTransmitEndReason.DriverError;
            RequestStopLocked(
                run => e.ChannelIndex is null ||
                    run.Definition.Request.ChannelIndex == e.ChannelIndex,
                reason);
            retired = channels
                .Select(RotateChannelCancellationLocked)
                .Where(cancellation => cancellation is not null)
                .Cast<CancellationTokenSource>()
                .ToArray();
        }

        foreach (var cancellation in retired)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }

        foreach (var channel in channels)
        {
            _session.LockTransmission(channel);
        }

        OnChanged();
    }

    private PeriodicTransmitEndReason ResolveCancellationEndReason(PeriodicRun run)
    {
        lock (_gate)
        {
            if (run.RequestedEndReason is { } requested)
            {
                return requested;
            }
        }

        var snapshot = _session.GetSnapshot();
        return snapshot.LastError?.Code == CanDeviceErrorCode.DeviceDisconnected
            ? PeriodicTransmitEndReason.DeviceDisconnected
            : PeriodicTransmitEndReason.StopAll;
    }

    private PeriodicRun[] RequestStopLocked(
        Func<PeriodicRun, bool> predicate,
        PeriodicTransmitEndReason reason)
    {
        var runs = _runs.Values.Where(run => run.IsRunning && predicate(run)).ToArray();
        foreach (var run in runs)
        {
            run.RequestStop(reason);
        }

        return runs;
    }

    private static Task AwaitRunsAsync(IEnumerable<PeriodicRun> runs) =>
        Task.WhenAll(runs.Select(run => run.Task ?? Task.CompletedTask));

    private static Task AwaitOperationsAsync(
        IEnumerable<PeriodicRun> runs,
        IEnumerable<Task<CanSessionSendResult>> sends) =>
        Task.WhenAll(
            AwaitRunsAsync(runs),
            Task.WhenAll(sends));

    private CancellationTokenSource? RotateChannelCancellationLocked(int channelIndex)
    {
        if (!_channelSendCancellations.TryGetValue(channelIndex, out var current))
        {
            return null;
        }

        _channelSendCancellations[channelIndex] = new CancellationTokenSource();
        return current;
    }

    private async Task DelayUntilAsync(long targetTimestamp, CancellationToken cancellationToken)
    {
        var delay = _timeProvider.GetElapsedTime(_timeProvider.GetTimestamp(), targetTimestamp);
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    private long CountMissedPeriods(long scheduled, long actual, TimeSpan period)
    {
        if (actual <= scheduled)
        {
            return 0;
        }

        var elapsed = _timeProvider.GetElapsedTime(scheduled, actual);
        var schedulingTolerance = _capability?.VerifiedMaximumJitter ?? TimeSpan.Zero;
        var overdue = elapsed - schedulingTolerance;
        return overdue <= TimeSpan.Zero
            ? 0
            : checked(((overdue.Ticks - 1) / period.Ticks) + 1);
    }

    private long CountScheduledPeriodsBefore(long first, long end, TimeSpan period)
    {
        if (first >= end)
        {
            return 0;
        }

        var available = _timeProvider.GetElapsedTime(first, end);
        return checked(((available.Ticks - 1) / period.Ticks) + 1);
    }

    private long Add(long timestamp, TimeSpan duration) =>
        checked(timestamp + (long)Math.Round(
            duration.TotalSeconds * _timeProvider.TimestampFrequency,
            MidpointRounding.AwayFromZero));

    private static TimeSpan Multiply(TimeSpan duration, long count) =>
        TimeSpan.FromTicks(checked(duration.Ticks * count));

    private DateTimeOffset ToUtc(long timestamp, long nowTimestamp) =>
        _timeProvider.GetUtcNow() - _timeProvider.GetElapsedTime(timestamp, nowTimestamp);

    private static PeriodicTransmitStartResult Failure(CanDeviceErrorCode code) =>
        new(false, null, CanOperationResult.Failure(code).Error);

    private void OnProgressChanged()
    {
        if (Interlocked.CompareExchange(ref _progressNotificationScheduled, 1, 0) != 0)
        {
            return;
        }

        var notificationTask = NotifyProgressChangedAsync();
        lock (_gate)
        {
            _progressNotificationTask = notificationTask;
        }
    }

    private async Task NotifyProgressChangedAsync()
    {
        try
        {
            await Task.Delay(ProgressNotificationInterval, _workerCancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            Interlocked.Exchange(ref _progressNotificationScheduled, 0);
        }

        if (!_disposed)
        {
            OnChanged();
        }
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private sealed record TransmitWorkItem(
        long Sequence,
        CanSendRequest Request,
        CancellationTokenSource Cancellation)
    {
        public TaskCompletionSource<CanSessionSendResult> Completion { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class PeriodicRun : IDisposable
    {
        public IDisposable? TransmitAdmission { get; set; }
        public PeriodicRun(
            PeriodicTransmitDefinition definition,
            DateTimeOffset startedAt,
            CancellationToken sessionLifetimeToken,
            IPeriodicTransmitAuditStore audit)
        {
            Definition = definition;
            StartedAt = startedAt;
            ArgumentNullException.ThrowIfNull(audit);
            try
            {
                Cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    sessionLifetimeToken);
                TransmitAudit = audit;
            }
            catch
            {
                audit.Dispose();
                throw;
            }
        }

        public PeriodicTransmitDefinition Definition { get; }

        public CancellationTokenSource Cancellation { get; }

        public Task? Task { get; set; }

        public bool IsRunning { get; set; } = true;

        public PeriodicTransmitEndReason EndReason { get; set; } =
            PeriodicTransmitEndReason.Running;

        public PeriodicTransmitEndReason? RequestedEndReason { get; private set; }

        public long PlannedCount { get; set; }

        public long SuccessfulCount { get; set; }

        public long FailedCount { get; set; }

        public long MissedCount { get; set; }

        public DateTimeOffset StartedAt { get; }

        public DateTimeOffset? EndedAt { get; set; }

        public DateTimeOffset? LastPlannedAt { get; set; }

        public DateTimeOffset? LastSubmittedAt { get; set; }

        public CanDeviceError? LastError { get; set; }

        public bool? LastSendSucceeded { get; set; }

        public IPeriodicTransmitAuditStore TransmitAudit { get; }

        public long DroppedTransmitAuditCount { get; set; }

        public CanDeviceError? AuditPersistenceError { get; set; }

        public void RequestStop(PeriodicTransmitEndReason reason)
        {
            RequestedEndReason ??= reason;
            Cancellation.Cancel();
        }

        public void AddTransmitAudit(PeriodicTransmitAuditEntry entry) =>
            TransmitAudit.Append(entry);

        public PeriodicTransmitRunSnapshot CreateSnapshot(DateTimeOffset now) =>
            new(
                Definition.Id,
                Definition.Name,
                Definition.Request.ChannelIndex,
                Definition.Period,
                Definition.EndMode,
                Definition.SendCount,
                Definition.Duration,
                IsRunning,
                EndReason,
                PlannedCount,
                SuccessfulCount,
                FailedCount,
                MissedCount,
                StartedAt,
                EndedAt,
                (EndedAt ?? now) - StartedAt,
                LastPlannedAt,
                LastSubmittedAt,
                LastSendSucceeded,
                LastError,
                AuditPersistenceError,
                TransmitAudit.Count,
                DroppedTransmitAuditCount);

        public void Dispose()
        {
            TransmitAdmission?.Dispose();
            TransmitAdmission = null;
            Cancellation.Dispose();
            TransmitAudit.Dispose();
        }
    }
}
