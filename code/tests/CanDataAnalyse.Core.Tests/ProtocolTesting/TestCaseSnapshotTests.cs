using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class TestCaseSnapshotTests
{
    [Test]
    public void DetachingPreservesSerializedFieldsAndContentHash()
    {
        var source = Definition();
        var before = TestCaseSerializer.Serialize(source);
        var after = TestCaseSerializer.Serialize(TestCaseSnapshot.Detach(source));
        Assert.That(after, Is.EqualTo(before));
        Assert.That(TestCaseSerializer.ContentHash(after), Is.EqualTo(TestCaseSerializer.ContentHash(before)));
    }

    [Test]
    public void CallerCannotChangeAnyOfTheThreeOwnedCollectionLevels()
    {
        var source = Definition();
        var snapshot = TestCaseSnapshot.Detach(source);
        var expected = TestCaseSerializer.Serialize(snapshot);
        ((List<TestParameterDefinition>)source.Parameters)[0] = source.Parameters[0] with { DefaultValue = TestOperand.Numeric(99) };
        ((List<TestSignalCondition>)source.Rules[0].Preconditions)[0] = new() { Value = TestOperand.Numeric(99) };
        ((List<TestRuleDefinition>)source.Rules)[0] = source.Rules[0] with { Name = "Changed" };
        Assert.That(TestCaseSerializer.Serialize(snapshot), Is.EqualTo(expected));
        Assert.Throws<NotSupportedException>(() => ((IList<TestRuleDefinition>)snapshot.Rules).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<TestParameterDefinition>)snapshot.Parameters).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<TestSignalCondition>)snapshot.Rules[0].Preconditions).Clear());
    }

    [Test]
    public void IndependentConsumersReceiveDifferentOwnedCollections()
    {
        var source = Definition(); var first = TestCaseSnapshot.Detach(source); var second = TestCaseSnapshot.Detach(source);
        Assert.That(first.Parameters, Is.Not.SameAs(second.Parameters)); Assert.That(first.Rules, Is.Not.SameAs(second.Rules));
        Assert.That(first.Rules[0].Preconditions, Is.Not.SameAs(second.Rules[0].Preconditions));
        Assert.That(first.Id, Is.EqualTo(second.Id)); Assert.That(first.Rules[0].Id, Is.EqualTo(second.Rules[0].Id));
    }

    [Test]
    public void NullDefinitionHasAnExplicitArgumentError() => Assert.Throws<ArgumentNullException>(() => TestCaseSnapshot.Detach(null!));

    private static TestCaseDefinition Definition() => new()
    {
        Name = "Collection ownership", Description = "A snapshot is not a new version", UserVersion = "2.3",
        Dbc = new("input.dbc", new string('a', 64), "inputs/input.dbc"), EvidenceBeforeMilliseconds = 12.5, EvidenceAfterMilliseconds = 30,
        Parameters = new List<TestParameterDefinition> { new() { Name = "expected", Type = TestParameterType.Number,
            DefaultValue = TestOperand.Numeric(13), Minimum = 3, Maximum = 20, Unit = "V", Description = "Physical value" } },
        Rules = new List<TestRuleDefinition> { new() { Name = "Ownership", Description = "All fields remain unchanged", Enabled = false,
            Trigger = new() { Value = TestOperand.Numeric(5), Tolerance = TestOperand.Numeric(0.25) },
            Target = new() { Value = TestOperand.Reference("expected"), DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 20 } },
            AssertionMode = TestAssertionMode.TimedResponse, ResponseMilliseconds = TestOperand.Numeric(20),
            ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue, RetriggerPolicy = TestRetriggerPolicy.Independent,
            InitialCondition = TestInitialConditionHandling.TriggerIfAlreadyTrue,
            Preconditions = new List<TestSignalCondition> { new() { Value = TestOperand.Enum(1, "on"), Comparison = TestComparison.NotEqual } } } }
    };
}
