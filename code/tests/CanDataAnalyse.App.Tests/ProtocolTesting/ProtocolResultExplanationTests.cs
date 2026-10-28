using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolResultExplanationTests
{
    private static TestRuleDefinition Rule(TestAssertionMode mode = TestAssertionMode.ContinuousConstraint) => new()
    {
        Name = "Rule name is not evidence of a later exit", AssertionMode = mode,
        Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Message", "A", ""), Value = TestOperand.Numeric(1) },
        Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Message", "B", "V"), Value = TestOperand.Numeric(13) },
        ResponseMilliseconds = mode == TestAssertionMode.TimedResponse ? TestOperand.Numeric(50) : null,
        ResponseSatisfaction = mode == TestAssertionMode.TimedResponse ? TestResponseSatisfaction.EnterExpectedValue : null,
        ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(20) : null
    };
    private static ProtocolEvidenceSource Source(long line) => new(@"C:\private\input.asc", line, line, line);
    private static ProtocolSampleEvidence Sample(TestSignalCondition condition, decimal value, decimal time, long line, string? invalid = null) => new(
        condition.Signal!, time, 0, value, (long)value, null, Source(line), invalid, new(100, TestDataValiditySource.Fallback100Milliseconds, null));
    private static ProtocolAssertionResult Result(TestRuleDefinition rule, string reason, ProtocolAssertionVerdict verdict) => new(
        rule.Id, 1, 21, Source(73), verdict, reason, Sample(rule.Target, 11, 21.01m, 74), [], Guid.NewGuid(),
        HoldConfirmationSeconds: 21, DeadlineSeconds: rule.AssertionMode == TestAssertionMode.TimedResponse ? 21.05m : 21.02m,
        ObservationSeconds: 21.01m, AssertionMode: rule.AssertionMode, ResponseSatisfaction: rule.ResponseSatisfaction,
        InitialTarget: Sample(rule.Target, 13, 21, 73), InitialTrigger: Sample(rule.Trigger, 1, 21, 73),
        FinalTrigger: Sample(rule.Trigger, 1, 21.01m, 74), CompletionSource: Source(74));
    private static ProtocolResultExplanation Presenter(TestRuleDefinition rule) => new(new() { Rules = [rule] }, []);

    [Test]
    public void ExpiredDataIsNotDescribedAsAProvenTargetViolation()
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule();
        var result = Result(rule, "CONSTRAINT_TARGET_EXPIRED", ProtocolAssertionVerdict.Indeterminate) with
        { Target = Sample(rule.Target, 0, 20.8m, 72, "DATA_EXPIRED"), EvidenceGapSeconds = 21.001m, EvidenceGapSource = Source(74) };
        var explanation = Presenter(rule).For(result);
        Assert.That(explanation.Conclusion, Does.Contain("无法判定"));
        Assert.That(Presenter(rule).Matches(result.Target, rule.Target), Is.Null);
        Assert.That(explanation.Facts.Where(fact => fact.Key == "Test.ActualValue").All(fact => !fact.IsMismatch), Is.True);
        Assert.That(explanation.Note, Is.Null);
        Assert.That(explanation.Steps.Single(step => step.Event == "证据缺口").Time, Is.EqualTo(21.001m));
    }

    [Test]
    public void ConditionExitDoesNotClaimTheSimultaneousTargetWasCheckedAfterExit()
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule();
        var result = Result(rule, "CONSTRAINT_CONDITION_EXITED", ProtocolAssertionVerdict.Pass) with
        { FinalTrigger = Sample(rule.Trigger, 0, 21.01m, 74), Target = Sample(rule.Target, 13, 21, 73) with { AgeMilliseconds = 10 } };
        var explanation = Presenter(rule).For(result);
        Assert.That(explanation.Conclusion, Does.Contain("明确退出").And.Contain("退出前未形成违例"));
        Assert.That(explanation.Conclusion, Does.Not.Contain("主触发仍成立"));
        Assert.That(explanation.Steps.Last().Detail, Does.Contain("采样 21 s，判读 21.01 s"));
    }

    [Test]
    public void NoLaterExitOrActualTriggerValueIsInventedFromTheRuleName()
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule();
        var explanation = Presenter(rule).For(Result(rule, "CONSTRAINT_TARGET_MISMATCHED", ProtocolAssertionVerdict.Violation) with { FinalTrigger = null, InitialTrigger = null });
        Assert.That(explanation.Conclusion, Does.Not.Contain("主触发仍成立"));
        Assert.That(explanation.Steps.Select(step => step.Time), Is.EqualTo(new[] { 21m, 21.01m }));
        Assert.That(explanation.Note, Is.Null, "Do not append boilerplate about unobserved later behavior.");
    }

    [Test]
    public void EnterExpectedTimeoutDoesNotClaimThatAnAlreadyMatchingValueIsAMismatch()
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule(TestAssertionMode.TimedResponse);
        var explanation = Presenter(rule).For(Result(rule, "RESPONSE_TIMEOUT", ProtocolAssertionVerdict.Violation) with
        { Target = Sample(rule.Target, 13, 21.05m, 75), ObservationSeconds = 21.05m });
        Assert.That(explanation.Conclusion, Does.Contain("响应超时").And.Contain("进入期望值").And.Contain("21.05"));
        Assert.That(explanation.Conclusion, Does.Not.Contain("目标实际为"));
        Assert.That(explanation.Note, Does.Contain("不满足 → 满足").And.Contain("初值不视为转换"));
    }

    [Test]
    public void InclusiveHoldEndpointIsExplainedWithoutInventingAFutureDeadlineEvent()
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule(TestAssertionMode.ContinuousHold);
        var explanation = Presenter(rule).For(Result(rule, "CONTINUOUS_HOLD_MISMATCHED", ProtocolAssertionVerdict.Violation));
        Assert.That(explanation.Requirement, Does.Contain("20 ms").And.Contain("含结束点"));
        Assert.That(explanation.Facts.Single(fact => fact.Key == "Test.Explanation.CheckInterval").Value, Does.Contain("21.02").And.Contain("含结束点"));
        Assert.That(explanation.Steps.All(step => step.Time <= 21.01m), Is.True, "A planned deadline is not an observed future event.");
    }

    [Test]
    public void ObservationLimitedPassDoesNotClaimTheWholeOperatingConditionPassed()
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule();
        Assert.That(Presenter(rule).For(Result(rule, "CONSTRAINT_OBSERVATION_COMPLETED", ProtocolAssertionVerdict.Pass)).Conclusion,
            Does.Contain("观测区间内通过").And.Contain("尚未观测到主触发退出").And.Contain("完整工况未覆盖"));
    }

    [TestCase(ProtocolAssertionVerdict.Canceled, "RESPONSE_CANCELED", "已取消")]
    [TestCase(ProtocolAssertionVerdict.Replaced, "RESPONSE_REPLACED", "替换")]
    [TestCase(ProtocolAssertionVerdict.NotApplicable, "PRECONDITION_FALSE", "不适用")]
    public void NonViolationStatesKeepTheirMeaning(ProtocolAssertionVerdict verdict, string reason, string expected)
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule(TestAssertionMode.TimedResponse);
        var explanation = Presenter(rule).For(Result(rule, reason, verdict) with { RelatedInstanceNumber = 2 });
        Assert.That(explanation.Conclusion, Does.Contain(expected)); Assert.That(explanation.Note, Is.Null);
    }

    [Test]
    public void SameTimestampDifferentSourcesRemainSeparateDecisiveSteps()
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule();
        var result = Result(rule, "CONSTRAINT_TARGET_MISMATCHED", ProtocolAssertionVerdict.Violation) with
        { ObservationSeconds = 21, Target = Sample(rule.Target, 11, 21, 74), FinalTrigger = Sample(rule.Trigger, 1, 21, 74) };
        var explanation = Presenter(rule).For(result);
        Assert.That(explanation.Steps, Has.Count.EqualTo(2));
        Assert.That(explanation.Steps.Select(step => step.Time), Is.EqualTo(new[] { 21m, 21m }));
        Assert.That(explanation.Steps[0].Sources.Select(source => source.FirstLine), Does.Contain(73));
        Assert.That(explanation.Steps[1].Sources.Select(source => source.FirstLine), Does.Contain(74));
    }

    [Test]
    public void ImmediateDebouncePublishesFrozenTriggerEvidenceNotAResample()
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule(TestAssertionMode.ImmediateState) with { HoldMilliseconds = TestOperand.Numeric(20) };
        var result = Result(rule, "IMMEDIATE_TARGET_MATCHED", ProtocolAssertionVerdict.Pass) with
        { Target = Sample(rule.Target, 13, 21, 73), ObservationSeconds = 21.02m, HoldConfirmationSeconds = 21.02m, FinalTrigger = null };
        var explanation = Presenter(rule).For(result);
        Assert.That(explanation.Steps.Last().Detail, Does.Contain("触发时刻冻结取值").And.Not.Contain("B = 13"));
        Assert.That(explanation.Steps[0].Detail, Does.Contain("B = 13"));
    }

    [Test]
    public void PhysicalValuesAndFrozenParameterOverridesAreNotRoundedOrReplacedByRawBits()
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule() with { Target = Rule().Target with { Value = TestOperand.Reference("Limit") } };
        var definition = new TestCaseDefinition { Rules = [rule], Parameters = [new() { Name = "Limit", DefaultValue = TestOperand.Numeric(100) }] };
        var presenter = new ProtocolResultExplanation(definition, [new("Limit", TestParameterType.Number, TestOperand.Numeric(13.00000001), "V", ProtocolRunParameterSource.Override, null)]);
        Assert.That(presenter.Expected(rule.Target.Value), Is.EqualTo("13.00000001"));
        Assert.That(presenter.Actual(Sample(rule.Target, 13.00000001m, 21, 73) with { EnumRawValue = 5 }, rule.Target), Is.EqualTo("13.00000001"));
        Assert.That(presenter.Condition(rule.Target), Does.Contain("13.00000001").And.Not.Contain("100"));
        Assert.That(presenter.Matches(Sample(rule.Target, 13.00000001m, 21, 73), rule.Target), Is.True);
        Assert.That(presenter.Matches(Sample(rule.Target, 13m, 21, 73), rule.Target), Is.False);
    }

    [Test]
    public void ShortPulseAuditIsNotMistakenForAFailedTargetAssertion()
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var rule = Rule() with { HoldMilliseconds = TestOperand.Numeric(20) };
        var audit = new ProtocolTriggerAudit(Guid.NewGuid(), rule.Id, 1, ProtocolTriggerAuditKind.ShortPulse, "HOLD_SHORT_PULSE", 21, 21.01m, 21.01m, Source(73), Source(74));
        var explanation = Presenter(rule).For(audit);
        Assert.That(explanation.Conclusion, Does.Contain("保持 10 ms").And.Contain("消抖要求 20 ms").And.Contain("触发未确认"));
    }
}
