using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Injection;
using System.Text;
using System.Text.Json.Nodes;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionSuitePreflightTests
{
    private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Test]
    public void FreezesAllPreparationAndFormalStepsBeforeAnyExecution()
    {
        var (definition, database) = Fixture();
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(result.Issues, Is.Empty);
        Assert.That(result.Plan, Is.Not.Null);
        var item = result.Plan!.Tests.Single();
        Assert.Multiple(() =>
        {
            Assert.That(item.Preparation.Single().RequestTemplate.Frame.Data,
                Is.EqualTo(new byte[] { 1, 1, 0x10, 0x0e, 0, 0, 0, 0 }));
            Assert.That(item.Steps[0].RequestTemplate.Frame.Data,
                Is.EqualTo(new byte[] { 1, 1, 0xd0, 7, 0, 0, 0, 0 }));
            Assert.That(item.Steps[1].DelayAfterPrevious, Is.EqualTo(TimeSpan.FromMilliseconds(1000)));
            Assert.That(item.Definition.Response!.TriggerStepId, Is.EqualTo(item.Steps[0].Definition.Id));
        });
    }

    [Test]
    public void MultiplePreparationParametersIncludingRepeatsRemainInExplicitOrder()
    {
        var (definition, database) = Fixture();
        var item = definition.InjectionSuite!.Tests[0];
        definition = WithItem(definition, item with { Preparation = [item.Preparation[0],
            new() { ParameterId = 0x0201, Value = new() { PhysicalValue = 25m } },
            new() { ParameterId = 0x0501, Value = new() { PhysicalValue = 0m } },
            new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.7m } }] });
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(result.Issues, Is.Empty);
        Assert.That(result.Plan!.Tests[0].Preparation.Select(s => s.Definition.ParameterId),
            Is.EqualTo(new ushort[] { 0x0101, 0x0201, 0x0501, 0x0101 }));
        Assert.That(result.Plan.Tests[0].Preparation[3].RequestTemplate.Frame.Data,
            Is.EqualTo(new byte[] { 1, 1, 0x74, 0x0e, 0, 0, 0, 0 }));
    }

    [TestCase(1e29)]
    [TestCase(double.MaxValue)]
    public void RejectsBusinessValuesTheRuntimeCannotRepresentBeforePreparation(double value)
    {
        var (definition, database) = Fixture();
        var item = definition.InjectionSuite!.Tests[0];
        definition = WithItem(definition, item with { Response = item.Response! with
            { Target = item.Response.Target with { Value = TestOperand.Numeric(value) } } });
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(result.Plan, Is.Null);
        Assert.That(result.Issues.Select(i => i.Code), Does.Contain("NUMERIC_PRECISION_UNSUPPORTED"));
    }

    [Test]
    public void MalformedStandaloneConditionReturnsAStructuralIssue()
    {
        var (_, database) = Fixture();
        var issues = TestCaseValidator.ValidateCondition(new() { DataValidity = null! }, [], database,
            Guid.NewGuid(), "Target");
        Assert.That(issues.Select(i => i.Code), Does.Contain("STRUCTURE_INVALID"));
    }

    [Test]
    public void ValidityPrecisionIsCheckedBeforeAnyPreparation()
    {
        var (definition, database) = Fixture();
        var item = definition.InjectionSuite!.Tests[0];
        definition = WithItem(definition, item with { Response = item.Response! with { Target = item.Response.Target with
            { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 1e-300 } } } });
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(result.Plan, Is.Null);
        Assert.That(result.Issues.Any(i => i.FieldPath.EndsWith(".DataValidity")), Is.True);
    }

    [TestCase(-1)]
    [TestCase(0.00001)]
    [TestCase(double.Epsilon)]
    [TestCase(1.0000000000000002)]
    [TestCase(double.MaxValue)]
    public void RejectsNegativeSubTickRoundedAndOverflowingIntervals(double milliseconds)
    {
        var (definition, database) = Fixture();
        var item = definition.InjectionSuite!.Tests[0];
        definition = WithItem(definition, item with { Steps = [item.Steps[0], item.Steps[1] with
            { DelayAfterPreviousMilliseconds = TestOperand.Numeric(milliseconds) }] });
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(result.Plan, Is.Null);
        Assert.That(result.Issues.Any(i => i.FieldPath.EndsWith("Steps[1].DelayAfterPreviousMilliseconds")), Is.True);
    }

    [TestCase(0)]
    [TestCase(0.0001)]
    [TestCase(200)]
    public void AcceptsExactlyRepresentableIntervalsAndZeroResponseWindow(double milliseconds)
    {
        var (definition, database) = Fixture();
        var item = definition.InjectionSuite!.Tests[0];
        definition = WithItem(definition, item with { Steps = [item.Steps[0], item.Steps[1] with
            { DelayAfterPreviousMilliseconds = TestOperand.Numeric(milliseconds) }],
            Response = item.Response! with { ResponseMilliseconds = TestOperand.Numeric(0) } });
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(result.Issues, Is.Empty);
        Assert.That(result.Plan!.Tests[0].Steps[1].DelayAfterPrevious.Ticks, Is.EqualTo((long)((decimal)milliseconds * 10000)));
        Assert.That(result.Plan.Tests[0].ResponseLimit, Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public void RejectsTooManyBoundSignalsBeforeAnyPreparationCanRun()
    {
        var (definition, _) = Fixture();
        var messages = Enumerable.Range(0, 1025).Select(i => new CanMessageDefinition((uint)(0x100 + i),
            CanFrameFormat.Standard, "Faults" + i, 8, "BMS", [new("Fault", 0, 1, SignalByteOrder.Intel, false, 1, 0, 0, 1, "", [], [])])).ToArray();
        var conditions = messages.Select(m => new TestSignalCondition
            { Signal = new(m.Id, m.Format, null, m.Name, "Fault", ""), Value = TestOperand.Numeric(1) }).ToArray();
        var item = definition.InjectionSuite!.Tests[0];
        definition = WithItem(definition, item with { PreparationConditions = conditions,
            Response = item.Response! with { Target = conditions[0] } });
        var result = BmsInjectionSuitePreflight.Prepare(definition, new(messages), Hash);
        Assert.That(result.Plan, Is.Null);
        Assert.That(result.Issues.Select(i => i.Code), Does.Contain("SIGNAL_RESOURCE_LIMIT"));
    }

    [TestCase("unknown-id")]
    [TestCase("out-of-range")]
    [TestCase("inexact-value")]
    [TestCase("missing-value")]
    [TestCase("mixed-value")]
    [TestCase("raw-on-voltage")]
    [TestCase("physical-on-raw")]
    [TestCase("short-raw")]
    [TestCase("cancel-with-value")]
    [TestCase("first-delay")]
    [TestCase("preparation-delay")]
    [TestCase("deleted-anchor")]
    [TestCase("preparation-anchor")]
    [TestCase("duplicate-step-id")]
    [TestCase("duplicate-item-id")]
    [TestCase("missing-response")]
    [TestCase("missing-target")]
    [TestCase("negative-response")]
    public void EntireSuiteIsRejectedForAnInvalidLaterItem(string boundary)
    {
        var (definition, database) = Fixture();
        var first = definition.InjectionSuite!.Tests.Single();
        var item = TestCaseIdentity.CopyAsIndependent(definition).InjectionSuite!.Tests.Single();
        var step = item.Steps[0];
        switch (boundary)
        {
            case "unknown-id": step = step with { ParameterId = 0x011f }; break;
            case "out-of-range": step = step with { Value = new() { PhysicalValue = -1m } }; break;
            case "inexact-value": step = step with { Value = new() { PhysicalValue = 2.0001m } }; break;
            case "missing-value": step = step with { Value = null }; break;
            case "mixed-value": step = step with { Value = new() { PhysicalValue = 2m, Parameter = "Cell" } }; break;
            case "raw-on-voltage": step = step with { Value = new() { RawBytes = new byte[] { 1, 2, 3, 4 } } }; break;
            case "physical-on-raw": step = step with { ParameterId = 0x0301 }; break;
            case "short-raw": step = step with { ParameterId = 0x0301, Value = new() { RawBytes = new byte[] { 1, 2, 3 } } }; break;
            case "cancel-with-value": step = step with { Operation = TestInjectionOperation.Cancel }; break;
            case "first-delay": step = step with { DelayAfterPreviousMilliseconds = TestOperand.Numeric(1) }; break;
            case "duplicate-step-id": step = step with { Id = first.Steps[0].Id }; break;
            case "duplicate-item-id": item = item with { Id = first.Id }; break;
            case "preparation-delay": item = item with { Preparation = [item.Preparation[0] with
                { DelayAfterPreviousMilliseconds = TestOperand.Numeric(1) }] }; break;
            case "deleted-anchor": item = item with { Response = item.Response! with { TriggerStepId = Guid.NewGuid() } }; break;
            case "preparation-anchor": item = item with { Response = item.Response! with { TriggerStepId = item.Preparation[0].Id } }; break;
            case "missing-response": item = item with { Response = null }; break;
            case "missing-target": item = item with { Response = item.Response! with { Target = new() } }; break;
            case "negative-response": item = item with { Response = item.Response! with { ResponseMilliseconds = TestOperand.Numeric(-1) } }; break;
        }
        item = item with { Steps = [step, item.Steps[1]] };
        definition = definition with { InjectionSuite = definition.InjectionSuite with { Tests = [first, item] } };
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(result.Plan, Is.Null, boundary);
        Assert.That(result.Issues, Is.Not.Empty, boundary);
        Assert.That(result.Issues.Any(i => i.FieldPath.StartsWith("InjectionSuite.Tests[1]")), Is.True);
    }

    [Test]
    public void CancelRawAndNegativeTemperatureUseTheProtocolCodec()
    {
        var (definition, database) = Fixture();
        var item = definition.InjectionSuite!.Tests.Single();
        definition = WithItem(definition, item with { Steps = [item.Steps[0],
            new() { ParameterId = 0x0201, Value = new() { PhysicalValue = -40.1m } },
            new() { ParameterId = 0x0301, Value = new() { RawBytes = new byte[] { 0xff, 0, 0x12, 0x80 } } },
            new() { ParameterId = 0x0101, Operation = TestInjectionOperation.Cancel }] });
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(result.Issues, Is.Empty);
        Assert.That(result.Plan!.Tests[0].Steps[1].RequestTemplate.Frame.Data,
            Is.EqualTo(new byte[] { 1, 2, 0x6f, 0xfe, 0xff, 0xff, 0, 0 }));
        Assert.That(result.Plan.Tests[0].Steps[2].RequestTemplate.Frame.Data,
            Is.EqualTo(new byte[] { 1, 3, 0xff, 0, 0x12, 0x80, 0, 0 }));
        Assert.That(result.Plan.Tests[0].Steps[3].RequestTemplate.Frame.Data,
            Is.EqualTo(new byte[] { 1, 1, 0, 0, 0, 0, 1, 0 }));
    }

    [Test]
    public void ExactNamedAndDurationOverridesAreFrozenWithoutEditingTheCase()
    {
        var (definition, database) = ParameterFixture();
        var overrides = new Dictionary<string, decimal> { ["Voltage"] = 2m };
        var business = new Dictionary<string, TestOperand> { ["Interval"] = TestOperand.Numeric(200) };
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash, overrides, business);
        Assert.That(result.Issues, Is.Empty);
        var plan = result.Plan!;
        overrides["Voltage"] = 4m; business["Interval"] = TestOperand.Numeric(999);
        Assert.Multiple(() =>
        {
            Assert.That(definition.InjectionSuite!.Parameters[0].DefaultValue, Is.EqualTo(3.6m));
            Assert.That(plan.OriginalDefinition.InjectionSuite!.Parameters[0].DefaultValue, Is.EqualTo(3.6m));
            Assert.That(plan.Definition.InjectionSuite!.Parameters[0].DefaultValue, Is.EqualTo(2m));
            Assert.That(plan.Tests[0].Steps[0].RequestTemplate.Frame.Data,
                Is.EqualTo(new byte[] { 1, 1, 0xd0, 7, 0, 0, 0, 0 }));
            Assert.That(plan.Tests[0].Steps[1].DelayAfterPrevious, Is.EqualTo(TimeSpan.FromMilliseconds(200)));
            Assert.That(plan.ExecutionSnapshotHash, Is.Not.EqualTo(plan.OriginalSnapshotHash));
        });
        Assert.Throws<NotSupportedException>(() => ((IList<TestInjectionParameter>)plan.Definition.InjectionSuite!.Parameters).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<PreparedBmsInjectionTest>)plan.Tests).Clear());
    }

    [Test]
    public void CallerDictionaryComparerCannotChangeOtherParameters()
    {
        var (definition, database) = ParameterFixture();
        var item = definition.InjectionSuite!.Tests[0];
        definition = WithItem(definition, item with { Steps = [item.Steps[0], item.Steps[1] with
            { Value = new() { Parameter = "voltage" } }], Response = item.Response! with
            { ResponseMilliseconds = TestOperand.Reference("interval") } });
        definition = definition with { Parameters = [definition.Parameters[0], definition.Parameters[0] with
            { Name = "interval", DefaultValue = TestOperand.Numeric(500) }], InjectionSuite = definition.InjectionSuite! with
            { Parameters = [definition.InjectionSuite!.Parameters[0], definition.InjectionSuite.Parameters[0] with
                { Name = "voltage", DefaultValue = 3.7m }] } };
        var injection = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["Voltage"] = 2m };
        var business = new Dictionary<string, TestOperand>(StringComparer.OrdinalIgnoreCase) { ["Interval"] = TestOperand.Numeric(200) };
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash, injection, business);
        Assert.That(result.Issues, Is.Empty);
        Assert.Multiple(() =>
        {
            Assert.That(result.Plan!.Definition.InjectionSuite!.Parameters[1].DefaultValue, Is.EqualTo(3.7m));
            Assert.That(result.Plan.Tests[0].Steps[1].RequestTemplate.Frame.Data,
                Is.EqualTo(new byte[] { 1, 1, 0x74, 0x0e, 0, 0, 0, 0 }));
            Assert.That(result.Plan.Tests[0].Steps[1].DelayAfterPrevious, Is.EqualTo(TimeSpan.FromMilliseconds(200)));
            Assert.That(result.Plan.Tests[0].ResponseLimit, Is.EqualTo(TimeSpan.FromMilliseconds(500)));
        });
    }

    [TestCase("1.00000000000000001")]
    [TestCase("-1e-400")]
    public void JsonTimePrecisionCannotBeLostBeforePreflight(string literal)
    {
        var (definition, _) = Fixture();
        var json = JsonNode.Parse(TestCaseSerializer.Serialize(definition))!;
        json["InjectionSuite"]!["Tests"]![0]!["Response"]!["ResponseMilliseconds"]!["Number"] = JsonNode.Parse(literal);
        Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(json.ToJsonString())));
    }

    [TestCase("unknown-override")]
    [TestCase("range-override")]
    [TestCase("precision-override")]
    [TestCase("default-hidden-by-override")]
    [TestCase("unit-mismatch")]
    [TestCase("cross-namespace-duplicate")]
    [TestCase("duration-wrong-type")]
    [TestCase("duration-wrong-unit")]
    [TestCase("duration-reference-cycle")]
    [TestCase("unknown-business-override")]
    public void InvalidParametersOrOverridesCannotProduceARunnablePlan(string boundary)
    {
        var (definition, database) = ParameterFixture();
        var parameter = definition.InjectionSuite!.Parameters[0];
        Dictionary<string, decimal>? injection = null;
        Dictionary<string, TestOperand>? business = null;
        switch (boundary)
        {
            case "unknown-override": injection = new() { ["Other"] = 2m }; break;
            case "range-override": injection = new() { ["Voltage"] = 5m }; break;
            case "precision-override": injection = new() { ["Voltage"] = 2.0000000000000000000000000001m }; break;
            case "default-hidden-by-override": parameter = parameter with { DefaultValue = 3.6001m }; injection = new() { ["Voltage"] = 2m }; break;
            case "unit-mismatch": parameter = parameter with { Unit = "mV" }; break;
            case "cross-namespace-duplicate": definition = definition with { Parameters = [definition.Parameters[0] with { Name = "Voltage" }] }; break;
            case "duration-wrong-type": definition = definition with { Parameters = [definition.Parameters[0] with { Type = TestParameterType.Number }] }; break;
            case "duration-wrong-unit": definition = definition with { Parameters = [definition.Parameters[0] with { Unit = "s" }] }; break;
            case "duration-reference-cycle": business = new() { ["Interval"] = TestOperand.Reference("Interval") }; break;
            case "unknown-business-override": business = new() { ["Other"] = TestOperand.Numeric(20) }; break;
        }
        definition = definition with { InjectionSuite = definition.InjectionSuite with { Parameters = [parameter] } };
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash, injection, business);
        Assert.That(result.Plan, Is.Null, boundary);
        Assert.That(result.Issues, Is.Not.Empty, boundary);
    }

    [TestCase("protocol-version", "INJECTION_PROTOCOL_UNSUPPORTED")]
    [TestCase("dbc-hash", "DBC_BINDING_CHANGED")]
    [TestCase("signal-binding", "SIGNAL_BINDING_CHANGED")]
    [TestCase("mixed-modes", "INJECTION_AND_OBSERVATION_MODES_MIXED")]
    [TestCase("no-enabled", "NO_ENABLED_INJECTION_TESTS")]
    public void RejectsChangedBindingsAndAmbiguousExecutionModes(string boundary, string expected)
    {
        var (definition, database) = Fixture();
        var item = definition.InjectionSuite!.Tests[0];
        var hash = Hash;
        switch (boundary)
        {
            case "protocol-version": definition = definition with { InjectionSuite = definition.InjectionSuite with { ProtocolVersion = "V1.1" } }; break;
            case "dbc-hash": hash = new string('b', 64); break;
            case "signal-binding": definition = WithItem(definition, item with { Response = item.Response! with
                { Target = item.Response.Target with { Signal = item.Response.Target.Signal! with { Unit = "V" } } } }); break;
            case "mixed-modes": definition = definition with { Rules = [new()] }; break;
            case "no-enabled": definition = WithItem(definition, item with { Enabled = false }); break;
        }
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, hash);
        Assert.That(result.Plan, Is.Null);
        Assert.That(result.Issues.Select(i => i.Code), Does.Contain(expected));
    }

    [Test]
    public void SelectionPreservesFileOrderAndDisabledDraftsRemainUnexecuted()
    {
        var (definition, database) = Fixture();
        var first = definition.InjectionSuite!.Tests.Single();
        var second = TestCaseIdentity.CopyAsIndependent(definition).InjectionSuite!.Tests.Single();
        var disabled = new TestInjectionDefinition { Enabled = false };
        definition = definition with { InjectionSuite = definition.InjectionSuite with { Tests = [first, disabled, second] } };
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash, selectedTestIds: [second.Id, first.Id]);
        Assert.That(result.Issues, Is.Empty);
        Assert.That(result.Plan!.Tests.Select(t => t.Definition.Id), Is.EqualTo(new[] { first.Id, second.Id }));
        var invalid = BmsInjectionSuitePreflight.Prepare(definition, database, Hash, selectedTestIds: [disabled.Id]);
        Assert.That(invalid.Plan, Is.Null);
        Assert.That(invalid.Issues.Select(i => i.Code), Does.Contain("INJECTION_SELECTION_INVALID"));
    }

    [Test]
    public void ReorderingStepsKeepsTheAnchorButDoesNotConvertItToAPosition()
    {
        var (definition, database) = Fixture();
        var item = definition.InjectionSuite!.Tests.Single();
        definition = WithItem(definition, item with { Steps = [item.Steps[1] with
            { DelayAfterPreviousMilliseconds = TestOperand.Numeric(0) }, item.Steps[0]] });
        var result = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(result.Issues, Is.Empty);
        Assert.That(result.Plan!.Tests[0].Definition.Response!.TriggerStepId, Is.EqualTo(result.Plan.Tests[0].Steps[1].Definition.Id));
    }

    [Test]
    public void PreparationConditionsAndManualZeroValidityUseTheSharedRuleValidator()
    {
        var (definition, database) = Fixture();
        var item = definition.InjectionSuite!.Tests.Single();
        var target = item.Response!.Target;
        definition = WithItem(definition, item with { PreparationConditions = [target], Response = item.Response with
            { Target = target with { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 0 } } } });
        Assert.That(BmsInjectionSuitePreflight.Prepare(definition, database, Hash).Issues, Is.Empty);
        definition = WithItem(definition, definition.InjectionSuite!.Tests[0] with
            { PreparationConditions = [target with { Value = TestOperand.Reference("Missing") }] });
        var invalid = BmsInjectionSuitePreflight.Prepare(definition, database, Hash);
        Assert.That(invalid.Plan, Is.Null);
        Assert.That(invalid.Issues.Any(i => i.Code == "PARAMETER_NOT_FOUND" && i.FieldPath.Contains("PreparationConditions[0]")), Is.True);
    }

    [Test]
    public void DatabaseAccessCannotMutateTheFrozenRuntimeBinding()
    {
        var (definition, database) = Fixture();
        var plan = BmsInjectionSuitePreflight.Prepare(definition, database, Hash).Plan!;
        var view = plan.CreateDatabaseSnapshot();
        ((CanSignalDefinition[])view.Messages[0].Signals)[0] = new("Changed", 0, 1, SignalByteOrder.Intel,
            false, 1, 0, 0, 1, "", [], []);
        Assert.That(plan.CreateDatabaseSnapshot().Messages[0].Signals[0].Name, Is.EqualTo("Undervoltage"));
        ((CanMessageDefinition[])database.Messages)[0] = new(0x101, CanFrameFormat.Standard, "Other", 8, "BMS", []);
        Assert.That(plan.CreateDatabaseSnapshot().Messages[0].Name, Is.EqualTo("Faults"));
    }

    private static (TestCaseDefinition Definition, CanDatabase Database) ParameterFixture()
    {
        var (definition, database) = Fixture();
        var item = definition.InjectionSuite!.Tests.Single();
        definition = WithItem(definition, item with { Steps = [item.Steps[0] with
            { Value = new() { Parameter = "Voltage" } }, item.Steps[1] with
            { DelayAfterPreviousMilliseconds = TestOperand.Reference("Interval") }] });
        return (definition with { Parameters = [new() { Name = "Interval", Type = TestParameterType.Duration,
            Unit = "ms", DefaultValue = TestOperand.Numeric(1000), Minimum = 0, Maximum = 2000 }],
            InjectionSuite = definition.InjectionSuite! with { Parameters = [new() { Name = "Voltage", Unit = "V",
                DefaultValue = 3.6m, Minimum = 0, Maximum = 4.2m }] } }, database);
    }

    private static TestCaseDefinition WithItem(TestCaseDefinition definition, TestInjectionDefinition item) =>
        definition with { InjectionSuite = definition.InjectionSuite! with { Tests = [item] } };

    private static (TestCaseDefinition Definition, CanDatabase Database) Fixture()
    {
        var signal = new CanSignalDefinition("Undervoltage", 0, 1, SignalByteOrder.Intel, false, 1, 0, 0, 1, "", [], []);
        var database = new CanDatabase([new(0x100, CanFrameFormat.Standard, "Faults", 8, "BMS", [signal])]);
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
        var item = new TestInjectionDefinition
        {
            Name = "Cell undervoltage", Preparation = [new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } }],
            Steps = [step, new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m },
                DelayAfterPreviousMilliseconds = TestOperand.Numeric(1000) }],
            Response = new() { TriggerStepId = step.Id, ResponseMilliseconds = TestOperand.Numeric(500),
                Target = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Faults", "Undervoltage", ""), Value = TestOperand.Numeric(1) } }
        };
        return (new() { FormatVersion = 2, Name = "Protection suite", Dbc = new("bms.dbc", Hash),
            InjectionSuite = new() { Tests = [item] } }, database);
    }
}
