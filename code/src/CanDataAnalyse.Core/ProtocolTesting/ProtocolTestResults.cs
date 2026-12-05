namespace CanDataAnalyse.Core.ProtocolTesting;

public enum ProtocolAssertionVerdict { Pass, Violation, Indeterminate, NotApplicable, Canceled, Replaced }
public enum ProtocolRunVerdict { Pass, Fail, Indeterminate, Partial, NoEffectiveVerdict }
public enum ProtocolRunEndReason { Completed, Canceled, InputRejected, InputChanged, OutputFailed, ResourceLimit }
public enum ProtocolRuleState { Completed, NotTriggered, Indeterminate, Canceled }
public enum ProtocolRuleVerdict { Pass, Fail, Indeterminate, Partial, NotTriggered, NotApplicable, Canceled, NoEffectiveVerdict }
public enum ProtocolTriggerAuditKind { ShortPulse, HoldIndeterminate, HoldCanceled, OverlapIgnored }
public enum ProtocolRunParameterSource { Default, Override }

public sealed record ProtocolRunParameter(string Name, TestParameterType Type, TestOperand Value,
    string Unit, ProtocolRunParameterSource Source, TestSignalReference? EnumSignal);

public sealed record ProtocolEvidenceSource(string FilePath, long RecordNumber, long FirstLine, long LastLine)
{
    public LogParsing.RecordedLogFrameMetadata? Recording { get; init; }
    public LogParsing.OnlineLogFrameReference? Online { get; init; }
}

public sealed record ProtocolSampleEvidence(TestSignalReference Signal, decimal SampleSeconds, decimal AgeMilliseconds,
    decimal? NumericValue, long? EnumRawValue, string? EnumName, ProtocolEvidenceSource Source, string? InvalidReason,
    ResolvedTestDataValidity DataValidity);

public sealed record ProtocolAssertionResult(Guid RuleId, long InstanceNumber, decimal TriggerSeconds,
    ProtocolEvidenceSource TriggerSource, ProtocolAssertionVerdict Verdict, string ReasonCode,
    ProtocolSampleEvidence? Target, IReadOnlyList<ProtocolSampleEvidence?> Preconditions, Guid RunId,
    decimal? HoldConfirmationSeconds = null, decimal? DeadlineSeconds = null, decimal? ObservationSeconds = null,
    TestAssertionMode AssertionMode = TestAssertionMode.ImmediateState,
    TestResponseSatisfaction? ResponseSatisfaction = null, long? RelatedInstanceNumber = null,
    decimal? EvidenceGapSeconds = null, ProtocolEvidenceSource? EvidenceGapSource = null,
    ProtocolSampleEvidence? TransitionBaseline = null, ProtocolSampleEvidence? InitialTarget = null,
    ProtocolEvidenceSource? CompletionSource = null, ProtocolSampleEvidence? InitialTrigger = null,
    ProtocolSampleEvidence? FinalTrigger = null)
{
    public decimal? ActualResponseMilliseconds => AssertionMode == TestAssertionMode.TimedResponse &&
        Verdict == ProtocolAssertionVerdict.Pass && ObservationSeconds is { } time ? (time - TriggerSeconds) * 1000 : null;
    public bool IsObservationLimited => AssertionMode == TestAssertionMode.ContinuousConstraint &&
        Verdict == ProtocolAssertionVerdict.Pass && ReasonCode == "CONSTRAINT_OBSERVATION_COMPLETED";
}

public sealed record ProtocolTriggerAudit(Guid RunId, Guid RuleId, long CandidateNumber,
    ProtocolTriggerAuditKind Kind, string ReasonCode, decimal TriggerSeconds, decimal EndSeconds,
    decimal ObservationSeconds, ProtocolEvidenceSource TriggerSource, ProtocolEvidenceSource? EndSource,
    long? RelatedInstanceNumber = null)
{
    public decimal DurationMilliseconds => (EndSeconds - TriggerSeconds) * 1000;
}

public sealed record ProtocolInputIssue(string Code, ProtocolEvidenceSource? Source);
public sealed record ProtocolRuleRunSummary(Guid RuleId, ProtocolRuleState State, long TriggerCount,
    long Passed, long Violations, long Indeterminate, long NotApplicable, long CandidateCount = 0,
    long ShortPulseCount = 0, long IndeterminateCandidateCount = 0, long CanceledCount = 0,
    long IgnoredCount = 0, long ReplacedCount = 0, int PendingCount = 0)
{
    public ProtocolRuleVerdict Verdict => Violations > 0 ? ProtocolRuleVerdict.Fail :
        Indeterminate > 0 || IndeterminateCandidateCount > 0 || State == ProtocolRuleState.Indeterminate ? ProtocolRuleVerdict.Indeterminate :
        Passed > 0 ? CanceledCount > 0 ? ProtocolRuleVerdict.Partial : ProtocolRuleVerdict.Pass :
        State == ProtocolRuleState.NotTriggered ? ProtocolRuleVerdict.NotTriggered :
        CanceledCount > 0 ? ProtocolRuleVerdict.Canceled :
        NotApplicable > 0 ? ProtocolRuleVerdict.NotApplicable :
        State == ProtocolRuleState.Canceled ? ProtocolRuleVerdict.Canceled : ProtocolRuleVerdict.NoEffectiveVerdict;
}

internal sealed class ProtocolReplayException(string code, ProtocolRunEndReason endReason, ProtocolEvidenceSource? source = null) : Exception(code)
{
    public string Code { get; } = code;
    public ProtocolRunEndReason EndReason { get; } = endReason;
    public ProtocolEvidenceSource? EvidenceSource { get; } = source;
}

public sealed record ProtocolCaseSource(string FilePath, string ContentHash);

public sealed record ProtocolOnlineRunMetadata(Guid SessionId, int ChannelIndex, Guid RecordingId,
    string RecordingEntryPath, bool OwnsRecording, long StartExclusiveSequence, long StopInclusiveSequence,
    long LastEvaluatedSequence, DateTimeOffset StartedAt, DateTimeOffset StoppedAt,
    decimal DurationMilliseconds, string EndCode, bool EvidenceComplete, string DbcSnapshotFile,
    decimal EvidenceBeforeMilliseconds, decimal EvidenceAfterMilliseconds);

public sealed record ProtocolRunTiming(DateTimeOffset StartedAt, DateTimeOffset EndedAt, DateTimeOffset ResultsSavedAt);
public sealed record ProtocolRunCoverage(decimal StartSeconds, decimal EndSeconds);
public sealed record ProtocolRunEnvironment(string SoftwareVersion, string OperatingSystem, string Architecture,
    string? DeviceName = null, string? AdapterType = null, string? DeviceInstanceId = null, string? SerialNumber = null,
    string? HardwareVersion = null, string? FirmwareVersion = null, string? DriverVersion = null, string? InterfaceLibraryVersion = null,
    int? ArbitrationBitrate = null, int? DataBitrate = null, string? ChannelMode = null);

public sealed record ProtocolRunSummary(ProtocolRunEndReason EndReason, ProtocolRunVerdict Verdict,
    IReadOnlyList<ProtocolRuleRunSummary> Rules, IReadOnlyList<ProtocolInputIssue> InputIssues,
    long InputIssueCount, string CaseContentHash, string DbcContentHash, string LogContentHash,
    string? CsvTemplateSnapshotHash, Guid RunId)
{
    internal static ProtocolRunVerdict DetermineVerdict(ProtocolRunEndReason end,
        IReadOnlyList<ProtocolRuleRunSummary> rules, long inputIssueCount) =>
        end == ProtocolRunEndReason.InputChanged ? ProtocolRunVerdict.Indeterminate :
        rules.Any(rule => rule.Violations > 0) ? ProtocolRunVerdict.Fail :
        inputIssueCount > 0 || rules.Any(rule => rule.Indeterminate > 0 || rule.IndeterminateCandidateCount > 0 || rule.State == ProtocolRuleState.Indeterminate)
            ? ProtocolRunVerdict.Indeterminate :
        !rules.Any(rule => rule.Passed > 0) ? ProtocolRunVerdict.NoEffectiveVerdict :
        end != ProtocolRunEndReason.Completed || rules.Any(rule => rule.State != ProtocolRuleState.Completed || rule.CanceledCount > 0)
            ? ProtocolRunVerdict.Partial : ProtocolRunVerdict.Pass;

    public ProtocolCaseSource? SourceCase { get; init; }
    public IReadOnlyList<ProtocolRunParameter> Parameters { get; init; } = [];
    public IReadOnlyList<ProtocolInputFileEvidence> InputFiles { get; init; } = [];
    public ProtocolOnlineRunMetadata? Online { get; init; }
    public ProtocolRunTiming? Timing { get; init; }
    public ProtocolRunEnvironment? Environment { get; init; }
    public ProtocolRunCoverage? Coverage { get; init; }
}

public sealed class ProtocolTestConfigurationException(IReadOnlyList<TestCaseIssue> issues)
    : InvalidOperationException("Protocol test configuration is invalid or not implemented.")
{
    public IReadOnlyList<TestCaseIssue> Issues { get; } = issues;
}
