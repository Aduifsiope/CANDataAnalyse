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
        return TestCaseSnapshot.Detach(source) with
        {
            Id = Guid.NewGuid(),
            UserVersion = "1.0",
            Rules = Array.AsReadOnly(source.Rules.Select(CopyRule).ToArray())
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
    // Records have immutable fields; only these three collection levels need independent ownership.
    public static TestCaseDefinition Detach(TestCaseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition with
        {
            Parameters = Array.AsReadOnly(definition.Parameters.ToArray()),
            Rules = Array.AsReadOnly(definition.Rules.Select(rule => rule with
            {
                Preconditions = Array.AsReadOnly(rule.Preconditions.ToArray())
            }).ToArray())
        };
    }
}
