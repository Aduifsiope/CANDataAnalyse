namespace CanDataAnalyse.Core.ProtocolTesting;

internal sealed partial class ProtocolReplayEngine
{
    private async ValueTask StartConstraintAsync(RuleState state, ProtocolAssertionResult result, CancellationToken token)
    {
        if (rules.Sum(PendingCount) >= 1024)
            throw new ProtocolReplayException("PENDING_INSTANCE_RESOURCE_LIMIT", ProtocolRunEndReason.ResourceLimit, result.TriggerSource);
        var due = After(result.TriggerSeconds, Resolve(state.Rule.HoldMilliseconds).Number!.Value, result.TriggerSource);
        result = result with { HoldConfirmationSeconds = due, InitialTarget = result.Target,
            InitialTrigger = Evidence(state.Rule.Trigger, result.TriggerSeconds) };
        if (result.ReasonCode == "CONSTRAINT_PENDING")
        {
            if (result.Target is null || result.Target.InvalidReason is not null)
                result = result with { ReasonCode = "CONSTRAINT_TARGET_UNKNOWN" };
            else if (!Matches(samples[state.Rule.Target.Signal!], state.Rule.Target))
                result = result with { Verdict = ProtocolAssertionVerdict.Violation, ReasonCode = "CONSTRAINT_TARGET_MISMATCHED" };
        }
        state.Candidates++;
        var constraint = new ConstraintWait(result);
        if (result.ReasonCode != "CONSTRAINT_PENDING")
        {
            constraint.Terminal = result with { ObservationSeconds = result.TriggerSeconds,
                FinalTrigger = result.InitialTrigger, CompletionSource = result.TriggerSource };
        }
        if (due > result.TriggerSeconds) state.Hold = new(result, due, null) { Constraint = constraint };
        else
        {
            state.Triggers++; state.Constraint = constraint;
            await CommitConstraintAsync(state, token).ConfigureAwait(false);
        }
    }

    private async ValueTask AdvanceConstraintAsync(RuleState state, decimal now, CancellationToken token)
    {
        if (state.Hold?.Constraint is { } candidate) AdvanceConstraint(state, candidate, now);
        if (state.Constraint is not { } constraint) return;
        AdvanceConstraint(state, constraint, now);
        await CommitConstraintAsync(state, token).ConfigureAwait(false);
    }

    private void AdvanceConstraint(RuleState state, ConstraintWait constraint, decimal now)
    {
        if (constraint.Terminal is not null) return;
        var trigger = samples[state.Rule.Trigger.Signal!];
        var target = samples[state.Rule.Target.Signal!];
        var triggerUsable = Usable(trigger, state.Rule.Trigger, now);
        var targetUsable = Usable(target, state.Rule.Target, now);
        if (!triggerUsable || !targetUsable)
        {
            var triggerEnd = triggerUsable ? decimal.MaxValue : trigger.Invalid is null
                ? After(trigger.Time, validities[state.Rule.Trigger].Milliseconds) : trigger.Time;
            var targetEnd = targetUsable ? decimal.MaxValue : target.Invalid is null
                ? After(target.Time, validities[state.Rule.Target].Milliseconds) : target.Time;
            var triggerFirst = triggerEnd <= targetEnd;
            var reason = triggerFirst ? trigger.Invalid is null ? "CONSTRAINT_TRIGGER_EXPIRED" : "CONSTRAINT_TRIGGER_INVALID"
                : target.Invalid is null ? "CONSTRAINT_TARGET_EXPIRED" : "CONSTRAINT_TARGET_INVALID";
            var end = Math.Max(constraint.Template.TriggerSeconds, Math.Min(triggerEnd, targetEnd));
            constraint.Terminal = ConstraintResult(state, constraint, ProtocolAssertionVerdict.Indeterminate, reason, now)
                with { ObservationSeconds = end, EvidenceGapSeconds = end, EvidenceGapSource = observationSource };
            return;
        }
        constraint.TargetBeforeFrame = target;
    }

    private async ValueTask ReceiveConstraintAsync(RuleState state, decimal now, CancellationToken token)
    {
        if (state.Hold?.Constraint is { } candidate) ReceiveConstraint(state, candidate, now);
        if (state.Constraint is not { } constraint) return;
        ReceiveConstraint(state, constraint, now);
        await CommitConstraintAsync(state, token).ConfigureAwait(false);
    }

    private void ReceiveConstraint(RuleState state, ConstraintWait constraint, decimal now)
    {
        if (constraint.Terminal is not null) return;
        var trigger = samples[state.Rule.Trigger.Signal!];
        if (!Usable(trigger, state.Rule.Trigger, now))
        {
            constraint.Terminal = ConstraintResult(state, constraint, ProtocolAssertionVerdict.Indeterminate, "CONSTRAINT_TRIGGER_INVALID", now)
                with { EvidenceGapSeconds = now, EvidenceGapSource = observationSource };
        }
        else if (!Matches(trigger, state.Rule.Trigger))
        {
            constraint.Terminal = constraint.Template with
            {
                Verdict = ProtocolAssertionVerdict.Pass, ReasonCode = "CONSTRAINT_CONDITION_EXITED",
                ObservationSeconds = now, Target = Evidence(state.Rule.Target, constraint.TargetBeforeFrame!, now),
                FinalTrigger = Evidence(state.Rule.Trigger, now), CompletionSource = observationSource
            };
        }
        else if (!Usable(samples[state.Rule.Target.Signal!], state.Rule.Target, now))
            constraint.Terminal = ConstraintResult(state, constraint, ProtocolAssertionVerdict.Indeterminate, "CONSTRAINT_TARGET_INVALID", now)
                with { EvidenceGapSeconds = now, EvidenceGapSource = observationSource };
        else if (!Matches(samples[state.Rule.Target.Signal!], state.Rule.Target))
            constraint.Terminal = ConstraintResult(state, constraint, ProtocolAssertionVerdict.Violation, "CONSTRAINT_TARGET_MISMATCHED", now);
    }

    private ProtocolAssertionResult ConstraintResult(RuleState state, ConstraintWait constraint, ProtocolAssertionVerdict verdict, string reason, decimal now) =>
        constraint.Template with { Verdict = verdict, ReasonCode = reason, ObservationSeconds = now,
            Target = Evidence(state.Rule.Target, now), FinalTrigger = Evidence(state.Rule.Trigger, now), CompletionSource = observationSource };

    private async ValueTask CommitConstraintAsync(RuleState state, CancellationToken token)
    {
        if (state.Constraint?.Terminal is not { } terminal) return;
        await PublishAsync(state, terminal, token, true).ConfigureAwait(false);
        state.Constraint = null;
    }

    private async ValueTask FinishConstraintAsync(RuleState state, ProtocolRunEndReason reason, CancellationToken token)
    {
        if (reason == ProtocolRunEndReason.Completed)
            await AdvanceConstraintAsync(state, observedTime ?? 0, token).ConfigureAwait(false);
        if (state.Constraint is not { } constraint) return;
        if (constraint.Terminal is null)
        {
            var now = observedTime ?? constraint.Template.TriggerSeconds;
            constraint.Terminal = constraint.Template with
            {
                Verdict = reason == ProtocolRunEndReason.Completed ? ProtocolAssertionVerdict.Pass :
                    reason == ProtocolRunEndReason.Canceled ? ProtocolAssertionVerdict.Canceled : ProtocolAssertionVerdict.Indeterminate,
                ReasonCode = reason == ProtocolRunEndReason.Completed ? "CONSTRAINT_OBSERVATION_COMPLETED" :
                    reason == ProtocolRunEndReason.Canceled ? "CONSTRAINT_CANCELED" : "CONSTRAINT_RUN_INTERRUPTED",
                ObservationSeconds = now, Target = Evidence(state.Rule.Target, now),
                FinalTrigger = Evidence(state.Rule.Trigger, now), CompletionSource = observationSource
            };
        }
        await CommitConstraintAsync(state, token).ConfigureAwait(false);
    }

    private sealed class ConstraintWait(ProtocolAssertionResult template)
    {
        public ProtocolAssertionResult Template { get; set; } = template;
        public ProtocolAssertionResult? Terminal { get; set; }
        public Sample? TargetBeforeFrame { get; set; }
    }
}
