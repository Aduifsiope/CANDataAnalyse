using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class BmsInjectionDesignCommandsTests
{
    [Test]
    public void UpgradePreservesLegacyContentAndCreatesNoTests()
    {
        var source = new TestCaseDefinition { Name = "Legacy", Rules = [new() { Name = "Rule" }],
            Parameters = [new() { Name = "Parameter" }] };
        var result = BmsInjectionDesignCommands.Upgrade(source);
        Assert.Multiple(() =>
        {
            Assert.That(result.FormatVersion, Is.EqualTo(TestCaseDefinition.InjectionFormatVersion));
            Assert.That(result.Id, Is.EqualTo(source.Id));
            Assert.That(result.Name, Is.EqualTo(source.Name));
            Assert.That(result.Rules.Single().Id, Is.EqualTo(source.Rules.Single().Id));
            Assert.That(result.Parameters, Is.EqualTo(source.Parameters));
            Assert.That(result.InjectionSuite!.Tests, Is.Empty);
            Assert.That(source.FormatVersion, Is.EqualTo(1));
            Assert.That(source.InjectionSuite, Is.Null);
        });
    }

    [Test]
    public void UpgradeOfV2PreservesExistingInjections()
    {
        var source = Case(Item());
        var result = BmsInjectionDesignCommands.Upgrade(source);
        Assert.That(result.FormatVersion, Is.EqualTo(TestCaseDefinition.InjectionFormatVersion));
        Assert.That(result.InjectionSuite!.Tests.Select(t => t.Id), Is.EqualTo(source.InjectionSuite!.Tests.Select(t => t.Id)));
    }

    [Test]
    public void AddTestAppendsABlankNamedTestWithOneUnconfiguredCheck()
    {
        var original = Item();
        var source = Case(original);
        var result = BmsInjectionDesignCommands.AddTest(source, "Draft");
        var added = result.InjectionSuite!.Tests.Last();
        Assert.Multiple(() =>
        {
            Assert.That(result.InjectionSuite.Tests.Count, Is.EqualTo(2));
            Assert.That(result.InjectionSuite.Tests[0], Is.SameAs(original));
            Assert.That(added.Name, Is.EqualTo("Draft"));
            Assert.That(added.Id, Is.Not.EqualTo(Guid.Empty).And.Not.EqualTo(original.Id));
            Assert.That(added.Preparation, Is.Empty);
            Assert.That(added.PreparationConditions, Is.Empty);
            Assert.That(added.Steps, Is.Empty);
            Assert.That(added.Responses, Has.Count.EqualTo(1));
            Assert.That(added.Responses[0].Target.Signal, Is.Null);
            Assert.That(source.InjectionSuite!.Tests.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public void AddTestSupportsAnEmptyV2SuiteAndAnEmptyDraftName()
    {
        var result = BmsInjectionDesignCommands.AddTest(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion }, "");
        Assert.That(result.InjectionSuite!.Tests.Single().Name, Is.Empty);
    }

    [Test]
    public void CopyTestRemapsAllIdsAndDeeplyDetachesCollectionsWithoutChangingOriginals()
    {
        var raw = new byte[] { 7, 8 };
        var preparation = new List<TestInjectionStep> { new() { Value = new() { RawBytes = raw } } };
        var steps = new List<TestInjectionStep> { new() { Value = new() { PhysicalValue = 4m } }, new() };
        var conditions = new List<TestSignalCondition> { new() { Value = TestOperand.Numeric(2) } };
        var original = new TestInjectionDefinition { Name = "Original", Enabled = false, Preparation = preparation,
            Steps = steps, PreparationConditions = conditions, Response = new() { TriggerStepId = steps[1].Id,
                Target = new() { Value = TestOperand.Numeric(3) }, ResponseMilliseconds = TestOperand.Numeric(50) } };
        var other = Item();
        var source = Case(original, other);
        var result = BmsInjectionDesignCommands.CopyTest(source, original.Id);
        var copy = result.InjectionSuite!.Tests.Last();
        var originalIds = new[] { original.Id }.Concat(preparation.Concat(steps).Select(s => s.Id)).ToArray();
        var copyIds = new[] { copy.Id }.Concat(copy.Preparation.Concat(copy.Steps).Select(s => s.Id)).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(result.InjectionSuite.Tests.Take(2), Is.EqualTo(new[] { original, other }));
            Assert.That(copyIds.Distinct().Count(), Is.EqualTo(copyIds.Length));
            Assert.That(copyIds.Intersect(originalIds), Is.Empty);
            Assert.That(copy.Name, Is.EqualTo(original.Name));
            Assert.That(copy.Enabled, Is.False);
            Assert.That(copy.Response!.TriggerStepId, Is.EqualTo(copy.Steps[1].Id));
            Assert.That(copy.Response.Target, Is.EqualTo(original.Response.Target));
            Assert.That(copy.Response.ResponseMilliseconds, Is.EqualTo(original.Response.ResponseMilliseconds));
            Assert.That(copy.Steps[0].Value!.PhysicalValue, Is.EqualTo(4m));
            Assert.That(original.Response.TriggerStepId, Is.EqualTo(steps[1].Id));
            Assert.That(source.InjectionSuite!.Tests.Count, Is.EqualTo(2));
        });
        raw[0] = 99;
        preparation.Clear();
        steps.Clear();
        conditions.Clear();
        Assert.Multiple(() =>
        {
            Assert.That(copy.Preparation.Single().Value!.RawBytes, Is.EqualTo(new byte[] { 7, 8 }));
            Assert.That(copy.Steps.Count, Is.EqualTo(2));
            Assert.That(copy.PreparationConditions.Count, Is.EqualTo(1));
            Assert.That(((ICollection<byte>)copy.Preparation.Single().Value!.RawBytes!).IsReadOnly, Is.True);
            Assert.That(((ICollection<TestInjectionStep>)copy.Steps).IsReadOnly, Is.True);
        });
    }

    [Test]
    public void CopyBlankTestDoesNotIntroduceStepsOrResponse()
    {
        var item = new TestInjectionDefinition();
        var copy = BmsInjectionDesignCommands.CopyTest(Case(item), item.Id).InjectionSuite!.Tests.Last();
        Assert.That(copy.Steps, Is.Empty);
        Assert.That(copy.Preparation, Is.Empty);
        Assert.That(copy.Response, Is.Null);
    }

    [Test]
    public void DeleteTestRemovesOnlyTheSelectedTest()
    {
        var first = Item(); var second = Item(); var third = Item();
        var source = Case(first, second, third);
        var result = BmsInjectionDesignCommands.DeleteTest(source, second.Id);
        Assert.That(result.InjectionSuite!.Tests, Is.EqualTo(new[] { first, third }));
        Assert.That(source.InjectionSuite!.Tests, Is.EqualTo(new[] { first, second, third }));
    }

    [TestCase(-1)]
    [TestCase(1)]
    public void MoveTestMovesExactlyOnePosition(int direction)
    {
        var first = Item(); var second = Item(); var third = Item();
        var source = Case(first, second, third);
        var result = BmsInjectionDesignCommands.MoveTest(source, second.Id, direction);
        Assert.That(result.InjectionSuite!.Tests, Is.EqualTo(direction < 0
            ? new[] { second, first, third } : new[] { first, third, second }));
        Assert.That(source.InjectionSuite!.Tests, Is.EqualTo(new[] { first, second, third }));
    }

    [TestCase(-1)]
    [TestCase(1)]
    public void MoveAtBoundaryIsANoOp(int direction)
    {
        var item = Item(); var source = Case(item);
        Assert.That(BmsInjectionDesignCommands.MoveTest(source, item.Id, direction), Is.SameAs(source));
        Assert.That(BmsInjectionDesignCommands.MoveStep(source, item.Id, item.Steps[0].Id, false, direction), Is.SameAs(source));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AddStepAppendsOnlyTheRequestedDefaultDraftStep(bool preparation)
    {
        var item = Item(); var other = Item(); var source = Case(item, other);
        var result = BmsInjectionDesignCommands.AddStep(source, item.Id, preparation);
        var changed = result.InjectionSuite!.Tests[0];
        var selected = preparation ? changed.Preparation : changed.Steps;
        var step = selected.Last();
        Assert.Multiple(() =>
        {
            Assert.That(selected.Count, Is.EqualTo(2));
            Assert.That(step.Id, Is.Not.EqualTo(Guid.Empty));
            Assert.That(item.Preparation.Concat(item.Steps).Select(s => s.Id), Does.Not.Contain(step.Id));
            Assert.That(step.ParameterId, Is.EqualTo(0x0101));
            Assert.That(step.Operation, Is.EqualTo(TestInjectionOperation.Set));
            Assert.That(step.Value!.PhysicalValue, Is.EqualTo(0m));
            Assert.That(step.Value.RawBytes, Is.Null);
            Assert.That(step.Value.Parameter, Is.Null);
            Assert.That(step.DelayAfterPreviousMilliseconds.Number, Is.EqualTo(0));
            Assert.That(preparation ? changed.Steps : changed.Preparation, Is.EqualTo(preparation ? item.Steps : item.Preparation));
            Assert.That(changed.Response, Is.EqualTo(item.Response));
            Assert.That(result.InjectionSuite.Tests[1], Is.SameAs(other));
            Assert.That(item.Steps.Count, Is.EqualTo(1));
            Assert.That(item.Preparation.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public void DeleteLinkedFormalStepRefusesWithoutReanchoringEvenWhenDisabled()
    {
        var item = Item() with { Enabled = false }; var source = Case(item);
        var error = Assert.Throws<InvalidOperationException>(() =>
            BmsInjectionDesignCommands.DeleteStep(source, item.Id, item.Steps[0].Id, false));
        Assert.That(error!.Message, Is.EqualTo("INJECTION_LINKED_STEP_DELETE"));
        Assert.That(item.Response!.TriggerStepId, Is.EqualTo(item.Steps.Single().Id));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DeleteUnlinkedStepPreservesResponseAndTheOtherList(bool preparation)
    {
        var item = Item(); var extra = new TestInjectionStep();
        if (!preparation) item = item with { Steps = [.. item.Steps, extra] };
        var source = Case(item);
        var id = preparation ? item.Preparation[0].Id : extra.Id;
        var changed = BmsInjectionDesignCommands.DeleteStep(source, item.Id, id, preparation).InjectionSuite!.Tests.Single();
        Assert.That(preparation ? changed.Preparation : changed.Steps, Does.Not.Contain(preparation ? item.Preparation[0] : extra));
        Assert.That(preparation ? changed.Steps : changed.Preparation, Is.EqualTo(preparation ? item.Steps : item.Preparation));
        Assert.That(changed.Response, Is.SameAs(item.Response));
        Assert.That(preparation ? item.Preparation.Count : item.Steps.Count, Is.EqualTo(preparation ? 1 : 2));
    }

    [TestCase(false, -1)]
    [TestCase(false, 1)]
    [TestCase(true, -1)]
    [TestCase(true, 1)]
    public void MoveStepChangesOnlySelectedListAndKeepsResponseAnchor(bool preparation, int direction)
    {
        var item = Item();
        var middle = new TestInjectionStep(); var last = new TestInjectionStep();
        var original = new[] { (preparation ? item.Preparation : item.Steps)[0], middle, last };
        item = preparation ? item with { Preparation = original } : item with { Steps = original };
        var source = Case(item);
        var changed = BmsInjectionDesignCommands.MoveStep(source, item.Id, middle.Id, preparation, direction).InjectionSuite!.Tests.Single();
        Assert.That(preparation ? changed.Preparation : changed.Steps, Is.EqualTo(direction < 0
            ? new[] { middle, original[0], last } : new[] { original[0], last, middle }));
        Assert.That(preparation ? changed.Steps : changed.Preparation, Is.EqualTo(preparation ? item.Steps : item.Preparation));
        Assert.That(changed.Response, Is.SameAs(item.Response));
        Assert.That(preparation ? item.Preparation : item.Steps, Is.EqualTo(original));
    }

    [Test]
    public void UpdateTestReplacesOnlyMatchingIdAndDetachesIncomingCollections()
    {
        var first = Item(); var second = Item(); var third = Item(); var source = Case(first, second, third);
        var bytes = new byte[] { 3 };
        var steps = new List<TestInjectionStep> { new() { Value = new() { RawBytes = bytes } } };
        var replacement = second with { Name = "Edited", Steps = steps, Response = null };
        var result = BmsInjectionDesignCommands.UpdateTest(source, replacement);
        bytes[0] = 9; steps.Clear();
        Assert.Multiple(() =>
        {
            Assert.That(result.InjectionSuite!.Tests[0], Is.SameAs(first));
            Assert.That(result.InjectionSuite.Tests[2], Is.SameAs(third));
            Assert.That(result.InjectionSuite.Tests[1].Id, Is.EqualTo(second.Id));
            Assert.That(result.InjectionSuite.Tests[1].Name, Is.EqualTo("Edited"));
            Assert.That(result.InjectionSuite.Tests[1].Steps.Single().Value!.RawBytes, Is.EqualTo(new byte[] { 3 }));
            Assert.That(source.InjectionSuite!.Tests[1], Is.SameAs(second));
            Assert.That(((ICollection<TestInjectionDefinition>)result.InjectionSuite.Tests).IsReadOnly, Is.True);
        });
    }

    [TestCase("copy")]
    [TestCase("delete")]
    [TestCase("move")]
    [TestCase("add-step")]
    [TestCase("delete-step")]
    [TestCase("move-step")]
    [TestCase("update")]
    public void MissingTestIsRejectedWithoutChangingOtherTests(string command)
    {
        var item = Item(); var source = Case(item);
        var error = Assert.Throws<InvalidOperationException>(() => Apply(command, source, Guid.NewGuid(), Guid.NewGuid()));
        Assert.That(error!.Message, Is.EqualTo("INJECTION_TEST_NOT_FOUND"));
        Assert.That(source.InjectionSuite!.Tests.Single(), Is.SameAs(item));
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void MissingOrWrongListStepIsRejected(bool preparation, bool move)
    {
        var item = Item(); var source = Case(item);
        var wrongListId = (preparation ? item.Steps : item.Preparation)[0].Id;
        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            _ = move ? BmsInjectionDesignCommands.MoveStep(source, item.Id, wrongListId, preparation, 1)
                : BmsInjectionDesignCommands.DeleteStep(source, item.Id, wrongListId, preparation);
        });
        Assert.That(error!.Message, Is.EqualTo("INJECTION_STEP_NOT_FOUND"));
    }

    [TestCase("add")]
    [TestCase("copy")]
    [TestCase("delete")]
    [TestCase("move")]
    [TestCase("add-step")]
    [TestCase("delete-step")]
    [TestCase("move-step")]
    [TestCase("update")]
    public void DuplicateTestIdsAreRejectedDeterministically(string command)
    {
        var item = Item(); var source = Case(item, item with { Name = "Duplicate" });
        var error = Assert.Throws<InvalidOperationException>(() => Apply(command, source, item.Id, item.Steps[0].Id));
        Assert.That(error!.Message, Is.EqualTo("INJECTION_ID_DUPLICATE"));
        Assert.That(source.InjectionSuite!.Tests.Count, Is.EqualTo(2));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DuplicateStepIdsAcrossListsOrTestsAreRejected(bool acrossTests)
    {
        var item = Item(); var other = Item();
        var source = acrossTests ? Case(item, other with { Steps = item.Steps })
            : Case(item with { Preparation = item.Steps });
        var error = Assert.Throws<InvalidOperationException>(() => BmsInjectionDesignCommands.CopyTest(source, item.Id));
        Assert.That(error!.Message, Is.EqualTo("INJECTION_ID_DUPLICATE"));
    }

    [Test]
    public void UpdateRejectsReplacementIdsThatCollideWithUnrelatedTests()
    {
        var item = Item(); var other = Item(); var source = Case(item, other);
        var error = Assert.Throws<InvalidOperationException>(() =>
            BmsInjectionDesignCommands.UpdateTest(source, item with { Steps = other.Steps }));
        Assert.That(error!.Message, Is.EqualTo("INJECTION_ID_DUPLICATE"));
        Assert.That(source.InjectionSuite!.Tests[0], Is.SameAs(item));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EmptyModelIdsAreRejected(bool step)
    {
        var item = Item();
        item = step ? item with { Steps = [new() { Id = Guid.Empty }] } : item with { Id = Guid.Empty };
        var error = Assert.Throws<InvalidOperationException>(() => BmsInjectionDesignCommands.AddTest(Case(item), "New"));
        Assert.That(error!.Message, Is.EqualTo("INJECTION_ID_EMPTY"));
    }

    [TestCase(0)]
    [TestCase(-2)]
    [TestCase(2)]
    [TestCase(int.MinValue)]
    [TestCase(int.MaxValue)]
    public void InvalidDirectionsAreRejected(int direction)
    {
        var item = Item(); var source = Case(item);
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionDesignCommands.MoveTest(source, item.Id, direction));
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionDesignCommands.MoveStep(source, item.Id, item.Steps[0].Id, false, direction));
    }

    [Test]
    public void EditingRequiresExplicitUpgrade()
    {
        var source = new TestCaseDefinition();
        var error = Assert.Throws<InvalidOperationException>(() => BmsInjectionDesignCommands.AddTest(source, "Draft"));
        Assert.That(error!.Message, Is.EqualTo("INJECTION_FORMAT_REQUIRED"));
        Assert.That(source.FormatVersion, Is.EqualTo(1));
    }

    private static TestCaseDefinition Apply(string command, TestCaseDefinition source, Guid testId, Guid stepId) => command switch
    {
        "add" => BmsInjectionDesignCommands.AddTest(source, "New"),
        "copy" => BmsInjectionDesignCommands.CopyTest(source, testId),
        "delete" => BmsInjectionDesignCommands.DeleteTest(source, testId),
        "move" => BmsInjectionDesignCommands.MoveTest(source, testId, 1),
        "add-step" => BmsInjectionDesignCommands.AddStep(source, testId, false),
        "delete-step" => BmsInjectionDesignCommands.DeleteStep(source, testId, stepId, false),
        "move-step" => BmsInjectionDesignCommands.MoveStep(source, testId, stepId, false, 1),
        "update" => BmsInjectionDesignCommands.UpdateTest(source, new() { Id = testId }),
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };

    private static TestCaseDefinition Case(params TestInjectionDefinition[] tests) => new()
    {
        FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Authoring", InjectionSuite = new() { Tests = tests }
    };

    private static TestInjectionDefinition Item()
    {
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 1m } };
        return new() { Name = "Existing", Preparation = [new()], Steps = [step],
            Response = new() { TriggerStepId = step.Id, ResponseMilliseconds = TestOperand.Numeric(100) } };
    }
}
