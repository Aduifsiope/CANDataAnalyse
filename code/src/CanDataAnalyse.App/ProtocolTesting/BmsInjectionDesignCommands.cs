using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class BmsInjectionDesignCommands
{
    public static TestCaseDefinition Upgrade(TestCaseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var upgraded = definition.FormatVersion switch
        {
            TestCaseDefinition.CurrentFormatVersion => TestCaseIdentity.UpgradeToInjectionFormat(definition),
            TestCaseDefinition.InjectionFormatVersion => TestCaseSnapshot.Detach(definition),
            _ => throw new InvalidOperationException("INJECTION_FORMAT_REQUIRED")
        };
        return upgraded with { InjectionSuite = Suite(upgraded) };
    }

    public static TestCaseDefinition AddTest(TestCaseDefinition definition, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var suite = Suite(definition);
        return WithTests(definition, suite, suite.Tests.Append(new TestInjectionDefinition { Name = name, Responses = [new()] }));
    }

    public static TestCaseDefinition CopyTest(TestCaseDefinition definition, Guid id)
    {
        var suite = Suite(definition);
        var item = suite.Tests[TestIndex(suite, id)];
        // Copy only the selected test; the Core helper owns detachment and ID/link remapping.
        var selected = definition with { InjectionSuite = suite with { Tests = [item] } };
        var copy = TestCaseIdentity.CopyAsIndependent(selected).InjectionSuite!.Tests.Single();
        return WithTests(definition, suite, suite.Tests.Append(copy));
    }

    public static TestCaseDefinition DeleteTest(TestCaseDefinition definition, Guid id)
    {
        var suite = Suite(definition);
        var index = TestIndex(suite, id);
        return WithTests(definition, suite, suite.Tests.Where((_, i) => i != index));
    }

    public static TestCaseDefinition MoveTest(TestCaseDefinition definition, Guid id, int direction)
    {
        var suite = Suite(definition);
        var index = TestIndex(suite, id);
        CheckDirection(direction);
        var destination = index + direction;
        if (destination < 0 || destination >= suite.Tests.Count) return definition;
        var tests = suite.Tests.ToArray();
        (tests[index], tests[destination]) = (tests[destination], tests[index]);
        return WithTests(definition, suite, tests);
    }

    public static TestCaseDefinition AddStep(TestCaseDefinition definition, Guid testId, bool preparation)
    {
        var suite = Suite(definition);
        var index = TestIndex(suite, testId);
        var item = suite.Tests[index];
        var step = new TestInjectionStep
        {
            ParameterId = 0x0101,
            Operation = TestInjectionOperation.Set,
            Value = new() { PhysicalValue = 0m }
        };
        var steps = Array.AsReadOnly(Steps(item, preparation).Append(step).ToArray());
        return ReplaceTest(definition, suite, index, WithSteps(item, steps, preparation));
    }

    public static TestCaseDefinition DeleteStep(TestCaseDefinition definition, Guid testId, Guid stepId, bool preparation)
    {
        var suite = Suite(definition);
        var index = TestIndex(suite, testId);
        var item = suite.Tests[index];
        var steps = Steps(item, preparation);
        var stepIndex = StepIndex(steps, stepId);
        if (!preparation && item.Responses.Any(response => response.TriggerStepId == stepId))
            throw new InvalidOperationException("INJECTION_LINKED_STEP_DELETE");
        var remaining = Array.AsReadOnly(steps.Where((_, i) => i != stepIndex).ToArray());
        return ReplaceTest(definition, suite, index, WithSteps(item, remaining, preparation));
    }

    public static TestCaseDefinition MoveStep(TestCaseDefinition definition, Guid testId, Guid stepId, bool preparation, int direction)
    {
        var suite = Suite(definition);
        var index = TestIndex(suite, testId);
        var item = suite.Tests[index];
        var steps = Steps(item, preparation);
        var stepIndex = StepIndex(steps, stepId);
        CheckDirection(direction);
        var destination = stepIndex + direction;
        if (destination < 0 || destination >= steps.Count) return definition;
        var reordered = steps.ToArray();
        (reordered[stepIndex], reordered[destination]) = (reordered[destination], reordered[stepIndex]);
        return ReplaceTest(definition, suite, index, WithSteps(item, Array.AsReadOnly(reordered), preparation));
    }

    public static TestCaseDefinition UpdateTest(TestCaseDefinition definition, TestInjectionDefinition replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        var suite = Suite(definition);
        var index = TestIndex(suite, replacement.Id);
        var selected = definition with { InjectionSuite = suite with { Tests = [replacement] } };
        var detached = TestCaseSnapshot.Detach(selected).InjectionSuite!.Tests.Single();
        return ReplaceTest(definition, suite, index, detached);
    }

    private static TestInjectionSuite Suite(TestCaseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.FormatVersion != TestCaseDefinition.InjectionFormatVersion)
            throw new InvalidOperationException("INJECTION_FORMAT_REQUIRED");
        var suite = definition.InjectionSuite ?? new TestInjectionSuite();
        ValidateIdentities(suite.Tests);
        return suite;
    }

    private static void ValidateIdentities(IReadOnlyList<TestInjectionDefinition> tests)
    {
        // Match preflight's suite-wide identity scope, including preparation and formal steps.
        var ids = new HashSet<Guid>();
        foreach (var test in tests)
        {
            Add(test.Id);
            foreach (var step in test.Preparation.Concat(test.Steps)) Add(step.Id);
            foreach (var response in test.Responses) Add(response.Id);
        }
        void Add(Guid id)
        {
            if (id == Guid.Empty) throw new InvalidOperationException("INJECTION_ID_EMPTY");
            if (!ids.Add(id)) throw new InvalidOperationException("INJECTION_ID_DUPLICATE");
        }
    }

    private static int TestIndex(TestInjectionSuite suite, Guid id)
    {
        for (var i = 0; i < suite.Tests.Count; i++)
            if (suite.Tests[i].Id == id) return i;
        throw new InvalidOperationException("INJECTION_TEST_NOT_FOUND");
    }

    private static int StepIndex(IReadOnlyList<TestInjectionStep> steps, Guid id)
    {
        for (var i = 0; i < steps.Count; i++)
            if (steps[i].Id == id) return i;
        throw new InvalidOperationException("INJECTION_STEP_NOT_FOUND");
    }

    private static void CheckDirection(int direction)
    {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
    }

    private static IReadOnlyList<TestInjectionStep> Steps(TestInjectionDefinition item, bool preparation) =>
        preparation ? item.Preparation : item.Steps;

    private static TestInjectionDefinition WithSteps(TestInjectionDefinition item,
        IReadOnlyList<TestInjectionStep> steps, bool preparation) =>
        preparation ? item with { Preparation = steps } : item with { Steps = steps };

    private static TestCaseDefinition ReplaceTest(TestCaseDefinition definition, TestInjectionSuite suite,
        int index, TestInjectionDefinition replacement) =>
        WithTests(definition, suite, suite.Tests.Select((item, i) => i == index ? replacement : item));

    private static TestCaseDefinition WithTests(TestCaseDefinition definition, TestInjectionSuite suite,
        IEnumerable<TestInjectionDefinition> tests)
    {
        var snapshot = Array.AsReadOnly(tests.ToArray());
        ValidateIdentities(snapshot);
        return definition with { InjectionSuite = suite with { Tests = snapshot } };
    }
}
