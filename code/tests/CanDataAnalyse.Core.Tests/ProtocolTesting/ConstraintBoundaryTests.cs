using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class ConstraintBoundaryTests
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
    public async Task B18_ConditionExitEndsTheValidConstraint()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 1 100 Rx d 1 00");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[0].ReasonCode, Is.EqualTo("CONSTRAINT_CONDITION_EXITED"));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.02m));
        Assert.That(results[0].InitialTrigger!.Source.FirstLine, Is.EqualTo(6));
        Assert.That(results[0].FinalTrigger!.Source.FirstLine, Is.EqualTo(8));
        Assert.That(results[0].FinalTrigger!.NumericValue, Is.Zero);
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(7));
        Assert.That(results[0].IsObservationLimited, Is.False);
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
    }

    [Test]
    public async Task B17_BadTargetImmediatelyFailsAndOnlyANewEntryStartsAnotherConstraint()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.015 1 101 Rx d 1 01\n1.02 1 100 Rx d 1 00\n1.03 1 100 Rx d 1 01\n1.04 1 101 Rx d 1 01\n1.05 1 100 Rx d 1 00");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results[0].ReasonCode, Is.EqualTo("CONSTRAINT_TARGET_MISMATCHED"));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.01m));
        Assert.That(results[0].Target!.Source.FirstLine, Is.EqualTo(7));
        Assert.That(results[1].InstanceNumber, Is.EqualTo(2));
        Assert.That(results[1].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[1].TriggerSeconds, Is.EqualTo(1.03m));
        Assert.That(results[1].ObservationSeconds, Is.EqualTo(1.05m));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
    }

    [TestCase(true, "CONSTRAINT_TRIGGER_EXPIRED", TestName = "B17_ExpiredTriggerCannotBeRepaired")]
    [TestCase(false, "CONSTRAINT_TARGET_EXPIRED", TestName = "B17_ExpiredTargetCannotBeRepaired")]
    public async Task ExpiryEndsTheConstraintBeforeTheFreshFrameIsDecoded(bool trigger, string reason)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n" +
            (trigger ? "1.09 1 101 Rx d 1 01\n1.1000001 1 100 Rx d 1 01" : "1.09 1 100 Rx d 1 01\n1.0950001 1 101 Rx d 1 01") +
            "\n1.11 CAN 1 Status: active");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results[0].ReasonCode, Is.EqualTo(reason));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(trigger ? 1.1m : 1.095m));
        Assert.That(results[0].EvidenceGapSeconds, Is.EqualTo(trigger ? 1.1m : 1.095m));
        Assert.That(results[0].EvidenceGapSource!.FirstLine, Is.EqualTo(8));
        Assert.That(summary.Rules.Single().Passed, Is.Zero);
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
    }

    [Test]
    public async Task B18_ValidNaturalEndIsOnlyAnObservationLimitedPass()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.02 CAN 1 Status: active");
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("CONSTRAINT_OBSERVATION_COMPLETED"));
        Assert.That(results.Single().IsObservationLimited, Is.True);
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.02m));
        Assert.That(results.Single().FinalTrigger!.NumericValue, Is.EqualTo(1));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.Null);
    }

    [TestCase(true, "1.0999999", ProtocolAssertionVerdict.Pass, TestName = "B17_TriggerRefreshBeforeExpiry")]
    [TestCase(true, "1.1000000", ProtocolAssertionVerdict.Pass, TestName = "B17_TriggerRefreshEqualsExpiry")]
    [TestCase(true, "1.1000001", ProtocolAssertionVerdict.Indeterminate, TestName = "B17_TriggerRefreshAfterExpiry")]
    [TestCase(false, "1.0949999", ProtocolAssertionVerdict.Pass, TestName = "B17_TargetRefreshBeforeExpiry")]
    [TestCase(false, "1.0950000", ProtocolAssertionVerdict.Pass, TestName = "B17_TargetRefreshEqualsExpiry")]
    [TestCase(false, "1.0950001", ProtocolAssertionVerdict.Indeterminate, TestName = "B17_TargetRefreshAfterExpiry")]
    public async Task RefreshMustNotBridgeEitherSignalsUnknownInterval(bool trigger, string time, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n" +
            (trigger ? "1.09 1 101 Rx d 1 01" : "1.09 1 100 Rx d 1 01") + $"\n{time} 1 {(trigger ? "100" : "101")} Rx d 1 01\n1.11 1 100 Rx d 1 00");
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(verdict));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? 1.11m : trigger ? 1.1m : 1.095m));
    }

    [TestCase(true, "1.0999999", ProtocolAssertionVerdict.Pass, TestName = "B18_EofBeforeTriggerExpiry")]
    [TestCase(true, "1.1000000", ProtocolAssertionVerdict.Pass, TestName = "B18_EofEqualsTriggerExpiry")]
    [TestCase(true, "1.1000001", ProtocolAssertionVerdict.Indeterminate, TestName = "B18_EofAfterTriggerExpiry")]
    [TestCase(false, "1.0949999", ProtocolAssertionVerdict.Pass, TestName = "B18_EofBeforeTargetExpiry")]
    [TestCase(false, "1.0950000", ProtocolAssertionVerdict.Pass, TestName = "B18_EofEqualsTargetExpiry")]
    [TestCase(false, "1.0950001", ProtocolAssertionVerdict.Indeterminate, TestName = "B18_EofAfterTargetExpiry")]
    public async Task EofPassRequiresBothSignalsToRemainValid(bool trigger, string time, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n" +
            (trigger ? "1.09 1 101 Rx d 1 01" : "1.09 1 100 Rx d 1 01") + $"\n{time} CAN 1 Status: active");
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().IsObservationLimited, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass
            ? decimal.Parse(time, System.Globalization.CultureInfo.InvariantCulture) : trigger ? 1.1m : 1.095m));
    }

    [TestCase(true, "CONSTRAINT_TRIGGER_INVALID")]
    [TestCase(false, "CONSTRAINT_TARGET_INVALID")]
    public async Task InvalidPayloadEndsTheConstraintAndRecoveryDoesNotReopenIt(bool trigger, string reason)
    {
        var id = trigger ? "100" : "101";
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 {id} Rx d 0\n1.015 1 {id} Rx d 1 01\n1.02 1 100 Rx d 1 00");
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results[0].ReasonCode, Is.EqualTo(reason));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1.01m));
        Assert.That(results[0].EvidenceGapSource!.FirstLine, Is.EqualTo(7));
        Assert.That(trigger ? results[0].FinalTrigger!.InvalidReason : results[0].Target!.InvalidReason, Is.EqualTo("DECODE_INVALID"));
    }

    [TestCase(null, ProtocolAssertionVerdict.Indeterminate, "CONSTRAINT_TARGET_UNKNOWN")]
    [TestCase("00", ProtocolAssertionVerdict.Violation, "CONSTRAINT_TARGET_MISMATCHED")]
    public async Task InitialTargetMustAlreadyBeUsableAndMatching(string? value, ProtocolAssertionVerdict verdict, string reason)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n" + (value is null ? "" : $"0.995 1 101 Rx d 1 {value}\n") +
            "1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 1 100 Rx d 1 00");
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Verdict, Is.EqualTo(verdict));
        Assert.That(results[0].ReasonCode, Is.EqualTo(reason));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1m));
    }

    [Test]
    public async Task B17_ExpiredInitialTargetIsNotAValidStartingState()
    {
        var input = await CreateInput("0.89 1 101 Rx d 1 01\n0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 1 100 Rx d 1 00");
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().InitialTarget!.InvalidReason, Is.EqualTo("DATA_EXPIRED"));
        Assert.That(results.Single().InitialTarget!.AgeMilliseconds, Is.EqualTo(110m));
    }

    [TestCase(null, ProtocolAssertionVerdict.Indeterminate)]
    [TestCase("00", ProtocolAssertionVerdict.NotApplicable)]
    public async Task PreconditionsAreCheckedAtTheEntryAndOnlyAnotherEntryCanRetry(string? value, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n" +
            (value is null ? "" : $"0.996 1 102 Rx d 1 {value}\n") +
            "1.0 1 100 Rx d 1 01\n1.01 1 102 Rx d 1 01\n1.02 1 100 Rx d 1 00\n1.03 1 100 Rx d 1 01\n1.04 1 100 Rx d 1 00",
            r => r with { Preconditions = [new() { Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", ""), Value = TestOperand.Numeric(1) }] });
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Verdict, Is.EqualTo(verdict));
        Assert.That(results[0].ObservationSeconds, Is.EqualTo(1m));
        Assert.That(results[1].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[1].TriggerSeconds, Is.EqualTo(1.03m));
    }

    [TestCase(TestInitialConditionHandling.RequireExitThenEntry, 0)]
    [TestCase(TestInitialConditionHandling.TriggerIfAlreadyTrue, 1)]
    public async Task InitiallyTrueHandlingRemainsExplicit(TestInitialConditionHandling initial, int count)
    {
        var input = await CreateInput("0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 00",
            r => r with { InitialCondition = initial });
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(count));
        if (count > 0) Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
    }

    [Test]
    public async Task B18_RepeatedTrueFramesDoNotCreateMoreConstraints()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 01\n1.02 1 101 Rx d 1 01\n1.03 1 100 Rx d 1 01\n1.04 CAN 1 Status: active");
        var (summary, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].IsObservationLimited, Is.True);
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1));
    }

    [Test]
    public async Task B17_LaterExpiryCannotOverwriteAnEarlierViolation()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.2 CAN 1 Status: active");
        var (summary, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.01m));
        Assert.That(summary.Rules.Single().Indeterminate, Is.Zero);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
    }

    [TestCase(true, "CONSTRAINT_TRIGGER_EXPIRED", "1.1")]
    [TestCase(false, "CONSTRAINT_TARGET_EXPIRED", "1.095")]
    public async Task FirstExpiredSignalDeterminesTheEarliestEvidenceGap(bool triggerFirst, string reason, string end)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n" +
            (triggerFirst ? "1.05 1 101 Rx d 1 01\n" : "") + "1.2 CAN 1 Status: active");
        var (_, results) = await Run(input);
        Assert.That(results.Single().ReasonCode, Is.EqualTo(reason));
        Assert.That(results.Single().EvidenceGapSeconds, Is.EqualTo(decimal.Parse(end, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(results.Single().FinalTrigger!.InvalidReason, Is.EqualTo("DATA_EXPIRED"));
        Assert.That(results.Single().Target!.InvalidReason, Is.EqualTo("DATA_EXPIRED"));
    }

    [TestCase(true, ProtocolAssertionVerdict.Pass)]
    [TestCase(false, ProtocolAssertionVerdict.Violation)]
    public async Task SameTimestampExitAndBadTargetStillFollowOriginalRecordOrder(bool exitFirst, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n" +
            (exitFirst ? "1.02 1 100 Rx d 1 00\n1.02 1 101 Rx d 1 00" : "1.02 1 101 Rx d 1 00\n1.02 1 100 Rx d 1 00"));
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.02m));
        Assert.That(results.Single().CompletionSource!.FirstLine, Is.EqualTo(8));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(exitFirst ? 7 : 8));
    }

    [Test]
    public async Task B18_SameFrameExitUsesTheLastValidConstrainedTarget()
    {
        var input = await CreateInput("0.99 1 100 Rx d 2 00 01\n1.0 1 100 Rx d 2 01 01\n1.02 1 100 Rx d 2 00 00",
            r => r with { Target = r.Target with { Signal = new(256, CanFrameFormat.Standard, null, "Condition", "B", "") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
             SG_ B : 8|8@1+ (1,0) [0|255] "" ECU
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().FinalTrigger!.Source.FirstLine, Is.EqualTo(6));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
        Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(1));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.02m));
    }

    [Test]
    public async Task B17_UnknownSameFrameTriggerCannotBlameTheBadTarget()
    {
        var input = await CreateInput("0.99 1 100 Rx d 2 01 00\n1.0 1 100 Rx d 2 01 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 2 01 01",
            r => r with { Target = r.Target with { Signal = new(256, CanFrameFormat.Standard, null, "Condition", "B", "") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 8|8@1+ (1,0) [0|255] "" ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("CONSTRAINT_TRIGGER_INVALID"));
        Assert.That(results.Single().FinalTrigger!.InvalidReason, Is.EqualTo("DECODE_INVALID"));
        Assert.That(results.Single().Target!.NumericValue, Is.Zero);
    }

    [Test]
    public async Task B18_SelfConstraintEndsWhenItsTriggerExits()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 00", r => r with { Target = r.Trigger });
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().InitialTarget!.NumericValue, Is.EqualTo(1));
        Assert.That(results.Single().FinalTrigger!.NumericValue, Is.Zero);
        Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(1));
    }

    [Test]
    public async Task B18_EntryAndExitAtOneTimestampAreStillDistinctSourceEvents()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.0 1 100 Rx d 1 00");
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1m));
        Assert.That(results.Single().TriggerSource.FirstLine, Is.EqualTo(6));
        Assert.That(results.Single().CompletionSource!.FirstLine, Is.EqualTo(7));
    }

    [Test]
    public async Task B17_PreconditionChangesDoNotChangeAnAlreadyApplicableConstraint()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n0.996 1 102 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.01 1 102 Rx d 1 00\n1.02 1 100 Rx d 1 00",
            r => r with { Preconditions = [new() { Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", ""), Value = TestOperand.Numeric(1) }] });
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Preconditions.Single()!.NumericValue, Is.EqualTo(1));
        Assert.That(results.Single().Preconditions.Single()!.Source.FirstLine, Is.EqualTo(6));
    }

    [Test]
    public async Task B17_ExplicitExitThenEntryCanStartAgainAfterAnUnknownInterval()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.09 1 101 Rx d 1 01\n1.1000001 1 100 Rx d 1 01\n1.11 1 100 Rx d 1 00\n1.12 1 100 Rx d 1 01\n1.13 1 100 Rx d 1 00");
        var (_, results) = await Run(input);
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results[1].Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results[1].TriggerSeconds, Is.EqualTo(1.12m));
        Assert.That(results[1].ObservationSeconds, Is.EqualTo(1.13m));
    }

    [TestCase("1.015", ProtocolAssertionVerdict.Pass)]
    [TestCase("1.0150001", ProtocolAssertionVerdict.Indeterminate)]
    public async Task TargetDbcCycleSetsItsOwnValidity(string exit, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n{exit} 1 100 Rx d 1 00", dbc:
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BA_DEF_ BO_ "GenMsgCycleTime" INT 0 10000;
            BA_ "GenMsgCycleTime" BO_ 257 20;
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().Target!.DataValidity.Milliseconds, Is.EqualTo(20));
        Assert.That(results.Single().Target!.DataValidity.Source, Is.EqualTo(TestDataValiditySource.DbcMessageCycle));
    }

    [TestCase("1.095 CAN 1 Status: active")]
    [TestCase("1.095 1 101 Rx r 1")]
    [TestCase("1.095 1 ErrorFrame")]
    public async Task NonDataEventsAdvanceObservationButDoNotRefreshTheTarget(string record)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n{record}");
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().IsObservationLimited, Is.True);
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
        Assert.That(results.Single().Target!.AgeMilliseconds, Is.EqualTo(100m));
    }

    [Test]
    public async Task B20_UserCancelDoesNotTurnAPendingConstraintIntoAnEofPass()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 00");
        var checking = input.Definition.Rules.Single();
        var notifier = checking with { Id = Guid.NewGuid(), Name = "Immediate cancel notifier", AssertionMode = TestAssertionMode.ImmediateState,
            Target = checking.Trigger };
        input.Definition = input.Definition with { Rules = [checking, notifier] };
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); if (result.RuleId == notifier.Id) cancel.Cancel(); return ValueTask.CompletedTask; }, cancel.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(results.Single(r => r.RuleId == checking.Id).Verdict, Is.EqualTo(ProtocolAssertionVerdict.Canceled));
        Assert.That(results.Single(r => r.RuleId == checking.Id).ReasonCode, Is.EqualTo("CONSTRAINT_CANCELED"));
        Assert.That(results.Single(r => r.RuleId == checking.Id).IsObservationLimited, Is.False);
        Assert.That(summary.Rules.Single(r => r.RuleId == checking.Id).PendingCount, Is.Zero);
    }

    [TestCase(false, TestName = "B20_CancelDuringConstraintPassWrite")]
    [TestCase(true, TestName = "B20_CancelDuringConstraintViolationWrite")]
    public async Task CancelDuringTerminalWriteCannotOverwriteTheComputedResult(bool bad)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n" +
            (bad ? "1.01 1 101 Rx d 1 00\n1.02 1 100 Rx d 1 00" : "1.02 1 100 Rx d 1 00"));
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, token) =>
            {
                if (token.CanBeCanceled) { cancel.Cancel(); token.ThrowIfCancellationRequested(); }
                results.Add(result);
                return ValueTask.CompletedTask;
            }, cancel.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(results.Single().Verdict, Is.EqualTo(bad ? ProtocolAssertionVerdict.Violation : ProtocolAssertionVerdict.Pass));
        Assert.That(summary.Rules.Single().CanceledCount, Is.Zero);
        Assert.That(summary.Rules.Single().PendingCount, Is.Zero);
        Assert.That(summary.Verdict, Is.EqualTo(bad ? ProtocolRunVerdict.Fail : ProtocolRunVerdict.Partial));
    }

    [Test]
    public async Task B20_CancelDuringEofPassWritePreservesItsLimitedScope()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.02 CAN 1 Status: active");
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, token) =>
            {
                if (token.CanBeCanceled) { cancel.Cancel(); token.ThrowIfCancellationRequested(); }
                results.Add(result);
                return ValueTask.CompletedTask;
            }, cancel.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().IsObservationLimited, Is.True);
        Assert.That(summary.Rules.Single().CanceledCount, Is.Zero);
    }

    [Test]
    public async Task B20_CancelDuringExpiryWritePreservesTheUnknownOutcome()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.2 CAN 1 Status: active");
        using var cancel = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, token) =>
            {
                if (token.CanBeCanceled) { cancel.Cancel(); token.ThrowIfCancellationRequested(); }
                results.Add(result);
                return ValueTask.CompletedTask;
            }, cancel.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("CONSTRAINT_TARGET_EXPIRED"));
        Assert.That(results.Single().EvidenceGapSeconds, Is.EqualTo(1.095m));
        Assert.That(summary.Rules.Single().CanceledCount, Is.Zero);
    }

    [Test]
    public async Task B26_FailedResultWriteCannotCountAPass()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 00");
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (_, _) => throw new IOException("Synthetic constraint result failure"));
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(summary.Rules.Single().Passed, Is.Zero);
        Assert.That(summary.Rules.Single().PendingCount, Is.EqualTo(1));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
    }

    [Test]
    public async Task B26_FailedCancelCloseIsAnOutputFailureNotASuccessfulCancel()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 00");
        using var cancel = new CancellationTokenSource();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (_, token) =>
            {
                if (token.CanBeCanceled) { cancel.Cancel(); token.ThrowIfCancellationRequested(); }
                throw new IOException("Synthetic failed constraint close");
            }, cancel.Token);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(summary.Rules.Single().Passed, Is.Zero);
        Assert.That(summary.Rules.Single().CanceledCount, Is.Zero);
        Assert.That(summary.Rules.Single().PendingCount, Is.EqualTo(1));
    }

    [Test]
    public async Task B26_FrozenBusinessTimeDoesNotDependOnConsumerDelay()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 00");
        var results = new List<ProtocolAssertionResult>();
        await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath), async (result, token) =>
        { await Task.Delay(20, token); results.Add(result); });
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1.02m));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task NonzeroTriggerFilterConfirmsTheOriginalConstraintWindow(bool parameter)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 01\n1.03 1 100 Rx d 1 00",
            r => r with { HoldMilliseconds = parameter ? TestOperand.Reference("Debounce") : TestOperand.Numeric(20) });
        if (parameter) input.Definition = input.Definition with { Parameters = [new() { Name = "Debounce", Type = TestParameterType.Duration,
            Unit = "ms", DefaultValue = TestOperand.Numeric(20) }] };
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; },
            triggerAuditConsumer: (_, _) => ValueTask.CompletedTask);
        var row = results.Single();
        Assert.That(row.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(row.ReasonCode, Is.EqualTo("CONSTRAINT_CONDITION_EXITED"));
        Assert.That(row.TriggerSeconds, Is.EqualTo(1m));
        Assert.That(row.HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(row.ObservationSeconds, Is.EqualTo(1.03m));
        Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1));
    }

    [Test]
    public async Task B18_ConstraintCannotSilentlyUseFixedHoldDuration()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01",
            r => r with { ContinuousMilliseconds = TestOperand.Numeric(20) });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("CONTINUOUS_CONFIGURATION_NOT_APPLICABLE"));
    }

    [Test]
    public async Task B18_ConstraintCannotSilentlyUseResponseModeOrRetriggerPolicy()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01", r => r with
        {
            ResponseMilliseconds = TestOperand.Numeric(50), ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue,
            RetriggerPolicy = TestRetriggerPolicy.Restart
        });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("RESPONSE_CONFIGURATION_NOT_APPLICABLE"));
    }

    [TestCase(false, ProtocolRunEndReason.Completed)]
    [TestCase(true, ProtocolRunEndReason.ResourceLimit)]
    public async Task ConstraintSharesTheBoundedPendingCapacity(bool overflow, ProtocolRunEndReason end)
    {
        var frames = new System.Text.StringBuilder("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n0.997 1 102 Rx d 1 00\n0.998 1 103 Rx d 1 00\n1.0 1 100 Rx d 1 01\n");
        for (var i = 0; i < 1023; i++)
        {
            var time = 1.001m + i * 0.00002m;
            frames.Append(time.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" 1 102 Rx d 1 01\n");
            frames.Append((time + 0.00001m).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" 1 102 Rx d 1 00\n");
        }
        frames.Append(overflow ? "1.025 1 103 Rx d 1 01" : "1.025 1 100 Rx d 1 00\n1.026 1 100 Rx d 1 01\n1.027 CAN 1 Status: active");
        var input = await CreateInput(frames.ToString(), dbc:
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 259 Extra: 8 ECU
             SG_ Q : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var checking = input.Definition.Rules.Single();
        var load = checking with { Id = Guid.NewGuid(), Name = "Independent response load", AssertionMode = TestAssertionMode.TimedResponse,
            ResponseMilliseconds = TestOperand.Numeric(1000), ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue,
            RetriggerPolicy = TestRetriggerPolicy.Independent, Target = checking.Target with { Value = TestOperand.Numeric(0) },
            Trigger = checking.Trigger with { Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", "") } };
        var extra = checking with { Id = Guid.NewGuid(), Name = "Extra constraint", Trigger = checking.Trigger with
        { Signal = new(259, CanFrameFormat.Standard, null, "Extra", "Q", "") } };
        input.Definition = input.Definition with { Rules = [checking, load, extra] };
        var (summary, results) = await Run(input);
        Assert.That(summary.EndReason, Is.EqualTo(end));
        Assert.That(summary.Rules.Select(r => r.PendingCount), Is.All.Zero);
        var own = results.Where(r => r.RuleId == checking.Id).ToArray();
        if (overflow)
        {
            Assert.That(own.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
            Assert.That(own.Single().ReasonCode, Is.EqualTo("CONSTRAINT_RUN_INTERRUPTED"));
            Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("PENDING_INSTANCE_RESOURCE_LIMIT"));
            Assert.That(summary.InputIssues.Single().Source!.FirstLine, Is.EqualTo(2055));
        }
        else
        {
            Assert.That(own, Has.Length.EqualTo(2));
            Assert.That(own.Select(r => r.Verdict), Is.All.EqualTo(ProtocolAssertionVerdict.Pass));
            Assert.That(own[0].IsObservationLimited, Is.False);
            Assert.That(own[1].IsObservationLimited, Is.True);
        }
        Assert.That(summary.Rules.Single(r => r.RuleId == load.Id).Indeterminate, Is.EqualTo(1023));
    }

    [TestCase(false, ProtocolAssertionVerdict.Pass)]
    [TestCase(true, ProtocolAssertionVerdict.Violation)]
    public async Task EnumConstraintUsesRawValueRatherThanScaledPhysicalValue(bool bad, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n" +
            (bad ? "1.01 1 101 Rx d 1 00\n" : "") + "1.02 1 100 Rx d 1 00",
            r => r with { Target = r.Target with { Value = TestOperand.Enum(1, "On") } },
            """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (2,10) [10|520] "" ECU
            VAL_ 257 B 0 "Off" 1 "On";
            """);
        var (_, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().InitialTarget!.EnumRawValue, Is.EqualTo(1));
        Assert.That(results.Single().InitialTarget!.NumericValue, Is.EqualTo(12));
        Assert.That(results.Single().Target!.EnumRawValue, Is.EqualTo(bad ? 0 : 1));
    }

    [TestCase(false, ProtocolAssertionVerdict.Pass)]
    [TestCase(true, ProtocolAssertionVerdict.Violation)]
    public async Task CsvConstraintUsesOriginalOrderAndRetainsItsOwnReferences(bool bad, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("");
        var csv = Path.Combine(directory, "constraint.csv");
        await File.WriteAllTextAsync(csv, "0.99,100,1,00\n0.995,101,1,01\n1.0,100,1,01\n1.02,101,1," +
            (bad ? "00" : "01") + "\n1.02,100,1,00\n");
        var template = new CsvTemplate("Synthetic constraint", CsvFileEncoding.Utf8, ",", 0,
            new CsvColumnMappings(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4), CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes);
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(csv, template),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().TriggerSource.FirstLine, Is.EqualTo(3));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(4));
        Assert.That(results.Single().CompletionSource!.FirstLine, Is.EqualTo(bad ? 4 : 5));
        Assert.That(results.Single().TriggerSource.FilePath, Is.EqualTo(csv));
        Assert.That(summary.CsvTemplateSnapshotHash, Has.Length.EqualTo(64));
    }

    private static async Task<(ProtocolRunSummary Summary, List<ProtocolAssertionResult> Results)> Run(
        (TestCaseDefinition Definition, string DbcPath, string LogPath) input)
    {
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        foreach (var rule in summary.Rules)
            Assert.That(rule.TriggerCount, Is.EqualTo(rule.Passed + rule.Violations + rule.Indeterminate + rule.NotApplicable +
                rule.CanceledCount + rule.IgnoredCount + rule.ReplacedCount + rule.PendingCount));
        return (summary, results);
    }

    private async Task<(TestCaseDefinition Definition, string DbcPath, string LogPath)> CreateInput(string frames,
        Func<TestRuleDefinition, TestRuleDefinition>? change = null, string? dbc = null)
    {
        var dbcPath = Path.Combine(directory, "constraint.dbc");
        await File.WriteAllTextAsync(dbcPath, dbc ?? """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var logPath = Path.Combine(directory, "constraint.asc");
        await File.WriteAllTextAsync(logPath, "date Mon Oct 12 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" + frames);
        var rule = new TestRuleDefinition
        {
            Name = "Independent sustained constraint boundary",
            Trigger = new() { Signal = new(256, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
            Target = new() { Signal = new(257, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) },
            AssertionMode = TestAssertionMode.ContinuousConstraint
        };
        return (new() { Name = "Synthetic sustained constraint boundary",
            Dbc = new("constraint.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbcPath))),
            Rules = [change?.Invoke(rule) ?? rule] }, dbcPath, logPath);
    }
}
