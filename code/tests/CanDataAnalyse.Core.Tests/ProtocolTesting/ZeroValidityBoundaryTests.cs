using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class ZeroValidityBoundaryTests
{
    private string root = null!;
    [SetUp] public void SetUp() { root = Path.Combine(Path.GetTempPath(), "zero-validity-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TearDown] public void TearDown() => Directory.Delete(root, true);

    [TestCase("1", false, ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", "0")]
    [TestCase("0.9999999", false, ProtocolAssertionVerdict.Indeterminate, "DATA_EXPIRED", "0.0001")]
    [TestCase("1", true, ProtocolAssertionVerdict.Indeterminate, "TARGET_NO_SAMPLE", null)]
    public async Task ZeroValidityUsesOnlyAlreadyObservedSamplesAtTheSameTimestamp(string sampleTime, bool after,
        ProtocolAssertionVerdict verdict, string reason, string? age)
    {
        var trigger = "1 1 100 Rx d 1 01\n"; var target = $"{sampleTime} 2 101 Tx d 1 01\n";
        var rule = Rule() with { Target = Zero(Condition(0x101, "Target", "B")) };
        var rows = await Run(rule, "0.99 1 100 Rx d 1 00\n" + (after ? trigger + target : target + trigger));
        var row = rows.Single();
        Assert.That(row.Verdict, Is.EqualTo(verdict)); Assert.That(row.ReasonCode, Is.EqualTo(reason));
        Assert.That(row.TriggerSeconds, Is.EqualTo(1m));
        if (age is null) Assert.That(row.Target, Is.Null);
        else
        {
            Assert.That(row.Target!.AgeMilliseconds, Is.EqualTo(decimal.Parse(age, System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(row.Target.DataValidity, Is.EqualTo(new ResolvedTestDataValidity(0, TestDataValiditySource.ManualOverride, null)));
            Assert.That(row.Target.Source.FirstLine, Is.EqualTo(3));
        }
    }

    [Test]
    public async Task ZeroValidityAllowsTheTriggerFramesOwnDecodedTarget()
    {
        var rule = Rule() with { Target = Zero(Condition(0x100, "Condition", "B")) };
        var rows = await Run(rule, "0.99 1 100 Rx d 2 00 01\n1 1 100 Rx d 2 01 01\n",
            "BO_ 256 Condition: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\n SG_ B : 8|8@1+ (1,0) [0|255] \"\" ECU\n");
        Assert.That(rows.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(rows.Single().Target!.AgeMilliseconds, Is.Zero); Assert.That(rows.Single().Target!.Source, Is.EqualTo(rows.Single().TriggerSource));
    }

    [TestCase("1", false, ProtocolAssertionVerdict.Pass)]
    [TestCase("0.9999999", false, ProtocolAssertionVerdict.Indeterminate)]
    [TestCase("1", true, ProtocolAssertionVerdict.Indeterminate)]
    public async Task PreconditionsWithZeroValidityAlsoRespectTimeAndOriginalOrder(string sampleTime, bool after, ProtocolAssertionVerdict expected)
    {
        var trigger = "1 1 100 Rx d 1 01\n"; var gate = $"{sampleTime} 1 102 Rx d 1 01\n";
        var rows = await Run(Rule() with { Preconditions = [Zero(Condition(0x102, "Gate", "P"))] },
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n" + (after ? trigger + gate : gate + trigger));
        Assert.That(rows.Single().Verdict, Is.EqualTo(expected));
        Assert.That(rows.Single().ReasonCode, Is.EqualTo(expected == ProtocolAssertionVerdict.Pass ? "IMMEDIATE_TARGET_MATCHED" : "PRECONDITION_UNKNOWN"));
    }

    [Test]
    public async Task ZeroDoesNotProvideContinuousEvidenceBetweenDifferentTimestamps()
    {
        var rows = await Run(Rule() with { AssertionMode = TestAssertionMode.ContinuousHold, ContinuousMilliseconds = TestOperand.Numeric(2),
            Target = Zero(Condition(0x101, "Target", "B")) },
            "0.99 1 100 Rx d 1 00\n1 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.001 1 101 Rx d 1 01\n1.002 1 101 Rx d 1 01\n");
        Assert.That(rows.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(rows.Single().ReasonCode, Is.EqualTo("CONTINUOUS_HOLD_DATA_EXPIRED"));
        Assert.That(rows.Single().ObservationSeconds, Is.EqualTo(1m));
    }

    [TestCase(false, ProtocolAssertionVerdict.Violation, "RESPONSE_TIMEOUT")]
    [TestCase(true, ProtocolAssertionVerdict.Pass, "RESPONSE_EXPECTED_RECEIVED")]
    public async Task AZeroResponseWindowStillNeedsARealPostTriggerResponse(bool after, ProtocolAssertionVerdict verdict, string reason)
    {
        var rule = Rule() with { Target = Zero(Condition(0x101, "Target", "B")), AssertionMode = TestAssertionMode.TimedResponse,
            ResponseMilliseconds = TestOperand.Numeric(0), ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue, RetriggerPolicy = TestRetriggerPolicy.Independent };
        var rows = await Run(rule, "0.99 1 100 Rx d 1 00\n1 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n" + (after ? "1 1 101 Rx d 1 01\n" : ""));
        Assert.That(rows.Single().Verdict, Is.EqualTo(verdict)); Assert.That(rows.Single().ReasonCode, Is.EqualTo(reason));
        if (after) Assert.That(rows.Single().Target!.Source.FirstLine, Is.EqualTo(5));
    }

    [TestCase("1", 1)]
    [TestCase("0.9999999", 0)]
    public async Task AnExpiredFalseTriggerSampleCannotProveANewEntry(string falseTime, int count)
    {
        var rows = await Run(Rule() with { Trigger = Zero(Condition(0x100, "Condition", "A")) },
            $"0.99 1 101 Rx d 1 01\n{falseTime} 1 100 Rx d 1 00\n1 1 100 Rx d 1 01\n");
        Assert.That(rows, Has.Count.EqualTo(count));
        if (count != 0) Assert.That(rows.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
    }

    [Test]
    public async Task AFreshNonmatchingSampleIsAViolationRatherThanAnExpiry()
    {
        var rows = await Run(Rule() with { Target = Zero(Condition(0x101, "Target", "B")) },
            "0.99 1 100 Rx d 1 00\n1 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n");
        Assert.That(rows.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(rows.Single().ReasonCode, Is.EqualTo("IMMEDIATE_TARGET_MISMATCHED"));
    }

    private async Task<List<ProtocolAssertionResult>> Run(TestRuleDefinition rule, string frames, string? dbcText = null)
    {
        var dbc = Path.Combine(root, "independent.dbc"); var asc = Path.Combine(root, "independent.asc");
        await File.WriteAllTextAsync(dbc, dbcText ?? "BO_ 256 Condition: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 257 Target: 8 ECU\n SG_ B : 0|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 258 Gate: 8 ECU\n SG_ P : 0|8@1+ (1,0) [0|255] \"\" ECU\n");
        await File.WriteAllTextAsync(asc, "base hex timestamps absolute\n" + frames);
        var definition = new TestCaseDefinition { Name = "Independent zero validity", Dbc = new("independent.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))), Rules = [rule] };
        var rows = new List<ProtocolAssertionResult>();
        await new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(asc), (row, _) => { rows.Add(row); return ValueTask.CompletedTask; });
        return rows;
    }
    private static TestSignalCondition Condition(uint id, string message, string signal) => new()
    { Signal = new(id, CanFrameFormat.Standard, null, message, signal, ""), Value = TestOperand.Numeric(1) };
    private static TestSignalCondition Zero(TestSignalCondition condition) => condition with
    { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 0 } };
    private static TestRuleDefinition Rule() => new() { Name = "Zero age", Trigger = Condition(0x100, "Condition", "A"), Target = Condition(0x101, "Target", "B") };
}
