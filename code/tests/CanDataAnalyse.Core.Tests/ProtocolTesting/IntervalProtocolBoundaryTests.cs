using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class IntervalProtocolBoundaryTests
{
    private string root = null!;
    [SetUp] public void SetUp() { root = Path.Combine(Path.GetTempPath(), "interval-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TearDown] public void TearDown() => Directory.Delete(root, true);

    private static IEnumerable<TestCaseData> Boundaries()
    {
        foreach (var role in new[] { "Trigger", "Precondition", "Target" })
        foreach (var comparison in new[] { TestComparison.Inside, TestComparison.Outside })
        foreach (var (raw, inside) in new[] { (99, false), (100, true), (150, true), (200, true), (201, false) })
            yield return new TestCaseData(role, comparison, raw, comparison == TestComparison.Inside ? inside : !inside);
    }

    [TestCaseSource(nameof(Boundaries))]
    public async Task EachBoundaryHasIndependentFramesForEachConditionRole(string role, TestComparison comparison, int raw, bool matches)
    {
        var rule = Rule();
        var interval = Condition(role == "Trigger" ? "A" : role == "Target" ? "B" : "P") with
        { Comparison = comparison, Value = TestOperand.Numeric(10), UpperValue = TestOperand.Numeric(20), Tolerance = TestOperand.Numeric(999) };
        rule = role switch { "Trigger" => rule with { Trigger = interval }, "Target" => rule with { Target = interval }, _ => rule with { Preconditions = [interval] } };
        var a0 = role == "Trigger" && comparison == TestComparison.Outside ? 150 : 0;
        var a = role == "Trigger" ? raw : 10; var b = role == "Target" ? raw : 10; var p = role == "Precondition" ? raw : 10;
        var (definition, dbc, log) = await Input(rule, $"0.99 1 100 Rx d 3 {a0:X2} {b:X2} {p:X2}\n1 2 100 Tx d 3 {a:X2} {b:X2} {p:X2}\n");
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(log), (row, _) => { results.Add(row); return ValueTask.CompletedTask; });
        if (role == "Trigger" && !matches)
        { Assert.That(results, Is.Empty); Assert.That(summary.Rules.Single().State, Is.EqualTo(ProtocolRuleState.NotTriggered)); return; }
        var result = results.Single();
        Assert.That(result.Verdict, Is.EqualTo(matches ? ProtocolAssertionVerdict.Pass : role == "Precondition" ? ProtocolAssertionVerdict.NotApplicable : ProtocolAssertionVerdict.Violation));
        Assert.That(result.TriggerSeconds, Is.EqualTo(1m)); Assert.That(result.TriggerSource.FirstLine, Is.EqualTo(3));
        var sample = role == "Precondition" ? result.Preconditions.Single() : role == "Target" ? result.Target : null;
        if (sample is not null)
        { Assert.That(sample.NumericValue, Is.EqualTo(raw / 10m)); Assert.That(sample.Source.FirstLine, Is.EqualTo(3)); }
    }

    [TestCase(TestComparison.Inside, 99, false)]
    [TestCase(TestComparison.Inside, 100, true)]
    [TestCase(TestComparison.Inside, 101, false)]
    [TestCase(TestComparison.Outside, 99, true)]
    [TestCase(TestComparison.Outside, 100, false)]
    [TestCase(TestComparison.Outside, 101, true)]
    public async Task EqualBoundsFormASingleValueClosedInterval(TestComparison comparison, int raw, bool matches)
    {
        var rule = Rule() with { Target = Condition("B") with { Comparison = comparison, Value = TestOperand.Numeric(10), UpperValue = TestOperand.Numeric(10) } };
        var (definition, dbc, log) = await Input(rule, $"0.99 1 100 Rx d 3 00 {raw:X2} 0A\n1 1 100 Rx d 3 0A {raw:X2} 0A\n");
        var rows = new List<ProtocolAssertionResult>();
        await new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(log), (row, _) => { rows.Add(row); return ValueTask.CompletedTask; });
        Assert.That(rows.Single().Verdict, Is.EqualTo(matches ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation));
    }

    [TestCase(TestAssertionMode.ImmediateState, TestComparison.Inside)]
    [TestCase(TestAssertionMode.TimedResponse, TestComparison.Inside)]
    [TestCase(TestAssertionMode.ContinuousHold, TestComparison.Inside)]
    [TestCase(TestAssertionMode.ContinuousConstraint, TestComparison.Inside)]
    [TestCase(TestAssertionMode.ImmediateState, TestComparison.Outside)]
    [TestCase(TestAssertionMode.TimedResponse, TestComparison.Outside)]
    [TestCase(TestAssertionMode.ContinuousHold, TestComparison.Outside)]
    [TestCase(TestAssertionMode.ContinuousConstraint, TestComparison.Outside)]
    public async Task AllFourAssertionModesUseTheSameIntervalComparison(TestAssertionMode mode, TestComparison comparison)
    {
        var raw = comparison == TestComparison.Inside ? 200 : 99;
        var rule = Rule() with { AssertionMode = mode,
            Target = Condition("B") with { Comparison = comparison, Value = TestOperand.Numeric(10), UpperValue = TestOperand.Numeric(20) },
            ResponseMilliseconds = mode == TestAssertionMode.TimedResponse ? TestOperand.Numeric(20) : null,
            ResponseSatisfaction = mode == TestAssertionMode.TimedResponse ? TestResponseSatisfaction.ReceiveExpectedValue : null,
            RetriggerPolicy = mode == TestAssertionMode.TimedResponse ? TestRetriggerPolicy.Independent : null,
            ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(20) : null };
        var (definition, dbc, log) = await Input(rule, $"0.99 1 100 Rx d 3 00 {raw:X2} 0A\n1 1 100 Rx d 3 0A {raw:X2} 0A\n1.01 1 100 Rx d 3 0A {raw:X2} 0A\n1.02 1 100 Rx d 3 00 {raw:X2} 0A\n1.03 1 100 Rx d 3 00 {raw:X2} 0A\n");
        var rows = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(log), (row, _) => { rows.Add(row); return ValueTask.CompletedTask; });
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass)); Assert.That(rows.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(rows.Single().TriggerSeconds, Is.EqualTo(1m));
    }

    [TestCase(150, true)]
    [TestCase(151, false)]
    public async Task BothBoundsCanReferenceFrozenNumericParameters(int raw, bool matches)
    {
        var rule = Rule() with { Target = Condition("B") with { Comparison = TestComparison.Inside, Value = TestOperand.Reference("Low"), UpperValue = TestOperand.Reference("High") } };
        var (definition, dbc, log) = await Input(rule, $"0.99 1 100 Rx d 3 00 {raw:X2} 0A\n1 1 100 Rx d 3 0A {raw:X2} 0A\n");
        definition = definition with { Parameters = [new() { Name = "Low", DefaultValue = TestOperand.Numeric(10), Unit = "V" }, new() { Name = "High", DefaultValue = TestOperand.Numeric(20), Unit = "V" }] };
        var rows = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(log), (row, _) => { rows.Add(row); return ValueTask.CompletedTask; },
            parameterOverrides: new Dictionary<string, TestOperand> { ["High"] = TestOperand.Numeric(15) });
        Assert.That(rows.Single().Verdict, Is.EqualTo(matches ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation));
        Assert.That(summary.Parameters.Single(p => p.Name == "High").Value.Number, Is.EqualTo(15));
        Assert.That(definition.Parameters.Single(p => p.Name == "High").DefaultValue.Number, Is.EqualTo(20));
    }

    [TestCase("missing", "VALUE_INVALID")]
    [TestCase("reversed", "INTERVAL_INVALID")]
    [TestCase("nonfinite", "VALUE_INVALID")]
    [TestCase("precision", "NUMERIC_PRECISION_UNSUPPORTED")]
    [TestCase("unknown_parameter", "PARAMETER_NOT_FOUND")]
    [TestCase("wrong_type", "PARAMETER_TYPE_MISMATCH")]
    [TestCase("wrong_unit", "PARAMETER_UNIT_MISMATCH")]
    public async Task InvalidUpperBoundsAreRejectedBeforeReplay(string scenario, string code)
    {
        var upper = scenario switch
        {
            "missing" => null, "reversed" => TestOperand.Numeric(-1), "nonfinite" => TestOperand.Numeric(double.NaN),
            "precision" => TestOperand.Numeric(1e-29), _ => TestOperand.Reference("Upper")
        };
        var rule = Rule() with { Target = Condition("B") with { Comparison = TestComparison.Inside, Value = TestOperand.Numeric(0), UpperValue = upper } };
        var (definition, dbc, log) = await Input(rule, "0.99 1 100 Rx d 3 00 0A 0A\n1 1 100 Rx d 3 0A 0A 0A\n");
        if (scenario is "wrong_type" or "wrong_unit") definition = definition with { Parameters = [new()
        { Name = "Upper", Type = scenario == "wrong_type" ? TestParameterType.Duration : TestParameterType.Number,
            Unit = scenario == "wrong_type" ? "ms" : "A", DefaultValue = TestOperand.Numeric(20) }] };
        var issues = ProtocolRunConfigurationValidator.Validate(definition, new CustomDbcParser().ParseFile(dbc).Database, definition.Dbc!.Sha256);
        Assert.That(issues.Any(issue => issue.Code == code && issue.FieldPath == (code == "INTERVAL_INVALID" ? "Target" : "Target.UpperValue")), Is.True);
        var called = false;
        if (scenario == "nonfinite")
        {
            Assert.That(Assert.Throws<InvalidDataException>(() => new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(log),
                (_, _) => { called = true; return ValueTask.CompletedTask; }))!.Message, Is.EqualTo("TEST_JSON_INVALID"));
            Assert.That(called, Is.False); return;
        }
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(() => new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(log),
            (_, _) => { called = true; return ValueTask.CompletedTask; }));
        Assert.That(exception!.Issues.Select(issue => issue.Code), Does.Contain(code)); Assert.That(called, Is.False);
    }

    private async Task<(TestCaseDefinition Definition, string Dbc, string Log)> Input(TestRuleDefinition rule, string frames)
    {
        var dbc = Path.Combine(root, "independent.dbc"); var log = Path.Combine(root, "independent.asc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Packed: 8 ECU\n SG_ A : 0|8@1+ (0.1,0) [0|25.5] \"V\" ECU\n SG_ B : 8|8@1+ (0.1,0) [0|25.5] \"V\" ECU\n SG_ P : 16|8@1+ (0.1,0) [0|25.5] \"V\" ECU\n");
        await File.WriteAllTextAsync(log, "base hex timestamps absolute\n" + frames);
        return (new() { Name = "Closed interval", Dbc = new("independent.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))), Rules = [rule] }, dbc, log);
    }
    private static TestSignalCondition Condition(string name) => new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Packed", name, "V"), Value = TestOperand.Numeric(1) };
    private static TestRuleDefinition Rule() => new() { Name = "Independent interval", Trigger = Condition("A"), Target = Condition("B") };
}
