using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class TemporalProtocolBoundaryTests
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
    public async Task B09_HoldConfirmationKeepsOriginalImmediateTimeAndTarget()
    {
        var input = await CreateInput("0.95 1 100 Rx d 1 00\n0.97 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.02 CAN 1 Status: active",
            r => r with { HoldMilliseconds = TestOperand.Numeric(20) });
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; },
            triggerAuditConsumer: (_, _) => ValueTask.CompletedTask);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m));
        Assert.That(results.Single().HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(results.Single().Target!.SampleSeconds, Is.EqualTo(0.97m));
        Assert.That(results.Single().Target!.AgeMilliseconds, Is.EqualTo(30m));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
    }

    [TestCase("1.0199999", false, "19.9999", TestName = "B09_PulseBeforeHoldBoundary")]
    [TestCase("1.0200000", true, "20", TestName = "B09_PulseExactlyHoldBoundary")]
    [TestCase("1.0200001", true, "20.0001", TestName = "B09_PulseAfterHoldBoundary")]
    public async Task HoldPulseBoundaryIsIndependentlyAudited(string exit, bool confirmed, string duration)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n{exit} 1 100 Rx d 1 00",
            r => r with { HoldMilliseconds = TestOperand.Numeric(20) });
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(confirmed ? 1 : 0));
        Assert.That(audits, Has.Count.EqualTo(confirmed ? 0 : 1));
        Assert.That(summary.Verdict, Is.EqualTo(confirmed ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.NoEffectiveVerdict));
        Assert.That(summary.Rules.Single().ShortPulseCount, Is.EqualTo(confirmed ? 0 : 1));
        if (confirmed) Assert.That(results.Single().HoldConfirmationSeconds, Is.EqualTo(1.02m));
        else
        {
            Assert.That(audits.Single().Kind, Is.EqualTo(ProtocolTriggerAuditKind.ShortPulse));
            Assert.That(audits.Single().DurationMilliseconds,
                Is.EqualTo(decimal.Parse(duration, System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(audits.Single().TriggerSource.FirstLine, Is.EqualTo(6));
            Assert.That(audits.Single().EndSource!.FirstLine, Is.EqualTo(7));
        }
    }

    [TestCase(100, "1.1000000", true, TestName = "B10_HoldExactlyTriggerValidity")]
    [TestCase(100.0001, "1.1000001", false, TestName = "B10_HoldBeyondTriggerValidity")]
    public async Task HoldingCannotBridgeExpiredTrigger(double hold, string observation, bool confirmed)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n{observation} 1 100 Rx d 1 01",
            r => r with { HoldMilliseconds = TestOperand.Numeric(hold) });
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(confirmed ? 1 : 0));
        Assert.That(summary.Verdict, Is.EqualTo(confirmed ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Indeterminate));
        if (!confirmed)
        {
            Assert.That(audits.Single().Kind, Is.EqualTo(ProtocolTriggerAuditKind.HoldIndeterminate));
            Assert.That(audits.Single().ReasonCode, Is.EqualTo("HOLD_TRIGGER_EXPIRED"));
            Assert.That(audits.Single().EndSeconds, Is.EqualTo(1.1m));
            Assert.That(summary.Rules.Single().TriggerCount, Is.Zero);
            Assert.That(summary.Rules.Single().IndeterminateCandidateCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task B10_InvalidTriggerDuringHoldProducesNoTargetAssertion()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 0\n1.02 1 100 Rx d 1 01",
            r => r with { HoldMilliseconds = TestOperand.Numeric(20) });
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Is.Empty);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(audits.Single().ReasonCode, Is.EqualTo("HOLD_TRIGGER_INVALID"));
    }

    [Test]
    public async Task B09_InputEndsBeforeHoldConfirmation()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.0199999 CAN 1 Status: active",
            r => r with { HoldMilliseconds = TestOperand.Numeric(20) });
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Is.Empty);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(audits.Single().ReasonCode, Is.EqualTo("HOLD_INPUT_ENDED"));
        Assert.That(audits.Single().DurationMilliseconds, Is.EqualTo(19.9999m));
    }

    [TestCase("00", "01", ProtocolAssertionVerdict.NotApplicable, TestName = "B11_HoldCannotReplaceFalsePreconditionAtT0")]
    [TestCase("01", "00", ProtocolAssertionVerdict.Pass, TestName = "B11_HoldCannotReplaceTruePreconditionAtT0")]
    public async Task HoldingFreezesPreconditionsAtOriginalEntry(string before, string after, ProtocolAssertionVerdict expected)
    {
        var input = await CreateInput($"0.98 1 100 Rx d 1 00\n0.99 1 102 Rx d 1 {before}\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 102 Rx d 1 {after}\n1.02 CAN 1 Status: active",
            r => r with { HoldMilliseconds = TestOperand.Numeric(20), Preconditions = [new()
            { Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", ""), Value = TestOperand.Numeric(1) }] });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().Preconditions.Single()!.SampleSeconds, Is.EqualTo(0.99m));
        Assert.That(results.Single().Preconditions.Single()!.AgeMilliseconds, Is.EqualTo(10m));
    }

    [Test]
    public async Task B12_ReceivedExpectedValueWithinWindowUsesRealTargetFrame()
    {
        var input = await CreateInput("0.95 1 100 Rx d 1 00\n0.97 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.04 2 101 Tx d 1 01", ResponseRule);
        var (summary, results, _) = await Run(input);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.04m));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1.05m));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(7));
    }

    [TestCase("1.0499999", ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", TestResponseSatisfaction.ReceiveExpectedValue, TestName = "B12_ResponseBeforeDeadline")]
    [TestCase("1.0500000", ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", TestResponseSatisfaction.ReceiveExpectedValue, TestName = "B12_ResponseExactlyDeadline")]
    [TestCase("1.0500001", ProtocolAssertionVerdict.Violation, "RESPONSE_TIMEOUT", TestResponseSatisfaction.ReceiveExpectedValue, TestName = "B12_ResponseAfterDeadline")]
    [TestCase("1.0499999", ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_ENTERED", TestResponseSatisfaction.EnterExpectedValue, TestName = "B12_EnteredBeforeDeadline")]
    [TestCase("1.0500000", ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_ENTERED", TestResponseSatisfaction.EnterExpectedValue, TestName = "B12_EnteredExactlyDeadline")]
    [TestCase("1.0500001", ProtocolAssertionVerdict.Violation, "RESPONSE_TIMEOUT", TestResponseSatisfaction.EnterExpectedValue, TestName = "B12_EnteredAfterDeadline")]
    public async Task InclusiveDeadlineUsesIndependentTargetFrames(string responseTime, ProtocolAssertionVerdict expected, string reason, TestResponseSatisfaction satisfaction)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n{responseTime} 1 101 Rx d 1 01",
            r => ResponseRule(r) with { ResponseSatisfaction = satisfaction });
        var (summary, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().ReasonCode, Is.EqualTo(reason));
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1.05m));
        Assert.That(summary.Verdict, Is.EqualTo(expected == ProtocolAssertionVerdict.Pass ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Fail));
        if (expected == ProtocolAssertionVerdict.Pass) Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(7));
        else Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
    }

    [TestCase(false, ProtocolAssertionVerdict.Violation, TestName = "B13_ZeroWindowTargetBeforeTrigger")]
    [TestCase(true, ProtocolAssertionVerdict.Pass, TestName = "B13_ZeroWindowTargetAfterTrigger")]
    public async Task ZeroWindowDoesNotReorderEqualTimeRecords(bool targetAfter, ProtocolAssertionVerdict expected)
    {
        var target = "1.0 2 101 Tx d 1 01";
        var trigger = "1.0 1 100 Rx d 1 01";
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n" + (targetAfter ? trigger + "\n" + target : target + "\n" + trigger),
            r => ResponseRule(r) with { ResponseMilliseconds = TestOperand.Numeric(0) });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1m));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1m));
        if (targetAfter) Assert.That(results.Single().ActualResponseMilliseconds, Is.Zero);
    }

    [TestCase("1.0499999", ProtocolAssertionVerdict.Indeterminate, "RESPONSE_INPUT_ENDED", TestName = "B19_EofBeforeDeadline")]
    [TestCase("1.0500000", ProtocolAssertionVerdict.Violation, "RESPONSE_TIMEOUT", TestName = "B19_EofExactlyDeadline")]
    [TestCase("1.0500001", ProtocolAssertionVerdict.Violation, "RESPONSE_TIMEOUT", TestName = "B19_EofAfterDeadline")]
    public async Task EofCoverageCannotInventFutureFailure(string end, ProtocolAssertionVerdict expected, string reason)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n{end} CAN 1 Status: active", ResponseRule);
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().ReasonCode, Is.EqualTo(reason));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1.05m));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(expected == ProtocolAssertionVerdict.Violation
            ? 1.05m : decimal.Parse(end, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Test]
    public async Task B15_ResponseDuringHoldIsPreservedUntilConfirmation()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 CAN 1 Status: active",
            r => ResponseRule(r) with { HoldMilliseconds = TestOperand.Numeric(20) });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.01m));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.EqualTo(10m));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(7));
    }

    [Test]
    public async Task B15_EarlyResponseDoesNotTurnAShortPulseIntoAnAssertion()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.015 1 100 Rx d 1 00",
            r => ResponseRule(r) with { HoldMilliseconds = TestOperand.Numeric(20) });
        var (summary, results, audits) = await Run(input);
        Assert.That(results, Is.Empty);
        Assert.That(audits.Single().Kind, Is.EqualTo(ProtocolTriggerAuditKind.ShortPulse));
        Assert.That(summary.Rules.Single().TriggerCount, Is.Zero);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.NoEffectiveVerdict));
    }

    [Test]
    public async Task B15_HoldCannotMoveTheOriginalResponseDeadline()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.015 1 101 Rx d 1 01\n1.02 CAN 1 Status: active",
            r => ResponseRule(r) with { HoldMilliseconds = TestOperand.Numeric(20), ResponseMilliseconds = TestOperand.Numeric(10) });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1.01m));
        Assert.That(results.Single().HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.01m));
    }

    [Test]
    public async Task B20_RecoveredBadTargetCannotEraseAnUnknownInterval()
    {
        var input = await CreateInput("0.99 1 101 Rx d 1 00\n0.995 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 CAN 1 Status: active\n1.04 1 101 Rx d 1 00\n1.05 CAN 1 Status: active",
            r => ResponseRule(r) with { Target = r.Target with { DataValidity = new()
            { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 10 } } });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("RESPONSE_EVIDENCE_GAP"));
        Assert.That(results.Single().EvidenceGapSeconds, Is.EqualTo(1m));
        Assert.That(results.Single().EvidenceGapSource!.FirstLine, Is.EqualTo(7));
    }

    [Test]
    public async Task B12_RealExpectedResponseCanProveSuccessAfterMissingHistory()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01", ResponseRule);
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.EqualTo(40m));
        Assert.That(results.Single().Target!.AgeMilliseconds, Is.Zero);
    }

    [TestCase("1.0999999", true, TestName = "B10_TriggerRefreshBeforeExpiryDuringHold")]
    [TestCase("1.1000000", true, TestName = "B10_TriggerRefreshAtExpiryDuringHold")]
    [TestCase("1.1000001", false, TestName = "B10_TriggerRefreshAfterExpiryDuringHold")]
    public async Task RefreshAtValidityBoundaryCannotBackfillAnExpiredHold(string refresh, bool confirmed)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n{refresh} 1 100 Rx d 1 01\n1.15 CAN 1 Status: active",
            r => r with { HoldMilliseconds = TestOperand.Numeric(150) });
        var (_, results, audits) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(confirmed ? 1 : 0));
        if (confirmed) Assert.That(results.Single().HoldConfirmationSeconds, Is.EqualTo(1.15m));
        else Assert.That(audits.Single().ReasonCode, Is.EqualTo("HOLD_TRIGGER_EXPIRED"));
    }

    [Test]
    public async Task B16_IndependentTriggersCanShareOneRealResponse()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01", ResponseRule);
        var (summary, results, _) = await Run(input);
        Assert.That(results.Select(r => r.TriggerSeconds), Is.EqualTo(new[] { 1m, 1.02m }));
        Assert.That(results.Select(r => r.ActualResponseMilliseconds), Is.EqualTo(new decimal?[] { 40m, 20m }));
        Assert.That(results.All(r => r.Verdict == ProtocolAssertionVerdict.Pass), Is.True);
        Assert.That(results.Select(r => r.Target!.Source.FirstLine), Is.EqualTo(new long[] { 9, 9 }));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(2));
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
    }

    [TestCase("1.05", 10)]
    [TestCase("1.07", 11)]
    public async Task B16_TwoEntriesEachConfirmedFor20msCreateTwoIndependentChecks(string responseTime, int responseLine)
    {
        var response = $"{responseTime} 1 101 Rx d 1 01\n";
        var frames = "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 01\n1.03 1 100 Rx d 1 00\n1.04 1 100 Rx d 1 01\n" +
            (responseTime == "1.05" ? response : "") + "1.06 1 100 Rx d 1 01\n" + (responseTime == "1.07" ? response : "");
        var input = await CreateInput(frames, rule => ResponseRule(rule) with
        { HoldMilliseconds = TestOperand.Numeric(20), ResponseMilliseconds = TestOperand.Numeric(100) });
        var (summary, results, audits) = await Run(input);
        Assert.That(results.Select(result => result.InstanceNumber), Is.EqualTo(new long[] { 1, 2 }));
        Assert.That(results.Select(result => result.TriggerSeconds), Is.EqualTo(new[] { 1m, 1.04m }));
        Assert.That(results.Select(result => result.HoldConfirmationSeconds), Is.EqualTo(new decimal?[] { 1.02m, 1.06m }));
        Assert.That(results.Select(result => result.DeadlineSeconds), Is.EqualTo(new decimal?[] { 1.1m, 1.14m }));
        Assert.That(results.All(result => result.Verdict == ProtocolAssertionVerdict.Pass), Is.True);
        Assert.That(results.Select(result => result.Target!.Source.FirstLine), Is.EqualTo(new long[] { responseLine, responseLine }));
        Assert.That(audits, Is.Empty, "Independent confirmed triggers must not be ignored or replace one another.");
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(2)); Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
    }

    [Test]
    public async Task B14_ReceiveExpectedAcceptsARealRepeatedValueAfterTrigger()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01", ResponseRule);
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(7));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.EqualTo(10m));
    }

    [TestCase(false, false, TestName = "B20_CancelPendingResponsePreservesOtherTerminalPass")]
    [TestCase(true, false, TestName = "B20_CancelPendingHoldPreservesOtherTerminalPass")]
    [TestCase(false, true, TestName = "B20_CancelPendingResponsePreservesOtherTerminalViolation")]
    [TestCase(true, true, TestName = "B20_CancelPendingHoldPreservesOtherTerminalViolation")]
    public async Task CancelClosesPendingWorkWithoutCancelingTerminalResults(bool holding, bool violation)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 CAN 1 Status: active",
            r => holding ? r with { HoldMilliseconds = TestOperand.Numeric(20) } : ResponseRule(r));
        var original = input.Definition.Rules.Single();
        var notifier = original with { Id = Guid.NewGuid(), Name = "Cancellation notifier", AssertionMode = TestAssertionMode.ImmediateState,
            HoldMilliseconds = TestOperand.Numeric(0), ResponseMilliseconds = null, ResponseSatisfaction = null, RetriggerPolicy = null,
            Target = original.Target with { Value = TestOperand.Numeric(violation ? 1 : 0) } };
        input.Definition = input.Definition with { Rules = [original, notifier] };
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var audits = new List<ProtocolTriggerAudit>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); if (result.RuleId == notifier.Id) cancel.Cancel(); return ValueTask.CompletedTask; }, cancel.Token,
            (audit, _) => { audits.Add(audit); return ValueTask.CompletedTask; });
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(summary.Verdict, Is.EqualTo(violation ? ProtocolRunVerdict.Fail : ProtocolRunVerdict.Partial));
        Assert.That(results.Single(r => r.RuleId == notifier.Id).Verdict, Is.EqualTo(violation ? ProtocolAssertionVerdict.Violation : ProtocolAssertionVerdict.Pass));
        Assert.That(summary.Rules.Single(r => r.RuleId == notifier.Id).Verdict, Is.EqualTo(violation ? ProtocolRuleVerdict.Fail : ProtocolRuleVerdict.Pass));
        Assert.That(summary.Rules.Single(r => r.RuleId == original.Id).PendingCount, Is.Zero);
        Assert.That(summary.Rules.Single(r => r.RuleId == original.Id).CanceledCount, Is.EqualTo(1));
        if (holding)
        {
            Assert.That(results.Any(r => r.RuleId == original.Id), Is.False);
            Assert.That(audits.Single().Kind, Is.EqualTo(ProtocolTriggerAuditKind.HoldCanceled));
        }
        else Assert.That(results.Single(r => r.RuleId == original.Id).Verdict, Is.EqualTo(ProtocolAssertionVerdict.Canceled));
    }

    [TestCase(1024, ProtocolRunEndReason.Completed, TestName = "B26_PendingInstancesExactlyAtCapacity")]
    [TestCase(1025, ProtocolRunEndReason.ResourceLimit, TestName = "B26_PendingInstancesBeyondCapacity")]
    public async Task InstanceCapacityNeverDropsPendingAssertionsToClaimPass(int triggers, ProtocolRunEndReason end)
    {
        var frames = new System.Text.StringBuilder("0.9999 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 00\n");
        for (var i = 0; i < triggers; i++)
        {
            var time = 1m + (2 * i + 1) / 100000m;
            frames.Append(System.Globalization.CultureInfo.InvariantCulture, $"{time} 1 100 Rx d 1 01\n{time + 0.00001m} 1 100 Rx d 1 00\n");
        }
        var input = await CreateInput(frames.ToString(), ResponseRule);
        var (summary, results, _) = await Run(input);
        Assert.That(summary.EndReason, Is.EqualTo(end));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(results, Has.Count.EqualTo(1024));
        Assert.That(results.All(r => r.Verdict == ProtocolAssertionVerdict.Indeterminate), Is.True);
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1024));
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
        if (end == ProtocolRunEndReason.ResourceLimit)
        {
            Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("PENDING_INSTANCE_RESOURCE_LIMIT"));
            Assert.That(summary.InputIssues.Single().Source!.FirstLine, Is.EqualTo(2054));
        }
    }

    [Test]
    public async Task B26_HoldRequiresAnAuditSinkBeforeExecution()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01", r => r with { HoldMilliseconds = TestOperand.Numeric(20) });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () =>
            await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath), (_, _) => ValueTask.CompletedTask));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("TRIGGER_AUDIT_CONSUMER_REQUIRED"));
    }

    [Test]
    public async Task B26_AuditWriterFailureIsNotAShortPulseOrDeviceViolation()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00",
            r => r with { HoldMilliseconds = TestOperand.Numeric(20) });
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath), (_, _) => ValueTask.CompletedTask,
            triggerAuditConsumer: (_, _) => throw new IOException("Synthetic audit failure"));
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.Rules.Single().ShortPulseCount, Is.Zero);
        Assert.That(summary.Rules.Single().Violations, Is.Zero);
    }

    [Test]
    public async Task B12_ConfirmedTriggerDoesNotRequireMoreTriggerFramesWhileWaitingForResponse()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.15 1 101 Rx d 1 01",
            r => ResponseRule(r) with { ResponseMilliseconds = TestOperand.Numeric(200) });
        var (summary, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.EqualTo(150m));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
    }

    [Test]
    public async Task B13_SameFrameTargetIsNotANewResponse()
    {
        var input = await CreateInput("0.99 1 100 Rx d 2 00 00\n1.0 1 100 Rx d 2 01 01",
            r => ResponseRule(r) with { ResponseMilliseconds = TestOperand.Numeric(0),
                Target = r.Target with { Signal = new(256, CanFrameFormat.Standard, null, "Condition", "B", "") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
             SG_ B : 8|8@1+ (1,0) [0|255] "" ECU
            """);
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("RESPONSE_TIMEOUT"));
    }

    [TestCase("1.05 1 101 Rx d 1 00", TestName = "B12_DeadlineDoesNotCloseAfterFirstTargetAtSameTime")]
    [TestCase("1.05 CAN 1 Status: active", TestName = "B12_DeadlineDoesNotCloseAfterFirstInternalEventAtSameTime")]
    public async Task AllEqualDeadlineRecordsAreConsumedBeforeTimeout(string earlier)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n" + earlier + "\n1.05 1 101 Rx d 1 01", ResponseRule);
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(8));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.EqualTo(50m));
    }

    [Test]
    public async Task B20_InvalidTargetThenBadRecoveryLeavesAnEvidenceGap()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 0\n1.04 1 101 Rx d 1 00\n1.05 CAN 1 Status: active", ResponseRule);
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("RESPONSE_EVIDENCE_GAP"));
        Assert.That(results.Single().EvidenceGapSeconds, Is.EqualTo(1.01m));
        Assert.That(results.Single().EvidenceGapSource!.FirstLine, Is.EqualTo(7));
    }

    [TestCase(false, TestName = "B09_HoldDurationBelowRepresentableSecondsIsRefused")]
    [TestCase(true, TestName = "B12_ResponseDurationBelowRepresentableSecondsIsRefused")]
    public async Task DurationPrecisionDoesNotSilentlyBecomeZero(bool response)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01", r => response
            ? ResponseRule(r) with { ResponseMilliseconds = TestOperand.Numeric(1e-26) }
            : r with { HoldMilliseconds = TestOperand.Numeric(1e-26) });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("DURATION_PRECISION_UNSUPPORTED"));
    }

    [Test]
    public async Task B09_DeadlineAdditionCannotRoundAwayATinyHold()
    {
        var input = await CreateInput("7.95 1 100 Rx d 1 00\n7.97 1 101 Rx d 1 01\n8.0 1 100 Rx d 1 01",
            r => r with { HoldMilliseconds = TestOperand.Numeric(1e-25) });
        var (summary, results, _) = await Run(input);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("EVENT_TIME_PRECISION_UNSUPPORTED"));
        Assert.That(results, Is.Empty);
    }

    [Test]
    public async Task B14_EnterExpectedCanUseAFreshPreTriggerBaseline()
    {
        var input = await CreateInput("0.98 1 100 Rx d 1 00\n0.99 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 1 101 Rx d 1 01",
            r => ResponseRule(r) with { ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue });
        var (summary, results, _) = await Run(input);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().ResponseSatisfaction, Is.EqualTo(TestResponseSatisfaction.EnterExpectedValue));
        Assert.That(results.Single().Target!.SampleSeconds, Is.EqualTo(1.02m));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.EqualTo(20m));
        Assert.That(results.Single().TransitionBaseline!.SampleSeconds, Is.EqualTo(0.99m));
        Assert.That(results.Single().TransitionBaseline!.AgeMilliseconds, Is.EqualTo(30m));
        Assert.That(results.Single().TransitionBaseline!.Source.FirstLine, Is.EqualTo(5));
    }

    [Test]
    public async Task B14_EnterExpectedDoesNotAcceptAnAlreadyTrueRepeatedValue()
    {
        var input = await CreateInput("0.98 1 100 Rx d 1 00\n0.99 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.02 1 101 Rx d 1 01\n1.05 CAN 1 Status: active",
            r => ResponseRule(r) with { ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("RESPONSE_TIMEOUT"));
        Assert.That(results.Single().TransitionBaseline!.NumericValue, Is.EqualTo(1m));
    }

    [Test]
    public async Task B14_EnterExpectedCannotInventAMissingBaseline()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.05 CAN 1 Status: active",
            r => ResponseRule(r) with { ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("RESPONSE_EVIDENCE_GAP"));
        Assert.That(results.Single().EvidenceGapSeconds, Is.EqualTo(1m));
    }

    [Test]
    public async Task B14_PostTriggerFalseThenTrueEstablishesARealNewBaseline()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.02 1 101 Rx d 1 01",
            r => ResponseRule(r) with { ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().TransitionBaseline!.SampleSeconds, Is.EqualTo(1.01m));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.EqualTo(20m));
    }

    [TestCase("1.0049999", ProtocolAssertionVerdict.Pass, TestName = "B14_BaselineBeforeExpiry")]
    [TestCase("1.0050000", ProtocolAssertionVerdict.Pass, TestName = "B14_BaselineAtExpiry")]
    [TestCase("1.0050001", ProtocolAssertionVerdict.Indeterminate, TestName = "B14_BaselineAfterExpiry")]
    public async Task TransitionBaselineHasItsOwnIndependentAgeBoundary(string responseTime, ProtocolAssertionVerdict expected)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n{responseTime} 1 101 Rx d 1 01\n1.05 CAN 1 Status: active",
            r => ResponseRule(r) with { ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue,
                Target = r.Target with { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 10 } } });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        if (expected == ProtocolAssertionVerdict.Pass) Assert.That(results.Single().TransitionBaseline!.SampleSeconds, Is.EqualTo(0.995m));
        else Assert.That(results.Single().EvidenceGapSeconds, Is.EqualTo(1.005m));
    }

    [TestCase(false, ProtocolAssertionVerdict.Indeterminate, TestName = "B14_InvalidBaselineCannotBeReused")]
    [TestCase(true, ProtocolAssertionVerdict.Pass, TestName = "B14_FalseRecoveryReestablishesBaseline")]
    public async Task InvalidBaselineRequiresExplicitNonExpectedRecovery(bool recovers, ProtocolAssertionVerdict expected)
    {
        var input = await CreateInput("0.98 1 100 Rx d 1 00\n0.99 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.005 1 101 Rx d 0\n" +
            (recovers ? "1.01 1 101 Rx d 1 00\n" : "") + "1.02 1 101 Rx d 1 01\n1.05 CAN 1 Status: active",
            r => ResponseRule(r) with { ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        if (recovers) Assert.That(results.Single().TransitionBaseline!.SampleSeconds, Is.EqualTo(1.01m));
        else Assert.That(results.Single().EvidenceGapSeconds, Is.EqualTo(1.005m));
    }

    [Test]
    public async Task B15_HoldingPreservesAnEnteredExpectedResponseAndItsHistoricalBaseline()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 CAN 1 Status: active",
            r => ResponseRule(r) with { HoldMilliseconds = TestOperand.Numeric(20), ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.01m));
        Assert.That(results.Single().TransitionBaseline!.SampleSeconds, Is.EqualTo(0.995m));
        Assert.That(results.Single().TransitionBaseline!.AgeMilliseconds, Is.EqualTo(15m));
    }

    [Test]
    public async Task B13_TriggerFrameCanProvideBaselineButOnlyLaterFrameCanRespond()
    {
        var input = await CreateInput("0.99 1 100 Rx d 2 00 00\n1.0 1 100 Rx d 2 01 00\n1.0 1 100 Rx d 2 01 01",
            r => ResponseRule(r) with { ResponseMilliseconds = TestOperand.Numeric(0), ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue,
                Target = r.Target with { Signal = new(256, CanFrameFormat.Standard, null, "Condition", "B", "") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
             SG_ B : 8|8@1+ (1,0) [0|255] "" ECU
            """);
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().TransitionBaseline!.Source, Is.EqualTo(results.Single().TriggerSource));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(6));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.Zero);
    }

    [TestCase(false, ProtocolAssertionVerdict.Violation, TestName = "B13_EnterZeroWindowTargetBeforeTrigger")]
    [TestCase(true, ProtocolAssertionVerdict.Pass, TestName = "B13_EnterZeroWindowTargetAfterTrigger")]
    public async Task EnterZeroWindowStillRequiresPostTriggerSourceOrder(bool after, ProtocolAssertionVerdict expected)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n" + (after
            ? "1.0 1 100 Rx d 1 01\n1.0 1 101 Rx d 1 01" : "1.0 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01"),
            r => ResponseRule(r) with { ResponseMilliseconds = TestOperand.Numeric(0), ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue });
        var (_, results, _) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        if (after) Assert.That(results.Single().TransitionBaseline!.SampleSeconds, Is.EqualTo(0.995m));
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap)]
    [TestCase(TestRetriggerPolicy.Restart)]
    public async Task RetriggerWithNonzeroTriggerHoldIsExplicitlyRefused(TestRetriggerPolicy policy)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01", r => ResponseRule(r) with { RetriggerPolicy = policy, HoldMilliseconds = TestOperand.Numeric(20) });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("RETRIGGER_HOLD_NOT_IMPLEMENTED"));
    }

    [Test]
    public async Task B26_ResponseResultWriterFailureCannotReportARulePass()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01", ResponseRule);
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (_, _) => throw new IOException("Synthetic response write failure"));
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.Rules.Single().Verdict, Is.EqualTo(ProtocolRuleVerdict.Indeterminate));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(summary.Rules.Single().Passed, Is.Zero);
    }

    [Test]
    public async Task B20_CancelDoesNotOverwriteATerminalNotApplicableRule()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n0.996 1 102 Rx d 1 00\n1.0 1 100 Rx d 1 01", ResponseRule);
        var waiting = input.Definition.Rules.Single();
        var notApplicable = waiting with { Id = Guid.NewGuid(), Name = "Not applicable notifier", AssertionMode = TestAssertionMode.ImmediateState,
            ResponseMilliseconds = null, ResponseSatisfaction = null, RetriggerPolicy = null, Preconditions = [new()
            { Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", ""), Value = TestOperand.Numeric(1) }] };
        input.Definition = input.Definition with { Rules = [waiting, notApplicable] };
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); if (result.RuleId == notApplicable.Id) cancel.Cancel(); return ValueTask.CompletedTask; }, cancel.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(summary.Rules.Single(r => r.RuleId == notApplicable.Id).Verdict, Is.EqualTo(ProtocolRuleVerdict.NotApplicable));
        Assert.That(results.Single(r => r.RuleId == waiting.Id).Verdict, Is.EqualTo(ProtocolAssertionVerdict.Canceled));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.NoEffectiveVerdict));
    }

    private static TestRuleDefinition ResponseRule(TestRuleDefinition rule) => rule with
    {
        AssertionMode = TestAssertionMode.TimedResponse, ResponseMilliseconds = TestOperand.Numeric(50),
        ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue, RetriggerPolicy = TestRetriggerPolicy.Independent
    };

    private static async Task<(ProtocolRunSummary Summary, List<ProtocolAssertionResult> Results, List<ProtocolTriggerAudit> Audits)> Run(
        (TestCaseDefinition Definition, string DbcPath, string LogPath) input)
    {
        var results = new List<ProtocolAssertionResult>();
        var audits = new List<ProtocolTriggerAudit>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; },
            triggerAuditConsumer: (audit, _) => { audits.Add(audit); return ValueTask.CompletedTask; });
        return (summary, results, audits);
    }

    private async Task<(TestCaseDefinition Definition, string DbcPath, string LogPath)> CreateInput(string frames,
        Func<TestRuleDefinition, TestRuleDefinition>? change = null, string? dbc = null)
    {
        var dbcPath = Path.Combine(directory, "temporal.dbc");
        await File.WriteAllTextAsync(dbcPath, dbc ?? """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var logPath = Path.Combine(directory, "temporal.asc");
        await File.WriteAllTextAsync(logPath, "date Mon Oct 12 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" + frames);
        var rule = new TestRuleDefinition
        {
            Name = "Independent temporal boundary",
            Trigger = new() { Signal = new(256, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
            Target = new() { Signal = new(257, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) }
        };
        return (new() { Name = "Synthetic temporal boundary",
            Dbc = new("temporal.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbcPath))),
            Rules = [change?.Invoke(rule) ?? rule] }, dbcPath, logPath);
    }
}
