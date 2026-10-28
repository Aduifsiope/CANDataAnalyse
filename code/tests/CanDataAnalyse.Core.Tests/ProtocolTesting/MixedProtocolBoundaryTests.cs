using System.Globalization;
using System.Text.Json;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class MixedProtocolBoundaryTests
{
    private string directory = null!;
    [SetUp]
    public void SetUp() { directory = Path.Combine(Path.GetTempPath(), "mixed-boundary-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory); }
    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [TestCase(false)]
    [TestCase(true)]
    public async Task FourModesKeepTheirOwnObservationAndSourceEvidence(bool csv)
    {
        var input = await CreateInput([.. Prefix, new("1.01", 0x101, "01"), new("1.025", 0x100, "00")], csv);
        var run = await Run(input);
        Assert.That(run.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
        Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Check(run, input, TestAssertionMode.ImmediateState, ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", 1m, 1);
        Check(run, input, TestAssertionMode.TimedResponse, ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 1.01m, 4);
        Check(run, input, TestAssertionMode.ContinuousHold, ProtocolAssertionVerdict.Pass, "CONTINUOUS_HOLD_COMPLETED", 1.02m, 4);
        Check(run, input, TestAssertionMode.ContinuousConstraint, ProtocolAssertionVerdict.Pass, "CONSTRAINT_CONDITION_EXITED", 1.025m, 4);
        Assert.That(run.Results.Single(r => r.AssertionMode == TestAssertionMode.TimedResponse).ActualResponseMilliseconds, Is.EqualTo(10m));
        Assert.That(run.Results.Single(r => r.AssertionMode == TestAssertionMode.ContinuousConstraint).FinalTrigger!.NumericValue, Is.EqualTo(3m));
        await CheckReplayOrderIndependence(input, run);
    }

    [TestCase("1.0199999", false)]
    [TestCase("1.0200000", false)]
    [TestCase("1.0200001", true)]
    public async Task ARealBadTargetAtTheClosedEndpointAffectsOnlyStillCheckingModes(string badTime, bool holdPassed)
    {
        var input = await CreateInput([.. Prefix, new("1.01", 0x101, "01"), new(badTime, 0x101, "00"), new("1.03", 0x100, "00")]);
        var run = await Run(input); var bad = decimal.Parse(badTime, CultureInfo.InvariantCulture);
        Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail)); Assert.That(run.Results, Has.Count.EqualTo(4));
        Check(run, input, TestAssertionMode.ImmediateState, ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", 1m, 1);
        Check(run, input, TestAssertionMode.TimedResponse, ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 1.01m, 4);
        Check(run, input, TestAssertionMode.ContinuousHold, holdPassed ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation,
            holdPassed ? "CONTINUOUS_HOLD_COMPLETED" : "CONTINUOUS_HOLD_MISMATCHED", holdPassed ? 1.02m : bad, holdPassed ? 4 : 5);
        Check(run, input, TestAssertionMode.ContinuousConstraint, ProtocolAssertionVerdict.Violation, "CONSTRAINT_TARGET_MISMATCHED", bad, 5);
        await CheckReplayOrderIndependence(input, run);
    }

    [TestCase("exit-first")]
    [TestCase("bad-first")]
    [TestCase("same-frame")]
    public async Task ConditionExitPriorityDoesNotRemoveTheContinuousHoldEndpointCheck(string ordering)
    {
        var packed = ordering == "same-frame";
        var frames = packed ? new Frame[] { new("0.99", 0x100, "00 01", 2), new("0.997", 0x102, "01"),
                new("1", 0x100, "01 01", 2), new("1.01", 0x100, "01 01", 2), new("1.02", 0x100, "00 00", 2) }
            : [.. Prefix, new("1.01", 0x101, "01"),
                ordering == "exit-first" ? new("1.02", 0x100, "00") : new("1.02", 0x101, "00"),
                ordering == "exit-first" ? new("1.02", 0x101, "00") : new("1.02", 0x100, "00")];
        var input = await CreateInput(frames, packed: packed); var run = await Run(input);
        var trigger = packed ? 2 : 3; var good = packed ? 3 : 4; var bad = ordering == "exit-first" ? 6 : packed ? 4 : 5;
        var constraintPassed = ordering != "bad-first";
        Assert.That(run.Results, Has.Count.EqualTo(4)); Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
        Check(run, input, TestAssertionMode.ImmediateState, ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", 1m, packed ? 2 : 1, triggerIndex: trigger);
        Check(run, input, TestAssertionMode.TimedResponse, ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 1.01m, good, triggerIndex: trigger);
        Check(run, input, TestAssertionMode.ContinuousHold, ProtocolAssertionVerdict.Violation, "CONTINUOUS_HOLD_MISMATCHED", 1.02m, bad, triggerIndex: trigger);
        var constraint = Check(run, input, TestAssertionMode.ContinuousConstraint, constraintPassed ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation,
            constraintPassed ? "CONSTRAINT_CONDITION_EXITED" : "CONSTRAINT_TARGET_MISMATCHED", 1.02m, constraintPassed ? good : bad, triggerIndex: trigger);
        Assert.That(constraint.CompletionSource!.FirstLine, Is.EqualTo(input.Line(packed ? 4 : 5)));
        await CheckReplayOrderIndependence(input, run);
    }

    [TestCase("1.0199999", false)]
    [TestCase("1.0200000", true)]
    [TestCase("1.0200001", true)]
    public async Task EndOfInputDoesNotTurnCachedStateIntoAReceivedResponse(string endTime, bool windowCovered)
    {
        var input = await CreateInput([.. Prefix, new(endTime, 0x200, "00")]); var run = await Run(input);
        var end = decimal.Parse(endTime, CultureInfo.InvariantCulture);
        Assert.That(run.Results, Has.Count.EqualTo(4));
        Assert.That(run.Summary.Verdict, Is.EqualTo(windowCovered ? ProtocolRunVerdict.Fail : ProtocolRunVerdict.Indeterminate));
        Check(run, input, TestAssertionMode.ImmediateState, ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", 1m, 1);
        Check(run, input, TestAssertionMode.TimedResponse, windowCovered ? ProtocolAssertionVerdict.Violation : ProtocolAssertionVerdict.Indeterminate,
            windowCovered ? "RESPONSE_TIMEOUT" : "RESPONSE_INPUT_ENDED", windowCovered ? 1.02m : end, 1);
        Check(run, input, TestAssertionMode.ContinuousHold, windowCovered ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Indeterminate,
            windowCovered ? "CONTINUOUS_HOLD_COMPLETED" : "CONTINUOUS_HOLD_INPUT_ENDED", windowCovered ? 1.02m : end, 1);
        var constraint = Check(run, input, TestAssertionMode.ContinuousConstraint, ProtocolAssertionVerdict.Pass, "CONSTRAINT_OBSERVATION_COMPLETED", end, 1);
        Assert.That(constraint.IsObservationLimited, Is.True); await CheckReplayOrderIndependence(input, run);
    }

    [TestCase("target")]
    [TestCase("trigger")]
    public async Task SharedSamplesStillUseEachRulesOwnValidity(string shortValidity)
    {
        var input = await CreateInput([.. Prefix, new("1.02", 0x101, "01"), new("1.03", 0x100, "00")], change: rule =>
            shortValidity == "target" && rule.AssertionMode == TestAssertionMode.ContinuousHold
                ? rule with { Target = rule.Target with { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 10 } } }
                : shortValidity == "trigger" && rule.AssertionMode == TestAssertionMode.ContinuousConstraint
                    ? rule with { Trigger = rule.Trigger with { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 10 } } } : rule);
        var run = await Run(input); Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Check(run, input, TestAssertionMode.ImmediateState, ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", 1m, 1);
        Check(run, input, TestAssertionMode.TimedResponse, ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 1.02m, 4);
        if (shortValidity == "target")
        {
            var hold = Check(run, input, TestAssertionMode.ContinuousHold, ProtocolAssertionVerdict.Indeterminate, "CONTINUOUS_HOLD_DATA_EXPIRED",
                1.005m, 1, "DATA_EXPIRED", evidenceTime: 1.02m);
            Assert.That(hold.EvidenceGapSeconds, Is.EqualTo(1.005m)); Assert.That(hold.EvidenceGapSource!.FirstLine, Is.EqualTo(input.Line(4)));
            Assert.That(hold.Target!.DataValidity.Milliseconds, Is.EqualTo(10));
            Check(run, input, TestAssertionMode.ContinuousConstraint, ProtocolAssertionVerdict.Pass, "CONSTRAINT_CONDITION_EXITED", 1.03m, 4);
        }
        else
        {
            Check(run, input, TestAssertionMode.ContinuousHold, ProtocolAssertionVerdict.Pass, "CONTINUOUS_HOLD_COMPLETED", 1.02m, 4);
            var constraint = Check(run, input, TestAssertionMode.ContinuousConstraint, ProtocolAssertionVerdict.Indeterminate, "CONSTRAINT_TRIGGER_EXPIRED",
                1.01m, 1, evidenceTime: 1.02m);
            Assert.That(constraint.EvidenceGapSeconds, Is.EqualTo(1.01m)); Assert.That(constraint.FinalTrigger!.InvalidReason, Is.EqualTo("DATA_EXPIRED"));
            Assert.That(constraint.FinalTrigger.DataValidity.Milliseconds, Is.EqualTo(10));
        }
        await CheckReplayOrderIndependence(input, run);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CancelKeepsTheImmediateConclusionAndClosesOnlyPendingModes(bool reversed)
    {
        var input = await CreateInput([.. Prefix, new("1.01", 0x101, "01"), new("1.025", 0x100, "00")]);
        if (reversed) input = input with { Definition = input.Definition with { Rules = input.Definition.Rules.Reverse().ToArray() } };
        using var cancellation = new CancellationTokenSource();
        var run = await Run(input, cancellation.Token, result => { if (result.AssertionMode == TestAssertionMode.ImmediateState) cancellation.Cancel(); });
        Assert.That(run.Results, Has.Count.EqualTo(4)); Assert.That(run.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Partial));
        Check(run, input, TestAssertionMode.ImmediateState, ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", 1m, 1);
        Check(run, input, TestAssertionMode.TimedResponse, ProtocolAssertionVerdict.Canceled, "RESPONSE_CANCELED", 1m, 1);
        Check(run, input, TestAssertionMode.ContinuousHold, ProtocolAssertionVerdict.Canceled, "CONTINUOUS_HOLD_CANCELED", 1m, 1);
        Check(run, input, TestAssertionMode.ContinuousConstraint, ProtocolAssertionVerdict.Canceled, "CONSTRAINT_CANCELED", 1m, 1);
        Assert.That(run.Summary.Rules.Sum(r => r.CanceledCount), Is.EqualTo(3));
    }

    [Test]
    public async Task PreconditionsAreFrozenPerTriggerAndDoNotModifyAlreadyRunningInstances()
    {
        var input = await CreateInput([.. Prefix, new("1.005", 0x102, "00"), new("1.01", 0x101, "01"),
            new("1.03", 0x100, "00"), new("1.04", 0x100, "01"), new("1.065", 0x200, "00")]);
        var run = await Run(input); Assert.That(run.Results, Has.Count.EqualTo(8)); Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Check(run, input, TestAssertionMode.ImmediateState, ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", 1m, 1);
        Check(run, input, TestAssertionMode.TimedResponse, ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 1.01m, 5);
        Check(run, input, TestAssertionMode.ContinuousHold, ProtocolAssertionVerdict.Pass, "CONTINUOUS_HOLD_COMPLETED", 1.02m, 5);
        Check(run, input, TestAssertionMode.ContinuousConstraint, ProtocolAssertionVerdict.Pass, "CONSTRAINT_CONDITION_EXITED", 1.03m, 5);
        foreach (var mode in Enum.GetValues<TestAssertionMode>())
        {
            Check(run, input, mode, ProtocolAssertionVerdict.NotApplicable, "PRECONDITION_FALSE", 1.04m, 5, triggerIndex: 7, instance: 2);
            var summary = run.Summary.Rules.Single(r => r.RuleId == input.Definition.Rules.Single(rule => rule.AssertionMode == mode).Id);
            Assert.That(summary.Passed, Is.EqualTo(1)); Assert.That(summary.NotApplicable, Is.EqualTo(1));
        }
        await CheckReplayOrderIndependence(input, run);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SharedPhysicalValuesKeepPerRuleComparisonsAndTolerances(bool tolerance)
    {
        var input = await CreateInput([.. Prefix, new("1.01", 0x101, "02"), new("1.025", 0x100, "00")], change: rule => rule with
        {
            Target = rule.Target with
            {
                Comparison = (rule.AssertionMode, tolerance) switch
                {
                    (TestAssertionMode.ImmediateState, false) => TestComparison.LessOrEqual,
                    (TestAssertionMode.TimedResponse, false) => TestComparison.Greater,
                    (TestAssertionMode.ContinuousHold, false) => TestComparison.Less,
                    (TestAssertionMode.ContinuousConstraint, false) => TestComparison.GreaterOrEqual,
                    (TestAssertionMode.TimedResponse or TestAssertionMode.ContinuousConstraint, true) => TestComparison.NotEqual,
                    _ => TestComparison.Equal
                },
                Value = TestOperand.Numeric((rule.AssertionMode, tolerance) switch
                {
                    (TestAssertionMode.ContinuousHold, false) or (TestAssertionMode.ContinuousConstraint, true) => 7,
                    (TestAssertionMode.ImmediateState, true) => 4,
                    _ => 5
                }),
                Tolerance = TestOperand.Numeric(tolerance ? rule.AssertionMode == TestAssertionMode.ContinuousHold ? 2 : 1 : 0)
            }
        });
        var run = await Run(input); Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
        Check(run, input, TestAssertionMode.ImmediateState, ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", 1m, 1);
        Check(run, input, TestAssertionMode.TimedResponse, ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED", 1.01m, 4);
        Check(run, input, TestAssertionMode.ContinuousHold, tolerance ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation,
            tolerance ? "CONTINUOUS_HOLD_COMPLETED" : "CONTINUOUS_HOLD_MISMATCHED", tolerance ? 1.02m : 1.01m, 4);
        Check(run, input, TestAssertionMode.ContinuousConstraint, tolerance ? ProtocolAssertionVerdict.Violation : ProtocolAssertionVerdict.Pass,
            tolerance ? "CONSTRAINT_TARGET_MISMATCHED" : "CONSTRAINT_CONDITION_EXITED", tolerance ? 1.01m : 1.025m, 4);
        await CheckReplayOrderIndependence(input, run);
    }

    private static readonly Frame[] Prefix = [new("0.99", 0x100, "00"), new("0.995", 0x101, "01"), new("0.997", 0x102, "01"), new("1", 0x100, "01")];
    private sealed record Frame(string Time, uint Id, string Data, int Dlc = 1);
    private sealed record Input(TestCaseDefinition Definition, string Dbc, string Log, Frame[] Frames, CsvTemplate? Template)
    { public int Line(int index) => index + (Template is null ? 2 : 1); }
    private sealed record RunResult(ProtocolRunSummary Summary, List<ProtocolAssertionResult> Results, List<ProtocolTriggerAudit> Audits);

    private async Task<Input> CreateInput(Frame[] frames, bool csv = false, Func<TestRuleDefinition, TestRuleDefinition>? change = null, bool packed = false)
    {
        var dbc = Path.Combine(directory, "independent.dbc");
        await File.WriteAllTextAsync(dbc, packed ? """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (2,3) [3|513] "" ECU
             SG_ B : 8|8@1+ (2,3) [3|513] "" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (2,3) [3|513] "" ECU
            """ : """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (2,3) [3|513] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (2,3) [3|513] "" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (2,3) [3|513] "" ECU
            """);
        var log = Path.Combine(directory, "independent." + (csv ? "csv" : "asc"));
        var lines = frames.Select(f => csv
            ? $"{f.Time},{f.Id:X},{f.Dlc},{f.Data},{(f.Id == 0x101 ? 2 : 1)},{(f.Id == 0x101 ? "Tx" : "Rx")}"
            : $"{f.Time} {(f.Id == 0x101 ? 2 : 1)} {f.Id:X} {(f.Id == 0x101 ? "Tx" : "Rx")} d {f.Dlc} {f.Data}");
        await File.WriteAllLinesAsync(log, csv ? lines : new[] { "base hex timestamps absolute" }.Concat(lines));
        var template = csv ? new CsvTemplate("Independent mixed CSV", CsvFileEncoding.Utf8, ",", 0,
            new(Timestamp: 1, CanId: 2, Dlc: 3, Data: 4, Channel: 5, Direction: 6), CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes) : null;
        var trigger = new TestSignalCondition { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(5) };
        var target = new TestSignalCondition { Signal = new(packed ? 0x100u : 0x101u, CanFrameFormat.Standard, null, packed ? "Condition" : "Target", "B", ""), Value = TestOperand.Numeric(5) };
        var gate = new TestSignalCondition { Signal = new(0x102, CanFrameFormat.Standard, null, "Gate", "P", ""), Value = TestOperand.Numeric(5) };
        var rules = new[] { TestAssertionMode.ImmediateState, TestAssertionMode.TimedResponse, TestAssertionMode.ContinuousHold, TestAssertionMode.ContinuousConstraint }
            .Select(mode => new TestRuleDefinition { Name = mode.ToString(), Trigger = trigger, Target = target, Preconditions = [gate], AssertionMode = mode,
                ResponseMilliseconds = mode == TestAssertionMode.TimedResponse ? TestOperand.Numeric(20) : null,
                ResponseSatisfaction = mode == TestAssertionMode.TimedResponse ? TestResponseSatisfaction.ReceiveExpectedValue : null,
                RetriggerPolicy = mode == TestAssertionMode.TimedResponse ? TestRetriggerPolicy.Independent : null,
                ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(20) : null })
            .Select(r => change?.Invoke(r) ?? r).ToArray();
        return new(new() { Name = "Independent four-mode boundary", Dbc = new("independent.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))), Rules = rules }, dbc, log, frames, template);
    }
    private static async Task<RunResult> Run(Input input, CancellationToken token = default, Action<ProtocolAssertionResult>? onResult = null)
    {
        var results = new List<ProtocolAssertionResult>(); var audits = new List<ProtocolTriggerAudit>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.Dbc, new(input.Log, input.Template),
            (result, _) => { results.Add(result); onResult?.Invoke(result); return ValueTask.CompletedTask; }, token,
            (audit, _) => { audits.Add(audit); return ValueTask.CompletedTask; });
        Assert.That(summary.InputIssues, Is.Empty); Assert.That(audits, Is.Empty);
        Assert.That(results.All(r => r.RunId == summary.RunId), Is.True);
        foreach (var rule in summary.Rules)
        {
            Assert.That(rule.PendingCount, Is.Zero);
            Assert.That(rule.TriggerCount, Is.EqualTo(rule.Passed + rule.Violations + rule.Indeterminate + rule.NotApplicable + rule.CanceledCount + rule.ReplacedCount + rule.IgnoredCount));
            Assert.That(results.Count(r => r.RuleId == rule.RuleId), Is.EqualTo(rule.TriggerCount));
        }
        return new(summary, results, audits);
    }
    private static ProtocolAssertionResult Check(RunResult run, Input input, TestAssertionMode mode, ProtocolAssertionVerdict verdict, string reason, decimal observation, int targetIndex,
        string? targetInvalid = null, int triggerIndex = 3, long instance = 1, decimal? evidenceTime = null)
    {
        var result = run.Results.Single(r => r.AssertionMode == mode && r.InstanceNumber == instance);
        var now = decimal.Parse(input.Frames[triggerIndex].Time, CultureInfo.InvariantCulture);
        var sample = decimal.Parse(input.Frames[targetIndex].Time, CultureInfo.InvariantCulture);
        Assert.That(result.RuleId, Is.EqualTo(input.Definition.Rules.Single(r => r.AssertionMode == mode).Id));
        Assert.That(result.TriggerSeconds, Is.EqualTo(now)); Assert.That(result.TriggerSource.FirstLine, Is.EqualTo(input.Line(triggerIndex)));
        Assert.That(result.Verdict, Is.EqualTo(verdict)); Assert.That(result.ReasonCode, Is.EqualTo(reason));
        Assert.That(result.ObservationSeconds, Is.EqualTo(observation));
        Assert.That(result.DeadlineSeconds, Is.EqualTo(mode == TestAssertionMode.ContinuousHold || mode == TestAssertionMode.TimedResponse && verdict != ProtocolAssertionVerdict.NotApplicable ? now + 0.02m : null));
        Assert.That(result.Target!.Source.FirstLine, Is.EqualTo(input.Line(targetIndex))); Assert.That(result.Target.Source.FilePath, Is.EqualTo(input.Log));
        Assert.That(result.Target.SampleSeconds, Is.EqualTo(sample)); Assert.That(result.Target.AgeMilliseconds, Is.EqualTo(((evidenceTime ?? observation) - sample) * 1000));
        var targetByte = input.Definition.Rules[0].Target.Signal!.MessageId == 0x100 ? 1 : 0;
        Assert.That(result.Target.NumericValue, Is.EqualTo(Convert.ToInt32(input.Frames[targetIndex].Data.Split(' ')[targetByte], 16) * 2m + 3m));
        Assert.That(result.Target.InvalidReason, Is.EqualTo(targetInvalid));
        var preIndex = Array.FindLastIndex(input.Frames, triggerIndex, f => f.Id == 0x102);
        var preTime = decimal.Parse(input.Frames[preIndex].Time, CultureInfo.InvariantCulture);
        var pre = result.Preconditions.Single()!; Assert.That(pre.Source.FirstLine, Is.EqualTo(input.Line(preIndex)));
        Assert.That(pre.SampleSeconds, Is.EqualTo(preTime)); Assert.That(pre.NumericValue, Is.EqualTo(Convert.ToInt32(input.Frames[preIndex].Data, 16) * 2m + 3m));
        Assert.That(pre.AgeMilliseconds, Is.EqualTo((now - preTime) * 1000)); Assert.That(pre.InvalidReason, Is.Null);
        return result;
    }
    private static async Task CheckReplayOrderIndependence(Input input, RunResult original)
    {
        var repeated = await Run(input with { Definition = input.Definition with { Rules = input.Definition.Rules.Reverse().ToArray() } });
        Assert.That(repeated.Summary.RunId, Is.Not.EqualTo(original.Summary.RunId));
        Assert.That(JsonSerializer.Serialize(repeated.Results.OrderBy(r => r.RuleId).ThenBy(r => r.InstanceNumber).Select(r => r with { RunId = Guid.Empty })),
            Is.EqualTo(JsonSerializer.Serialize(original.Results.OrderBy(r => r.RuleId).ThenBy(r => r.InstanceNumber).Select(r => r with { RunId = Guid.Empty }))));
        Assert.That(repeated.Summary.Verdict, Is.EqualTo(original.Summary.Verdict));
        Assert.That(repeated.Summary.EndReason, Is.EqualTo(original.Summary.EndReason));
        Assert.That(repeated.Summary.Rules.OrderBy(r => r.RuleId), Is.EqualTo(original.Summary.Rules.OrderBy(r => r.RuleId)));
    }
}
