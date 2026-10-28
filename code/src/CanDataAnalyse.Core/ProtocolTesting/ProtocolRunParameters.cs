namespace CanDataAnalyse.Core.ProtocolTesting;

internal static class ProtocolRunParameters
{
    public static (TestCaseDefinition Definition, IReadOnlyList<ProtocolRunParameter> Parameters) Freeze(
        TestCaseDefinition definition, IReadOnlyDictionary<string, TestOperand>? overrides)
    {
        var values = overrides?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal)
            ?? new Dictionary<string, TestOperand>(StringComparer.Ordinal);
        var issues = new List<TestCaseIssue>();
        foreach (var (name, value) in values)
        {
            if (!definition.Parameters.Any(p => p.Name == name))
                issues.Add(new("PARAMETER_OVERRIDE_NOT_FOUND", null, $"ParameterOverrides[{name}]"));
            else if (value is null)
                issues.Add(new("VALUE_INVALID", null, $"ParameterOverrides[{name}]"));
        }
        if (issues.Count > 0) throw new ProtocolTestConfigurationException(issues.AsReadOnly());

        var parameters = definition.Parameters.Select(p => new ProtocolRunParameter(p.Name, p.Type,
            values.TryGetValue(p.Name, out var value) ? value : p.DefaultValue, p.Unit,
            values.ContainsKey(p.Name) ? ProtocolRunParameterSource.Override : ProtocolRunParameterSource.Default,
            p.EnumSignal)).ToArray();
        var effective = definition with
        {
            Parameters = Array.AsReadOnly(definition.Parameters.Select((p, index) =>
                p with { DefaultValue = parameters[index].Value }).ToArray())
        };
        return (effective, Array.AsReadOnly(parameters));
    }
}
