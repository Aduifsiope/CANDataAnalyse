using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class RunParameterBoundaryTests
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
    public async Task NumericOverrideUsesThePhysicalValueWithoutChangingTheCase()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01");
        var original = TestCaseSerializer.Serialize(input.Definition);
        var (summary, results) = await Run(input, new() { ["Expected"] = TestOperand.Numeric(7) });

        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(7m));
        Assert.That(results.Single().Target!.EnumRawValue, Is.EqualTo(12));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
        Assert.That(summary.Parameters.Single(p => p.Name == "Expected").Value.Number, Is.EqualTo(7));
        Assert.That(summary.Parameters.Single(p => p.Name == "Expected").Source, Is.EqualTo(ProtocolRunParameterSource.Override));
        Assert.That(summary.Parameters.Single(p => p.Name == "Expected").Unit, Is.EqualTo("V"));
        Assert.That(summary.Parameters.Single(p => p.Name == "Window").Source, Is.EqualTo(ProtocolRunParameterSource.Default));
        Assert.That(summary.Parameters.Single(p => p.Name == "Window").Value.Number, Is.EqualTo(20));
        Assert.That(summary.CaseContentHash, Is.EqualTo(TestCaseSerializer.ContentHash(original)));
        Assert.That(TestCaseSerializer.Serialize(input.Definition), Is.EqualTo(original));
    }

    [Test]
    public async Task ValidOverrideCannotHideAnInvalidDefault()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01",
            d => d with { Parameters = d.Parameters.Select(p => p.Name == "Expected"
                ? p with { DefaultValue = TestOperand.Numeric(11) } : p).ToArray() });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () =>
            await Run(input, new() { ["Expected"] = TestOperand.Numeric(7) }));
        Assert.That(exception!.Issues, Has.Some.Matches<TestCaseIssue>(i =>
            i.Code == "PARAMETER_OUT_OF_RANGE" && i.FieldPath == "Parameters[0].DefaultValue"));
    }

    [TestCase(-0.0001, false, TestName = "P01_OverrideBelowMinimum")]
    [TestCase(0, true, TestName = "P01_OverrideEqualsMinimum")]
    [TestCase(0.0001, true, TestName = "P01_OverrideAboveMinimum")]
    [TestCase(9.9999, true, TestName = "P01_OverrideBelowMaximum")]
    [TestCase(10, true, TestName = "P01_OverrideEqualsMaximum")]
    [TestCase(10.0001, false, TestName = "P01_OverrideAboveMaximum")]
    public async Task NumericOverrideHonorsBothDeclaredRangeBoundaries(double value, bool accepted)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01");
        var overrides = new Dictionary<string, TestOperand> { ["Expected"] = TestOperand.Numeric(value) };
        if (!accepted)
        {
            var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input, overrides));
            Assert.That(exception!.Issues, Has.Some.Matches<TestCaseIssue>(i =>
                i.Code == "PARAMETER_OUT_OF_RANGE" && i.FieldPath == "ParameterOverrides[Expected]"));
            return;
        }
        var (summary, results) = await Run(input, overrides);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
        Assert.That(summary.Parameters.Single(p => p.Name == "Expected").Value.Number, Is.EqualTo(value));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(7m));
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m));
    }

    [TestCase("unknown", "PARAMETER_OVERRIDE_NOT_FOUND", "ParameterOverrides[unknown]")]
    [TestCase("case", "PARAMETER_OVERRIDE_NOT_FOUND", "ParameterOverrides[expected]")]
    [TestCase("null", "VALUE_INVALID", "ParameterOverrides[Expected]")]
    [TestCase("nan", "VALUE_INVALID", "ParameterOverrides[Expected]")]
    [TestCase("infinity", "VALUE_INVALID", "ParameterOverrides[Expected]")]
    [TestCase("enum", "VALUE_INVALID", "ParameterOverrides[Expected]")]
    [TestCase("reference", "PARAMETER_REFERENCE_NOT_ALLOWED", "ParameterOverrides[Expected]")]
    [TestCase("mixed", "VALUE_INVALID", "ParameterOverrides[Expected]")]
    [TestCase("empty", "VALUE_INVALID", "ParameterOverrides[Expected]")]
    [TestCase("negativeDuration", "VALUE_INVALID", "ParameterOverrides[Window]")]
    public async Task InvalidOverridesAreRejectedBeforeAnyAssertion(string variant, string code, string path)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01");
        var (name, value) = variant switch
        {
            "unknown" => ("unknown", TestOperand.Numeric(7)),
            "case" => ("expected", TestOperand.Numeric(7)),
            "null" => ("Expected", null),
            "nan" => ("Expected", TestOperand.Numeric(double.NaN)),
            "infinity" => ("Expected", TestOperand.Numeric(double.PositiveInfinity)),
            "enum" => ("Expected", TestOperand.Enum(1, "On")),
            "reference" => ("Expected", TestOperand.Reference("Window")),
            "mixed" => ("Expected", TestOperand.Numeric(7) with { Enumeration = new(1, "On") }),
            "empty" => ("Expected", new TestOperand()),
            _ => ("Window", TestOperand.Numeric(-1))
        };
        var assertions = 0;
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () =>
            await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
                (_, _) => { assertions++; return ValueTask.CompletedTask; },
                parameterOverrides: new Dictionary<string, TestOperand> { [name] = value! }));
        Assert.That(exception!.Issues, Has.Some.Matches<TestCaseIssue>(i => i.Code == code && i.FieldPath == path));
        Assert.That(assertions, Is.Zero);
    }

    [TestCase("1.0099999", ProtocolAssertionVerdict.Pass, TestName = "P02_OverriddenResponseBeforeDeadline")]
    [TestCase("1.0100000", ProtocolAssertionVerdict.Pass, TestName = "P02_OverriddenResponseEqualsDeadline")]
    [TestCase("1.0100001", ProtocolAssertionVerdict.Violation, TestName = "P02_OverriddenResponseAfterDeadline")]
    public async Task DurationOverrideUsesItsOwnInclusiveDeadline(string responseTime, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n{responseTime} 1 101 Rx d 1 0C",
            d => d with { Rules = [ResponseRule(d.Rules[0])] });
        var (summary, results) = await Run(input, new() { ["Expected"] = TestOperand.Numeric(7), ["Window"] = TestOperand.Numeric(10) });
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1.01m));
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m));
        Assert.That(results.Single().ReasonCode, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? "RESPONSE_EXPECTED_RECEIVED" : "RESPONSE_TIMEOUT"));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? 7 : 5));
        Assert.That(summary.Parameters.Single(p => p.Name == "Window").Type, Is.EqualTo(TestParameterType.Duration));
        Assert.That(summary.Parameters.Single(p => p.Name == "Window").Unit, Is.EqualTo("ms"));
    }

    [Test]
    public async Task ZeroDurationOverrideStillRequiresALaterOriginalRecord()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.0 1 101 Rx d 1 0C",
            d => d with { Rules = [ResponseRule(d.Rules[0])] });
        var (_, results) = await Run(input, new() { ["Expected"] = TestOperand.Numeric(7), ["Window"] = TestOperand.Numeric(0) });
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.Zero);
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(6));
    }

    [Test]
    public async Task SameValueOverrideIsStillRecordedAsAnOverride()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 08\n1.0 1 100 Rx d 1 01");
        var (summary, results) = await Run(input, new() { ["Expected"] = TestOperand.Numeric(5) });
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(summary.Parameters.Single(p => p.Name == "Expected").Source, Is.EqualTo(ProtocolRunParameterSource.Override));
    }

    [Test]
    public async Task NoOverridesRecordsEveryDefaultIncludingUnusedParameters()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 08\n1.0 1 100 Rx d 1 01");
        var (summary, results) = await Run(input);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(summary.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "Expected", "Window" }));
        Assert.That(summary.Parameters.All(p => p.Source == ProtocolRunParameterSource.Default), Is.True);
        Assert.Throws<NotSupportedException>(() => ((IList<ProtocolRunParameter>)summary.Parameters).Clear());
    }

    [Test]
    public async Task EnumOverrideUsesRawValueAndRetainsTheExactMapping()
    {
        var input = await CreateEnumInput();
        var (summary, results) = await Run(input, new() { ["Expected"] = TestOperand.Enum(1, "On") });
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.EnumRawValue, Is.EqualTo(1));
        Assert.That(results.Single().Target!.EnumName, Is.EqualTo("On"));
        Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(10.5m));
        Assert.That(summary.Parameters[0].Type, Is.EqualTo(TestParameterType.DbcEnum));
        Assert.That(summary.Parameters[0].Value.Enumeration, Is.EqualTo(new TestEnumValue(1, "On")));
        Assert.That(summary.Parameters[0].EnumSignal, Is.EqualTo(input.Definition.Rules[0].Target.Signal));
        Assert.That(summary.Parameters[0].Source, Is.EqualTo(ProtocolRunParameterSource.Override));
    }

    [TestCase(1, "Off", TestName = "P03_EnumWrongNameForExistingRawValue")]
    [TestCase(0, "On", TestName = "P03_EnumWrongRawValueForExistingName")]
    [TestCase(2, "On", TestName = "P03_EnumUndefinedRawValue")]
    public async Task EnumOverrideCannotSilentlyChangeTheDbcMapping(long raw, string name)
    {
        var input = await CreateEnumInput();
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () =>
            await Run(input, new() { ["Expected"] = TestOperand.Enum(raw, name) }));
        Assert.That(exception!.Issues, Has.Some.Matches<TestCaseIssue>(i =>
            i.Code == "ENUM_MAPPING_CHANGED" && i.FieldPath == "ParameterOverrides[Expected]"));
    }

    [Test]
    public async Task NumericOverrideCannotStandInForAnEnumLiteral()
    {
        var input = await CreateEnumInput();
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () =>
            await Run(input, new() { ["Expected"] = TestOperand.Numeric(1) }));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("ENUM_MAPPING_CHANGED"));
    }

    [Test]
    public async Task CallerEditsCannotChangeAnAlreadyStartedRun()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01");
        var editableParameters = input.Definition.Parameters.ToList();
        var editableRules = input.Definition.Rules.ToList();
        var editable = input.Definition with { Parameters = editableParameters, Rules = editableRules };
        var originalHash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(editable));
        var overrides = new Dictionary<string, TestOperand> { ["Expected"] = TestOperand.Numeric(7) };
        var firstResult = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var results = new List<ProtocolAssertionResult>();
        var run = new OfflineProtocolTestRunner().RunAsync(editable, input.DbcPath, new(input.LogPath), async (result, token) =>
        {
            results.Add(result);
            if (results.Count == 1)
            {
                firstResult.SetResult();
                await resume.Task.WaitAsync(token);
            }
        }, parameterOverrides: overrides);
        try
        {
            await firstResult.Task.WaitAsync(TimeSpan.FromSeconds(5));
            overrides["Expected"] = TestOperand.Numeric(9);
            editableParameters[0] = editableParameters[0] with { DefaultValue = TestOperand.Numeric(9) };
            editableRules.Clear();
        }
        finally { resume.TrySetResult(); }
        var summary = await run;
        Assert.That(results.Select(r => r.Verdict), Is.EqualTo(new[] { ProtocolAssertionVerdict.Pass, ProtocolAssertionVerdict.Pass }));
        Assert.That(results.Select(r => r.TriggerSeconds), Is.EqualTo(new[] { 1m, 1.02m }));
        Assert.That(summary.Parameters[0].Value.Number, Is.EqualTo(7));
        Assert.That(summary.CaseContentHash, Is.EqualTo(originalHash));
    }

    [TestCase(false, TestName = "P04_DefaultResponseWindow")]
    [TestCase(true, TestName = "P04_OverrideResponseWindow")]
    public async Task EachRunHasItsOwnParametersAndDoesNotPolluteTheNext(bool overrideWindow)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.015 1 101 Rx d 1 0C",
            d => d with { Rules = [ResponseRule(d.Rules[0])] });
        var overrides = new Dictionary<string, TestOperand> { ["Expected"] = TestOperand.Numeric(7) };
        if (overrideWindow) overrides["Window"] = TestOperand.Numeric(10);
        var (summary, results) = await Run(input, overrides);
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(overrideWindow ? 1.01m : 1.02m));
        Assert.That(results.Single().Verdict, Is.EqualTo(overrideWindow ? ProtocolAssertionVerdict.Violation : ProtocolAssertionVerdict.Pass));
        var (nextSummary, nextResults) = await Run(input, new() { ["Expected"] = TestOperand.Numeric(7) });
        Assert.That(nextResults.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(nextSummary.Parameters.Single(p => p.Name == "Window").Source, Is.EqualTo(ProtocolRunParameterSource.Default));
        Assert.That(nextSummary.CaseContentHash, Is.EqualTo(summary.CaseContentHash));
        Assert.That(nextSummary.RunId, Is.Not.EqualTo(summary.RunId));
    }

    [TestCase(0, false, TestName = "P05_ZeroOverrideRemovesHoldAuditRequirement")]
    [TestCase(10, true, TestName = "P05_PositiveOverrideRequiresHoldAudit")]
    public async Task ExecutionGuardsUseTheFinalDurationRatherThanTheDefault(double hold, bool rejected)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01",
            d => d with { Rules = [d.Rules[0] with { HoldMilliseconds = TestOperand.Reference("Window") }] });
        var overrides = new Dictionary<string, TestOperand> { ["Expected"] = TestOperand.Numeric(7), ["Window"] = TestOperand.Numeric(hold) };
        if (rejected)
        {
            var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await Run(input, overrides));
            Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("TRIGGER_AUDIT_CONSUMER_REQUIRED"));
        }
        else
        {
            var (_, results) = await Run(input, overrides);
            Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        }
    }

    [Test]
    public async Task PositiveConstraintHoldOverrideStillRequiresTriggerAuditing()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01",
            d => d with
            {
                Parameters = d.Parameters.Select(p => p.Name == "Window" ? p with { DefaultValue = TestOperand.Numeric(0) } : p).ToArray(),
                Rules = [d.Rules[0] with { AssertionMode = TestAssertionMode.ContinuousConstraint, HoldMilliseconds = TestOperand.Reference("Window") }]
            });
        var exception = Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () =>
            await Run(input, new() { ["Window"] = TestOperand.Numeric(10) }));
        Assert.That(exception!.Issues.Select(i => i.Code), Does.Contain("TRIGGER_AUDIT_CONSUMER_REQUIRED"));
    }

    [TestCase("canceled", ProtocolRunEndReason.Canceled)]
    [TestCase("rejected", ProtocolRunEndReason.InputRejected)]
    [TestCase("output", ProtocolRunEndReason.OutputFailed)]
    public async Task NonSuccessfulRunsStillRetainTheFrozenParameters(string mode, ProtocolRunEndReason end)
    {
        var input = await CreateInput(mode == "rejected" ? "0.995 1 101 Rx d 2 0C"
            : "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01");
        using var cancellation = new CancellationTokenSource();
        if (mode == "canceled") cancellation.Cancel();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (_, _) => mode == "output" ? throw new IOException("Synthetic result output failure") : ValueTask.CompletedTask,
            cancellation.Token, parameterOverrides: new Dictionary<string, TestOperand> { ["Expected"] = TestOperand.Numeric(7) });
        Assert.That(summary.EndReason, Is.EqualTo(end));
        Assert.That(summary.Parameters[0].Value.Number, Is.EqualTo(7));
        Assert.That(summary.Parameters[0].Source, Is.EqualTo(ProtocolRunParameterSource.Override));
        Assert.That(summary.CaseContentHash, Is.EqualTo(TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(input.Definition))));
    }

    [Test]
    public async Task TriggerParameterOverrideChangesTheEntryCondition()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 02", d => d with
        {
            Parameters = [.. d.Parameters, new() { Name = "Entry", Type = TestParameterType.Number, DefaultValue = TestOperand.Numeric(1) }],
            Rules = [d.Rules[0] with { Trigger = d.Rules[0].Trigger with { Value = TestOperand.Reference("Entry") } }]
        });
        var (_, results) = await Run(input, new() { ["Expected"] = TestOperand.Numeric(7), ["Entry"] = TestOperand.Numeric(2) });
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1.01m));
        Assert.That(results.Single().TriggerSource.FirstLine, Is.EqualTo(7));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
    }

    [Test]
    public async Task PreconditionParameterOverrideIsCheckedAtTheOriginalTrigger()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n0.996 1 102 Rx d 1 07\n1.0 1 100 Rx d 1 01", d => d with
        {
            Rules = [d.Rules[0] with { Preconditions = [new()
            {
                Signal = new(258, CanFrameFormat.Standard, null, "Gate", "P", "V"), Value = TestOperand.Reference("Expected")
            }] }]
        }, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (0.5,1) [0|128.5] "V" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (1,0) [0|255] "V" ECU
            """);
        var (_, results) = await Run(input, new() { ["Expected"] = TestOperand.Numeric(7) });
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Preconditions.Single()!.NumericValue, Is.EqualTo(7m));
        Assert.That(results.Single().Preconditions.Single()!.Source.FirstLine, Is.EqualTo(6));
        Assert.That(results.Single().Preconditions.Single()!.AgeMilliseconds, Is.EqualTo(4m));
    }

    [TestCase(0.9999, ProtocolAssertionVerdict.Violation, TestName = "P06_OverrideToleranceBelowDifference")]
    [TestCase(1, ProtocolAssertionVerdict.Pass, TestName = "P06_OverrideToleranceEqualsDifference")]
    [TestCase(1.0001, ProtocolAssertionVerdict.Pass, TestName = "P06_OverrideToleranceAboveDifference")]
    public async Task ToleranceOverrideRespectsTheExactPhysicalDifference(double tolerance, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0A\n1.0 1 100 Rx d 1 01", d => d with
        {
            Parameters = [.. d.Parameters, new() { Name = "Tolerance", Type = TestParameterType.Number, Unit = "V", DefaultValue = TestOperand.Numeric(0) }],
            Rules = [d.Rules[0] with { Target = d.Rules[0].Target with { Tolerance = TestOperand.Reference("Tolerance") } }]
        });
        var (_, results) = await Run(input, new() { ["Expected"] = TestOperand.Numeric(7), ["Tolerance"] = TestOperand.Numeric(tolerance) });
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(6m));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(5));
    }

    [TestCase("1.0099999", ProtocolAssertionVerdict.Indeterminate, TestName = "P07_OverriddenContinuousHoldBeforeEnd")]
    [TestCase("1.0100000", ProtocolAssertionVerdict.Pass, TestName = "P07_OverriddenContinuousHoldEqualsEnd")]
    [TestCase("1.0100001", ProtocolAssertionVerdict.Pass, TestName = "P07_OverriddenContinuousHoldAfterEnd")]
    public async Task ContinuousDurationOverrideKeepsTheClosedInterval(string end, ProtocolAssertionVerdict verdict)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01\n{end} CAN 1 Status: active", d => d with
        {
            Rules = [d.Rules[0] with { AssertionMode = TestAssertionMode.ContinuousHold, ContinuousMilliseconds = TestOperand.Reference("Window") }]
        });
        var (_, results) = await Run(input, new() { ["Expected"] = TestOperand.Numeric(7), ["Window"] = TestOperand.Numeric(10) });
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1.01m));
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m));
    }

    [TestCase("1.0099999", false, TestName = "P08_OverriddenTriggerHoldBeforeConfirmation")]
    [TestCase("1.0100000", true, TestName = "P08_OverriddenTriggerHoldEqualsConfirmation")]
    [TestCase("1.0100001", true, TestName = "P08_OverriddenTriggerHoldAfterConfirmation")]
    public async Task TriggerHoldOverrideUsesOriginalTimeAndProducesTheCorrectAudit(string exit, bool confirmed)
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 0C\n1.0 1 100 Rx d 1 01\n{exit} 1 100 Rx d 1 00", d => d with
        {
            Rules = [d.Rules[0] with { HoldMilliseconds = TestOperand.Reference("Window") }]
        });
        var results = new List<ProtocolAssertionResult>();
        var audits = new List<ProtocolTriggerAudit>();
        await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; },
            triggerAuditConsumer: (audit, _) => { audits.Add(audit); return ValueTask.CompletedTask; },
            parameterOverrides: new Dictionary<string, TestOperand> { ["Expected"] = TestOperand.Numeric(7), ["Window"] = TestOperand.Numeric(10) });
        Assert.That(results, Has.Count.EqualTo(confirmed ? 1 : 0));
        Assert.That(audits, Has.Count.EqualTo(confirmed ? 0 : 1));
        if (confirmed)
        {
            Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
            Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1m));
            Assert.That(results.Single().HoldConfirmationSeconds, Is.EqualTo(1.01m));
            Assert.That(results.Single().Target!.SampleSeconds, Is.EqualTo(0.995m));
        }
        else
        {
            Assert.That(audits.Single().Kind, Is.EqualTo(ProtocolTriggerAuditKind.ShortPulse));
            Assert.That(audits.Single().DurationMilliseconds, Is.EqualTo(9.9999m));
        }
    }

    private Task<(TestCaseDefinition Definition, string DbcPath, string LogPath)> CreateEnumInput() =>
        CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01", d =>
        {
            var target = d.Rules[0].Target with { Signal = d.Rules[0].Target.Signal! with { Unit = "" } };
            return d with
            {
                Parameters = [new() { Name = "Expected", Type = TestParameterType.DbcEnum,
                    EnumSignal = target.Signal, DefaultValue = TestOperand.Enum(0, "Off") }],
                Rules = [d.Rules[0] with { Target = target }]
            };
        }, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (0.5,10) [0|138] "" ECU
            VAL_ 257 B 0 "Off" 1 "On";
            """);

    private static TestRuleDefinition ResponseRule(TestRuleDefinition rule) => rule with
    {
        AssertionMode = TestAssertionMode.TimedResponse,
        ResponseMilliseconds = TestOperand.Reference("Window"),
        ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue,
        RetriggerPolicy = TestRetriggerPolicy.Independent
    };

    private static async Task<(ProtocolRunSummary Summary, List<ProtocolAssertionResult> Results)> Run(
        (TestCaseDefinition Definition, string DbcPath, string LogPath) input,
        Dictionary<string, TestOperand>? overrides = null)
    {
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.DbcPath, new(input.LogPath),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; }, parameterOverrides: overrides);
        return (summary, results);
    }

    private async Task<(TestCaseDefinition Definition, string DbcPath, string LogPath)> CreateInput(string frames,
        Func<TestCaseDefinition, TestCaseDefinition>? change = null, string? dbc = null)
    {
        var dbcPath = Path.Combine(directory, "parameters.dbc");
        await File.WriteAllTextAsync(dbcPath, dbc ?? """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (0.5,1) [0|128.5] "V" ECU
            """);
        var logPath = Path.Combine(directory, "parameters.asc");
        await File.WriteAllTextAsync(logPath, "date Tue Oct 13 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" + frames);
        var definition = new TestCaseDefinition
        {
            Name = "Independent parameter boundary",
            Dbc = new("parameters.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbcPath))),
            Parameters =
            [
                new() { Name = "Expected", Type = TestParameterType.Number, Unit = "V", DefaultValue = TestOperand.Numeric(5), Minimum = 0, Maximum = 10 },
                new() { Name = "Window", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(20), Minimum = 0, Maximum = 100 }
            ],
            Rules = [new()
            {
                Name = "Parameter assertion",
                Trigger = new() { Signal = new(256, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(257, CanFrameFormat.Standard, null, "Target", "B", "V"), Value = TestOperand.Reference("Expected") }
            }]
        };
        return (change?.Invoke(definition) ?? definition, dbcPath, logPath);
    }
}
