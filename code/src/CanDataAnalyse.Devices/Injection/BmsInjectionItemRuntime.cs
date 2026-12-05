using System.Globalization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Injection;

// Internal live transport/observation only. The suite owner supplies and retains resource guards and
// the channel lease; this component never starts/stops recording or releases another owner's lease.
internal sealed class BmsInjectionItemRuntime : IBmsInjectionItemRuntime
{
    private static readonly TimeSpan HealthInterval = TimeSpan.FromMilliseconds(25);
    private readonly object gate = new();
    private readonly OnlineCanSession session;
    private readonly BmsInjectionClient client;
    private readonly BmsInjectionRunLease lease;
    private readonly PreparedBmsInjectionTest test;
    private readonly Func<string?> resourceError;
    private readonly BmsInjectionSuiteProgressState? progress;
    private readonly Func<HostTimeSample?> getStopBoundary;
    private readonly TimeProvider time;
    private readonly TimeSpan progressTimeout;
    private readonly OnlineAscV1TimestampCapability capability;
    private readonly OnlineCanFrameSubscription subscription;
    private readonly BmsInjectionResponseMonitor[] responses;
    private readonly PreparationCondition[] preparation;
    private readonly CancellationTokenSource stop = new();
    private readonly CancellationTokenSource faultCancellation = new();
    private readonly CancellationTokenSource transmissionLifetime;
    private readonly CancellationTokenRegistration transmissionStopped;
    private readonly Task consumer;
    private readonly Task healthMonitor;
    private readonly TaskCompletionSource disposal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource changed = NewSignal();
    private Task? activeExecution;
    private string? fault;
    private long lastSequence;
    private readonly long startExclusive;
    private decimal? lastDeviceTime;
    private (string Domain, long Epoch, ulong Zero)? timeline;
    private long lastProgress;
    private int disposing;
    private readonly HashSet<Guid> confirmedSteps = [];
    private IReadOnlyList<BmsInjectionPreparationSnapshot> preparationChecks = [];
    private long? preparationStartHostTicks;
    private decimal? preparationDeviceTime;

    internal BmsInjectionItemRuntime(BmsInjectionSuitePlan plan, Guid testId, OnlineCanSession session,
        BmsInjectionClient client, BmsInjectionRunLease lease, Func<string?> resourceError,
        TimeProvider? timeProvider = null, TimeSpan? noDeviceTimeProgressTimeout = null, int subscriptionCapacity = 65536,
        BmsInjectionSuiteProgressState? progress = null, Func<HostTimeSample?>? stoppedAt = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(resourceError);
        ArgumentOutOfRangeException.ThrowIfLessThan(subscriptionCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(subscriptionCapacity, 65536);
        this.session = session; this.client = client; this.lease = lease; this.resourceError = resourceError;
        this.progress = progress;
        getStopBoundary = stoppedAt ?? (() => null);
        time = timeProvider ?? TimeProvider.System;
        progressTimeout = noDeviceTimeProgressTimeout ?? TimeSpan.FromSeconds(5);
        if (progressTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(noDeviceTimeProgressTimeout));
        if (client.SessionId != session.SessionId || client.ChannelIndex < 0 ||
            client.ChannelIndex >= session.Device.Capabilities.ChannelCount ||
            !ReferenceEquals(lease.State, session.GetInjectionState(client.ChannelIndex)))
            throw new ArgumentException("INJECTION_SOURCE_CHANGED");
        test = plan.Tests.Single(item => item.Definition.Id == testId);
        capability = OnlineAscV1TimestampCapability.From(session.Device.Capabilities.DeviceTimestamp);
        var database = plan.CreateDatabaseSnapshot();
        TestOperand Resolve(TestOperand value) => value.Parameter is { } name
            ? plan.Definition.Parameters.Single(p => p.Name == name).DefaultValue : value;
        preparation = test.Definition.PreparationConditions.Select(condition =>
        {
            var reference = condition.Signal!;
            var message = database.Messages.Single(m => m.Id == reference.MessageId && m.Format == reference.Format);
            var signal = message.Signals.Single(s => s.Name == reference.SignalName);
            var validity = TestDataValidityResolver.Resolve(condition.DataValidity, message);
            return new PreparationCondition(condition with { Value = Resolve(condition.Value), Tolerance = Resolve(condition.Tolerance),
                UpperValue = condition.UpperValue is { } upper ? Resolve(upper) : null }, new(message, signal),
                validity);
        }).ToArray();
        responses = test.Responses.Select(check => new BmsInjectionResponseMonitor(plan, testId, session.SessionId,
            session.Device.AdapterType, session.Device.DeviceInstanceId, client.ChannelIndex, capability,
            responseId: check.Definition.Id, database: database)).ToArray();
        lastProgress = time.GetTimestamp();
        transmissionLifetime = client.ObserveTransmissionLifetime();
        transmissionStopped = transmissionLifetime.Token.Register(() => Fail("INJECTION_TRANSMISSION_STOPPED"));
        try
        {
            if (SourceError() is { } error) throw new BmsInjectionObservationException(error);
            subscription = session.Frames.Subscribe($"injection-item-{Guid.NewGuid():N}", subscriptionCapacity,
                OnlineFrameDeliveryClass.Complete, new(client.ChannelIndex, CanFrameDirection.Receive));
            startExclusive = session.LastAssignedSequence;
            lastSequence = startExclusive;
            consumer = Task.Run(ConsumeAsync);
            healthMonitor = Task.Run(MonitorHealthAsync);
        }
        catch
        {
            transmissionStopped.Dispose(); transmissionLifetime.Dispose();
            throw;
        }
    }

    internal long LastProcessedSequence => Interlocked.Read(ref lastSequence);
    internal int PendingFrames => subscription.Reader.Count;
    public BmsInjectionResponseSnapshot? CurrentResponse => CurrentResponses.FirstOrDefault();
    public IReadOnlyList<BmsInjectionResponseSnapshot> CurrentResponses
    {
        get { lock (gate) return responses.Select(response => response.Snapshot).ToArray(); }
    }
    public IReadOnlyList<BmsInjectionPreparationSnapshot> CurrentPreparation { get { lock (gate) return preparationChecks; } }

    public void EnsureHealthy()
    {
        string? error;
        lock (gate) error = fault;
        if (error is null)
        {
            try
            {
                error = SourceError();
                lock (gate)
                    if (error is null && Volatile.Read(ref disposing) == 0 && getStopBoundary() is null && time.GetElapsedTime(lastProgress) >= progressTimeout)
                        error = "INJECTION_DEVICE_TIME_STALLED";
            }
            catch (Exception) { error = "INJECTION_RESOURCE_CHECK_FAILED"; }
            if (error is not null) Fail(error);
        }
        if (error is not null) throw new BmsInjectionObservationException(error);
    }

    public async ValueTask<bool> CheckPreparationAsync(CancellationToken token)
    {
        long started;
        lock (gate)
        {
            preparationStartHostTicks = session.HostClock.Capture().MonotonicTicks;
            started = time.GetTimestamp();
            preparationDeviceTime = lastDeviceTime;
        }
        using var operation = Link(token);
        try
        {
            await SynchronizeAsync(operation.Token).ConfigureAwait(false);
            var deadlineDrained = false;
            while (true)
            {
                EnsureHealthy(); operation.Token.ThrowIfCancellationRequested();
                if (!deadlineDrained && time.GetElapsedTime(started) >= test.PreparationLimit)
                {
                    // Fence ingress, then drain the fixed subscription watermark. Arrival time,
                    // not delayed consumer scheduling, decides whether a sample met the deadline.
                    await SynchronizeAsync(operation.Token).ConfigureAwait(false);
                    deadlineDrained = true;
                }
                Task signal;
                bool satisfied;
                lock (gate)
                {
                    preparationChecks = Array.AsReadOnly(preparation.Select((item, index) =>
                    {
                        var sample = item.Sample;
                        var state = sample is null ? BmsInjectionPreparationState.Missing :
                            sample.InvalidReason is not null ? BmsInjectionPreparationState.Invalid :
                            preparationDeviceTime is not { } now || now < sample.Seconds || now - sample.Seconds > item.ValiditySeconds
                                ? BmsInjectionPreparationState.Expired :
                            TestConditionComparison.EvaluateValue(sample.NumericValue, sample.RawValue, item.Condition.Comparison,
                                item.Condition.Value, item.Condition.Tolerance, item.Condition.UpperValue) == true
                                ? BmsInjectionPreparationState.Passed : BmsInjectionPreparationState.Mismatched;
                        return new BmsInjectionPreparationSnapshot(index, item.Condition, state, item.Validity, preparationDeviceTime, sample);
                    }).ToArray());
                    satisfied = preparationChecks.All(check => check.State == BmsInjectionPreparationState.Passed);
                    signal = changed.Task;
                }
                progress?.UpdatePreparation(test.Definition.Id, CurrentPreparation);
                if (satisfied) return true;
                var remaining = test.PreparationLimit - time.GetElapsedTime(started);
                if (deadlineDrained) return false;
                if (remaining <= TimeSpan.Zero) continue;
                // Bound each wait so very large configured durations do not overflow timer limits.
                try { await signal.WaitAsync(remaining < HealthInterval ? remaining : HealthInterval, time, operation.Token).ConfigureAwait(false); }
                catch (TimeoutException) { }
            }
        }
        catch (OperationCanceledException) { EnsureHealthy(); throw; }
        finally { lock (gate) preparationStartHostTicks = null; }
    }

    public void ArmResponse()
    {
        if (test.Responses.FirstOrDefault() is { } first) ArmResponses(first.Definition.TriggerStepId);
    }

    public void ArmResponses(Guid stepId)
    {
        EnsureHealthy();
        lock (gate)
        {
            foreach (var response in responses.Where(response => response.Snapshot.TriggerStepId == stepId)) response.Arm();
            Pulse();
        }
    }

    public void ConfirmResponse(BmsInjectionExecutionResult confirmation)
    {
        if (test.Responses.FirstOrDefault() is { } first) ConfirmResponses(first.Definition.TriggerStepId, confirmation);
    }

    public void ConfirmResponses(Guid stepId, BmsInjectionExecutionResult confirmation)
    {
        lock (gate)
        {
            if (!confirmedSteps.Add(stepId)) return;
            foreach (var response in responses.Where(response => response.Snapshot.TriggerStepId == stepId))
                response.Confirm(confirmation);
            Pulse();
        }
        CheckResponseFault();
    }

    public async ValueTask<BmsInjectionExecutionResult> ExecuteAsync(PreparedBmsInjectionStep step, CancellationToken token)
    {
        EnsureHealthy();
        if (!test.Preparation.Concat(test.Steps).Any(expected => expected.Definition.Id == step.Definition.Id &&
            expected.RequestTemplate.Frame.Data.SequenceEqual(step.RequestTemplate.Frame.Data)))
            throw new ArgumentException("INJECTION_STEP_NOT_SELECTED", nameof(step));
        var done = NewSignal();
        lock (gate)
        {
            stop.Token.ThrowIfCancellationRequested();
            if (activeExecution is not null) throw new InvalidOperationException("INJECTION_STEP_ALREADY_ACTIVE");
            activeExecution = done.Task;
        }
        try
        {
            using var operation = Link(token);
            // Always return the actual outcome; the sequencer stores it before inspecting health/stop.
            return await client.ExecuteOwnedAsync(step.RequestTemplate, lease, operation.Token, confirmation =>
            {
                if (test.Responses.Any(check => check.Definition.TriggerStepId == step.Definition.Id))
                    ConfirmResponses(step.Definition.Id, confirmation);
            }, getStopBoundary).ConfigureAwait(false);
        }
        finally
        {
            lock (gate) { activeExecution = null; done.TrySetResult(); }
        }
    }

    public async ValueTask WaitAfterReplyAsync(BmsInjectionReply previous, TimeSpan interval, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, TimeSpan.Zero);
        var evidence = previous.Evidence;
        if (!previous.Succeeded || evidence.SessionId != session.SessionId || evidence.ChannelIndex != client.ChannelIndex ||
            evidence.AdapterType != session.Device.AdapterType || evidence.DeviceInstanceId != session.Device.DeviceInstanceId)
            throw new BmsInjectionObservationException("INJECTION_CONFIRMATION_INVALID");
        using var operation = Link(token);
        try
        {
            while (true)
            {
                EnsureHealthy(); operation.Token.ThrowIfCancellationRequested();
                var elapsed = ((decimal)session.HostClock.Capture().MonotonicTicks - evidence.HostMonotonicTicks) /
                    session.HostClock.MonotonicFrequency;
                if (elapsed < 0) { Fail("INJECTION_HOST_TIME_REGRESSION"); EnsureHealthy(); }
                var remaining = interval.Ticks / (decimal)TimeSpan.TicksPerSecond - elapsed;
                progress?.UpdateInterval(test.Definition.Id, Math.Max(0, remaining * 1000));
                if (remaining <= 0) return;
                var delay = TimeSpan.FromTicks(checked((long)decimal.Ceiling(remaining * TimeSpan.TicksPerSecond)));
                if (delay > TimeSpan.FromMilliseconds(100)) delay = TimeSpan.FromMilliseconds(100);
                await Task.Delay(delay, time, operation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { EnsureHealthy(); throw; }
    }

    public async ValueTask<BmsInjectionResponseSnapshot?> WaitResponseAsync(CancellationToken token) =>
        (await WaitResponsesAsync(token).ConfigureAwait(false)).FirstOrDefault();

    public async ValueTask<IReadOnlyList<BmsInjectionResponseSnapshot>> WaitResponsesAsync(CancellationToken token)
    {
        if (responses.Length == 0) return [];
        using var operation = Link(token);
        try
        {
            while (true)
            {
                EnsureHealthy(); operation.Token.ThrowIfCancellationRequested();
                Task signal;
                lock (gate)
                {
                    if (responses.All(response => response.Snapshot.IsTerminal)) return CurrentResponses;
                    signal = changed.Task;
                }
                await signal.WaitAsync(operation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { EnsureHealthy(); throw; }
    }

    private async Task SynchronizeAsync(CancellationToken token)
    {
        using var operation = Link(token);
        try
        {
            EnsureHealthy();
            await session.FlushIngressAsync(operation.Token).ConfigureAwait(false);
            var through = subscription.LastEnqueuedSequence;
            while (true)
            {
                EnsureHealthy(); operation.Token.ThrowIfCancellationRequested();
                Task signal;
                lock (gate) { if (lastSequence >= through) return; signal = changed.Task; }
                await signal.WaitAsync(operation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { EnsureHealthy(); throw; }
    }

    private async Task ConsumeAsync()
    {
        try
        {
            await foreach (var frame in subscription.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (frame.SessionSequence <= startExclusive) continue;
                lock (gate)
                {
                    if (fault is not null) continue;
                    if (getStopBoundary() is { } boundary && frame.HostCaptureSequence > boundary.CaptureSequence)
                    {
                        Interlocked.Exchange(ref lastSequence, frame.SessionSequence); Pulse();
                        continue;
                    }
                    var seconds = Validate(frame);
                    if (lastDeviceTime is null || seconds > lastDeviceTime) lastProgress = time.GetTimestamp();
                    lastDeviceTime = seconds;
                    var withinPreparation = preparationStartHostTicks is not { } began ||
                        ((decimal)frame.HostMonotonicTicks - began) / session.HostClock.MonotonicFrequency <=
                            test.PreparationLimit.Ticks / (decimal)TimeSpan.TicksPerSecond;
                    if (withinPreparation) preparationDeviceTime = seconds;
                    foreach (var item in preparation)
                        if (frame.Frame.Kind == CanFrameKind.Data && frame.Frame.Id == item.Condition.Signal!.MessageId &&
                            frame.Frame.Format == item.Condition.Signal.Format && withinPreparation &&
                            item.Decoder.IsActive(frame.Frame))
                        {
                            var decoded = item.Decoder.Decode(frame.Frame, item.Condition.Signal.RequiredProtocol);
                            item.Sample = new(seconds, decoded.NumericValue, decoded.RawValue, decoded.InvalidReason, frame, item.Validity);
                        }
                    foreach (var response in responses) response.Accept(frame);
                    Interlocked.Exchange(ref lastSequence, frame.SessionSequence);
                    Pulse();
                }
                CheckResponseFault();
            }
            if (Volatile.Read(ref disposing) == 0) Fail("INJECTION_STREAM_ENDED");
        }
        catch (ProtocolInputException error) { Fail(error.Code); }
        catch (Exception) { Fail("INJECTION_RECEIVE_FAILED"); }
    }

    private decimal Validate(OnlineCanFrame frame)
    {
        if (frame.SessionId != session.SessionId || frame.AdapterType != session.Device.AdapterType ||
            frame.DeviceInstanceId != session.Device.DeviceInstanceId || frame.ChannelIndex != client.ChannelIndex ||
            frame.Frame.Channel != client.ChannelIndex || frame.Direction != CanFrameDirection.Receive ||
            frame.Frame.Direction != CanFrameDirection.Receive)
            throw new ProtocolInputException("INJECTION_SOURCE_CHANGED");
        var seconds = OnlineCanDeviceTime.ExactSeconds(frame, capability, "INJECTION");
        if (string.IsNullOrWhiteSpace(frame.DeviceTimeDomainId)) throw new ProtocolInputException("INJECTION_TIMELINE_CHANGED");
        var current = (frame.DeviceTimeDomainId, frame.DeviceTimeEpoch, frame.DeviceTimeZeroRaw!.Value);
        if (timeline is { } established && current != established) throw new ProtocolInputException("INJECTION_TIMELINE_CHANGED");
        timeline ??= current;
        if (frame.SessionSequence <= lastSequence) throw new ProtocolInputException("INJECTION_SEQUENCE_INVALID");
        if (lastDeviceTime is { } previous && seconds < previous) throw new ProtocolInputException("INJECTION_TIME_REGRESSION");
        return seconds;
    }

    private async Task MonitorHealthAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (getStopBoundary() is not null) return;
                progress?.UpdateResponses(test.Definition.Id, CurrentResponses);
                EnsureHealthy();
                await Task.Delay(HealthInterval, time, stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (BmsInjectionObservationException) { }
        catch (Exception) { Fail("INJECTION_HEALTH_MONITOR_FAILED"); }
    }

    private string? SourceError()
    {
        var snapshot = session.GetSnapshot();
        if (snapshot.DeviceState != CanDeviceSessionState.Open ||
            snapshot.Channels[client.ChannelIndex] is not { State: CanChannelState.Running, Configuration.Protocol: CanProtocolType.ClassicCan,
                Configuration.Mode: CanChannelMode.Normal }) return "INJECTION_SOURCE_UNAVAILABLE";
        if (!lease.State.IsAuthorized(lease.Id)) return "INJECTION_OWNERSHIP_LOST";
        if (client.TransmissionBlocked || transmissionLifetime.IsCancellationRequested)
            return "INJECTION_TRANSMISSION_STOPPED";
        if (snapshot.Integrity != CanSessionIntegrity.Complete || subscription?.RejectedCount > 0) return "INJECTION_SOURCE_INCOMPLETE";
        if (!capability.ReceiveTimestampAvailable || capability.Scope == CanDeviceTimestampScope.None) return "INJECTION_TIME_SOURCE_UNAVAILABLE";
        return resourceError();
    }

    private void CheckResponseFault()
    {
        foreach (var response in responses)
            if (response.Snapshot.ContextError is { } error) { Fail(error); return; }
    }

    private void Fail(string error)
    {
        lock (gate)
        {
            if (fault is not null) return;
            fault = error; InterruptResponses(error); Pulse();
        }
        faultCancellation.Cancel();
    }

    private CancellationTokenSource Link(CancellationToken token) =>
        CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token, faultCancellation.Token);

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private void Pulse() { var signal = changed; changed = NewSignal(); signal.TrySetResult(); }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposing, 1) == 0) return new(DisposeCoreAsync());
        return new(disposal.Task);
    }

    private async Task DisposeCoreAsync()
    {
        try
        {
            try
            {
                if (getStopBoundary() is not null)
                {
                    // Keep the subscription alive until ingress has published pre-stop evidence.
                    // ConsumeAsync rejects frames captured after the frozen stop boundary.
                    try { await session.FlushIngressAsync(CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception) { Fail("INJECTION_SOURCE_INCOMPLETE"); }
                }
                subscription.Dispose();
                stop.Cancel();
                Task? executing;
                lock (gate) { executing = activeExecution; Pulse(); }
                await Task.WhenAll(consumer, healthMonitor, executing ?? Task.CompletedTask).ConfigureAwait(false);
                lock (gate)
                    if (getStopBoundary() is not null) { InterruptResponses("INJECTION_SUITE_STOPPED"); Pulse(); }
                if (SourceError() is { } error) Fail(error);
            }
            finally
            {
                transmissionStopped.Dispose(); transmissionLifetime.Dispose();
            }
            disposal.TrySetResult();
        }
        catch (Exception error) { disposal.TrySetException(error); throw; }
    }

    private void InterruptResponses(string error)
    {
        foreach (var response in responses)
            if (error != "INJECTION_SUITE_STOPPED" || response.Snapshot.State != BmsInjectionResponseState.Observing)
                response.Interrupt(error);
    }

    private sealed class PreparationCondition(TestSignalCondition condition, TestSignalValueDecoder decoder, ResolvedTestDataValidity validity)
    {
        internal TestSignalCondition Condition { get; } = condition;
        internal TestSignalValueDecoder Decoder { get; } = decoder;
        internal ResolvedTestDataValidity Validity { get; } = validity;
        internal decimal ValiditySeconds { get; } = decimal.Parse(validity.Milliseconds.ToString("R", CultureInfo.InvariantCulture),
            NumberStyles.Float, CultureInfo.InvariantCulture) / 1000;
        internal BmsInjectionResponseSample? Sample { get; set; }
    }

}
