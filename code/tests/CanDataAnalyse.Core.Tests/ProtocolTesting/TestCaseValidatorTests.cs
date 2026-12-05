using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class TestCaseValidatorTests
{
    private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Test]
    public void MissingCycleIsExecutableAndSameNamedSignalsAreBoundByMessage()
    {
        var (definition, database) = Fixture();
        var result = TestCaseValidator.Validate(definition, database, Hash);
        Assert.That(result, Is.Empty);
    }

    [Test]
    public void InvalidEnabledRuleIsLocatedButDisabledDraftIsIgnored()
    {
        var (definition, database) = Fixture();
        var draft = new TestRuleDefinition();
        var invalid = definition with { Rules = [draft] };
        var issues = TestCaseValidator.Validate(invalid, database, Hash);
        Assert.That(issues, Has.Some.Matches<TestCaseIssue>(i => i.RuleId == draft.Id && i.FieldPath == "Trigger.Signal"));
        Assert.That(TestCaseValidator.Validate(definition with { Rules = [definition.Rules[0], draft with { Enabled = false }] }, database, Hash), Is.Empty);
    }

    [Test]
    public void HashProtocolFormatAndEnumChangesCannotBeSilentlyRebound()
    {
        var (definition, database) = Fixture();
        AssertCode(definition, database, "DBC_BINDING_CHANGED", new string('b', 64));
        var rule = definition.Rules[0];
        AssertCode(definition with { Rules = [rule with
        {
            Target = rule.Target with { Signal = rule.Target.Signal! with { Format = CanFrameFormat.Extended } }
        }] }, database, "SIGNAL_NOT_FOUND");
        AssertCode(definition with { Rules = [rule with
        {
            Target = rule.Target with { Signal = rule.Target.Signal! with { RequiredProtocol = CanProtocolType.CanFd } }
        }] }, database, "SIGNAL_BINDING_CHANGED");
        AssertCode(definition with { Rules = [rule with
        {
            Target = rule.Target with { Value = TestOperand.Enum(0, "renamed") }
        }] }, database, "ENUM_MAPPING_CHANGED");
    }

    [Test]
    public void ManualZeroIsValidButNegativeAndNonFiniteDataCannotPassValidation()
    {
        var (definition, database) = Fixture();
        var rule = definition.Rules[0];
        Assert.That(TestCaseValidator.Validate(definition with { Rules = [rule with { Trigger = rule.Trigger with
        { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 0 } } }] }, database, Hash), Is.Empty);
        foreach (var number in new[] { -1, double.NaN, double.PositiveInfinity })
            AssertCode(definition with { Rules = [rule with { Trigger = rule.Trigger with
            {
                DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = number }
            } }] }, database, "DATA_VALIDITY_INVALID");
        AssertCode(definition with { Rules = [rule with { Trigger = rule.Trigger with { Value = TestOperand.Numeric(double.NaN) } }] }, database, "VALUE_INVALID");
    }

    [Test]
    public void ParametersAreTypedNonRecursiveAndWithinRange()
    {
        var (definition, database) = Fixture();
        var parameter = new TestParameterDefinition { Name = "Threshold", Type = TestParameterType.Number,
            Unit = "V", DefaultValue = TestOperand.Numeric(20), Minimum = 0, Maximum = 100 };
        var rule = definition.Rules[0] with { Trigger = definition.Rules[0].Trigger with { Value = TestOperand.Reference("Threshold") } };
        var valid = definition with { Parameters = [parameter], Rules = [rule] };
        Assert.That(TestCaseValidator.Validate(valid, database, Hash), Is.Empty);
        AssertCode(valid with { Parameters = [parameter, parameter] }, database, "PARAMETER_DUPLICATE");
        AssertCode(valid with { Parameters = [parameter with { Type = TestParameterType.Duration, Unit = "ms" }] }, database, "PARAMETER_TYPE_MISMATCH");
        AssertCode(valid with { Parameters = [parameter with { DefaultValue = TestOperand.Reference("Other") }] }, database, "PARAMETER_REFERENCE_NOT_ALLOWED");
        AssertCode(valid with { Parameters = [parameter with { DefaultValue = TestOperand.Numeric(101) }] }, database, "PARAMETER_OUT_OF_RANGE");
        AssertCode(valid with { Parameters = [] }, database, "PARAMETER_NOT_FOUND");
        var unitIssue = TestCaseValidator.Validate(valid with { Parameters = [parameter with { Unit = "A" }] }, database, Hash)
            .Single(issue => issue.Code == "PARAMETER_UNIT_MISMATCH");
        Assert.That(unitIssue.UnitMismatch, Is.EqualTo(new TestParameterUnitMismatch("Threshold", "A", "V")));
    }

    [Test]
    public void DurationParameterReportsMillisecondsAsTheRequiredUnit()
    {
        var (definition, database) = Fixture();
        var issues = TestCaseValidator.ValidateCommonFields(definition with { Parameters = [new()
        {
            Name = "Delay", Type = TestParameterType.Duration, Unit = "s", DefaultValue = TestOperand.Numeric(1)
        }] }, database, Hash);
        var issue = issues.Single(issue => issue.Code == "PARAMETER_UNIT_MISMATCH");
        Assert.That(issue.FieldPath, Is.EqualTo("Parameters[0].Unit"));
        Assert.That(issue.UnitMismatch, Is.EqualTo(new TestParameterUnitMismatch("Delay", "s", "ms")));
    }

    [Test]
    public void TimedFieldsToleranceAndUnknownSemanticsAreValidated()
    {
        var (definition, database) = Fixture();
        var rule = definition.Rules[0];
        AssertCode(definition with { Rules = [rule with { AssertionMode = TestAssertionMode.TimedResponse }] }, database, "RESPONSE_CONFIGURATION_REQUIRED");
        var timed = rule with { AssertionMode = TestAssertionMode.TimedResponse, ResponseMilliseconds = TestOperand.Numeric(0),
            ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue, RetriggerPolicy = TestRetriggerPolicy.Independent };
        Assert.That(TestCaseValidator.Validate(definition with { Rules = [timed] }, database, Hash), Is.Empty);
        AssertCode(definition with { Rules = [rule with { Target = rule.Target with { Comparison = TestComparison.Greater } }] }, database, "ENUM_COMPARISON_UNSUPPORTED");
        AssertCode(definition with { Rules = [rule with { Trigger = rule.Trigger with { Comparison = TestComparison.Equal, Tolerance = TestOperand.Numeric(-1) } }] }, database, "TOLERANCE_INVALID");
        Assert.That(TestCaseValidator.Validate(definition with { Rules = [rule with { Trigger = rule.Trigger with { Comparison = TestComparison.Inside, UpperValue = TestOperand.Numeric(100) } }] }, database, Hash), Is.Empty);
        AssertCode(definition with { Rules = [rule with { AssertionMode = (TestAssertionMode)99 }] }, database, "SEMANTIC_CODE_INVALID");
    }

    [Test]
    public void EnumParameterMustBindToTheExactSignal()
    {
        var (definition, database) = Fixture();
        var rule = definition.Rules[0];
        var parameter = new TestParameterDefinition { Name = "Expected", Type = TestParameterType.DbcEnum,
            EnumSignal = rule.Target.Signal, DefaultValue = TestOperand.Enum(0, "Off") };
        var configured = definition with { Parameters = [parameter], Rules = [rule with
        {
            Target = rule.Target with { Value = TestOperand.Reference("Expected") }
        }] };
        Assert.That(TestCaseValidator.Validate(configured, database, Hash), Is.Empty);
        AssertCode(configured with { Parameters = [parameter with { EnumSignal = rule.Trigger.Signal }] }, database, "PARAMETER_ENUM_BINDING_MISMATCH");
    }

    [Test]
    public void StableIdentitiesMustBeUniqueAndDbcHashMustBeRealSha256()
    {
        var (definition, database) = Fixture();
        AssertCode(definition with { Rules = [definition.Rules[0], definition.Rules[0]] }, database, "RULE_ID_DUPLICATE");
        AssertCode(definition with { Dbc = definition.Dbc! with { Sha256 = "not-a-hash" } }, database, "DBC_BINDING_INVALID");
        AssertCode(definition with { Rules = [] }, database, "NO_ENABLED_RULES");
    }

    private static void AssertCode(TestCaseDefinition definition, CanDatabase database, string code, string hash = Hash) =>
        Assert.That(TestCaseValidator.Validate(definition, database, hash).Select(i => i.Code), Does.Contain(code));

    internal static (TestCaseDefinition Definition, CanDatabase Database) Fixture()
    {
        var numeric = new CanSignalDefinition("Value", 0, 8, SignalByteOrder.Intel, false, 1, 0, 0, 255, "V", [], []);
        var enumeration = new CanSignalDefinition("Value", 0, 8, SignalByteOrder.Intel, false, 0.5, 10, 0, 255, "", [], [new(0, "Off"), new(1, "On")]);
        var database = new CanDatabase([new(256, CanFrameFormat.Standard, "Condition", 8, "ECU", [numeric]),
            new(257, CanFrameFormat.Standard, "Target", 8, "ECU", [enumeration])]);
        var rule = new TestRuleDefinition { Name = "Check", Trigger = new()
        {
            Signal = new(256, CanFrameFormat.Standard, null, "Condition", "Value", "V"),
            Comparison = TestComparison.Greater, Value = TestOperand.Numeric(10)
        }, Target = new()
        {
            Signal = new(257, CanFrameFormat.Standard, null, "Target", "Value", ""), Value = TestOperand.Enum(0, "Off")
        } };
        return (new() { Name = "Set", Dbc = new("sample.dbc", Hash), Rules = [rule] }, database);
    }
}
