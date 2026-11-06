using CanDataAnalyse.Core.Domain;
using System.Text.Json.Serialization;

namespace CanDataAnalyse.Core.ProtocolTesting;

public sealed record TestCaseDefinition
{
    public const int CurrentFormatVersion = 1;
    public const int InjectionFormatVersion = 2;
    [JsonRequired]
    public int FormatVersion { get; init; } = CurrentFormatVersion;
    [JsonRequired]
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string UserVersion { get; init; } = "1.0";
    public TestDbcBinding? Dbc { get; init; }
    public double EvidenceBeforeMilliseconds { get; init; }
    public double EvidenceAfterMilliseconds { get; init; }
    public IReadOnlyList<TestParameterDefinition> Parameters { get; init; } = [];
    public IReadOnlyList<TestRuleDefinition> Rules { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestInjectionSuite? InjectionSuite { get; init; }
}

public sealed record TestDbcBinding(string FileName, string Sha256, string? RelativePath = null);

public sealed record TestSignalReference(
    uint MessageId,
    CanFrameFormat Format,
    CanProtocolType? RequiredProtocol,
    string MessageName,
    string SignalName,
    string Unit);

public sealed record TestEnumValue(long RawValue, string Name);

// Exactly one literal or parameter reference is permitted; invalid drafts are retained for editing.
public sealed record TestOperand
{
    public double? Number { get; init; }
    public TestEnumValue? Enumeration { get; init; }
    public string? Parameter { get; init; }
    public static TestOperand Numeric(double value) => new() { Number = value };
    public static TestOperand Enum(long rawValue, string name) => new() { Enumeration = new(rawValue, name) };
    public static TestOperand Reference(string name) => new() { Parameter = name };
}

public sealed record TestParameterDefinition
{
    public string Name { get; init; } = string.Empty;
    public TestParameterType Type { get; init; }
    public TestOperand DefaultValue { get; init; } = new();
    public string Unit { get; init; } = string.Empty;
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public TestSignalReference? EnumSignal { get; init; }
    public string Description { get; init; } = string.Empty;
}

public sealed record TestDataValidity
{
    public TestDataValidityMode Mode { get; init; } = TestDataValidityMode.Automatic;
    public double? ManualMilliseconds { get; init; }
}

public sealed record TestSignalCondition
{
    public TestSignalReference? Signal { get; init; }
    public TestComparison Comparison { get; init; } = TestComparison.Equal;
    public TestOperand Value { get; init; } = new();
    public TestOperand? UpperValue { get; init; }
    public TestOperand Tolerance { get; init; } = TestOperand.Numeric(0);
    public TestDataValidity DataValidity { get; init; } = new();
}

public sealed record TestRuleDefinition
{
    [JsonRequired]
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public bool Enabled { get; init; } = true;
    public TestSignalCondition Trigger { get; init; } = new();
    public TestTriggerMode TriggerMode { get; init; } = TestTriggerMode.ConditionEntry;
    public TestInitialConditionHandling InitialCondition { get; init; } = TestInitialConditionHandling.RequireExitThenEntry;
    public TestOperand HoldMilliseconds { get; init; } = TestOperand.Numeric(0);
    public IReadOnlyList<TestSignalCondition> Preconditions { get; init; } = [];
    public TestSignalCondition Target { get; init; } = new();
    public TestAssertionMode AssertionMode { get; init; } = TestAssertionMode.ImmediateState;
    public TestOperand? ContinuousMilliseconds { get; init; }
    public TestOperand? ResponseMilliseconds { get; init; }
    public TestResponseSatisfaction? ResponseSatisfaction { get; init; }
    public TestRetriggerPolicy? RetriggerPolicy { get; init; }
}

public enum TestParameterType { Number, DbcEnum, Duration }
public enum TestDataValidityMode { Automatic, Manual }
public enum TestComparison { Equal, NotEqual, Greater, GreaterOrEqual, Less, LessOrEqual, Inside, Outside }
public enum TestTriggerMode { ConditionEntry }
public enum TestInitialConditionHandling { RequireExitThenEntry, TriggerIfAlreadyTrue }
public enum TestAssertionMode { ImmediateState, TimedResponse, ContinuousConstraint, ContinuousHold }
public enum TestResponseSatisfaction { ReceiveExpectedValue, EnterExpectedValue }
public enum TestRetriggerPolicy { Independent, IgnoreOverlap, Restart }

public enum TestDataValiditySource { DbcMessageCycle, DbcAttributeDefault, Fallback100Milliseconds, ManualOverride }

public sealed record ResolvedTestDataValidity(double Milliseconds, TestDataValiditySource Source, int? DbcLineNumber);

public static class TestDataValidityResolver
{
    public static ResolvedTestDataValidity Resolve(TestDataValidity config, CanMessageDefinition message)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(message);
        if (config.Mode == TestDataValidityMode.Manual)
        {
            if (config.ManualMilliseconds is not { } manual || !double.IsFinite(manual) ||
                manual < 0 || manual > TimeSpan.MaxValue.TotalMilliseconds)
                throw new ArgumentOutOfRangeException(nameof(config), "Manual data validity must be nonnegative and representable.");
            return new(manual, TestDataValiditySource.ManualOverride, null);
        }
        if (config.Mode != TestDataValidityMode.Automatic)
            throw new ArgumentOutOfRangeException(nameof(config));
        return message.CycleTime is { } cycle
            ? new(cycle.Milliseconds, cycle.Source == CanMessageCycleSource.MessageAssignment
                ? TestDataValiditySource.DbcMessageCycle : TestDataValiditySource.DbcAttributeDefault, cycle.LineNumber)
            : new(100, TestDataValiditySource.Fallback100Milliseconds, null);
    }
}
