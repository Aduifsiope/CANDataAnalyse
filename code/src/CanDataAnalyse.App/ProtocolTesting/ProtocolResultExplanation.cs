using System.Globalization;
using System.IO;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record ProtocolExplanationStep(decimal Time, string Event, string Detail, IReadOnlyList<ProtocolEvidenceSource> Sources);
internal sealed record ProtocolExplanationFact(string Key, string Value, bool IsMismatch = false);
internal sealed record ProtocolExplanation(string Requirement, string Conclusion, IReadOnlyList<ProtocolExplanationStep> Steps, string? Note)
{
    public IReadOnlyList<ProtocolExplanationFact> Facts { get; init; } = [];
}

// Stored reason codes supply the verdict. Sample highlighting uses the engine's comparator, not a new temporal verdict.
internal sealed class ProtocolResultExplanation(TestCaseDefinition definition, IReadOnlyList<ProtocolRunParameter>? parameters)
{
    public bool IsEnum(TestOperand? operand) => operand?.Enumeration is not null || operand?.Parameter is { } name &&
        definition.Parameters.Any(parameter => parameter.Name == name && parameter.Type == TestParameterType.DbcEnum);
    public TestOperand? Resolve(TestOperand? operand) => operand?.Parameter is not { } name ? operand :
        parameters?.FirstOrDefault(parameter => parameter.Name == name)?.Value ?? definition.Parameters.FirstOrDefault(parameter => parameter.Name == name)?.DefaultValue;
    public string Expected(TestOperand? operand) => Resolve(operand) switch
    {
        { Enumeration: { } value } => string.IsNullOrEmpty(value.Name) ? $"({value.RawValue})" : $"{value.Name} ({value.RawValue})",
        { Number: { } number } => number.ToString("R", CultureInfo.CurrentCulture), _ => "--"
    };
    public string Actual(ProtocolSampleEvidence? sample, TestSignalCondition? condition)
    {
        if (sample is null) return "--";
        if (!IsEnum(condition?.Value)) return sample.NumericValue?.ToString("G29", CultureInfo.CurrentCulture) ?? "--";
        return sample.EnumRawValue is { } raw ? string.IsNullOrEmpty(sample.EnumName) ? $"({raw})" : $"{sample.EnumName} ({raw})" : "--";
    }
    public bool? Matches(ProtocolSampleEvidence? sample, TestSignalCondition? condition) => condition is null ? null :
        TestConditionComparison.EvaluateEvidence(sample, condition.Comparison, Resolve(condition.Value), Resolve(condition.Tolerance), Resolve(condition.UpperValue));
    public string ExpectedCondition(TestSignalCondition condition) => condition.Comparison is TestComparison.Inside or TestComparison.Outside
        ? $"[{Expected(condition.Value)}, {Expected(condition.UpperValue)}]" : Expected(condition.Value);
    public string Condition(TestSignalCondition? condition)
    {
        if (condition is null) return "--";
        var text = $"{condition.Signal?.SignalName ?? "--"} {ProtocolTestUi.Text("Test.Compare." + condition.Comparison)} {ExpectedCondition(condition)}{Unit(condition.Signal?.Unit)}";
        if (condition.Comparison is TestComparison.Equal or TestComparison.NotEqual && Resolve(condition.Tolerance)?.Number is > 0 && !IsEnum(condition.Value))
            text += ProtocolTestUi.Format("Test.Explanation.Tolerance", Expected(condition.Tolerance));
        return text;
    }
    public ProtocolExplanation For(ProtocolAssertionResult result)
    {
        var rule = definition.Rules.FirstOrDefault(rule => rule.Id == result.RuleId);
        var a = Condition(rule?.Trigger); var b = Condition(rule?.Target);
        var requirement = rule is null ? ProtocolTestUi.Text("Test.Explanation.RequirementMissing") : ProtocolTestUi.Format(
            "Test.Explanation.Requirement." + result.AssertionMode, a, b, Expected(rule.ResponseMilliseconds), Expected(rule.ContinuousMilliseconds),
            Satisfaction(rule.ResponseSatisfaction));
        if (rule is not null && Resolve(rule.HoldMilliseconds)?.Number is > 0)
            requirement += " " + ProtocolTestUi.Format("Test.Explanation.Debounce", Expected(rule.HoldMilliseconds));
        var observed = Number(result.ObservationSeconds);
        var conclusion = result.ReasonCode switch
        {
            "CONSTRAINT_TARGET_MISMATCHED" => ProtocolTestUi.Text("Test.Explanation.ConstraintMismatch"),
            "CONSTRAINT_CONDITION_EXITED" => ProtocolTestUi.Text("Test.Explanation.ConstraintExit"),
            "CONSTRAINT_OBSERVATION_COMPLETED" => ProtocolTestUi.Text("Test.Explanation.ObservationCompleted"),
            "CONTINUOUS_HOLD_MISMATCHED" => ProtocolTestUi.Text("Test.Explanation.HoldMismatch"),
            "CONTINUOUS_HOLD_COMPLETED" => ProtocolTestUi.Text("Test.Explanation.HoldCompleted"),
            "IMMEDIATE_TARGET_MISMATCHED" => ProtocolTestUi.Text("Test.Explanation.ImmediateMismatch"),
            "IMMEDIATE_TARGET_MATCHED" => ProtocolTestUi.Text("Test.Explanation.ImmediateMatched"),
            "RESPONSE_TIMEOUT" => ProtocolTestUi.Format("Test.Explanation.Timeout", Number(result.DeadlineSeconds), Satisfaction(result.ResponseSatisfaction)),
            "RESPONSE_EXPECTED_ENTERED" => ProtocolTestUi.Text("Test.Explanation.Entered"),
            "RESPONSE_EXPECTED_RECEIVED" => ProtocolTestUi.Text("Test.Explanation.Received"),
            "PRECONDITION_FALSE" => ProtocolTestUi.Text("Test.Explanation.PreconditionFalse"),
            "PRECONDITION_UNKNOWN" => ProtocolTestUi.Text("Test.Explanation.PreconditionUnknown"),
            "RESPONSE_REPLACED" => ProtocolTestUi.Format("Test.Explanation.Replaced", result.RelatedInstanceNumber?.ToString() ?? "--"),
            _ when result.Verdict == ProtocolAssertionVerdict.Canceled => ProtocolTestUi.Text("Test.Explanation.Canceled"),
            _ when result.Verdict == ProtocolAssertionVerdict.Indeterminate => ProtocolTestUi.Format("Test.Explanation.Indeterminate",
                ProtocolIssueText.ReasonDescription(result.ReasonCode), Number(result.EvidenceGapSeconds ?? result.ObservationSeconds)),
            _ => ProtocolTestUi.Format("Test.Explanation.Fallback", ProtocolIssueText.ReasonDescription(result.ReasonCode))
        };
        string? note = null;
        if (result.ReasonCode == "RESPONSE_TIMEOUT" && result.ResponseSatisfaction == TestResponseSatisfaction.EnterExpectedValue)
            note = ProtocolTestUi.Text("Test.Explanation.TransitionRequired");
        var steps = new List<ProtocolExplanationStep>();
        var initial = new List<string> { result.InitialTrigger is null ? ProtocolTestUi.Format("Test.Explanation.TriggerEntry", a) : Snapshot(result.InitialTrigger, rule?.Trigger) };
        var initialTarget = result.InitialTarget ?? (result.AssertionMode == TestAssertionMode.ImmediateState ? result.Target : null);
        if (initialTarget is not null) initial.Add(Snapshot(initialTarget, rule?.Target));
        steps.Add(new(result.TriggerSeconds, ProtocolTestUi.Text("Test.Explanation.Step.Start"), string.Join("\n", initial),
            Sources(result.TriggerSource, result.InitialTrigger?.Source, initialTarget?.Source)));
        if (result.HoldConfirmationSeconds is { } confirmed && confirmed > result.TriggerSeconds)
            steps.Add(new(confirmed, ProtocolTestUi.Text("Test.Explanation.Step.Confirmed"), ProtocolTestUi.Text("Test.Explanation.Confirmed"), Sources(result.TriggerSource)));
        if (result.EvidenceGapSeconds is { } gap && gap >= result.TriggerSeconds && (result.ObservationSeconds is null || gap <= result.ObservationSeconds))
            steps.Add(new(gap, ProtocolTestUi.Text("Test.Explanation.Step.Gap"), ProtocolTestUi.Text("Test.Explanation.Gap"), Sources(result.EvidenceGapSource)));
        if (result.ObservationSeconds is { } decision)
        {
            var finalState = new List<string>();
            if (result.FinalTrigger is not null) finalState.Add(Snapshot(result.FinalTrigger, rule?.Trigger));
            if (result.AssertionMode == TestAssertionMode.ImmediateState && decision > result.TriggerSeconds)
                finalState.Add(ProtocolTestUi.Text("Test.Explanation.FrozenImmediate"));
            else if (result.Target is not null) finalState.Add(Snapshot(result.Target, rule?.Target));
            finalState.Add(ProtocolTestUi.Text("Test.InstanceVerdict." + result.Verdict));
            steps.Add(new(decision, ProtocolTestUi.Text("Test.Explanation.Step.Decision"), string.Join("\n", finalState),
                Sources(result.CompletionSource, result.FinalTrigger?.Source, result.Target?.Source)));
        }
        var facts = new List<ProtocolExplanationFact>();
        if (result.DeadlineSeconds is { } deadline)
            facts.Add(new("Test.Explanation.CheckInterval", ProtocolTestUi.Format("Test.Explanation.ClosedInterval", Number(result.TriggerSeconds), Number(deadline))));
        facts.Add(new(result.Verdict == ProtocolAssertionVerdict.Violation ? "Test.Explanation.ViolationTime" : "Test.ObservationSeconds", observed));
        if (result.DeadlineSeconds is { } limit && result.ObservationSeconds == limit)
            facts.Add(new("Test.Explanation.TimePosition", ProtocolTestUi.Text("Test.Explanation.Endpoint")));
        if (result.ObservationSeconds is { } end && end >= result.TriggerSeconds)
            facts.Add(new("Test.Explanation.ElapsedLabel", Number((end - result.TriggerSeconds) * 1000)));
        if (rule is not null)
        {
            var match = Matches(result.Target, rule.Target);
            facts.Add(new("Test.Explanation.TargetCondition", b, match == false));
            facts.Add(new("Test.ActualValue", State(result.Target, rule.Target), match == false));
            facts.Add(new("Test.Explanation.SampleAssessment", ProtocolTestUi.Text(match is null ? "Test.Explanation.SampleUnknown" :
                match.Value ? "Test.Explanation.SampleMatched" : "Test.Explanation.SampleMismatched"), match == false));
            var basis = ProtocolIssueText.ReasonDescription(result.ReasonCode);
            if (match is not null && result.ReasonCode is "CONTINUOUS_HOLD_MISMATCHED" or "CONSTRAINT_TARGET_MISMATCHED" or "IMMEDIATE_TARGET_MISMATCHED" or "IMMEDIATE_TARGET_MATCHED")
                basis += "; " + ComparisonExpression(result.Target!, rule.Target);
            facts.Add(new("Test.Explanation.Basis", basis, result.Verdict == ProtocolAssertionVerdict.Violation));
        }
        else facts.Add(new("Test.Explanation.Basis", ProtocolIssueText.ReasonDescription(result.ReasonCode)));
        return new(requirement, conclusion, steps.OrderBy(step => step.Time).ToArray(), note) { Facts = facts };
    }
    public ProtocolExplanation For(ProtocolTriggerAudit audit)
    {
        var rule = definition.Rules.FirstOrDefault(rule => rule.Id == audit.RuleId);
        var requirement = ProtocolTestUi.Format("Test.Explanation.AuditRequirement", Condition(rule?.Trigger), Expected(rule?.HoldMilliseconds));
        var conclusion = audit.Kind switch
        {
            ProtocolTriggerAuditKind.ShortPulse => ProtocolTestUi.Format("Test.Explanation.ShortPulse", Number(audit.DurationMilliseconds), Expected(rule?.HoldMilliseconds)),
            ProtocolTriggerAuditKind.OverlapIgnored => ProtocolTestUi.Format("Test.Explanation.OverlapIgnored", audit.RelatedInstanceNumber?.ToString() ?? "--"),
            ProtocolTriggerAuditKind.HoldCanceled => ProtocolTestUi.Text("Test.Explanation.CanceledCandidate"),
            _ => ProtocolTestUi.Format("Test.Explanation.UnknownCandidate", ProtocolIssueText.ReasonDescription(audit.ReasonCode))
        };
        return new(requirement, conclusion,
            [new(audit.TriggerSeconds, ProtocolTestUi.Text("Test.Explanation.Step.Start"), Condition(rule?.Trigger), Sources(audit.TriggerSource)),
             new(audit.ObservationSeconds, ProtocolTestUi.Text("Test.Explanation.Step.Decision"), ProtocolTestUi.Text("Test.AuditKind." + audit.Kind), Sources(audit.EndSource))], null);
    }
    private string State(ProtocolSampleEvidence? sample, TestSignalCondition? condition) => sample is null
        ? ProtocolTestUi.Text("Test.Explanation.NoSample")
        : sample.InvalidReason is not null ? ProtocolTestUi.Format("Test.Explanation.InvalidSample", sample.Signal.SignalName, ProtocolIssueText.ReasonDescription(sample.InvalidReason))
        : $"{sample.Signal.SignalName} = {Actual(sample, condition)}{Unit(sample.Signal.Unit)}";
    private string Snapshot(ProtocolSampleEvidence sample, TestSignalCondition? condition) => ProtocolTestUi.Format("Test.Explanation.Snapshot",
        State(sample, condition), Number(sample.SampleSeconds), Number(sample.AgeMilliseconds), Number(sample.SampleSeconds + sample.AgeMilliseconds / 1000));
    private static string Satisfaction(TestResponseSatisfaction? mode) => mode is null ? "--" : ProtocolTestUi.Text("Test.Response." + mode);
    private string ComparisonExpression(ProtocolSampleEvidence sample, TestSignalCondition condition)
    {
        var actual = Actual(sample, condition) + Unit(condition.Signal?.Unit);
        var expected = Expected(condition.Value) + Unit(condition.Signal?.Unit);
        if (condition.Comparison is TestComparison.Inside or TestComparison.Outside)
        {
            var upper = Expected(condition.UpperValue) + Unit(condition.Signal?.Unit);
            return condition.Comparison == TestComparison.Inside ? $"{expected} <= {actual} <= {upper}" : $"{actual} < {expected} || {actual} > {upper}";
        }
        if (!IsEnum(condition.Value) && condition.Comparison is TestComparison.Equal or TestComparison.NotEqual && Resolve(condition.Tolerance)?.Number is > 0)
            return $"|{actual} - {expected}| {(condition.Comparison == TestComparison.Equal ? "<=" : ">")} {Expected(condition.Tolerance)}{Unit(condition.Signal?.Unit)}";
        return actual + " " + Operator(condition.Comparison) + " " + expected;
    }
    private static string Operator(TestComparison comparison) => comparison switch
    {
        TestComparison.Equal => "=", TestComparison.NotEqual => "!=", TestComparison.Greater => ">", TestComparison.GreaterOrEqual => ">=",
        TestComparison.Less => "<", TestComparison.LessOrEqual => "<=", _ => ProtocolTestUi.Text("Test.Compare." + comparison)
    };
    private static string Unit(string? unit) => string.IsNullOrWhiteSpace(unit) ? "" : " " + unit;
    internal static string Number(decimal? number) => number?.ToString("0.############################", CultureInfo.CurrentCulture) ?? "--";
    internal static string SourceLabel(ProtocolEvidenceSource source) => source.Online is { } online
        ? Path.GetFileName(source.FilePath) + " / " + ProtocolTestUi.Format("Test.Online.FrameSequence", online.SessionSequence)
        : Path.GetFileName(source.FilePath) + " : " +
            (source.FirstLine == source.LastLine ? source.FirstLine.ToString(CultureInfo.CurrentCulture) : $"{source.FirstLine}-{source.LastLine}");
    private static IReadOnlyList<ProtocolEvidenceSource> Sources(params ProtocolEvidenceSource?[] sources) => sources.OfType<ProtocolEvidenceSource>()
        .DistinctBy(source => (source.FilePath, source.FirstLine, source.LastLine, source.Online?.SessionSequence)).ToArray();
}
