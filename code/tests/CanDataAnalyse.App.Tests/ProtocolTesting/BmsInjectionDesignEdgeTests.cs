using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionDesignEdgeTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void InvalidFixedValueAfterParameterReferenceSurvivesWindowRecovery(bool preparation) =>
        ProtocolTestWindowTests.RunOnDispatcher(async () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "m26-design-edge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var store = new TestCaseRevisionStore(Path.Combine(root, "drafts"));
            var window = new ProtocolTestWindow(new(document: new(revisions: store)));
            ProtocolTestWindow? restored = null;
            try
            {
                var step = Step() with { Value = new() { Parameter = "voltage" } };
                var item = new TestInjectionDefinition { Name = "Draft", Preparation = preparation ? [step] : [], Steps = preparation ? [] : [step] };
                window.SetDefinition(Case(item) with { InjectionSuite = new() { Parameters = [new() { Name = "voltage", DefaultValue = 2m }], Tests = [item] } });
                var path = Path.Combine(root, "source.cantest.json");
                await window.SaveDocumentAsync(path);
                var saved = await File.ReadAllBytesAsync(path);
                var editor = preparation ? window.InjectionEditor!.PreparationEditor! : window.InjectionEditor!.StepsEditor!;
                ValueMode(editor).SelectedValue = "Fixed";
                editor.ValueBox!.Text = "2.00000000000000000000000000001";
                Assert.That(editor.TryRead(out _), Is.False);
                await window.CaptureRecoveryAsync();
                var draft = (await store.GetRecoveryAsync()).Drafts.Single();
                restored = new(new(document: new(revisions: store)));
                await restored.RestoreRevisionAsync(draft, true);
                var recovered = preparation ? restored.InjectionEditor!.PreparationEditor! : restored.InjectionEditor!.StepsEditor!;
                Assert.Multiple(() =>
                {
                    Assert.That(ValueMode(recovered).SelectedValue, Is.EqualTo("Fixed"));
                    Assert.That(recovered.ValueBox!.Visibility, Is.EqualTo(Visibility.Visible));
                    Assert.That(recovered.ValueBox.Text, Is.EqualTo("2.00000000000000000000000000001"));
                    Assert.That(recovered.TryRead(out _), Is.False);
                });
                Assert.ThrowsAsync<InvalidOperationException>(() => restored.SaveDocumentAsync(path));
                Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(saved));
                await restored.CaptureRecoveryAsync();
                Assert.That((await store.GetRecoveryAsync()).Drafts.Single().RecoveryFields, Is.EquivalentTo(draft.RecoveryFields));
                recovered.ValueBox!.Text = "2100";
                await restored.SaveDocumentAsync(path);
                var final = TestCaseSerializer.Deserialize(await File.ReadAllBytesAsync(path)).InjectionSuite!.Tests.Single();
                var changed = (preparation ? final.Preparation : final.Steps).Single();
                Assert.That(changed.Id, Is.EqualTo(step.Id));
                Assert.That(changed.Value!.PhysicalValue, Is.EqualTo(2.1m));
                Assert.That(changed.Value.Parameter, Is.Null);
                Assert.That(step.Value!.Parameter, Is.EqualTo("voltage"));
            }
            finally
            {
                if (restored is not null) { await restored.DisposeForTestsAsync(); restored.Close(); }
                await window.DisposeForTestsAsync(); window.Close();
                Directory.Delete(root, true);
            }
        });

    [TestCase("time")]
    [TestCase("target")]
    [TestCase("preparation")]
    public void NewResponseAnchorCannotBeDeletedWhileAnotherFieldIsInvalid(string invalidField) => OnUi(() =>
    {
        var first = Step(); var second = Step();
        var editor = SuiteWithResponse(first, second);
        MakeInvalid(editor, invalidField);
        var anchor = Descendants(editor).OfType<ComboBox>().Single(c => c.SelectedValue is Guid);
        anchor.SelectedValue = second.Id;
        var steps = editor.StepsEditor!;
        steps.Table.SelectedIndex = 1;
        DeleteButton(steps).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Multiple(() =>
        {
            Assert.That(steps.LinkedStepId, Is.EqualTo(second.Id));
            Assert.That(steps.Error, Is.EqualTo("LinkedStepDelete"));
            Assert.That(steps.TryRead(out var remaining), Is.True);
            Assert.That(remaining.Select(s => s.Id), Is.EqualTo(new[] { first.Id, second.Id }));
        });
        FixInvalid(editor, invalidField);
        Assert.That(editor.TryRead(out var suite), Is.True);
        Assert.That(suite!.Tests.Single().Response!.TriggerStepId, Is.EqualTo(second.Id));
        Assert.That(suite.Tests.Single().Steps.Count, Is.EqualTo(2));
    });

    [Test]
    public void DisablingResponseReleasesDeletionProtectionEvenWithInvalidPreparation() => OnUi(() =>
    {
        var step = Step(); var editor = SuiteWithResponse(step);
        MakeInvalid(editor, "preparation");
        Descendants(editor).OfType<CheckBox>().Single(c => Equals(c.Content, BmsInjectionDesignUi.Text("EnableResponse"))).IsChecked = false;
        var steps = editor.StepsEditor!;
        DeleteButton(steps).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(steps.LinkedStepId, Is.Null);
        Assert.That(steps.TryRead(out var remaining), Is.True);
        Assert.That(remaining, Is.Empty);
        FixInvalid(editor, "preparation");
        Assert.That(editor.TryRead(out var suite), Is.True);
        Assert.That(suite!.Tests.Single().Response, Is.Null);
    });

    [TestCase("tests")]
    [TestCase("steps")]
    [TestCase("test-step")]
    public void DuplicateIdsShowRecognizableDiagnosticsAndBlockWindowCommitWithoutEscapingEvents(string collision) =>
        ProtocolTestWindowTests.RunOnDispatcher(async () =>
        {
            var first = new TestInjectionDefinition { Name = "First", Steps = [Step()] };
            var second = new TestInjectionDefinition { Name = "Second", Steps = [Step()] };
            second = collision switch
            {
                "tests" => second with { Id = first.Id },
                "steps" => second with { Steps = [second.Steps[0] with { Id = first.Steps[0].Id }] },
                _ => second with { Steps = [second.Steps[0] with { Id = first.Id }] }
            };
            var definition = Case(first, second);
            var hash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(definition));
            var window = new ProtocolTestWindow();
            try
            {
                window.SetDefinition(definition);
                var editor = window.InjectionEditor!;
                Assert.DoesNotThrow(() => NameBox(editor).Text = "Unsaved edit");
                Assert.That(editor.TryRead(out _), Is.False);
                Assert.That(Descendants(editor).OfType<TextBlock>().Any(t => t.Text.Contains("INJECTION_ID_DUPLICATE", StringComparison.Ordinal) ||
                    t.Text.Contains(ProtocolIssueText.Description("INJECTION_ID_DUPLICATE"), StringComparison.Ordinal)), Is.True);
                Assert.That(TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(window.Workspace.Document.Definition)), Is.EqualTo(hash));
                Assert.That(editor.SelectTest(second.Id), Is.False);
            }
            finally { await window.DisposeForTestsAsync(); window.Close(); }
        });

    [TestCase(false)]
    [TestCase(true)]
    public void RawParameterAlwaysDisplaysDisabledFixedModeWithoutRecursiveEdits(bool importedRaw) => OnUi(() =>
    {
        var step = Step() with { ParameterId = importedRaw ? (ushort)0x0301 : (ushort)0x0101, Value = new() { Parameter = "voltage" } };
        var editor = new BmsInjectionStepListEditor([step], false, [new() { Name = "voltage" }], []);
        var changes = 0;
        editor.Edited += (_, _) => { changes++; Assert.That(changes, Is.LessThan(4), "Normalizing the mode must not recursively publish edits."); };
        editor.ParameterBox!.SelectedValue = (ushort)0x0301;
        Assert.Multiple(() =>
        {
            Assert.That(ValueMode(editor).SelectedValue, Is.EqualTo("Fixed"));
            Assert.That(ValueMode(editor).IsEnabled, Is.False);
            Assert.That(editor.ValueBox!.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(editor.ExternalValueBox!.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(changes, Is.EqualTo(importedRaw ? 0 : 1));
        });
        editor.ExternalValueBox!.SelectedIndex = 1;
        Assert.That(editor.TryRead(out var steps), Is.True);
        Assert.That(steps.Single().Value!.RawBytes, Is.EqualTo(new byte[] { 1, 0, 0, 0 }));
        Assert.That(steps.Single().Value!.Parameter, Is.Null);
    });

    [Test]
    public void SelectTestCommitsValidCurrentEditsBeforeNavigating() => OnUi(() =>
    {
        var first = new TestInjectionDefinition { Name = "First" }; var second = new TestInjectionDefinition { Name = "Second" };
        var editor = new BmsInjectionSuiteEditor(Case(first, second), []);
        NameBox(editor).Text = "Edited first";
        Assert.That(editor.SelectTest(second.Id), Is.True);
        Assert.That(editor.SelectedTestId, Is.EqualTo(second.Id));
        Assert.That(editor.TryRead(out var suite), Is.True);
        Assert.That(suite!.Tests[0].Name, Is.EqualTo("Edited first"));
        Assert.That(suite.Tests[0].Id, Is.EqualTo(first.Id));
        Assert.That(first.Name, Is.EqualTo("First"));
    });

    [Test]
    public void SelectTestDoesNotLeaveInvalidCurrentInput() => OnUi(() =>
    {
        var first = new TestInjectionDefinition { Steps = [Step()] }; var second = new TestInjectionDefinition();
        var editor = new BmsInjectionSuiteEditor(Case(first, second), []);
        editor.StepsEditor!.ValueBox!.Text = "invalid fixed input";
        Assert.That(editor.SelectTest(second.Id), Is.False);
        Assert.That(editor.SelectedTestId, Is.EqualTo(first.Id));
        Assert.That(editor.StepsEditor.ValueBox.Text, Is.EqualTo("invalid fixed input"));
    });

    [Test]
    public void SelectMissingTestDoesNotChangeSelectionOrDiscardCurrentEditor() => OnUi(() =>
    {
        var first = new TestInjectionDefinition { Steps = [Step()] };
        var editor = new BmsInjectionSuiteEditor(Case(first), []);
        var steps = editor.StepsEditor;
        Assert.That(editor.SelectTest(Guid.NewGuid()), Is.False);
        Assert.That(editor.SelectedTestId, Is.EqualTo(first.Id));
        Assert.That(editor.StepsEditor, Is.SameAs(steps));
    });

    [Test]
    public void UnexpectedEditingExceptionsAreNotSwallowed() => OnUi(() =>
    {
        var editor = new BmsInjectionSuiteEditor(Case(new TestInjectionDefinition()), []);
        editor.Edited += (_, _) => throw new InvalidOperationException("UNEXPECTED_EDGE_TEST");
        var exception = Assert.Throws<InvalidOperationException>(() => NameBox(editor).Text = "Edit");
        Assert.That(exception!.Message, Is.EqualTo("UNEXPECTED_EDGE_TEST"));
    });

    private static BmsInjectionSuiteEditor SuiteWithResponse(params TestInjectionStep[] steps) => new(Case(new TestInjectionDefinition
    {
        Preparation = [Step()], Steps = steps, Response = new() { TriggerStepId = steps[0].Id,
            Target = new() { Value = TestOperand.Numeric(1) }, ResponseMilliseconds = TestOperand.Numeric(100) }
    }), []);

    private static void MakeInvalid(BmsInjectionSuiteEditor editor, string field)
    {
        if (field == "target") editor.TargetEditor!.ValueEditor.NumberBox.Text = "invalid";
        else if (field == "preparation") editor.PreparationEditor!.ValueBox!.Text = "invalid";
        else ResponseTime(editor).NumberBox.Text = "invalid";
    }

    private static void FixInvalid(BmsInjectionSuiteEditor editor, string field)
    {
        if (field == "target") editor.TargetEditor!.ValueEditor.NumberBox.Text = "1";
        else if (field == "preparation") editor.PreparationEditor!.ValueBox!.Text = "2";
        else ResponseTime(editor).NumberBox.Text = "100";
    }

    private static ProtocolOperandEditor ResponseTime(BmsInjectionSuiteEditor editor) =>
        Descendants(editor).OfType<ProtocolOperandEditor>()
            .Except(Descendants(editor.TargetEditor!).OfType<ProtocolOperandEditor>()).Last();

    private static ComboBox ValueMode(BmsInjectionStepListEditor editor) =>
        Descendants(editor).OfType<ComboBox>().First(c => c.SelectedValue is "Fixed" or "Parameter");

    private static TextBox NameBox(BmsInjectionSuiteEditor editor) =>
        Descendants(editor).OfType<TextBox>().Single(b => b.Name == "InjectionTestNameBox");

    private static Button DeleteButton(BmsInjectionStepListEditor editor) =>
        Descendants(editor).OfType<Button>().Single(b => Equals(b.ToolTip, ProtocolTestUi.Text("Test.Delete")));

    private static TestInjectionStep Step() => new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
    private static TestCaseDefinition Case(params TestInjectionDefinition[] tests) =>
        new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Edge authoring", InjectionSuite = new() { Tests = tests } };

    private static void OnUi(Action action) => ProtocolTestWindowTests.RunOnDispatcher(() => { action(); return Task.CompletedTask; });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in Descendants(child)) yield return nested;
    }
}
