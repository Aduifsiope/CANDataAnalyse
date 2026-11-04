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
        if (summary.InputFiles.Any(file => file.ByteLength < 0))
            throw new InvalidDataException("RESULT_EVIDENCE_RANGE_INVALID");
        if (summary.Coverage is { } coverage && coverage.EndSeconds < coverage.StartSeconds)
            throw new InvalidDataException("RESULT_EVIDENCE_RANGE_INVALID");
        if (summary.Online is { } online &&
            (online.SessionId == Guid.Empty || online.RecordingId == Guid.Empty || online.ChannelIndex < 0 ||
             online.StartExclusiveSequence < 0 || online.StopInclusiveSequence < online.StartExclusiveSequence ||
             online.LastEvaluatedSequence < 0 || online.LastEvaluatedSequence > online.StopInclusiveSequence ||
             online.LastEvaluatedSequence != 0 && online.LastEvaluatedSequence <= online.StartExclusiveSequence ||
             online.DurationMilliseconds < 0 || online.EvidenceBeforeMilliseconds < 0 || online.EvidenceAfterMilliseconds < 0 ||
             string.IsNullOrWhiteSpace(online.EndCode) || string.IsNullOrWhiteSpace(online.RecordingEntryPath) ||
             string.IsNullOrWhiteSpace(online.DbcSnapshotFile) ||
             online.DbcSnapshotFile != Path.GetFileName(online.DbcSnapshotFile) ||
             online.EvidenceComplete && (summary.InputFiles.Count < 2 || summary.InputFiles.Any(file => file.ByteLength is null))))
            throw new InvalidDataException("RESULT_ONLINE_METADATA_INVALID");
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
        var verdict = ProtocolRunSummary.DetermineVerdict(summary.EndReason, summary.Rules, summary.InputIssueCount);
        if (summary.Verdict != verdict) throw new InvalidDataException("RESULT_SUMMARY_VERDICT_MISMATCH");
    }
}
