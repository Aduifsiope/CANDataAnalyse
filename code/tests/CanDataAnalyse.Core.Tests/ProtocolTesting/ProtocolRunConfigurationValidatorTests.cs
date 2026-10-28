using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class ProtocolRunConfigurationValidatorTests
{
    private string directory = null!;
    [SetUp] public void SetUp() { directory = Path.Combine(Path.GetTempPath(), "run-config-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory); }
    [TearDown] public void TearDown() => Directory.Delete(directory, true);

    [TestCase(4.9999999, false)]
    [TestCase(5.0, true)]
    [TestCase(5.0000001, true)]
    [TestCase(9.9999999, true)]
    [TestCase(10.0, true)]
    [TestCase(10.0000001, false)]
    public async Task PreflightAndActualReplayAgreeAtBothParameterRangeBoundaries(double value, bool accepted)
    {
        var dbc = Path.Combine(directory, "independent.dbc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "V" ECU
            """);
        var log = Path.Combine(directory, "independent.asc");
        await File.WriteAllTextAsync(log, "base hex timestamps absolute\n0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 05\n1 1 100 Rx d 1 01\n");
        var hash = TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc));
        var definition = new TestCaseDefinition
        {
            Name = "Override range", Dbc = new("independent.dbc", hash),
            Parameters = [new() { Name = "expected", Unit = "V", Minimum = 5, Maximum = 10, DefaultValue = TestOperand.Numeric(5) }],
            Rules = [new() { Name = "Independent rule",
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", "V"), Value = TestOperand.Reference("expected") } }]
        };
        var values = new Dictionary<string, TestOperand> { ["expected"] = TestOperand.Numeric(value) };
        var database = new CustomDbcParser().ParseFile(dbc).Database;
        var issues = ProtocolRunConfigurationValidator.Validate(definition, database, hash, values);
        if (!accepted)
        {
            Assert.That(issues.Single().Code, Is.EqualTo("PARAMETER_OUT_OF_RANGE"));
            Assert.That(issues.Single().FieldPath, Is.EqualTo("ParameterOverrides[expected]"));
            var replay = Assert.ThrowsAsync<ProtocolTestConfigurationException>(() => new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(log),
                (_, _) => ValueTask.CompletedTask, parameterOverrides: values));
            Assert.That(replay!.Issues, Is.EqualTo(issues));
        }
        else
        {
            Assert.That(issues, Is.Empty); var results = new List<ProtocolAssertionResult>();
            var run = await new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(log),
                (item, _) => { results.Add(item); return ValueTask.CompletedTask; }, parameterOverrides: values);
            Assert.That(run.Verdict, Is.EqualTo(value == 5 ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Fail));
            Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m)); Assert.That(results.Single().TriggerSource.FirstLine, Is.EqualTo(4));
        }
    }

    [TestCase(0, true)]
    [TestCase(1e-26, false)]
    [TestCase(1e-25, true)]
    public async Task PreflightAndReplayUseTheSameExactDurationPrecision(double window, bool accepted)
    {
        var input = await CreateTemporalInput();
        var values = new Dictionary<string, TestOperand> { ["window"] = TestOperand.Numeric(window) };
        var issues = ProtocolRunConfigurationValidator.Validate(input.Definition, input.Database, input.Hash, values);
        if (!accepted)
        {
            Assert.That(issues.Single().Code, Is.EqualTo("DURATION_PRECISION_UNSUPPORTED"));
            Assert.That(issues.Single().FieldPath, Is.EqualTo("ResponseMilliseconds"));
            var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(() => new OfflineProtocolTestRunner().RunAsync(
                input.Definition, input.Dbc, new(input.Log), (_, _) => ValueTask.CompletedTask, parameterOverrides: values));
            Assert.That(exception!.Issues, Is.EqualTo(issues));
        }
        else
        {
            Assert.That(issues, Is.Empty); var results = new List<ProtocolAssertionResult>();
            var run = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.Dbc, new(input.Log),
                (item, _) => { results.Add(item); return ValueTask.CompletedTask; }, parameterOverrides: values);
            Assert.That(run.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
            Assert.That(results.Single().ReasonCode, Is.EqualTo("RESPONSE_TIMEOUT"));
            Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(window == 0 ? 1m : 1.0000000000000000000000000001m));
            Assert.That(results.Single().TriggerSource.FirstLine, Is.EqualTo(4));
        }
    }

    [TestCase(TestRetriggerPolicy.IgnoreOverlap)]
    [TestCase(TestRetriggerPolicy.Restart)]
    public async Task PreflightDoesNotOpenAnUnimplementedNonzeroHoldRetriggerCombination(TestRetriggerPolicy policy)
    {
        var input = await CreateTemporalInput();
        var definition = input.Definition with { Rules = [input.Definition.Rules[0] with { HoldMilliseconds = TestOperand.Numeric(1), RetriggerPolicy = policy }] };
        var issues = ProtocolRunConfigurationValidator.Validate(definition, input.Database, input.Hash);
        Assert.That(issues.Single().Code, Is.EqualTo("RETRIGGER_HOLD_NOT_IMPLEMENTED"));
        Assert.That(issues.Single().FieldPath, Is.EqualTo("HoldMilliseconds"));
        var calls = 0;
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(() => new OfflineProtocolTestRunner().RunAsync(
            definition, input.Dbc, new(input.Log), (_, _) => { calls++; return ValueTask.CompletedTask; },
            triggerAuditConsumer: (_, _) => ValueTask.CompletedTask));
        Assert.That(exception!.Issues, Is.EqualTo(issues)); Assert.That(calls, Is.Zero);
    }

    [Test]
    public async Task AValidRunOverrideCannotMaskAnInvalidSavedDefaultDuringPreflight()
    {
        var input = await CreateTemporalInput();
        var definition = input.Definition with { Parameters = [input.Definition.Parameters[0] with { Minimum = 1, DefaultValue = TestOperand.Numeric(0) }] };
        var values = new Dictionary<string, TestOperand> { ["window"] = TestOperand.Numeric(10) };
        var issues = ProtocolRunConfigurationValidator.Validate(definition, input.Database, input.Hash, values);
        Assert.That(issues.Single().Code, Is.EqualTo("PARAMETER_OUT_OF_RANGE"));
        Assert.That(issues.Single().FieldPath, Is.EqualTo("Parameters[0].DefaultValue"));
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(() => new OfflineProtocolTestRunner().RunAsync(
            definition, input.Dbc, new(input.Log), (_, _) => ValueTask.CompletedTask, parameterOverrides: values));
        Assert.That(exception!.Issues, Is.EqualTo(issues));
    }

    private async Task<(TestCaseDefinition Definition, CanDatabase Database, string Hash, string Dbc, string Log)> CreateTemporalInput()
    {
        var dbc = Path.Combine(directory, "temporal.dbc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var log = Path.Combine(directory, "temporal.asc");
        await File.WriteAllTextAsync(log, "base hex timestamps absolute\n0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.0000001 1 101 Rx d 1 01\n");
        var hash = TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc));
        var definition = new TestCaseDefinition { Name = "Temporal preflight", Dbc = new("temporal.dbc", hash),
            Parameters = [new() { Name = "window", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(10) }],
            Rules = [new() { Name = "Independent temporal guard", AssertionMode = TestAssertionMode.TimedResponse,
                ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue, ResponseMilliseconds = TestOperand.Reference("window"),
                RetriggerPolicy = TestRetriggerPolicy.Independent,
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) } }] };
        return (definition, new CustomDbcParser().ParseFile(dbc).Database, hash, dbc, log);
    }
}
