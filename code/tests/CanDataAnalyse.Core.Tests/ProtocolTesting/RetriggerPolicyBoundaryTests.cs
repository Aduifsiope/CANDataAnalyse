using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class RetriggerPolicyBoundaryTests
{
    private string directory = null!;

    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [Test]
    public async Task B16_IgnoreOverlapKeepsTheOriginalDeadlineAndAuditsTheNewTrigger()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01");
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[0].TriggerSeconds, Is.EqualTo(1m));
        Assert.That(results[0].DeadlineSeconds, Is.EqualTo(1.05m));
        Assert.That(results[0].ActualResponseMilliseconds, Is.EqualTo(40m));
        Assert.That(audits, Has.Count.EqualTo(1));
        Assert.That(audits[0].Kind, Is.EqualTo(ProtocolTriggerAuditKind.OverlapIgnored));
        Assert.That(audits[0].CandidateNumber, Is.EqualTo(2));
        Assert.That(audits[0].RelatedInstanceNumber, Is.EqualTo(1));
        Assert.That(audits[0].TriggerSeconds, Is.EqualTo(1.02m));
        Assert.That(audits[0].TriggerSource.FirstLine, Is.EqualTo(8));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(2));
        Assert.That(summary.Rules.Single().IgnoredCount, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().Passed, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
    }

    [Test]
    public async Task B16_RestartEndsTheOldInstanceAndUsesTheNewDeadline()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.06 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = TestRetriggerPolicy.Restart });
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Replaced));
        Assert.That(results[0].ReasonCode, Is.EqualTo("RESPONSE_REPLACED"));
        Assert.That(results[0].TriggerSeconds, Is.EqualTo(1m));
        Assert.That(results[0].DeadlineSeconds, Is.EqualTo(1.05m));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.02m));
        Assert.That(results[0].RelatedInstanceNumber, Is.EqualTo(2));
        Assert.That(results[0].CompletionSource!.FirstLine, Is.EqualTo(8));
        Assert.That(results[1].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[1].TriggerSeconds, Is.EqualTo(1.02m));
        Assert.That(results[1].DeadlineSeconds, Is.EqualTo(1.07m));
        Assert.That(results[1].ActualResponseMilliseconds, Is.EqualTo(40m));
        Assert.That(results[1].RelatedInstanceNumber, Is.EqualTo(1));
        Assert.That(audits, Is.Empty);
        Assert.That(summary.Rules.Single().ReplacedCount, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(2));
        Assert.That(summary.Rules.Single().Violations, Is.Zero);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
    }

    [TestCase("1.0199999", ProtocolAssertionVerdict.Pass, TestName = "B16_RestartResponseBeforeNewDeadline")]
    [TestCase("1.0200000", ProtocolAssertionVerdict.Pass, TestName = "B16_RestartResponseEqualsNewDeadline")]
    [TestCase("1.0200001", ProtocolAssertionVerdict.Violation, TestName = "B16_RestartResponseAfterNewDeadline")]
    public async Task RestartUsesAnInclusiveNewDeadline(string response, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.009 1 100 Rx d 1 00\n1.01 1 100 Rx d 1 01\n{response} 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = TestRetriggerPolicy.Restart, ResponseMilliseconds = TestOperand.Numeric(10) });
        var (_, results, _) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Replaced));
        Assert.That(results[1].Verdict, Is.EqualTo(verdict));
        Assert.That(results[1].TriggerSeconds, Is.EqualTo(1.01m));
        Assert.That(results[1].DeadlineSeconds, Is.EqualTo(1.02m));
        Assert.That(results[1].ObservationSeconds, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass
            ? decimal.Parse(response, System.Globalization.CultureInfo.InvariantCulture) : 1.02m));
    }

    [Test]
    public async Task B16_IgnoreNeverExtendsTheOldDeadlineForALateResponse()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.0500001 1 101 Rx d 1 01");
        var (summary, results, audits) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("RESPONSE_TIMEOUT"));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.05m));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
        Assert.That(audits, Has.Count.EqualTo(1));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap, TestName = "B16_IgnoreDoesNotAlterAnAlreadyPassedInstance")]
    [TestCase(TestRetriggerPolicy.Restart, TestName = "B16_RestartDoesNotAlterAnAlreadyPassedInstance")]
    public async Task TerminalPassIsNeverIgnoredOrReplaced(TestRetriggerPolicy policy)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.015 1 101 Rx d 1 01\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = policy });
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results.Select(r => r.Verdict), Is.All.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Select(r => r.ObservationSeconds), Is.EqualTo(new[] { 1.015m, 1.04m }));
        Assert.That(audits, Is.Empty);
        Assert.That(summary.Rules.Single().ReplacedCount, Is.Zero);
        Assert.That(summary.Rules.Single().IgnoredCount, Is.Zero);
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap, TestName = "B16_IgnoreDoesNotEraseAnOldTimeout")]
    [TestCase(TestRetriggerPolicy.Restart, TestName = "B16_RestartDoesNotEraseAnOldTimeout")]
    public async Task NewTriggerAfterOldDeadlinePreservesTheViolation(TestRetriggerPolicy policy)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.04 1 100 Rx d 1 00\n1.0500001 1 100 Rx d 1 01\n1.07 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = policy });
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.05m));
        Assert.That(results[1].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[1].TriggerSeconds, Is.EqualTo(1.0500001m));
        Assert.That(audits, Is.Empty);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
        Assert.That(summary.Rules.Single().ReplacedCount, Is.Zero);
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap, false, TestName = "B16_IgnoreTriggerPrecedesResponseAtOldDeadline")]
    [TestCase(TestRetriggerPolicy.IgnoreOverlap, true, TestName = "B16_IgnoreResponsePrecedesTriggerAtOldDeadline")]
    [TestCase(TestRetriggerPolicy.Restart, false, TestName = "B16_RestartTriggerPrecedesResponseAtOldDeadline")]
    [TestCase(TestRetriggerPolicy.Restart, true, TestName = "B16_RestartResponsePrecedesTriggerAtOldDeadline")]
    public async Task OriginalRecordOrderControlsOverlapAtTheOldDeadline(TestRetriggerPolicy policy, bool responseFirst)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.04 1 100 Rx d 1 00\n" +
            (responseFirst ? "1.05 1 101 Rx d 1 01\n1.05 1 100 Rx d 1 01" : "1.05 1 100 Rx d 1 01\n1.05 1 101 Rx d 1 01") +
            "\n1.06 1 101 Rx d 1 01", r => r with { RetriggerPolicy = policy });
        var (_, results, audits) = await Run(input);
        var ignored = policy == TestRetriggerPolicy.IgnoreOverlap && !responseFirst;
        Assert.That(results, Has.Count.EqualTo(ignored ? 1 : 2));
        Assert.That(results[0].Verdict, Is.EqualTo(!responseFirst && policy == TestRetriggerPolicy.Restart
            ? ProtocolAssertionVerdict.Replaced : ProtocolAssertionVerdict.Pass));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.05m));
        Assert.That(audits, Has.Count.EqualTo(ignored ? 1 : 0));
        if (!ignored)
        {
            Assert.That(results[1].TriggerSeconds, Is.EqualTo(1.05m));
            Assert.That(results[1].DeadlineSeconds, Is.EqualTo(1.1m));
            Assert.That(results[1].ObservationSeconds, Is.EqualTo(policy == TestRetriggerPolicy.Restart && !responseFirst ? 1.05m : 1.06m));
        }
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap, TestName = "B16_IgnoreZeroWindowStillHasSourceOrder")]
    [TestCase(TestRetriggerPolicy.Restart, TestName = "B16_RestartZeroWindowStillHasSourceOrder")]
    public async Task ZeroResponseWindowStillUsesDistinctSourceInstances(TestRetriggerPolicy policy)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.0 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.0 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = policy, ResponseMilliseconds = TestOperand.Numeric(0) });
        var (_, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(policy == TestRetriggerPolicy.IgnoreOverlap ? 1 : 2));
        Assert.That(results.Last().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Last().ActualResponseMilliseconds, Is.Zero);
        Assert.That(results[0].TriggerSource.FirstLine, Is.EqualTo(6));
        if (policy == TestRetriggerPolicy.Restart)
        {
            Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Replaced));
            Assert.That(results[1].TriggerSource.FirstLine, Is.EqualTo(8));
        }
        else Assert.That(audits.Single().TriggerSource.FirstLine, Is.EqualTo(8));
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap, TestName = "B16_IgnoreSameFrameResponseFinishesOldBeforeNewTrigger")]
    [TestCase(TestRetriggerPolicy.Restart, TestName = "B16_RestartSameFrameResponseFinishesOldBeforeNewTrigger")]
    public async Task SameFrameTargetIsObservedByOldInstanceBeforeNewTrigger(TestRetriggerPolicy policy)
    {
        var input = await CreateInput("0.99 1 100 Rx d 2 00 00\n1.0 1 100 Rx d 2 01 00\n1.01 1 100 Rx d 2 00 00\n1.02 1 100 Rx d 2 01 01\n1.03 1 100 Rx d 2 01 01",
            r => r with { RetriggerPolicy = policy, Target = r.Target with { Signal = new(256, CanFrameFormat.Standard, null, "Condition", "B", "") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
             SG_ B : 8|8@1+ (1,0) [0|255] "" ECU
            """);
        var (_, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results.Select(r => r.Verdict), Is.All.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(7));
        Assert.That(results[1].TriggerSource.FirstLine, Is.EqualTo(7));
        Assert.That(results[1].Target!.Source.FirstLine, Is.EqualTo(8));
        Assert.That(audits, Is.Empty);
    }

    [Test]
    public async Task B16_RepeatedIgnoredTriggersAllReferenceTheOriginalInstance()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.025 1 100 Rx d 1 00\n1.03 1 100 Rx d 1 01\n1.035 1 100 Rx d 1 00\n1.04 1 100 Rx d 1 01\n1.045 1 101 Rx d 1 01");
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1.05m));
        Assert.That(audits.Select(a => a.CandidateNumber), Is.EqualTo(new long[] { 2, 3, 4 }));
        Assert.That(audits.Select(a => a.RelatedInstanceNumber), Is.All.EqualTo(1));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(4));
        Assert.That(summary.Rules.Single().CandidateCount, Is.EqualTo(4));
        Assert.That(summary.Rules.Single().IgnoredCount, Is.EqualTo(3));
    }

    [Test]
    public async Task B16_RepeatedRestartsPreserveEveryReplacementLink()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.025 1 100 Rx d 1 00\n1.03 1 100 Rx d 1 01\n1.07 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = TestRetriggerPolicy.Restart });
        var (summary, results, _) = await Run(input);
        Assert.That(results.Select(r => r.Verdict), Is.EqualTo(new[] { ProtocolAssertionVerdict.Replaced, ProtocolAssertionVerdict.Replaced, ProtocolAssertionVerdict.Pass }));
        Assert.That(results.Select(r => r.RelatedInstanceNumber), Is.EqualTo(new long?[] { 2, 3, 2 }));
        Assert.That(results.Select(r => r.DeadlineSeconds), Is.EqualTo(new decimal?[] { 1.05m, 1.07m, 1.08m }));
        Assert.That(summary.Rules.Single().ReplacedCount, Is.EqualTo(2));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(3));
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap, false, ProtocolAssertionVerdict.NotApplicable)]
    [TestCase(TestRetriggerPolicy.IgnoreOverlap, true, ProtocolAssertionVerdict.Indeterminate)]
    [TestCase(TestRetriggerPolicy.Restart, false, ProtocolAssertionVerdict.NotApplicable)]
    [TestCase(TestRetriggerPolicy.Restart, true, ProtocolAssertionVerdict.Indeterminate)]
    public async Task NewInapplicableOrUnknownPreconditionDoesNotReplaceAnApplicableOldInstance(
        TestRetriggerPolicy policy, bool invalid, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n0.996 1 102 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n" +
            (invalid ? "1.015 1 102 Rx d 0" : "1.015 1 102 Rx d 1 00") + "\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = policy, Preconditions = [new() { Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", ""), Value = TestOperand.Numeric(1) }] });
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].InstanceNumber, Is.EqualTo(2));
        Assert.That(results[0].Verdict, Is.EqualTo(verdict));
        Assert.That(results[1].InstanceNumber, Is.EqualTo(1));
        Assert.That(results[1].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[1].DeadlineSeconds, Is.EqualTo(1.05m));
        Assert.That(audits, Is.Empty);
        Assert.That(summary.Rules.Single().ReplacedCount, Is.Zero);
        Assert.That(summary.Rules.Single().IgnoredCount, Is.Zero);
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap, TestResponseSatisfaction.ReceiveExpectedValue, ProtocolAssertionVerdict.Pass)]
    [TestCase(TestRetriggerPolicy.IgnoreOverlap, TestResponseSatisfaction.EnterExpectedValue, ProtocolAssertionVerdict.Violation)]
    [TestCase(TestRetriggerPolicy.Restart, TestResponseSatisfaction.ReceiveExpectedValue, ProtocolAssertionVerdict.Pass)]
    [TestCase(TestRetriggerPolicy.Restart, TestResponseSatisfaction.EnterExpectedValue, ProtocolAssertionVerdict.Violation)]
    public async Task RetriggerDoesNotTurnRepeatedExpectedValuesIntoTransitions(
        TestRetriggerPolicy policy, TestResponseSatisfaction mode, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01\n1.07 CAN 1 Status: active",
            r => r with { RetriggerPolicy = policy, ResponseSatisfaction = mode });
        var (_, results, _) = await Run(input);
        Assert.That(results.Last().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Last().ReasonCode, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? "RESPONSE_EXPECTED_RECEIVED" : "RESPONSE_TIMEOUT"));
        Assert.That(results.Last().ObservationSeconds, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? 1.04m : policy == TestRetriggerPolicy.Restart ? 1.07m : 1.05m));
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap)]
    [TestCase(TestRetriggerPolicy.Restart)]
    public async Task EnterModeCanUseAStillValidHistoricalNonmatchingBaseline(TestRetriggerPolicy policy)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = policy, ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue });
        var (_, results, _) = await Run(input);
        Assert.That(results.Last().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Last().ReasonCode, Is.EqualTo("RESPONSE_EXPECTED_ENTERED"));
        Assert.That(results.Last().TransitionBaseline!.SampleSeconds, Is.EqualTo(0.995m));
        Assert.That(results.Last().TransitionBaseline!.AgeMilliseconds, Is.EqualTo(45m));
        Assert.That(results.Last().TransitionBaseline!.Source.FirstLine, Is.EqualTo(5));
    }

    [TestCase(false, ProtocolAssertionVerdict.Indeterminate)]
    [TestCase(true, ProtocolAssertionVerdict.Pass)]
    public async Task RestartCannotReuseAnInvalidatedOldTransitionBaseline(bool rebuild, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.015 1 101 Rx d 0\n1.02 1 100 Rx d 1 01\n" +
            (rebuild ? "1.03 1 101 Rx d 1 00\n" : "") + "1.04 1 101 Rx d 1 01\n1.07 CAN 1 Status: active",
            r => r with { RetriggerPolicy = TestRetriggerPolicy.Restart, ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue });
        var (_, results, _) = await Run(input);
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Replaced));
        Assert.That(results[0].EvidenceGapSeconds, Is.EqualTo(1.015m));
        Assert.That(results.Last().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Last().EvidenceGapSeconds, Is.EqualTo(1.02m));
        if (rebuild) Assert.That(results.Last().TransitionBaseline!.Source.FirstLine, Is.EqualTo(10));
        else
        {
            Assert.That(results.Last().TransitionBaseline!.SampleSeconds, Is.EqualTo(1.04m));
            Assert.That(results.Last().TransitionBaseline!.NumericValue, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task B16_IgnoreOverlapRequiresAnAuditConsumerBeforeReplay()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01");
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () =>
            await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath), (_, _) => ValueTask.CompletedTask));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("RETRIGGER_AUDIT_CONSUMER_REQUIRED"));
    }

    [Test]
    public async Task B16_RestartIsAuditedThroughItsReplacementResultWithoutAnExtraConsumer()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = TestRetriggerPolicy.Restart });
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        Assert.That(results.Select(r => r.Verdict), Is.EqualTo(new[] { ProtocolAssertionVerdict.Replaced, ProtocolAssertionVerdict.Pass }));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap)]
    [TestCase(TestRetriggerPolicy.Restart)]
    public async Task RetriggerWithNonzeroHoldParameterIsRefused(TestRetriggerPolicy policy)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01",
            r => r with { RetriggerPolicy = policy, HoldMilliseconds = TestOperand.Reference("Debounce") });
        input.Definition = input.Definition with { Parameters = [new() { Name = "Debounce", Type = TestParameterType.Duration,
            Unit = "ms", DefaultValue = TestOperand.Numeric(20) }] };
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("RETRIGGER_HOLD_NOT_IMPLEMENTED"));
    }

    [Test]
    public async Task B16_IgnoreAuditFailureCannotPretendTheTriggerWasRetained()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01");
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (_, _) => ValueTask.CompletedTask, triggerAuditConsumer: (_, _) => throw new IOException("Synthetic ignored audit failure"));
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.Rules.Single().IgnoredCount, Is.Zero);
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().PendingCount, Is.EqualTo(1));
    }

    [Test]
    public async Task B16_ReplacementWriteFailureKeepsTheOldInstanceUncommitted()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = TestRetriggerPolicy.Restart });
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (_, _) => throw new IOException("Synthetic replacement result failure"));
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(summary.Rules.Single().ReplacedCount, Is.Zero);
        Assert.That(summary.Rules.Single().Passed, Is.Zero);
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().PendingCount, Is.EqualTo(1));
    }

    [Test]
    public async Task B16_CancelAfterIgnoredAuditPreservesItAndCancelsOnlyTheOldWait()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01");
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var audits = new List<ProtocolTriggerAudit>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; }, cancel.Token,
            (audit, _) => { audits.Add(audit); cancel.Cancel(); return ValueTask.CompletedTask; });
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(audits, Has.Count.EqualTo(1));
        Assert.That(results.Single().InstanceNumber, Is.EqualTo(1));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Canceled));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(2));
        Assert.That(summary.Rules.Single().IgnoredCount, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
    }

    [Test]
    public async Task B16_CancelAfterReplacementKeepsItAndCancelsTheNewWait()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = TestRetriggerPolicy.Restart });
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); if (result.Verdict == ProtocolAssertionVerdict.Replaced) cancel.Cancel(); return ValueTask.CompletedTask; }, cancel.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(results.Select(r => r.Verdict), Is.EqualTo(new[] { ProtocolAssertionVerdict.Replaced, ProtocolAssertionVerdict.Canceled }));
        Assert.That(results[1].InstanceNumber, Is.EqualTo(2));
        Assert.That(summary.Rules.Single().ReplacedCount, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(2));
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap)]
    [TestCase(TestRetriggerPolicy.Restart)]
    public async Task IgnoreOrReplacementCanOperateAtTheSharedPendingCapacityLimit(TestRetriggerPolicy policy)
    {
        var frames = new System.Text.StringBuilder("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n0.997 1 102 Rx d 1 00\n1.0 1 100 Rx d 1 01\n");
        for (var i = 0; i < 1023; i++)
        {
            var time = 1.001m + i * 0.00002m;
            frames.Append(time.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" 1 102 Rx d 1 01\n");
            frames.Append((time + 0.00001m).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" 1 102 Rx d 1 00\n");
        }
        frames.Append("1.025 1 100 Rx d 1 00\n1.026 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01");
        var input = await CreateInput(frames.ToString(), r => r with { RetriggerPolicy = policy });
        var retrigger = input.Definition.Rules.Single();
        var independent = retrigger with { Id = Guid.NewGuid(), Name = "Independent capacity load", RetriggerPolicy = TestRetriggerPolicy.Independent,
            Trigger = retrigger.Trigger with { Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", "") } };
        input.Definition = input.Definition with { Rules = [independent, retrigger] };
        var (summary, results, audits) = await Run(input);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(summary.InputIssues, Is.Empty);
        Assert.That(summary.Rules.Single(r => r.RuleId == independent.Id).Passed, Is.EqualTo(1023));
        var ownResults = results.Where(r => r.RuleId == retrigger.Id).ToArray();
        Assert.That(ownResults, Has.Length.EqualTo(policy == TestRetriggerPolicy.IgnoreOverlap ? 1 : 2));
        Assert.That(ownResults.Last().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(ownResults.Last().TriggerSeconds, Is.EqualTo(policy == TestRetriggerPolicy.IgnoreOverlap ? 1m : 1.026m));
        Assert.That(audits, Has.Count.EqualTo(policy == TestRetriggerPolicy.IgnoreOverlap ? 1 : 0));
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap)]
    [TestCase(TestRetriggerPolicy.Restart)]
    public async Task EnumResponseUsesRawValueAfterRetrigger(TestRetriggerPolicy policy)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = policy, Target = r.Target with { Value = TestOperand.Enum(1, "On") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (2,10) [10|520] "" ECU
            VAL_ 257 B 0 "Off" 1 "On";
            """);
        var (_, results, _) = await Run(input);
        Assert.That(results.Last().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Last().Target!.EnumRawValue, Is.EqualTo(1));
        Assert.That(results.Last().Target!.NumericValue, Is.EqualTo(12));
        Assert.That(results.Last().InitialTarget!.EnumRawValue, Is.Zero);
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap, ProtocolAssertionVerdict.Violation)]
    [TestCase(TestRetriggerPolicy.Restart, ProtocolAssertionVerdict.Pass)]
    public async Task CsvUsesTheSameRetriggerPolicyAndRetainsItsOwnRecordReferences(TestRetriggerPolicy policy, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("", r => r with { RetriggerPolicy = policy });
        var csv = Path.Combine(directory, "retrigger.csv");
        await File.WriteAllTextAsync(csv, "0.99,100,1,00\n0.995,101,1,00\n1.0,100,1,01\n1.01,100,1,00\n1.02,100,1,01\n1.06,101,1,01\n");
        var template = new CsvTemplate("Synthetic retrigger", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4), CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
        var results = new List<ProtocolAssertionResult>();
        var audits = new List<ProtocolTriggerAudit>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(csv, template),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; },
            triggerAuditConsumer: (audit, _) => { audits.Add(audit); return ValueTask.CompletedTask; });
        Assert.That(results.Last().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Last().TriggerSource.FilePath, Is.EqualTo(csv));
        Assert.That(summary.CsvTemplateSnapshotHash, Has.Length.EqualTo(64));
        if (policy == TestRetriggerPolicy.IgnoreOverlap)
        {
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.05m));
            Assert.That(audits.Single().TriggerSource.FirstLine, Is.EqualTo(5));
        }
        else
        {
            Assert.That(results[0].CompletionSource!.FirstLine, Is.EqualTo(5));
            Assert.That(results[1].TriggerSource.FirstLine, Is.EqualTo(5));
            Assert.That(results[1].Target!.Source.FirstLine, Is.EqualTo(6));
        }
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap, "1.12", "1.095")]
    [TestCase(TestRetriggerPolicy.Restart, "1.22", "1.1")]
    public async Task RetriggerCannotTurnExpiredTargetEvidenceIntoATimeoutViolation(TestRetriggerPolicy policy, string end, string gap)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.09 1 100 Rx d 1 00\n1.1 1 100 Rx d 1 01\n{end} CAN 1 Status: active",
            r => r with { RetriggerPolicy = policy, ResponseMilliseconds = TestOperand.Numeric(120) });
        var (summary, results, _) = await Run(input);
        Assert.That(results.Last().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Last().ReasonCode, Is.EqualTo("RESPONSE_EVIDENCE_GAP"));
        Assert.That(results.Last().EvidenceGapSeconds, Is.EqualTo(decimal.Parse(gap, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(summary.Rules.Single().Violations, Is.Zero);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
    }

    [Test]
    public async Task B16_CancelDuringIgnoredAuditStillRetainsTheTriggerDuringClose()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01");
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var audits = new List<ProtocolTriggerAudit>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; }, cancel.Token,
            (audit, token) =>
            {
                if (token.CanBeCanceled) { cancel.Cancel(); token.ThrowIfCancellationRequested(); }
                audits.Add(audit);
                return ValueTask.CompletedTask;
            });
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(audits, Has.Count.EqualTo(1));
        Assert.That(audits.Single().CandidateNumber, Is.EqualTo(2));
        Assert.That(audits.Single().RelatedInstanceNumber, Is.EqualTo(1));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Canceled));
        Assert.That(summary.Rules.Single().IgnoredCount, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().CandidateCount, Is.EqualTo(2));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(2));
    }

    [Test]
    public async Task B16_CancelDuringReplacementStillRetainsTheNewInstanceDuringClose()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = TestRetriggerPolicy.Restart });
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, token) =>
            {
                if (result.Verdict == ProtocolAssertionVerdict.Replaced && token.CanBeCanceled)
                { cancel.Cancel(); token.ThrowIfCancellationRequested(); }
                results.Add(result);
                return ValueTask.CompletedTask;
            }, cancel.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(results.Select(r => r.Verdict), Is.EqualTo(new[] { ProtocolAssertionVerdict.Replaced, ProtocolAssertionVerdict.Canceled }));
        Assert.That(results[0].RelatedInstanceNumber, Is.EqualTo(2));
        Assert.That(results[1].RelatedInstanceNumber, Is.EqualTo(1));
        Assert.That(results[1].TriggerSource.FirstLine, Is.EqualTo(8));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(2));
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap, false)]
    [TestCase(TestRetriggerPolicy.IgnoreOverlap, true)]
    [TestCase(TestRetriggerPolicy.Restart, false)]
    [TestCase(TestRetriggerPolicy.Restart, true)]
    public async Task CancelDuringTerminalResponseWriteCannotReplaceTheComputedOutcome(TestRetriggerPolicy policy, bool bad)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n" +
            (bad ? "1.06 1 101 Rx d 1 00\n1.07 CAN 1 Status: active" : "1.04 1 101 Rx d 1 01"), r => r with { RetriggerPolicy = policy });
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, token) =>
            {
                if (result.Verdict is ProtocolAssertionVerdict.Pass or ProtocolAssertionVerdict.Violation && token.CanBeCanceled)
                { cancel.Cancel(); token.ThrowIfCancellationRequested(); }
                results.Add(result);
                return ValueTask.CompletedTask;
            }, cancel.Token, (_, _) => ValueTask.CompletedTask);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(results.Last().Verdict, Is.EqualTo(bad ? ProtocolAssertionVerdict.Violation : ProtocolAssertionVerdict.Pass));
        Assert.That(summary.Rules.Single().CanceledCount, Is.Zero);
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
        Assert.That(summary.Verdict, Is.EqualTo(bad ? ProtocolRunVerdict.Fail : ProtocolRunVerdict.Partial));
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap)]
    [TestCase(TestRetriggerPolicy.Restart)]
    public async Task FailedRetriggerCloseCannotBeReportedAsASuccessfulCancellation(TestRetriggerPolicy policy)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01",
            r => r with { RetriggerPolicy = policy });
        using var cancel = new CancellationTokenSource();
        ValueTask Fail(CancellationToken token)
        {
            if (token.CanBeCanceled) { cancel.Cancel(); token.ThrowIfCancellationRequested(); }
            throw new IOException("Synthetic failed non-cancelable close");
        }
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, token) => policy == TestRetriggerPolicy.Restart && result.Verdict == ProtocolAssertionVerdict.Replaced
                ? Fail(token) : ValueTask.CompletedTask, cancel.Token,
            (_, token) => policy == TestRetriggerPolicy.IgnoreOverlap ? Fail(token) : ValueTask.CompletedTask);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("RESULT_CONSUMER_FAILED"));
        Assert.That(summary.Rules.Single().IgnoredCount, Is.Zero);
        Assert.That(summary.Rules.Single().ReplacedCount, Is.Zero);
        Assert.That(summary.Rules.Single().PendingCount, Is.EqualTo(1));
    }

    private static async Task<(ProtocolRunSummary Summary, List<ProtocolAssertionResult> Results, List<ProtocolTriggerAudit> Audits)> Run(
        (TestCaseDefinition Definition, string DbcPath, string LogPath) input)
    {
        var results = new List<ProtocolAssertionResult>();
        var audits = new List<ProtocolTriggerAudit>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; },
            triggerAuditConsumer: (audit, _) => { audits.Add(audit); return ValueTask.CompletedTask; });
        foreach (var rule in summary.Rules)
            Assert.That(rule.TriggerCount, Is.EqualTo(rule.Passed + rule.Violations + rule.Indeterminate + rule.NotApplicable +
                rule.CanceledCount + rule.IgnoredCount + rule.ReplacedCount + rule.PendingCount), "Retrigger accounting must balance.");
        return (summary, results, audits);
    }

    private async Task<(TestCaseDefinition Definition, string DbcPath, string LogPath)> CreateInput(string frames,
        Func<TestRuleDefinition, TestRuleDefinition>? change = null, string? dbc = null)
    {
        var dbcPath = Path.Combine(directory, "retrigger.dbc");
        await File.WriteAllTextAsync(dbcPath, dbc ?? """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var logPath = Path.Combine(directory, "retrigger.asc");
        await File.WriteAllTextAsync(logPath, "date Mon Oct 12 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" + frames);
        var rule = new TestRuleDefinition
        {
            Name = "Independent retrigger boundary",
            Trigger = new() { Signal = new(256, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
            Target = new() { Signal = new(257, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) },
            AssertionMode = TestAssertionMode.TimedResponse, ResponseMilliseconds = TestOperand.Numeric(50),
            ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue, RetriggerPolicy = TestRetriggerPolicy.IgnoreOverlap
        };
        return (new() { Name = "Synthetic retrigger boundary",
            Dbc = new("retrigger.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbcPath))),
            Rules = [change?.Invoke(rule) ?? rule] }, dbcPath, logPath);
    }
}
