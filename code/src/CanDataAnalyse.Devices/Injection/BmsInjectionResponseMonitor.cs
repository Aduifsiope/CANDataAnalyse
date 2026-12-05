using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Injection;

public enum BmsInjectionResponseState { Observing, AwaitingConfirmation, Pending, Passed, Violation, Indeterminate }

public sealed record BmsInjectionResponseSample(decimal Seconds, decimal? NumericValue, long? RawValue,
    string? InvalidReason, OnlineCanFrame Frame, ResolvedTestDataValidity DataValidity);

public sealed record BmsInjectionResponseSnapshot(Guid TestId, Guid TriggerStepId,
    BmsInjectionResponseState State, string Code, decimal? ConfirmationSeconds = null, decimal? DeadlineSeconds = null,
    decimal? ObservationSeconds = null, decimal? ResponseMilliseconds = null, bool ObservedBeforeConfirmation = false,
    BmsInjectionResponseSample? Target = null, OnlineCanFrame? ConfirmationEvidence = null,
    string? ContextError = null, OnlineCanFrame? ContextEvidence = null,
    BmsInjectionResponseSample? FirstInvalidTarget = null,
    decimal? WindowStartSeconds = null, decimal? ExpectedResponseSeconds = null, decimal? TimingToleranceMilliseconds = null,
    BmsInjectionDataAvailabilitySnapshot? DataAvailability = null)
{
    public Guid ResponseId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsTerminal => State is BmsInjectionResponseState.Passed or BmsInjectionResponseState.Violation or BmsInjectionResponseState.Indeterminate;
}

// One response check. The item owns the complete subscription and fans out Rx frames.
// No device calls, disk work, timers or UI notifications run under this state lock.
internal sealed class BmsInjectionResponseMonitor
{
    private readonly object gate = new();
    private readonly Guid sessionId;
    private readonly string adapterType;
    private readonly string deviceInstanceId;
    private readonly int channelIndex;
    private readonly OnlineAscV1TimestampCapability capability;
    private readonly TestSignalCondition condition;
    private readonly TestSignalValueDecoder decoder;
    private readonly BmsInjectionRequest request;
    private readonly ResolvedTestDataValidity validity;
    private readonly TestInjectionDataAvailability availabilityPolicy;
    private readonly double messageCycleMilliseconds;
    private BmsInjectionMessageCadence? cadence;
    private readonly decimal responseSeconds;
    private readonly decimal? timingToleranceSeconds;
    private readonly bool requireHold;
    private readonly decimal? manualValiditySeconds;
    private readonly int capacity;
    private readonly List<BmsInjectionResponseSample> candidates = [];
    private BmsInjectionResponseSnapshot snapshot;
    private BmsInjectionResponseSample? latest;
    private BmsInjectionResponseSample? baseline;
    private BmsInjectionResponseSample? coverageSample;
    private HostTimeSample? submission;
    private (string Domain, long Epoch, ulong Zero)? timeline;
    private long lastSequence;
    private decimal? lastTime;
    private bool invalidCoverage;
    private bool holdCoverageGap;

    internal BmsInjectionResponseMonitor(BmsInjectionSuitePlan plan, Guid testId, Guid sessionId, string adapterType,
        string deviceInstanceId, int channelIndex, OnlineAscV1TimestampCapability capability, int capacity = 4096,
        Guid? responseId = null, CanDatabase? database = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (sessionId == Guid.Empty) throw new ArgumentException("A session is required.", nameof(sessionId));
        ArgumentException.ThrowIfNullOrWhiteSpace(adapterType);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceInstanceId);
        ArgumentOutOfRangeException.ThrowIfNegative(channelIndex);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, 65536);
        this.sessionId = sessionId; this.adapterType = adapterType; this.deviceInstanceId = deviceInstanceId;
        this.channelIndex = channelIndex; this.capability = capability; this.capacity = capacity;
        var test = plan.Tests.Single(t => t.Definition.Id == testId);
        var prepared = responseId is { } id ? test.Responses.Single(check => check.Definition.Id == id) : test.Responses.First();
        var response = prepared.Definition;
        TestOperand Resolve(TestOperand operand) => operand.Parameter is { } name
            ? plan.Definition.Parameters.Single(p => p.Name == name).DefaultValue : operand;
        condition = response.Target with { Value = Resolve(response.Target.Value), Tolerance = Resolve(response.Target.Tolerance),
            UpperValue = response.Target.UpperValue is { } upper ? Resolve(upper) : null };
        var reference = condition.Signal!;
        var message = (database ?? plan.CreateDatabaseSnapshot()).Messages.Single(m => m.Id == reference.MessageId && m.Format == reference.Format);
        decoder = new(message, message.Signals.Single(s => s.Name == reference.SignalName));
        request = test.Steps.Single(s => s.Definition.Id == response.TriggerStepId).RequestTemplate;
        validity = TestDataValidityResolver.Resolve(condition.DataValidity, message);
        requireHold = response.RequireContinuousHold;
        manualValiditySeconds = condition.DataValidity.Mode == TestDataValidityMode.Manual ? (decimal)validity.Milliseconds / 1000 : null;
        availabilityPolicy = plan.Definition.InjectionSuite!.DataAvailability;
        messageCycleMilliseconds = message.CycleTime?.Milliseconds ?? 100;
        responseSeconds = prepared.Limit.Ticks / (decimal)TimeSpan.TicksPerSecond;
        timingToleranceSeconds = prepared.TimingTolerance?.Ticks / (decimal)TimeSpan.TicksPerSecond;
        snapshot = new(testId, response.TriggerStepId, BmsInjectionResponseState.Observing, "INJECTION_RESPONSE_NOT_ARMED")
        { ResponseId = response.Id };
    }

    internal BmsInjectionResponseSnapshot Snapshot { get { lock (gate) return snapshot; } }

    internal void Arm()
    {
        lock (gate)
        {
            if (snapshot.ContextError is not null) return;
            if (snapshot.State != BmsInjectionResponseState.Observing) throw new InvalidOperationException("Already armed.");
            baseline = latest;
            snapshot = snapshot with { State = BmsInjectionResponseState.AwaitingConfirmation, Code = "INJECTION_RESPONSE_AWAITING_CONFIRMATION" };
        }
    }

    internal void Accept(OnlineCanFrame frame)
    {
        lock (gate)
        {
            if (snapshot.ContextError is not null || frame.ChannelIndex != channelIndex || frame.Direction != CanFrameDirection.Receive) return;
            try
            {
                var now = Validate(frame, streamFrame: true);
                // Strictly greater: another frame at the closed deadline may still contain the response.
                if (snapshot.State == BmsInjectionResponseState.Pending && now > snapshot.DeadlineSeconds)
                    FinishDeadline();
                if (snapshot.IsTerminal) return;
                if (frame.Frame.Kind == CanFrameKind.Data && frame.Frame.Id == condition.Signal!.MessageId &&
                    frame.Frame.Format == condition.Signal.Format && decoder.IsActive(frame.Frame))
                {
                    var value = decoder.Decode(frame.Frame, condition.Signal.RequiredProtocol);
                    latest = new(now, value.NumericValue, value.RawValue, value.InvalidReason, frame, validity);
                    if (snapshot.State == BmsInjectionResponseState.AwaitingConfirmation)
                    {
                        if (candidates.Count == capacity) { Fault("INJECTION_RESPONSE_BUFFER_OVERFLOW", frame); return; }
                        candidates.Add(latest);
                    }
                    else if (snapshot.State == BmsInjectionResponseState.Pending) Receive(latest);
                }
                if (snapshot.State == BmsInjectionResponseState.Pending) CoverUntil(now);
            }
            catch (ProtocolInputException error) { Fault(error.Code, frame); }
        }
    }

    internal void Confirm(BmsInjectionExecutionResult confirmation)
    {
        lock (gate)
        {
            if (snapshot.ContextError is not null && snapshot.ConfirmationEvidence is not null) return;
            if (snapshot.State != BmsInjectionResponseState.AwaitingConfirmation && snapshot.ContextError is null)
                throw new InvalidOperationException("Not awaiting confirmation.");
            var ack = confirmation.Reply?.Evidence;
            if (!confirmation.InjectionConfirmed || confirmation.Request is not { } actual || confirmation.SubmissionTime is not { } submitted ||
                ack is null || !actual.Frame.Data.SequenceEqual(request.WithSequence(actual.Sequence).Frame.Data) ||
                !BmsInjectionReplies.TryMatch(actual, sessionId, channelIndex, ack, out var reply) || !reply.Succeeded ||
                ack.HostCaptureSequence <= submitted.CaptureSequence || ack.HostMonotonicTicks < submitted.MonotonicTicks)
            { Fault("INJECTION_CONFIRMATION_INVALID", ack); return; }
            try
            {
                var start = Validate(ack, streamFrame: false);
                if (baseline is { } previous && previous.Seconds > start)
                { Fault("INJECTION_TIME_REGRESSION", ack); return; }
                decimal deadline, expected, windowStart;
                try
                {
                    expected = checked(start + responseSeconds);
                    deadline = checked(expected + (timingToleranceSeconds ?? 0));
                    windowStart = checked(start + Math.Max(0, responseSeconds - (timingToleranceSeconds ?? responseSeconds)));
                }
                catch (OverflowException) { Fault("INJECTION_TIME_RANGE_UNSUPPORTED", ack); return; }
                if (deadline - start != responseSeconds + (timingToleranceSeconds ?? 0) ||
                    windowStart - start != Math.Max(0, responseSeconds - (timingToleranceSeconds ?? responseSeconds)))
                { Fault("INJECTION_TIME_PRECISION_UNSUPPORTED", ack); return; }
                snapshot = snapshot with { WindowStartSeconds = windowStart, ExpectedResponseSeconds = expected,
                    TimingToleranceMilliseconds = timingToleranceSeconds * 1000 };
                if (snapshot.ContextError is not null)
                {
                    snapshot = snapshot with { ConfirmationSeconds = start, DeadlineSeconds = deadline, ConfirmationEvidence = ack };
                    return;
                }
                submission = submitted; coverageSample = baseline;
                cadence = new(availabilityPolicy, messageCycleMilliseconds, start, baseline?.Seconds);
                snapshot = snapshot with { State = BmsInjectionResponseState.Pending, Code = "INJECTION_RESPONSE_PENDING",
                    ConfirmationSeconds = start, DeadlineSeconds = deadline, ConfirmationEvidence = ack };
                foreach (var sample in candidates)
                {
                    if (snapshot.State != BmsInjectionResponseState.Pending) break;
                    if (sample.Seconds > deadline) { FinishDeadline(); break; }
                    Receive(sample);
                }
                candidates.Clear();
                if (snapshot.State == BmsInjectionResponseState.Pending && lastTime is { } progress)
                {
                    if (progress > deadline) FinishDeadline();
                    else CoverUntil(progress);
                }
            }
            catch (ProtocolInputException error) { Fault(error.Code, ack); }
        }
    }

    internal void Interrupt(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        lock (gate)
        {
            if (snapshot.State == BmsInjectionResponseState.Observing)
                snapshot = snapshot with { ContextError = snapshot.ContextError ?? code };
            else Fault(code, null);
        }
    }

    private decimal Validate(OnlineCanFrame frame, bool streamFrame)
    {
        if (frame.SessionId != sessionId || frame.AdapterType != adapterType || frame.DeviceInstanceId != deviceInstanceId ||
            frame.ChannelIndex != channelIndex || frame.Direction != CanFrameDirection.Receive ||
            frame.Frame.Channel != channelIndex || frame.Frame.Direction != CanFrameDirection.Receive)
            throw new ProtocolInputException("INJECTION_SOURCE_CHANGED");
        var seconds = OnlineCanDeviceTime.ExactSeconds(frame, capability, "INJECTION");
        if (string.IsNullOrWhiteSpace(frame.DeviceTimeDomainId)) throw new ProtocolInputException("INJECTION_TIMELINE_CHANGED");
        var current = (frame.DeviceTimeDomainId, frame.DeviceTimeEpoch, frame.DeviceTimeZeroRaw!.Value);
        if (timeline is { } established && current != established) throw new ProtocolInputException("INJECTION_TIMELINE_CHANGED");
        timeline ??= current;
        if (streamFrame)
        {
            if (frame.SessionSequence <= lastSequence) throw new ProtocolInputException("INJECTION_SEQUENCE_INVALID");
            if (lastTime is { } previous && seconds < previous) throw new ProtocolInputException("INJECTION_TIME_REGRESSION");
            lastSequence = frame.SessionSequence; lastTime = seconds;
        }
        return seconds;
    }

    private void Receive(BmsInjectionResponseSample sample)
    {
        CoverUntil(sample.Seconds);
        var beforeConfirmation = BeforeConfirmation(sample);
        var invalid = sample.InvalidReason is not null ? sample :
            sample.Seconds == snapshot.ConfirmationSeconds && coverageSample?.InvalidReason is not null ? coverageSample : null;
        if (!beforeConfirmation && invalid is not null) RetainInvalidCoverage(invalid);
        coverageSample = sample;
        cadence!.Observe(sample.Seconds);
        snapshot = snapshot with { DataAvailability = cadence.At(sample.Seconds) };
        var eligible = sample.Frame.HostCaptureSequence > submission!.CaptureSequence &&
            sample.Frame.HostMonotonicTicks >= submission.MonotonicTicks;
        var matches = Matches(sample);
        if (requireHold)
        {
            if (beforeConfirmation) return;
            if (!eligible || matches is null) holdCoverageGap = true;
            else if (matches == false)
            {
                snapshot = snapshot with { State = BmsInjectionResponseState.Violation, Code = "INJECTION_HOLD_STATE_CHANGED",
                    Target = sample, ObservationSeconds = sample.Seconds,
                    ResponseMilliseconds = (sample.Seconds - snapshot.ConfirmationSeconds) * 1000 };
            }
            return;
        }
        if (eligible && matches == true)
        {
            var tooEarly = timingToleranceSeconds is not null && (beforeConfirmation || sample.Seconds < snapshot.WindowStartSeconds);
            snapshot = snapshot with { State = tooEarly ? BmsInjectionResponseState.Violation : BmsInjectionResponseState.Passed,
                Code = tooEarly ? "INJECTION_RESPONSE_TOO_EARLY" : "INJECTION_RESPONSE_MATCHED",
                Target = sample, ObservationSeconds = sample.Seconds, ObservedBeforeConfirmation = beforeConfirmation,
                ResponseMilliseconds = beforeConfirmation ? null : (sample.Seconds - snapshot.ConfirmationSeconds) * 1000 };
        }
    }

    private bool? Matches(BmsInjectionResponseSample sample) => sample.InvalidReason is null
        ? TestConditionComparison.EvaluateValue(sample.NumericValue, sample.RawValue, condition.Comparison,
            condition.Value, condition.Tolerance, condition.UpperValue)
        : null;

    private bool BeforeConfirmation(BmsInjectionResponseSample sample) => sample.Seconds < snapshot.ConfirmationSeconds ||
        sample.Seconds == snapshot.ConfirmationSeconds &&
            (requireHold ? sample.Frame.SessionSequence <= snapshot.ConfirmationEvidence!.SessionSequence
                : sample.Frame.SessionSequence < snapshot.ConfirmationEvidence!.SessionSequence);

    private void RetainInvalidCoverage(BmsInjectionResponseSample sample)
    {
        invalidCoverage = true;
        snapshot = snapshot with { FirstInvalidTarget = snapshot.FirstInvalidTarget ?? sample };
    }

    private void CoverUntil(decimal progress)
    {
        var end = Math.Min(progress, snapshot.DeadlineSeconds!.Value);
        if (end < snapshot.ConfirmationSeconds) return;
        if (end > snapshot.ConfirmationSeconds && coverageSample?.InvalidReason is not null) RetainInvalidCoverage(coverageSample);
        snapshot = snapshot with { DataAvailability = cadence!.At(end) };
        if (requireHold && end > snapshot.ConfirmationSeconds &&
            (coverageSample is not { } sample || Matches(sample) != true ||
                (manualValiditySeconds is { } limit && end - sample.Seconds > limit) ||
                snapshot.DataAvailability.IsInsufficient))
            holdCoverageGap = true;
    }

    private void FinishDeadline()
    {
        CoverUntil(snapshot.DeadlineSeconds!.Value);
        var coverageIncomplete = invalidCoverage || coverageSample is null || snapshot.DataAvailability!.IsInsufficient;
        if (requireHold)
        {
            coverageIncomplete |= holdCoverageGap || coverageSample is not { } sample || BeforeConfirmation(sample);
            snapshot = snapshot with { State = coverageIncomplete ? BmsInjectionResponseState.Indeterminate : BmsInjectionResponseState.Passed,
                Code = coverageIncomplete ? "INJECTION_RESPONSE_COVERAGE_INCOMPLETE" : "INJECTION_HOLD_COMPLETED",
                ObservationSeconds = snapshot.DeadlineSeconds, Target = coverageSample,
                ResponseMilliseconds = coverageIncomplete ? null : responseSeconds * 1000 };
            return;
        }
        snapshot = snapshot with { State = coverageIncomplete ? BmsInjectionResponseState.Indeterminate : BmsInjectionResponseState.Violation,
            Code = coverageIncomplete ? "INJECTION_RESPONSE_COVERAGE_INCOMPLETE" : timingToleranceSeconds is not null
                ? "INJECTION_RESPONSE_WINDOW_EXPIRED" : "INJECTION_RESPONSE_DEADLINE_EXCEEDED",
            ObservationSeconds = snapshot.DeadlineSeconds, Target = coverageSample };
    }

    private void Fault(string code, OnlineCanFrame? evidence)
    {
        if (snapshot.ContextError is not null) return;
        var terminal = snapshot.State is BmsInjectionResponseState.Passed or BmsInjectionResponseState.Violation or BmsInjectionResponseState.Indeterminate;
        snapshot = snapshot with { ContextError = code, ContextEvidence = evidence,
            State = terminal ? snapshot.State : BmsInjectionResponseState.Indeterminate, Code = terminal ? snapshot.Code : code };
        candidates.Clear();
    }
}
