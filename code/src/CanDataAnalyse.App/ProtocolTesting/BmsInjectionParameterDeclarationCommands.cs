using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class BmsInjectionParameterDeclarationCommands
{
    internal static bool NamesValid(TestCaseDefinition definition)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        return definition.Parameters.Select(p => p.Name).Concat(definition.InjectionSuite!.Parameters.Select(p => p.Name))
            .All(name => !string.IsNullOrWhiteSpace(name) && names.Add(name));
    }

    internal static bool IsReferenced(TestInjectionSuite suite, string name) => FindReference(suite, name) is not null;

    internal static (string TestName, bool Preparation, int StepNumber)? FindReference(TestInjectionSuite suite, string name)
    {
        foreach (var test in suite.Tests)
        {
            for (var i = 0; i < test.Preparation.Count; i++)
                if (string.Equals(test.Preparation[i].Value?.Parameter, name, StringComparison.Ordinal))
                    return (test.Name, true, i + 1);
            for (var i = 0; i < test.Steps.Count; i++)
                if (string.Equals(test.Steps[i].Value?.Parameter, name, StringComparison.Ordinal))
                    return (test.Name, false, i + 1);
        }
        return null;
    }

    internal static TestInjectionSuite Rename(TestInjectionSuite suite, string oldName, string newName)
    {
        if (oldName == newName) return suite;
        TestInjectionStep Update(TestInjectionStep step) => step.Value is { } value && value.Parameter == oldName
            ? step with { Value = value with { Parameter = newName } } : step;
        return suite with { Tests = suite.Tests.Select(t => t with
        { Preparation = t.Preparation.Select(Update).ToArray(), Steps = t.Steps.Select(Update).ToArray() }).ToArray() };
    }
}
