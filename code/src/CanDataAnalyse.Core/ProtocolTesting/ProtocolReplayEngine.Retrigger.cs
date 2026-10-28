namespace CanDataAnalyse.Core.ProtocolTesting;

internal sealed partial class ProtocolReplayEngine
{
    private async ValueTask IgnoreOverlapAsync(RuleState state, ProtocolAssertionResult candidate, CancellationToken token)
    {
        state.PendingIgnoredAudit = new(runId, state.Rule.Id, candidate.InstanceNumber, ProtocolTriggerAuditKind.OverlapIgnored,
            "RESPONSE_OVERLAP_IGNORED", candidate.TriggerSeconds, candidate.TriggerSeconds, candidate.TriggerSeconds,
            candidate.TriggerSource, candidate.TriggerSource, state.Waiting[0].Template.InstanceNumber);
        await CommitIgnoredAuditAsync(state, token).ConfigureAwait(false);
    }

    private async ValueTask CommitIgnoredAuditAsync(RuleState state, CancellationToken token)
    {
        if (state.PendingIgnoredAudit is not { } audit) return;
        await auditConsumer!(audit, token).ConfigureAwait(false);
        state.PendingIgnoredAudit = null;
        state.Candidates++;
        state.Triggers++;
        state.Ignored++;
    }

    private async ValueTask ReplaceWaitingAsync(RuleState state, ResponseWait replacement, CancellationToken token)
    {
        state.PendingRestart = replacement;
        var next = replacement.Template;
        replacement.Template = next with { RelatedInstanceNumber = next.RelatedInstanceNumber ?? state.Waiting[0].Template.InstanceNumber };
        for (var i = 0; i < state.Waiting.Count;)
        {
            var old = state.Waiting[i];
            await PublishAsync(state, old.Template with
            {
                Verdict = ProtocolAssertionVerdict.Replaced, ReasonCode = "RESPONSE_REPLACED",
                ObservationSeconds = next.TriggerSeconds, CompletionSource = next.TriggerSource,
                Target = Evidence(state.Rule.Target, next.TriggerSeconds), RelatedInstanceNumber = next.InstanceNumber,
                TransitionBaseline = state.Rule.ResponseSatisfaction == TestResponseSatisfaction.EnterExpectedValue && old.TransitionBaseline is { } baseline
                    ? Evidence(state.Rule.Target, baseline, next.TriggerSeconds) : null
            }, token, true).ConfigureAwait(false);
            state.Waiting.RemoveAt(i);
        }
        state.PendingRestart = null;
    }

    private async ValueTask FinishRetriggerAsync(RuleState state, CancellationToken token)
    {
        // A canceled output is completed during closing before the remaining waits are terminated.
        await CommitIgnoredAuditAsync(state, token).ConfigureAwait(false);
        if (state.PendingRestart is not { } replacement) return;
        await ReplaceWaitingAsync(state, replacement, token).ConfigureAwait(false);
        state.Candidates++;
        state.Hold = new(replacement.Template, replacement.Template.TriggerSeconds, replacement);
        await AdvanceHoldAsync(state, replacement.Template.TriggerSeconds, replacement.Template.TriggerSource, token).ConfigureAwait(false);
    }
}
