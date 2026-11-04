using System.Globalization;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.ProtocolTesting;

internal sealed partial class ProtocolReplayEngine
{
    private readonly RuleState[] rules;
    private readonly Dictionary<TestSignalReference, Binding> bindings;
    private readonly Dictionary<TestSignalReference, Sample> samples = [];
    private readonly Dictionary<TestSignalCondition, ResolvedTestDataValidity> validities;
    private readonly Dictionary<TestSignalCondition, decimal> validityMilliseconds;
    private readonly IReadOnlyDictionary<string, TestParameterDefinition> parameters;
    private readonly CanSignalDecoder decoder = new();
    private readonly Func<ProtocolAssertionResult, CancellationToken, ValueTask> consumer;
    private readonly Guid runId;
    private readonly Func<ProtocolTriggerAudit, CancellationToken, ValueTask>? auditConsumer;
    private decimal? observedTime;
    private ProtocolEvidenceSource? observationSource;

    public ProtocolReplayEngine(TestCaseDefinition definition, CanDatabase database,
        Func<ProtocolAssertionResult, CancellationToken, ValueTask> consumer, Guid runId,
        Func<ProtocolTriggerAudit, CancellationToken, ValueTask>? auditConsumer = null)
    {
        this.consumer = consumer;
        this.runId = runId;
        this.auditConsumer = auditConsumer;
        parameters = definition.Parameters.ToDictionary(p => p.Name, StringComparer.Ordinal);
        rules = definition.Rules.Where(r => r.Enabled).Select(r => new RuleState(r)).ToArray();
        bindings = rules.SelectMany(r => new[] { r.Rule.Trigger, r.Rule.Target }.Concat(r.Rule.Preconditions))
            .Select(c => c.Signal!).Distinct().ToDictionary(reference => reference, reference =>
            {
                var message = database.Messages.Single(m => m.Id == reference.MessageId && m.Format == reference.Format);
                return new Binding(message, message.Signals.Single(s => s.Name == reference.SignalName));
            });
        validities = rules.SelectMany(r => new[] { r.Rule.Trigger, r.Rule.Target }.Concat(r.Rule.Preconditions))
            .Distinct().ToDictionary(condition => condition,
                condition => TestDataValidityResolver.Resolve(condition.DataValidity, bindings[condition.Signal!].Message));
        validityMilliseconds = validities.ToDictionary(p => p.Key, p => TryDecimal(p.Value.Milliseconds, out var value)
            ? value : throw new ProtocolReplayException("DATA_VALIDITY_PRECISION_UNSUPPORTED", ProtocolRunEndReason.InputRejected));
    }

    public async ValueTask AcceptAsync(LogRecordEvent item, CancellationToken cancellationToken)
    {
        if (item.TimestampSeconds is not { } now) return;
        observedTime = now;
        observationSource = Position(item.Source);
        foreach (var state in rules)
        {
            await AdvanceConstraintAsync(state, now, cancellationToken).ConfigureAwait(false);
            await AdvanceContinuousAsync(state, now, false, cancellationToken).ConfigureAwait(false);
            await AdvanceResponsesAsync(state, now, false, cancellationToken).ConfigureAwait(false);
            await AdvanceHoldAsync(state, now, Position(item.Source), cancellationToken).ConfigureAwait(false);
            if (samples.TryGetValue(state.Rule.Trigger.Signal!, out var old) && !Usable(old, state.Rule.Trigger, now))
            {
                state.PreviousTruth = null;
            }
        }
        if (item.Kind != IncrementalLogLineParseKind.DataFrame || item.Frame is not { } frame) return;

        var updated = new HashSet<TestSignalReference>();
        foreach (var (reference, binding) in bindings)
        {
            if (reference.MessageId != frame.Id || reference.Format != frame.Format) continue;
            var isEnum = binding.Signal.ValueDescriptions.Count > 0;
            var result = decoder.Decode(frame, isEnum ? binding.RawSignal : binding.Signal);
            string? invalid = reference.RequiredProtocol is { } required && required != frame.Protocol
                ? "PROTOCOL_MISMATCH" : !result.IsSupported ? "DECODE_INVALID" : null;
            decimal? numeric = null;
            if (invalid is null)
            {
                if (result.RawValue is not { } raw) invalid = "NUMERIC_PRECISION_UNSUPPORTED";
                else if (TryDecimal(binding.Signal.Factor, out var factor) && TryDecimal(binding.Signal.Offset, out var offset) &&
                    TryPhysicalValue(raw, factor, offset, out var physical))
                    numeric = physical;
                else if (!isEnum) invalid = "NUMERIC_PRECISION_UNSUPPORTED";
            }
            samples[reference] = new(now, numeric, result.RawValue, Position(item.Source), invalid);
            updated.Add(reference);
        }

        // All referenced signals in the frame have been decoded before any rule is evaluated.
        foreach (var state in rules)
        {
            await ReceiveConstraintAsync(state, now, cancellationToken).ConfigureAwait(false);
            if (updated.Contains(state.Rule.Target.Signal!))
            {
                await ReceiveContinuousAsync(state, now, cancellationToken).ConfigureAwait(false);
                await ReceiveResponseAsync(state, now, item.Source.RecordNumber, cancellationToken).ConfigureAwait(false);
            }
        }
        foreach (var state in rules)
        {
            var rule = state.Rule;
            if (!updated.Contains(rule.Trigger.Signal!)) continue;
            var trigger = samples[rule.Trigger.Signal!];
            if (!Usable(trigger, rule.Trigger, now))
            {
                await EndHoldAsync(state, ProtocolTriggerAuditKind.HoldIndeterminate, "HOLD_TRIGGER_INVALID",
                    now, now, Position(item.Source), cancellationToken).ConfigureAwait(false);
                state.PreviousTruth = null;
                state.HadUnknownTrigger = true;
                continue;
            }
            var truth = Matches(trigger, rule.Trigger);
            state.HasTriggerSample = true;
            var initial = !state.HasEstablishedTruth;
            if (!initial && state.PreviousTruth is null && truth) state.HadUnknownTrigger = true;
            var entered = truth && (state.PreviousTruth == false || initial &&
                rule.InitialCondition == TestInitialConditionHandling.TriggerIfAlreadyTrue);
            state.HasEstablishedTruth = true;
            state.PreviousTruth = truth;
            if (!truth)
                await EndHoldAsync(state, ProtocolTriggerAuditKind.ShortPulse, "HOLD_SHORT_PULSE",
                    now, now, Position(item.Source), cancellationToken).ConfigureAwait(false);
            if (!entered) continue;

            var pre = rule.Preconditions.Select(c => Evidence(c, now)).ToArray();
            var knownFalse = rule.Preconditions.Where((c, i) => pre[i] is { InvalidReason: null } &&
                !Matches(samples[c.Signal!], c)).Any();
            ProtocolAssertionVerdict verdict;
            string reason;
            var target = Evidence(rule.Target, now);
            if (knownFalse) { verdict = ProtocolAssertionVerdict.NotApplicable; reason = "PRECONDITION_FALSE"; }
            else if (pre.Any(p => p is null || p.InvalidReason is not null))
            { verdict = ProtocolAssertionVerdict.Indeterminate; reason = "PRECONDITION_UNKNOWN"; }
            else if (rule.AssertionMode == TestAssertionMode.TimedResponse)
            { verdict = ProtocolAssertionVerdict.Indeterminate; reason = "RESPONSE_PENDING"; }
            else if (rule.AssertionMode == TestAssertionMode.ContinuousHold)
            { verdict = ProtocolAssertionVerdict.Indeterminate; reason = "CONTINUOUS_HOLD_PENDING"; }
            else if (rule.AssertionMode == TestAssertionMode.ContinuousConstraint)
            { verdict = ProtocolAssertionVerdict.Indeterminate; reason = "CONSTRAINT_PENDING"; }
            else if (target is null || target.InvalidReason is not null)
            { verdict = ProtocolAssertionVerdict.Indeterminate; reason = target?.InvalidReason ?? "TARGET_NO_SAMPLE"; }
            else if (Matches(samples[rule.Target.Signal!], rule.Target))
            { verdict = ProtocolAssertionVerdict.Pass; reason = "IMMEDIATE_TARGET_MATCHED"; }
            else { verdict = ProtocolAssertionVerdict.Violation; reason = "IMMEDIATE_TARGET_MISMATCHED"; }

            var assertion = new ProtocolAssertionResult(rule.Id, state.Candidates + 1, now, Position(item.Source),
                verdict, reason, target, Array.AsReadOnly(pre), runId, AssertionMode: rule.AssertionMode,
                ResponseSatisfaction: rule.AssertionMode == TestAssertionMode.TimedResponse ? rule.ResponseSatisfaction : null);
            if (rule.AssertionMode == TestAssertionMode.ContinuousConstraint)
            {
                await StartConstraintAsync(state, assertion, cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (rule.AssertionMode == TestAssertionMode.ContinuousHold)
            {
                await StartContinuousAsync(state, assertion, cancellationToken).ConfigureAwait(false);
                continue;
            }
            var due = After(now, Resolve(rule.HoldMilliseconds).Number!.Value, observationSource);
            ResponseWait? response = null;
            if (reason == "RESPONSE_PENDING")
            {
                assertion = assertion with { DeadlineSeconds = After(now, Resolve(rule.ResponseMilliseconds!).Number!.Value, observationSource), InitialTarget = target };
                response = new(assertion) { TransitionBaseline = target is { InvalidReason: null } ? samples[rule.Target.Signal!] : null };
                if (target is null || target.InvalidReason is not null) MarkGap(response, now, assertion.TriggerSource);
            }
            if (response is not null && due == now && state.Waiting.Count > 0)
            {
                if (rule.RetriggerPolicy == TestRetriggerPolicy.IgnoreOverlap)
                {
                    await IgnoreOverlapAsync(state, assertion, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (rule.RetriggerPolicy == TestRetriggerPolicy.Restart)
                {
                    await ReplaceWaitingAsync(state, response, cancellationToken).ConfigureAwait(false);
                    assertion = response.Template;
                }
            }
            if ((response is not null || due > now) && rules.Sum(PendingCount) >= 1024)
                throw new ProtocolReplayException("PENDING_INSTANCE_RESOURCE_LIMIT", ProtocolRunEndReason.ResourceLimit, observationSource);
            state.Candidates++;
            // Even an immediate result must remain recoverable until its submission succeeds.
            state.Hold = new(assertion, due, response);
            await AdvanceHoldAsync(state, now, Position(item.Source), cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask AdvanceHoldAsync(RuleState state, decimal now, ProtocolEvidenceSource? source, CancellationToken token)
    {
        if (state.Hold is not { } hold) return;
        var trigger = samples[state.Rule.Trigger.Signal!];
        if (hold.Confirmed || hold.Due <= now && Usable(trigger, state.Rule.Trigger, hold.Due))
        {
            if (!hold.Confirmed) { hold.Confirmed = true; state.Triggers++; }
            if (hold.Continuous is { } continuous)
            {
                continuous.Template = continuous.Template with { HoldConfirmationSeconds = hold.Due };
                if (continuous.Terminal is { } terminal)
                {
                    continuous.Terminal = terminal with { HoldConfirmationSeconds = hold.Due };
                    await PublishAsync(state, continuous.Terminal, token, true).ConfigureAwait(false);
                }
                else state.ContinuousWaiting.Add(continuous);
            }
            else if (hold.Constraint is { } constraint)
            {
                constraint.Template = constraint.Template with { HoldConfirmationSeconds = hold.Due };
                if (constraint.Terminal is { } terminal)
                {
                    constraint.Terminal = terminal with { HoldConfirmationSeconds = hold.Due };
                    await PublishAsync(state, constraint.Terminal, token, true).ConfigureAwait(false);
                }
                else state.Constraint = constraint;
            }
            else if (hold.Response is { } response)
            {
                response.Template = response.Template with { HoldConfirmationSeconds = hold.Due };
                if (response.Terminal is not null) response.Terminal = response.Terminal with { HoldConfirmationSeconds = hold.Due };
                if (response.Terminal is { } terminal) await PublishAsync(state, terminal, token, true).ConfigureAwait(false);
                else state.Waiting.Add(response);
            }
            else await PublishAsync(state, hold.Result with { HoldConfirmationSeconds = hold.Due, ObservationSeconds = hold.Due }, token, true).ConfigureAwait(false);
            state.Hold = null;
        }
        else if (!Usable(trigger, state.Rule.Trigger, now))
        {
            var expiry = After(trigger.Time, validities[state.Rule.Trigger].Milliseconds);
            await EndHoldAsync(state, ProtocolTriggerAuditKind.HoldIndeterminate, "HOLD_TRIGGER_EXPIRED",
                expiry, now, source, token).ConfigureAwait(false);
        }
    }

    private async ValueTask EndHoldAsync(RuleState state, ProtocolTriggerAuditKind kind, string reason,
        decimal end, decimal observed, ProtocolEvidenceSource? source, CancellationToken token)
    {
        if (state.Hold is not { } hold) return;
        await auditConsumer!(new(runId, state.Rule.Id, hold.Result.InstanceNumber, kind, reason,
            hold.Result.TriggerSeconds, end, observed, hold.Result.TriggerSource, source), token).ConfigureAwait(false);
        state.Hold = null;
        if (kind == ProtocolTriggerAuditKind.ShortPulse) state.ShortPulses++;
        else if (kind == ProtocolTriggerAuditKind.HoldCanceled) state.Canceled++;
        else { state.UnknownHolds++; state.HadUnknownTrigger = true; }
    }

    private async ValueTask PublishAsync(RuleState state, ProtocolAssertionResult result, CancellationToken token, bool alreadyCounted = false)
    {
        await consumer(result, token).ConfigureAwait(false);
        if (!alreadyCounted) state.Triggers++;
        switch (result.Verdict)
        {
            case ProtocolAssertionVerdict.Pass: state.Passed++; break;
            case ProtocolAssertionVerdict.Violation: state.Violations++; break;
            case ProtocolAssertionVerdict.Indeterminate: state.Indeterminate++; break;
            case ProtocolAssertionVerdict.NotApplicable: state.NotApplicable++; break;
            case ProtocolAssertionVerdict.Canceled: state.Canceled++; break;
            case ProtocolAssertionVerdict.Replaced: state.Replaced++; break;
        }
    }

    private async ValueTask AdvanceResponsesAsync(RuleState state, decimal now, bool closeEqual, CancellationToken token)
    {
        void Advance(ResponseWait response)
        {
            if (response.Terminal is not null) return;
            var deadline = response.Template.DeadlineSeconds!.Value;
            var windowTime = Math.Min(now, deadline);
            if (response.Template.EvidenceGapSeconds is null &&
                (!samples.TryGetValue(state.Rule.Target.Signal!, out var target) || !Usable(target, state.Rule.Target, windowTime)))
                MarkGap(response, target is { Invalid: null } ? Math.Max(response.Template.TriggerSeconds,
                    After(target.Time, validities[state.Rule.Target].Milliseconds)) : windowTime, observationSource);
            // Equal-time source records are all consumed before closing the inclusive deadline.
            if (now > deadline || closeEqual && now == deadline)
                response.Terminal = response.Template with
                {
                    Verdict = response.Template.EvidenceGapSeconds is not null ? ProtocolAssertionVerdict.Indeterminate : ProtocolAssertionVerdict.Violation,
                    ReasonCode = response.Template.EvidenceGapSeconds is not null ? "RESPONSE_EVIDENCE_GAP" : "RESPONSE_TIMEOUT",
                    ObservationSeconds = deadline, Target = Evidence(state.Rule.Target, deadline),
                    TransitionBaseline = state.Rule.ResponseSatisfaction == TestResponseSatisfaction.EnterExpectedValue && response.TransitionBaseline is { } baseline
                        ? Evidence(state.Rule.Target, baseline, deadline) : null
                };
        }
        if (state.Hold?.Response is { } holding) Advance(holding);
        for (var i = 0; i < state.Waiting.Count;)
        {
            var response = state.Waiting[i];
            Advance(response);
            if (response.Terminal is { } terminal)
            {
                await PublishAsync(state, terminal, token, true).ConfigureAwait(false);
                state.Waiting.RemoveAt(i);
            }
            else i++;
        }
    }

    private async ValueTask ReceiveResponseAsync(RuleState state, decimal now, long recordNumber, CancellationToken token)
    {
        void Receive(ResponseWait response)
        {
            if (response.Terminal is not null || recordNumber <= response.Template.TriggerSource.RecordNumber ||
                now > response.Template.DeadlineSeconds) return;
            var target = samples[state.Rule.Target.Signal!];
            if (!Usable(target, state.Rule.Target, now))
            {
                response.TransitionBaseline = null;
                MarkGap(response, now, target.Source);
                return;
            }
            var baseline = response.TransitionBaseline;
            var enters = baseline is not null && Usable(baseline, state.Rule.Target, now) && !Matches(baseline, state.Rule.Target);
            if (Matches(target, state.Rule.Target) && (state.Rule.ResponseSatisfaction == TestResponseSatisfaction.ReceiveExpectedValue || enters))
                response.Terminal = response.Template with
            {
                Verdict = ProtocolAssertionVerdict.Pass, ReasonCode = state.Rule.ResponseSatisfaction == TestResponseSatisfaction.ReceiveExpectedValue
                    ? "RESPONSE_EXPECTED_RECEIVED" : "RESPONSE_EXPECTED_ENTERED",
                ObservationSeconds = now, Target = Evidence(state.Rule.Target, now),
                TransitionBaseline = state.Rule.ResponseSatisfaction == TestResponseSatisfaction.EnterExpectedValue
                    ? Evidence(state.Rule.Target, baseline!, now) : null
            };
            response.TransitionBaseline = target;
        }
        if (state.Hold?.Response is { } holding) Receive(holding);
        for (var i = 0; i < state.Waiting.Count;)
        {
            var response = state.Waiting[i];
            Receive(response);
            if (response.Terminal is { } terminal)
            {
                await PublishAsync(state, terminal, token, true).ConfigureAwait(false);
                state.Waiting.RemoveAt(i);
            }
            else i++;
        }
    }

    private static void MarkGap(ResponseWait response, decimal time, ProtocolEvidenceSource? source)
    {
        if (response.Template.EvidenceGapSeconds is null)
            response.Template = response.Template with { EvidenceGapSeconds = time, EvidenceGapSource = source };
    }

    public async ValueTask FinishAsync(ProtocolRunEndReason reason, CancellationToken token)
    {
        var canceled = reason == ProtocolRunEndReason.Canceled;
        var normal = reason == ProtocolRunEndReason.Completed;
        foreach (var state in rules)
        {
            if (state.Hold is { Confirmed: true })
                await AdvanceHoldAsync(state, observedTime ?? 0, observationSource, token).ConfigureAwait(false);
            await FinishRetriggerAsync(state, token).ConfigureAwait(false);
            await FinishConstraintAsync(state, reason, token).ConfigureAwait(false);
            await FinishContinuousAsync(state, reason, token).ConfigureAwait(false);
            if (normal) await AdvanceResponsesAsync(state, observedTime ?? 0, true, token).ConfigureAwait(false);
            await EndHoldAsync(state, canceled ? ProtocolTriggerAuditKind.HoldCanceled : ProtocolTriggerAuditKind.HoldIndeterminate,
                canceled ? "HOLD_CANCELED" : normal ? "HOLD_INPUT_ENDED" : "HOLD_RUN_INTERRUPTED",
                observedTime ?? 0, observedTime ?? 0, null, token).ConfigureAwait(false);
            for (var i = 0; i < state.Waiting.Count;)
            {
                var response = state.Waiting[i];
                await PublishAsync(state, response.Terminal ?? response.Template with
                {
                    Verdict = canceled ? ProtocolAssertionVerdict.Canceled : ProtocolAssertionVerdict.Indeterminate,
                    ReasonCode = canceled ? "RESPONSE_CANCELED" : normal ? "RESPONSE_INPUT_ENDED" : "RESPONSE_RUN_INTERRUPTED",
                    ObservationSeconds = observedTime, Target = Evidence(state.Rule.Target, observedTime ?? response.Template.TriggerSeconds),
                    TransitionBaseline = state.Rule.ResponseSatisfaction == TestResponseSatisfaction.EnterExpectedValue && response.TransitionBaseline is { } baseline
                        ? Evidence(state.Rule.Target, baseline, observedTime ?? response.Template.TriggerSeconds) : null
                }, token, true).ConfigureAwait(false);
                state.Waiting.RemoveAt(i);
            }
        }
    }

    public IReadOnlyList<ProtocolRuleRunSummary> Summaries(bool canceled) => Array.AsReadOnly(rules.Select(s =>
        new ProtocolRuleRunSummary(s.Rule.Id,
            canceled && (!s.HasTriggerSample || s.Canceled > 0) ? ProtocolRuleState.Canceled :
                s.HadUnknownTrigger || !s.HasTriggerSample || s.Triggers == 0 && s.PreviousTruth is null
                ? ProtocolRuleState.Indeterminate : s.Triggers == 0 ? ProtocolRuleState.NotTriggered : ProtocolRuleState.Completed,
            s.Triggers, s.Passed, s.Violations, s.Indeterminate, s.NotApplicable, s.Candidates,
            s.ShortPulses, s.UnknownHolds, s.Canceled, IgnoredCount: s.Ignored, ReplacedCount: s.Replaced,
            PendingCount: PendingCount(s))).ToArray());

    private static int PendingCount(RuleState state) => state.Waiting.Count + state.ContinuousWaiting.Count +
        (state.Hold is null ? 0 : 1) + (state.Constraint is null ? 0 : 1);

    private ProtocolSampleEvidence? Evidence(TestSignalCondition condition, decimal now)
    {
        if (!samples.TryGetValue(condition.Signal!, out var sample)) return null;
        return Evidence(condition, sample, now);
    }

    private ProtocolSampleEvidence Evidence(TestSignalCondition condition, Sample sample, decimal now)
    {
        var age = (now - sample.Time) * 1000;
        var reason = sample.Invalid ?? (Usable(sample, condition, now) ? null : "DATA_EXPIRED");
        var label = bindings[condition.Signal!].Signal.ValueDescriptions.FirstOrDefault(v => v.RawValue == sample.Raw)?.Text;
        return new(condition.Signal!, sample.Time, age, sample.Numeric, sample.Raw, label, sample.Source, reason, validities[condition]);
    }

    private bool Usable(Sample sample, TestSignalCondition condition, decimal now)
    {
        return sample.Invalid is null && now >= sample.Time && (now - sample.Time) * 1000 <= validityMilliseconds[condition];
    }

    private bool Matches(Sample sample, TestSignalCondition condition)
    {
        var expected = Resolve(condition.Value);
        var tolerance = expected.Enumeration is null && condition.Comparison is TestComparison.Equal or TestComparison.NotEqual ? Resolve(condition.Tolerance) : null;
        var upper = condition.Comparison is TestComparison.Inside or TestComparison.Outside && condition.UpperValue is not null ? Resolve(condition.UpperValue) : null;
        return TestConditionComparison.EvaluateValue(sample.Numeric, sample.Raw, condition.Comparison, expected, tolerance, upper)
            ?? throw new InvalidOperationException("Invalid or unimplemented comparison.");
    }

    private static bool TryPhysicalValue(long raw, decimal factor, decimal offset, out decimal value)
    {
        // Decimal arithmetic can round without overflowing; preserve the exact scaled integer first.
        var scaled = raw * Scaled(factor) + Scaled(offset);
        var scale = 28;
        while (scale > 0 && scaled % 10 == 0) { scaled /= 10; scale--; }
        var coefficient = System.Numerics.BigInteger.Abs(scaled);
        value = 0;
        if (coefficient >= System.Numerics.BigInteger.One << 96) return false;
        value = new decimal(unchecked((int)(uint)(coefficient & uint.MaxValue)),
            unchecked((int)(uint)((coefficient >> 32) & uint.MaxValue)),
            unchecked((int)(uint)(coefficient >> 64)), scaled.Sign < 0, (byte)scale);
        return true;
    }

    private static System.Numerics.BigInteger Scaled(decimal value) => TestConditionComparison.Scaled(value);

    internal static bool TryDecimal(double value, out decimal exact) =>
        TestConditionComparison.TryDecimal(value, out exact);

    internal static bool TryDuration(double milliseconds, out decimal seconds)
    {
        seconds = 0;
        if (!TryDecimal(milliseconds, out var value)) return false;
        seconds = value / 1000;
        return seconds * 1000 == value;
    }

    private static decimal After(decimal start, double milliseconds, ProtocolEvidenceSource? source = null) =>
        TryDuration(milliseconds, out var seconds) && ExactLogTime.TryAdd(start, seconds, out var end)
            ? end : throw new ProtocolReplayException("EVENT_TIME_PRECISION_UNSUPPORTED", ProtocolRunEndReason.InputRejected, source);

    private TestOperand Resolve(TestOperand value) => value.Parameter is { } name ? parameters[name].DefaultValue : value;
    internal static ProtocolEvidenceSource Position(LogRecordSource source) =>
        new(source.FilePath, source.RecordNumber, source.FirstLine, source.LastLine) { Recording = source.Recording, Online = source.Online };
    private sealed record Binding(CanMessageDefinition Message, CanSignalDefinition Signal)
    {
        public CanSignalDefinition RawSignal { get; } = new(Signal.Name, Signal.StartBit, Signal.Length,
            Signal.ByteOrder, Signal.IsSigned, 1, 0, Signal.Minimum, Signal.Maximum, Signal.Unit,
            Signal.Receivers, Signal.ValueDescriptions);
    }
    private sealed record Sample(decimal Time, decimal? Numeric, long? Raw, ProtocolEvidenceSource Source, string? Invalid);
    private sealed record HoldCandidate(ProtocolAssertionResult Result, decimal Due, ResponseWait? Response)
    {
        public ContinuousWait? Continuous { get; init; }
        public ConstraintWait? Constraint { get; init; }
        // Keep confirmation latched if delivering a terminal result must be retried.
        public bool Confirmed { get; set; }
    }
    private sealed class ResponseWait(ProtocolAssertionResult template)
    {
        public ProtocolAssertionResult Template { get; set; } = template;
        public ProtocolAssertionResult? Terminal { get; set; }
        public Sample? TransitionBaseline { get; set; }
    }
    private sealed class RuleState(TestRuleDefinition rule)
    {
        public TestRuleDefinition Rule { get; } = rule;
        public bool? PreviousTruth { get; set; }
        public bool HasEstablishedTruth { get; set; }
        public bool HasTriggerSample { get; set; }
        public bool HadUnknownTrigger { get; set; }
        public HoldCandidate? Hold { get; set; }
        public List<ResponseWait> Waiting { get; } = [];
        public ProtocolTriggerAudit? PendingIgnoredAudit { get; set; }
        public ResponseWait? PendingRestart { get; set; }
        public List<ContinuousWait> ContinuousWaiting { get; } = [];
        public ConstraintWait? Constraint { get; set; }
        public long Candidates, Triggers, Passed, Violations, Indeterminate, NotApplicable, ShortPulses, UnknownHolds, Canceled, Ignored, Replaced;
    }
}
