namespace CanDataAnalyse.Core.ProtocolTesting;

public static class TestCaseIdentity
{
    public static TestCaseDefinition NewVersion(TestCaseDefinition source, string version)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (string.Equals(source.UserVersion, version.Trim(), StringComparison.Ordinal))
            throw new ArgumentException("A new version must differ from the source version.", nameof(version));
        return TestCaseSnapshot.Detach(source) with { UserVersion = version.Trim() };
    }

    public static TestCaseDefinition CopyAsIndependent(TestCaseDefinition source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var detached = TestCaseSnapshot.Detach(source);
        return detached with
        {
            Id = Guid.NewGuid(),
            UserVersion = "1.0",
            Rules = Array.AsReadOnly(detached.Rules.Select(CopyRule).ToArray()),
            InjectionSuite = detached.InjectionSuite is { } suite ? suite with
            { Tests = Array.AsReadOnly(suite.Tests.Select(CopyInjectionTest).ToArray()) } : null
        };
    }

    public static TestCaseDefinition UpgradeToInjectionFormat(TestCaseDefinition source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.FormatVersion != TestCaseDefinition.CurrentFormatVersion)
            throw new ArgumentException("Only a V1 case can be explicitly upgraded.", nameof(source));
        return TestCaseSnapshot.Detach(source) with { FormatVersion = TestCaseDefinition.InjectionFormatVersion };
    }

    private static TestInjectionDefinition CopyInjectionTest(TestInjectionDefinition source)
    {
        var remap = source.Preparation.Concat(source.Steps).ToDictionary(s => s.Id, _ => Guid.NewGuid());
        return source with
        {
            Id = Guid.NewGuid(),
            Preparation = Array.AsReadOnly(source.Preparation.Select(s => s with { Id = remap[s.Id] }).ToArray()),
            Steps = Array.AsReadOnly(source.Steps.Select(s => s with { Id = remap[s.Id] }).ToArray()),
            Responses = Array.AsReadOnly(source.Responses.Select(response => response with
            {
                Id = Guid.NewGuid(),
                TriggerStepId = remap.GetValueOrDefault(response.TriggerStepId, Guid.Empty)
            }).ToArray())
        };
    }

    public static TestRuleDefinition CopyRule(TestRuleDefinition source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source with { Id = Guid.NewGuid(), Preconditions = Array.AsReadOnly(source.Preconditions.ToArray()) };
    }
}

public static class TestCaseSnapshot
{
    // Detach every collection, including raw injection bytes, before background storage or execution.
    public static TestCaseDefinition Detach(TestCaseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition with
        {
            Parameters = Array.AsReadOnly(definition.Parameters.ToArray()),
            Rules = Array.AsReadOnly(definition.Rules.Select(rule => rule with
            {
                Preconditions = Array.AsReadOnly(rule.Preconditions.ToArray())
            }).ToArray()),
            InjectionSuite = definition.InjectionSuite is { } suite ? suite with
            {
                Parameters = Array.AsReadOnly(suite.Parameters.ToArray()),
                Tests = Array.AsReadOnly(suite.Tests.Select(item => item with
                {
                    Preparation = DetachSteps(item.Preparation), Steps = DetachSteps(item.Steps),
                    PreparationConditions = Array.AsReadOnly(item.PreparationConditions.ToArray()),
                    Responses = Array.AsReadOnly(item.Responses.ToArray())
                }).ToArray())
            } : null
        };
    }

    private static IReadOnlyList<TestInjectionStep> DetachSteps(IReadOnlyList<TestInjectionStep> steps) =>
        Array.AsReadOnly(steps.Select(step => step with
        {
            Value = step.Value is { RawBytes: { } bytes } value
                ? value with { RawBytes = Array.AsReadOnly(bytes.ToArray()) } : step.Value
        }).ToArray());
}
