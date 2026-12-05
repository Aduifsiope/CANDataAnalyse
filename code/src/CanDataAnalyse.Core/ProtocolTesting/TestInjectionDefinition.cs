using System.Text.Json.Serialization;

namespace CanDataAnalyse.Core.ProtocolTesting;

public sealed record TestInjectionSuite
{
    public const string CurrentProtocolVersion = "CAN-INJ-001/V1.5";
    public TestInjectionDataAvailability DataAvailability { get; init; } = new();
    [JsonRequired]
    public string ProtocolVersion { get; init; } = CurrentProtocolVersion;
    public IReadOnlyList<TestInjectionParameter> Parameters { get; init; } = [];
    [JsonRequired]
    public IReadOnlyList<TestInjectionDefinition> Tests { get; init; } = [];
}

public sealed record TestInjectionDataAvailability
{
    public double AllowedPeriodDeviationPercent { get; init; } = 10;
    public int ConsecutiveExceededIntervals { get; init; } = 3;
}

// Injection values use decimal independently of legacy double-valued business operands.
public sealed record TestInjectionParameter
{
    public string Name { get; init; } = string.Empty;
    public string Unit { get; init; } = string.Empty;
    [JsonRequired]
    public decimal DefaultValue { get; init; }
    public decimal? Minimum { get; init; }
    public decimal? Maximum { get; init; }
    public string Description { get; init; } = string.Empty;
}

public sealed record TestInjectionDefinition
{
    private IReadOnlyList<TestInjectionResponse> responses = [];
    [JsonRequired]
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = string.Empty;
    [JsonRequired]
    public bool Enabled { get; init; } = true;
    [JsonRequired]
    public IReadOnlyList<TestInjectionStep> Preparation { get; init; } = [];
    public IReadOnlyList<TestSignalCondition> PreparationConditions { get; init; } = [];
    public TestOperand PreparationTimeoutMilliseconds { get; init; } = TestOperand.Numeric(3000);
    [JsonRequired]
    public IReadOnlyList<TestInjectionStep> Steps { get; init; } = [];
    [JsonRequired]
    public IReadOnlyList<TestInjectionResponse> Responses { get => responses; init => responses = value; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TestInjectionDraft? Draft { get; init; }
    [JsonIgnore]
    public TestInjectionResponse? Response { get => responses.FirstOrDefault(); init => responses = value is null ? [] : [value]; }
}

public sealed record TestInjectionDraft(string Preparation, string InitialState, string Input, string Verification);

public enum TestInjectionOperation { Set, Cancel }

public sealed record TestInjectionStep
{
    [JsonRequired]
    public Guid Id { get; init; } = Guid.NewGuid();
    [JsonRequired]
    public ushort ParameterId { get; init; }
    [JsonRequired]
    public TestInjectionOperation Operation { get; init; }
    public TestInjectionValue? Value { get; init; }
    public TestOperand DelayAfterPreviousMilliseconds { get; init; } = TestOperand.Numeric(0);
}

public sealed record TestInjectionValue
{
    public decimal? PhysicalValue { get; init; }
    public IReadOnlyList<byte>? RawBytes { get; init; }
    public string? Parameter { get; init; }
}

public sealed record TestInjectionResponse
{
    [JsonRequired]
    public Guid Id { get; init; } = Guid.NewGuid();
    [JsonRequired]
    public Guid TriggerStepId { get; init; }
    public TestSignalCondition Target { get; init; } = new();
    public TestOperand ResponseMilliseconds { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireContinuousHold { get; init; }
    public bool UseTimingTolerance { get; init; }
    public double? TimingToleranceMilliseconds { get; init; }
}
