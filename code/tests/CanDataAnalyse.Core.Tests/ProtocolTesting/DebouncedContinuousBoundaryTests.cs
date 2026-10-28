using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class DebouncedContinuousBoundaryTests
{
    private string root = null!;
    [SetUp] public void SetUp() { root = Path.Combine(Path.GetTempPath(), "debounced-continuous-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TearDown] public void TearDown() => Directory.Delete(root, true);

    [Test]
    public async Task ContinuousHoldRetainsABadTargetObservedBeforeTriggerConfirmation()
    {
        var result = await Run(TestAssertionMode.ContinuousHold,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.015 1 101 Rx d 1 01\n1.02 1 100 Rx d 1 01\n1.04 CAN 1 Status: active\n");
        var row = result.Rows.Single();
        Assert.That(row.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(row.ReasonCode, Is.EqualTo("CONTINUOUS_HOLD_MISMATCHED"));
        Assert.That(row.TriggerSeconds, Is.EqualTo(1m)); Assert.That(row.HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(row.ObservationSeconds, Is.EqualTo(1.01m)); Assert.That(row.Target!.Source.FirstLine, Is.EqualTo(5));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1)); Assert.That(result.Audits, Is.Empty);
    }

    [Test]
    public async Task ConstraintRetainsABadTargetDuringDebounceRatherThanPassingAtLaterExit()
    {
        var result = await Run(TestAssertionMode.ContinuousConstraint,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.015 1 101 Rx d 1 01\n1.02 1 100 Rx d 1 01\n1.03 1 100 Rx d 1 00\n");
        var row = result.Rows.Single();
        Assert.That(row.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation)); Assert.That(row.ReasonCode, Is.EqualTo("CONSTRAINT_TARGET_MISMATCHED"));
        Assert.That(row.TriggerSeconds, Is.EqualTo(1m)); Assert.That(row.HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(row.ObservationSeconds, Is.EqualTo(1.01m)); Assert.That(row.Target!.Source.FirstLine, Is.EqualTo(5));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
    }

    [TestCase(TestAssertionMode.ContinuousHold)]
    [TestCase(TestAssertionMode.ContinuousConstraint)]
    public async Task ShortPulseDiscardsProvisionalTargetViolation(TestAssertionMode mode)
    {
        var result = await Run(mode,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.0199999 1 100 Rx d 1 00\n1.04 CAN 1 Status: active\n");
        Assert.That(result.Rows, Is.Empty);
        Assert.That(result.Audits.Single().ReasonCode, Is.EqualTo("HOLD_SHORT_PULSE"));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.Zero);
    }

    [TestCase(TestAssertionMode.ContinuousHold, "1.0199999", false)]
    [TestCase(TestAssertionMode.ContinuousHold, "1.02", true)]
    [TestCase(TestAssertionMode.ContinuousHold, "1.0200001", true)]
    [TestCase(TestAssertionMode.ContinuousConstraint, "1.0199999", false)]
    [TestCase(TestAssertionMode.ContinuousConstraint, "1.02", true)]
    [TestCase(TestAssertionMode.ContinuousConstraint, "1.0200001", true)]
    public async Task TriggerExitUsesExistingDebounceConfirmationBoundary(TestAssertionMode mode, string exit, bool confirmed)
    {
        var result = await Run(mode,
            $"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n{exit} 1 100 Rx d 1 00\n1.04 CAN 1 Status: active\n");
        Assert.That(result.Rows, Has.Count.EqualTo(confirmed ? 1 : 0));
        Assert.That(result.Audits, Has.Count.EqualTo(confirmed ? 0 : 1));
        if (confirmed)
        {
            Assert.That(result.Rows.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
            Assert.That(result.Rows.Single().HoldConfirmationSeconds, Is.EqualTo(1.02m));
            Assert.That(result.Rows.Single().ObservationSeconds, Is.EqualTo(mode == TestAssertionMode.ContinuousHold ? 1.04m : decimal.Parse(exit, System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    [TestCase(TestAssertionMode.ContinuousHold, false)]
    [TestCase(TestAssertionMode.ContinuousHold, true)]
    [TestCase(TestAssertionMode.ContinuousConstraint, false)]
    [TestCase(TestAssertionMode.ContinuousConstraint, true)]
    public async Task InvalidOrExpiredTriggerNeverConfirmsAProvisionalCheck(TestAssertionMode mode, bool invalid)
    {
        var result = await Run(mode,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n" +
            (invalid ? "1.01 1 100 Rx d 0\n" : "1.0100001 CAN 1 Status: active\n") + "1.04 CAN 1 Status: active\n",
            configure: r => invalid ? r : r with { Trigger = r.Trigger with { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 10 } } });
        Assert.That(result.Rows, Is.Empty);
        Assert.That(result.Audits.Single().ReasonCode, Is.EqualTo(invalid ? "HOLD_TRIGGER_INVALID" : "HOLD_TRIGGER_EXPIRED"));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.Zero);
    }

    [TestCase("1.0099999", ProtocolAssertionVerdict.Violation)]
    [TestCase("1.01", ProtocolAssertionVerdict.Violation)]
    [TestCase("1.0100001", ProtocolAssertionVerdict.Pass)]
    public async Task TargetEndpointBeforeConfirmationRemainsInclusive(string badTime, ProtocolAssertionVerdict verdict)
    {
        var result = await Run(TestAssertionMode.ContinuousHold,
            $"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n{badTime} 1 101 Rx d 1 00\n1.02 1 100 Rx d 1 01\n",
            duration: 10);
        var row = result.Rows.Single();
        Assert.That(row.Verdict, Is.EqualTo(verdict));
        Assert.That(row.DeadlineSeconds, Is.EqualTo(1.01m));
        Assert.That(row.HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(row.ObservationSeconds, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? 1.01m : decimal.Parse(badTime, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task EarlyEofCannotPublishEvenAProvisionalTerminalCheck(bool bad)
    {
        var result = await Run(TestAssertionMode.ContinuousHold,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n" +
            (bad ? "1.005 1 101 Rx d 1 00\n" : "") + "1.015 CAN 1 Status: active\n", duration: 10);
        Assert.That(result.Rows, Is.Empty);
        Assert.That(result.Audits.Single().ReasonCode, Is.EqualTo("HOLD_INPUT_ENDED"));
    }

    [TestCase(TestAssertionMode.ContinuousHold, "00", "01", ProtocolAssertionVerdict.NotApplicable)]
    [TestCase(TestAssertionMode.ContinuousHold, "01", "00", ProtocolAssertionVerdict.Pass)]
    [TestCase(TestAssertionMode.ContinuousConstraint, "00", "01", ProtocolAssertionVerdict.NotApplicable)]
    [TestCase(TestAssertionMode.ContinuousConstraint, "01", "00", ProtocolAssertionVerdict.Pass)]
    public async Task PreconditionsRemainFrozenAtOriginalEntry(TestAssertionMode mode, string before, string after, ProtocolAssertionVerdict verdict)
    {
        var result = await Run(mode,
            $"0.99 1 100 Rx d 1 00\n0.994 1 102 Rx d 1 {before}\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.01 1 102 Rx d 1 {after}\n1.02 1 100 Rx d 1 01\n1.03 1 100 Rx d 1 00\n1.04 CAN 1 Status: active\n",
            configure: r => r with { Preconditions = [Condition(0x102, "Gate", "P")] });
        var row = result.Rows.Single();
        Assert.That(row.Verdict, Is.EqualTo(verdict));
        Assert.That(row.Preconditions.Single()!.SampleSeconds, Is.EqualTo(0.994m));
        Assert.That(row.Preconditions.Single()!.NumericValue, Is.EqualTo(before == "01" ? 1m : 0m));
    }

    [TestCase(TestAssertionMode.ContinuousHold, false)]
    [TestCase(TestAssertionMode.ContinuousHold, true)]
    [TestCase(TestAssertionMode.ContinuousConstraint, false)]
    [TestCase(TestAssertionMode.ContinuousConstraint, true)]
    public async Task TargetInvalidityOrGapDuringDebounceCannotBeRepairedLater(TestAssertionMode mode, bool invalid)
    {
        var result = await Run(mode,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n" +
            (invalid ? "1.001 1 101 Rx d 0\n" : "1.0050001 CAN 1 Status: active\n") +
            "1.015 1 101 Rx d 1 01\n1.02 1 100 Rx d 1 01\n1.03 1 100 Rx d 1 00\n1.04 CAN 1 Status: active\n",
            configure: r => r with { Target = r.Target with { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 10 } } });
        var row = result.Rows.Single();
        Assert.That(row.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(row.ObservationSeconds, Is.EqualTo(invalid ? 1.001m : 1.005m));
        Assert.That(row.HoldConfirmationSeconds, Is.EqualTo(1.02m));
    }

    [TestCase(TestAssertionMode.ContinuousHold)]
    [TestCase(TestAssertionMode.ContinuousConstraint)]
    public async Task TwoEntriesEachConfirmedFor20msCreateTwoChecks(TestAssertionMode mode)
    {
        var result = await Run(mode,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.02 1 100 Rx d 1 01\n1.03 1 100 Rx d 1 00\n1.04 1 100 Rx d 1 01\n1.06 1 100 Rx d 1 01\n1.08 1 100 Rx d 1 00\n");
        Assert.That(result.Rows, Has.Count.EqualTo(2));
        Assert.That(result.Rows.Select(r => r.Verdict), Is.All.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(result.Rows.Select(r => r.TriggerSeconds), Is.EqualTo(new[] { 1m, 1.04m }));
        Assert.That(result.Rows.Select(r => r.HoldConfirmationSeconds), Is.EqualTo(new decimal?[] { 1.02m, 1.06m }));
        Assert.That(result.Rows.Select(r => r.InstanceNumber), Is.EqualTo(new long[] { 1, 2 }));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(2));
    }

    [TestCase(TestAssertionMode.ContinuousHold)]
    [TestCase(TestAssertionMode.ContinuousConstraint)]
    public async Task MissingPreconditionAtEntryCannotBeFilledDuringDebounce(TestAssertionMode mode)
    {
        var result = await Run(mode,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.01 1 102 Rx d 1 01\n1.02 1 100 Rx d 1 01\n",
            configure: r => r with { Preconditions = [Condition(0x102, "Gate", "P")] });
        Assert.That(result.Rows.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(result.Rows.Single().ReasonCode, Is.EqualTo("PRECONDITION_UNKNOWN"));
        Assert.That(result.Rows.Single().ObservationSeconds, Is.EqualTo(1m));
    }

    [TestCase(TestAssertionMode.ContinuousHold)]
    [TestCase(TestAssertionMode.ContinuousConstraint)]
    public async Task CancellationWhilePublishingConfirmedViolationPreservesOneTerminalResult(TestAssertionMode mode)
    {
        using var cancel = new CancellationTokenSource();
        var attempts = 0;
        var result = await Run(mode,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.02 1 100 Rx d 1 01\n",
            consume: (_, token) =>
            {
                if (++attempts == 1) { cancel.Cancel(); token.ThrowIfCancellationRequested(); }
                return ValueTask.CompletedTask;
            }, token: cancel.Token);
        Assert.That(attempts, Is.EqualTo(2));
        Assert.That(result.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(result.Rows.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(result.Rows.Single().ObservationSeconds, Is.EqualTo(1.01m));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().Violations, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().PendingCount, Is.Zero);
        Assert.That(result.Audits, Is.Empty);
    }

    [TestCase(TestAssertionMode.ContinuousHold)]
    [TestCase(TestAssertionMode.ContinuousConstraint)]
    public async Task FailedResultWriteCannotCountOrDiscardConfirmedViolation(TestAssertionMode mode)
    {
        var result = await Run(mode,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 00\n1.02 1 100 Rx d 1 01\n",
            consume: (_, _) => throw new IOException("Synthetic confirmed-result failure"));
        Assert.That(result.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(result.Rows, Is.Empty);
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().Violations, Is.Zero);
        Assert.That(result.Summary.Rules.Single().PendingCount, Is.EqualTo(1));
        Assert.That(result.Audits, Is.Empty);
    }

    [TestCase(TestAssertionMode.ContinuousHold)]
    [TestCase(TestAssertionMode.ContinuousConstraint)]
    public async Task SameFrameTargetViolationBeforeConfirmationIsRetained(TestAssertionMode mode)
    {
        var result = await Run(mode,
            "0.99 1 100 Rx d 2 00 01\n1 1 100 Rx d 2 01 01\n1.01 1 100 Rx d 2 01 00\n1.02 1 100 Rx d 2 01 01\n1.04 CAN 1 Status: active\n",
            configure: r => r with { Target = Condition(0x100, "Condition", "S") });
        var row = result.Rows.Single();
        Assert.That(row.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(row.ObservationSeconds, Is.EqualTo(1.01m));
        Assert.That(row.HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(row.Target!.Source.FirstLine, Is.EqualTo(4));
    }

    [TestCase(TestAssertionMode.ContinuousHold, ProtocolAssertionVerdict.Violation)]
    [TestCase(TestAssertionMode.ContinuousConstraint, ProtocolAssertionVerdict.Pass)]
    public async Task SameFrameExitPriorityIsNotChangedByDebounce(TestAssertionMode mode, ProtocolAssertionVerdict verdict)
    {
        var result = await Run(mode,
            "0.99 1 100 Rx d 2 00 01\n1 1 100 Rx d 2 01 01\n1.02 1 100 Rx d 2 01 01\n1.04 1 100 Rx d 2 00 00\n",
            configure: r => r with { Target = Condition(0x100, "Condition", "S") });
        var row = result.Rows.Single();
        Assert.That(row.Verdict, Is.EqualTo(verdict));
        Assert.That(row.ObservationSeconds, Is.EqualTo(1.04m));
        Assert.That(row.Target!.NumericValue, Is.EqualTo(mode == TestAssertionMode.ContinuousHold ? 0m : 1m));
        Assert.That(row.Target.Source.FirstLine, Is.EqualTo(mode == TestAssertionMode.ContinuousHold ? 5 : 4));
    }

    private async Task<(ProtocolRunSummary Summary, List<ProtocolAssertionResult> Rows, List<ProtocolTriggerAudit> Audits)> Run(
        TestAssertionMode mode, string frames, double filter = 20, double duration = 40,
        Func<TestRuleDefinition, TestRuleDefinition>? configure = null,
        Func<ProtocolAssertionResult, CancellationToken, ValueTask>? consume = null, CancellationToken token = default)
    {
        var dbc = Path.Combine(root, "independent.dbc"); var asc = Path.Combine(root, "independent.asc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Condition: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\n SG_ S : 8|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 257 Target: 8 ECU\n SG_ B : 0|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 258 Gate: 8 ECU\n SG_ P : 0|8@1+ (1,0) [0|255] \"\" ECU\n");
        await File.WriteAllTextAsync(asc, "base hex timestamps absolute\n" + frames);
        var rule = new TestRuleDefinition { Name = "Independent filtered check", Trigger = Condition(0x100, "Condition", "A"),
            Target = Condition(0x101, "Target", "B"), HoldMilliseconds = TestOperand.Numeric(filter), AssertionMode = mode,
            ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(duration) : null };
        var definition = new TestCaseDefinition { Name = "Independent debounced continuous", Dbc = new("independent.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
            Rules = [configure?.Invoke(rule) ?? rule] };
        var rows = new List<ProtocolAssertionResult>(); var audits = new List<ProtocolTriggerAudit>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(asc), async (row, ct) =>
            { if (consume is not null) await consume(row, ct); rows.Add(row); }, token,
            (audit, _) => { audits.Add(audit); return ValueTask.CompletedTask; });
        return (summary, rows, audits);
    }
    private static TestSignalCondition Condition(uint id, string message, string signal) => new()
    { Signal = new(id, CanFrameFormat.Standard, null, message, signal, ""), Value = TestOperand.Numeric(1) };
}
