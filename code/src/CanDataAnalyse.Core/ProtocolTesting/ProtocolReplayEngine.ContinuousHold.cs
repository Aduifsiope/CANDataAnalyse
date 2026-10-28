namespace CanDataAnalyse.Core.ProtocolTesting;

internal sealed partial class ProtocolReplayEngine
{
    private async ValueTask StartContinuousAsync(RuleState state, ProtocolAssertionResult result, CancellationToken token)
    {
        var due = After(result.TriggerSeconds, Resolve(state.Rule.HoldMilliseconds).Number!.Value, result.TriggerSource);
        result = result with
        {
            DeadlineSeconds = After(result.TriggerSeconds, Resolve(state.Rule.ContinuousMilliseconds!).Number!.Value, result.TriggerSource),
            HoldConfirmationSeconds = due, InitialTarget = result.Target
        };
        if (result.ReasonCode == "CONTINUOUS_HOLD_PENDING")
        {
            if (result.Target is null || result.Target.InvalidReason is not null)
                result = result with { ReasonCode = result.Target?.InvalidReason ?? "TARGET_NO_SAMPLE" };
            else if (!Matches(samples[state.Rule.Target.Signal!], state.Rule.Target))
                result = result with { Verdict = ProtocolAssertionVerdict.Violation, ReasonCode = "CONTINUOUS_HOLD_MISMATCHED" };
        }
        var wait = new ContinuousWait(result);
        if (result.ReasonCode != "CONTINUOUS_HOLD_PENDING")
            wait.Terminal = result with { ObservationSeconds = result.TriggerSeconds, CompletionSource = result.TriggerSource };
        if ((due > result.TriggerSeconds || wait.Terminal is null) && rules.Sum(PendingCount) >= 1024)
            throw new ProtocolReplayException("PENDING_INSTANCE_RESOURCE_LIMIT", ProtocolRunEndReason.ResourceLimit, result.TriggerSource);
        state.Candidates++;
        if (due > result.TriggerSeconds) state.Hold = new(result, due, null) { Continuous = wait };
        else
        {
            state.Triggers++; state.ContinuousWaiting.Add(wait);
            if (wait.Terminal is { } terminal)
            {
                await PublishAsync(state, terminal, token, true).ConfigureAwait(false);
                state.ContinuousWaiting.Remove(wait);
            }
        }
    }

    private async ValueTask AdvanceContinuousAsync(RuleState state, decimal now, bool closeEqual, CancellationToken token)
    {
        void Advance(ContinuousWait wait)
        {
            if (wait.Terminal is not null) return;
            var result = wait.Template;
            var deadline = result.DeadlineSeconds!.Value;
            var windowTime = Math.Min(now, deadline);
            var target = samples[state.Rule.Target.Signal!];
            if (!Usable(target, state.Rule.Target, windowTime))
            {
                var expiry = Math.Max(result.TriggerSeconds, After(target.Time, validities[state.Rule.Target].Milliseconds));
                wait.Terminal = result with
                {
                    Verdict = ProtocolAssertionVerdict.Indeterminate, ReasonCode = "CONTINUOUS_HOLD_DATA_EXPIRED",
                    ObservationSeconds = expiry, Target = Evidence(state.Rule.Target, windowTime), CompletionSource = observationSource,
                    EvidenceGapSeconds = expiry, EvidenceGapSource = observationSource
                };
            }
            // Success waits until every source record at the inclusive endpoint has been consumed.
            else if (now > deadline || closeEqual && now == deadline)
            {
                wait.Terminal = result with
                {
                    Verdict = ProtocolAssertionVerdict.Pass, ReasonCode = "CONTINUOUS_HOLD_COMPLETED",
                    ObservationSeconds = deadline, Target = Evidence(state.Rule.Target, deadline), CompletionSource = observationSource
                };
            }
        }
        if (state.Hold?.Continuous is { } candidate) Advance(candidate);
        for (var i = 0; i < state.ContinuousWaiting.Count;)
        {
            var wait = state.ContinuousWaiting[i]; Advance(wait);
            if (wait.Terminal is { } terminal)
            {
                await PublishAsync(state, terminal, token, true).ConfigureAwait(false);
                state.ContinuousWaiting.RemoveAt(i);
            }
            else i++;
        }
    }

    private async ValueTask ReceiveContinuousAsync(RuleState state, decimal now, CancellationToken token)
    {
        void Receive(ContinuousWait wait)
        {
            if (wait.Terminal is not null) return;
            var result = wait.Template;
            var target = Evidence(state.Rule.Target, now)!;
            if (target.InvalidReason is not null || !Matches(samples[state.Rule.Target.Signal!], state.Rule.Target))
            {
                wait.Terminal = result with
                {
                    Verdict = target.InvalidReason is null ? ProtocolAssertionVerdict.Violation : ProtocolAssertionVerdict.Indeterminate,
                    ReasonCode = target.InvalidReason is null ? "CONTINUOUS_HOLD_MISMATCHED" : "CONTINUOUS_HOLD_TARGET_INVALID",
                    ObservationSeconds = now, Target = target, CompletionSource = target.Source,
                    EvidenceGapSeconds = target.InvalidReason is null ? null : now,
                    EvidenceGapSource = target.InvalidReason is null ? null : target.Source
                };
            }
        }
        if (state.Hold?.Continuous is { } candidate) Receive(candidate);
        for (var i = 0; i < state.ContinuousWaiting.Count;)
        {
            var wait = state.ContinuousWaiting[i]; Receive(wait);
            if (wait.Terminal is { } terminal)
            {
                await PublishAsync(state, terminal, token, true).ConfigureAwait(false);
                state.ContinuousWaiting.RemoveAt(i);
            }
            else i++;
        }
    }

    private async ValueTask FinishContinuousAsync(RuleState state, ProtocolRunEndReason reason, CancellationToken token)
    {
        if (reason == ProtocolRunEndReason.Completed)
            await AdvanceContinuousAsync(state, observedTime ?? 0, true, token).ConfigureAwait(false);
        for (var i = 0; i < state.ContinuousWaiting.Count;)
        {
            var wait = state.ContinuousWaiting[i]; var result = wait.Template;
            wait.Terminal ??= result with
            {
                Verdict = reason == ProtocolRunEndReason.Canceled ? ProtocolAssertionVerdict.Canceled : ProtocolAssertionVerdict.Indeterminate,
                ReasonCode = reason == ProtocolRunEndReason.Canceled ? "CONTINUOUS_HOLD_CANCELED" :
                    reason == ProtocolRunEndReason.Completed ? "CONTINUOUS_HOLD_INPUT_ENDED" : "CONTINUOUS_HOLD_RUN_INTERRUPTED",
                ObservationSeconds = observedTime, Target = Evidence(state.Rule.Target, observedTime ?? result.TriggerSeconds),
                CompletionSource = observationSource
            };
            await PublishAsync(state, wait.Terminal, token, true).ConfigureAwait(false);
            state.ContinuousWaiting.RemoveAt(i);
        }
    }

    private sealed class ContinuousWait(ProtocolAssertionResult template)
    {
        public ProtocolAssertionResult Template { get; set; } = template;
        public ProtocolAssertionResult? Terminal { get; set; }
    }
}
