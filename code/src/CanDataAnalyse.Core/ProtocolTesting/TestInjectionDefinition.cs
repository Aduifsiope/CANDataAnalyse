using System.Text.Json.Serialization;

namespace CanDataAnalyse.Core.ProtocolTesting;

public sealed record TestInjectionSuite
{
    [JsonRequired]
    public string ProtocolVersion { get; init; } = "CAN-INJ-001/V1.2";
    public IReadOnlyList<TestInjectionParameter> Parameters { get; init; } = [];
    [JsonRequired]
    public IReadOnlyList<TestInjectionDefinition> Tests { get; init; } = [];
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
    [JsonRequired]
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = string.Empty;
    [JsonRequired]
    public bool Enabled { get; init; } = true;
    [JsonRequired]
    public IReadOnlyList<TestInjectionStep> Preparation { get; init; } = [];
    public IReadOnlyList<TestSignalCondition> PreparationConditions { get; init; } = [];
    [JsonRequired]
    public IReadOnlyList<TestInjectionStep> Steps { get; init; } = [];
    public TestInjectionResponse? Response { get; init; }
}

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
    public Guid TriggerStepId { get; init; }
    public TestSignalCondition Target { get; init; } = new();
    public TestOperand ResponseMilliseconds { get; init; } = new();
}
