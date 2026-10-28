namespace CanDataAnalyse.Core.ProtocolTesting.Storage;

internal static class ProtocolResultValidation
{
    public static void CheckSummary(ProtocolRunSummary summary, ProtocolResultHeader header, IReadOnlySet<Guid> enabled,
        IReadOnlyList<ProtocolStoredOutcomeCount> assertions, IReadOnlyList<ProtocolStoredOutcomeCount> audits)
    {
        if (summary.RunId != header.RunId || summary.CaseContentHash != header.CaseContentHash || summary.SourceCase != header.SourceCase ||
            !enabled.SetEquals(summary.Rules.Select(r => r.RuleId)) || summary.Rules.Count != enabled.Count)
            throw new InvalidDataException("RESULT_SUMMARY_IDENTITY_MISMATCH");
        if (!Enum.IsDefined(summary.EndReason) || !Enum.IsDefined(summary.Verdict) ||
            summary.InputIssueCount < summary.InputIssues.Count || summary.InputIssueCount < 0)
            throw new InvalidDataException("RESULT_SUMMARY_INVALID");
        foreach (var rule in summary.Rules)
        {
            if (!Enum.IsDefined(rule.State) || new[] { rule.TriggerCount, rule.Passed, rule.Violations, rule.Indeterminate,
                    rule.NotApplicable, rule.ReplacedCount, rule.CanceledCount, rule.ShortPulseCount,
                    rule.IndeterminateCandidateCount, rule.IgnoredCount, rule.PendingCount }.Any(n => n < 0))
                throw new InvalidDataException("RESULT_SUMMARY_INVALID");
            long A(ProtocolAssertionVerdict kind) => assertions.Where(c => c.RuleId == rule.RuleId && c.Code == (int)kind).Sum(c => c.Count);
            long H(ProtocolTriggerAuditKind kind) => audits.Where(c => c.RuleId == rule.RuleId && c.Code == (int)kind).Sum(c => c.Count);
            if (rule.Passed != A(ProtocolAssertionVerdict.Pass) || rule.Violations != A(ProtocolAssertionVerdict.Violation) ||
                rule.Indeterminate != A(ProtocolAssertionVerdict.Indeterminate) || rule.NotApplicable != A(ProtocolAssertionVerdict.NotApplicable) ||
                rule.ReplacedCount != A(ProtocolAssertionVerdict.Replaced) || rule.CanceledCount != A(ProtocolAssertionVerdict.Canceled) + H(ProtocolTriggerAuditKind.HoldCanceled) ||
                rule.ShortPulseCount != H(ProtocolTriggerAuditKind.ShortPulse) || rule.IndeterminateCandidateCount != H(ProtocolTriggerAuditKind.HoldIndeterminate) ||
                rule.IgnoredCount != H(ProtocolTriggerAuditKind.OverlapIgnored) ||
                rule.TriggerCount != assertions.Where(c => c.RuleId == rule.RuleId).Sum(c => c.Count) + rule.IgnoredCount + rule.PendingCount)
                throw new InvalidDataException("RESULT_SUMMARY_COUNTS_MISMATCH");
        }
        var verdict = summary.EndReason == ProtocolRunEndReason.InputChanged ? ProtocolRunVerdict.Indeterminate :
            summary.Rules.Any(r => r.Violations > 0) ? ProtocolRunVerdict.Fail :
            summary.InputIssueCount > 0 || summary.Rules.Any(r => r.Indeterminate > 0 || r.State == ProtocolRuleState.Indeterminate) ? ProtocolRunVerdict.Indeterminate :
            !summary.Rules.Any(r => r.Passed > 0) ? ProtocolRunVerdict.NoEffectiveVerdict :
            summary.EndReason != ProtocolRunEndReason.Completed || summary.Rules.Any(r => r.State != ProtocolRuleState.Completed || r.CanceledCount > 0)
                ? ProtocolRunVerdict.Partial : ProtocolRunVerdict.Pass;
        if (summary.Verdict != verdict) throw new InvalidDataException("RESULT_SUMMARY_VERDICT_MISMATCH");
    }
}
