using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionParameterDeclarationsTests
{
    [Test]
    public void ResponseDeadlineImmediatelyOffersANewlyTypedDurationParameter() => OnWindow(async window =>
    {
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
        window.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "时间参数刷新", Parameters = [new()
            { Name = "响应等待", DefaultValue = TestOperand.Numeric(5000) }], InjectionSuite = new() { Tests = [new()
            { Name = "测试", Steps = [step], Response = new() { TriggerStepId = step.Id, ResponseMilliseconds = TestOperand.Numeric(5000) } }] } });
        var suite = window.InjectionEditor!;
        // Locate by its enclosing labelled row rather than the number of condition operands.
        var response = Descendants(suite).OfType<Grid>().Where(grid => grid.Children.OfType<TextBlock>().Any(label => label.Text == ProtocolTestUi.Text("Injection.Design.ResponseTime")))
            .SelectMany(grid => Descendants(grid).OfType<ProtocolOperandEditor>()).Single();
        response.ModeBox.SelectedValue = "Parameter";
        Assert.That(response.ParameterBox.Items.Count, Is.Zero);
        var business = (ProtocolParameterEditor)((ContentControl)window.FindName("ParameterEditorHost")).Content;
        business.TypeBox.SelectedValue = TestParameterType.Duration;
        business.ValueEditor.NumberBox.Text = "5000";
        Assert.That(business.UnitBox.Text, Is.EqualTo("ms"));
        Assert.That(response.ParameterBox.Items.Cast<object>().Select(choice => choice.ToString()), Does.Contain("响应等待"));
        response.ParameterBox.SelectedValue = "响应等待";
        Assert.That(suite.TryRead(out var configured), Is.True);
        Assert.That(configured!.Tests[0].Response!.ResponseMilliseconds.Parameter, Is.EqualTo("响应等待"));
        business.NameBox.Text = "故障等待";
        Assert.That(response.ParameterBox.SelectedValue, Is.EqualTo("响应等待"));
        Assert.That(response.ParameterBox.SelectedItem.ToString(), Does.Contain(ProtocolTestUi.Text("Test.Unresolved")));
        Assert.That(response.ParameterBox.Items.Cast<object>().Select(choice => choice.ToString()), Does.Contain("故障等待"));
        response.ParameterBox.SelectedValue = "故障等待";
        Assert.That(suite.TryRead(out configured), Is.True);
        Assert.That(configured!.Tests[0].Response!.ResponseMilliseconds.Parameter, Is.EqualTo("故障等待"));
        Assert.That(window.InjectionEditor, Is.SameAs(suite));
        await Task.CompletedTask;
    });

    [Test]
    public void DefaultV2HasSeparateDeclarationAndBusinessTabs() => OnWindow(async window =>
    {
        Assert.That(window.Workspace.Document.Definition.FormatVersion, Is.EqualTo(TestCaseDefinition.InjectionFormatVersion));
        var tabs = (TabControl)window.FindName("DesignTabs");
        Assert.That(tabs.Items.Contains(window.FindName("InjectionParametersTab")), Is.True);
        Assert.That(tabs.Items.Contains(window.FindName("ParametersTab")), Is.True);
        Assert.That(Editor(window), Is.InstanceOf<UserControl>());
        Click(Editor(window), "Test.AddParameter");
        Assert.That(window.Workspace.Document.Definition.InjectionSuite!.Parameters, Has.Count.EqualTo(1));
        Assert.That(window.Workspace.Document.Definition.Parameters, Is.Empty);
        await Task.CompletedTask;
    });

    [Test]
    public void RenameUpdatesEveryReferenceIncludingDisabledTestsAndRefusesReferencedDelete() => OnWindow(async window =>
    {
        window.SetDefinition(Definition());
        Box(window, "Name").Text = "Voltage";
        var suite = window.Workspace.Document.Definition.InjectionSuite!;
        Assert.That(suite.Parameters[0].Name, Is.EqualTo("Voltage"));
        Assert.That(suite.Tests.SelectMany(t => t.Preparation.Concat(t.Steps)).Select(s => s.Value!.Parameter), Is.All.EqualTo("Voltage"));
        Click(Editor(window), "Test.Delete");
        Assert.That(window.Workspace.Document.Definition.InjectionSuite!.Parameters, Has.Count.EqualTo(2));
        Assert.That(Descendants(Editor(window)).OfType<TextBlock>().Any(t => t.Text == ProtocolTestUi.Text("Injection.Parameters.Referenced")), Is.True);
        Table(window).SelectedIndex = 1;
        Click(Editor(window), "Test.Delete");
        Assert.That(window.Workspace.Document.Definition.InjectionSuite!.Parameters, Has.Count.EqualTo(1));
        await Task.CompletedTask;
    });

    [Test]
    public void RenameSurvivesRepeatedCommitsForEverySelectedAndUnselectedStep() => OnWindow(async window =>
    {
        var root = Path.Combine(Path.GetTempPath(), "m26-rename-all-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            window.SetDefinition(MultiStepDefinition());
            var suiteEditor = window.InjectionEditor!;
            var preparation = suiteEditor.PreparationEditor!;
            var steps = suiteEditor.StepsEditor!;
            var preparationId = preparation.SelectedId;
            var stepId = steps.SelectedId;
            Box(window, "Name").Text = "Voltage";
            ((TextBox)window.FindName("CaseNameBox")).Text = "Commit one";
            ((TextBox)window.FindName("VersionBox")).Text = "2.0";
            var path = Path.Combine(root, "renamed.cantest.json");
            await window.SaveDocumentAsync(path);
            await window.SaveDocumentAsync(path);
            Assert.Multiple(() =>
            {
                Assert.That(suiteEditor.PreparationEditor, Is.SameAs(preparation));
                Assert.That(suiteEditor.StepsEditor, Is.SameAs(steps));
                Assert.That(preparation.SelectedId, Is.EqualTo(preparationId));
                Assert.That(steps.SelectedId, Is.EqualTo(stepId));
            });
            await window.OpenCaseFileAsync(path);
            AssertRenamedReferences(window.Workspace.Document.Definition, "Voltage");
        }
        finally { Directory.Delete(root, true); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void RecoveryRenameWhileBusinessInputIsInvalidSurvivesCorrectionAndSave(bool captureTwice) => OnWindow(async window =>
    {
        var root = Path.Combine(Path.GetTempPath(), "m26-recovery-rename-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new TestCaseRevisionStore(Path.Combine(root, "drafts"));
        var source = new ProtocolTestWindow(new(document: new(revisions: store)));
        try
        {
            source.SetDefinition(MultiStepDefinition());
            var suiteEditor = source.InjectionEditor!;
            var preparation = suiteEditor.PreparationEditor!;
            var steps = suiteEditor.StepsEditor!;
            preparation.Table.SelectedIndex = steps.Table.SelectedIndex = 1;
            var preparationId = preparation.SelectedId;
            var stepId = steps.SelectedId;
            var business = (ProtocolParameterEditor)((ContentControl)source.FindName("ParameterEditorHost")).Content;
            var number = business.ValueEditor.NumberBox;
            number.Text = "unfinished business value";
            Box(source, "Name").Text = "Voltage";
            await source.CaptureRecoveryAsync();
            if (captureTwice) await source.CaptureRecoveryAsync();
            var draft = (await store.GetRecoveryAsync()).Drafts.Single();
            Assert.That(draft.RecoveryFields["Parameters[0].DefaultValue"], Is.EqualTo("unfinished business value"));
            Assert.Multiple(() =>
            {
                Assert.That(suiteEditor.PreparationEditor, Is.SameAs(preparation));
                Assert.That(suiteEditor.StepsEditor, Is.SameAs(steps));
                Assert.That(preparation.SelectedId, Is.EqualTo(preparationId));
                Assert.That(steps.SelectedId, Is.EqualTo(stepId));
                Assert.That(number.Text, Is.EqualTo("unfinished business value"));
                Assert.That(Box(source, "Name").Text, Is.EqualTo("Voltage"));
            });
            number.Text = "10";
            var path = Path.Combine(root, "corrected.cantest.json");
            await source.SaveDocumentAsync(path);
            await source.SaveDocumentAsync(path);
            await source.OpenCaseFileAsync(path);
            AssertRenamedReferences(source.Workspace.Document.Definition, "Voltage");
            AssertRenamedReferences(draft.Definition, "Voltage");
        }
        finally { await source.DisposeForTestsAsync(); source.Close(); Directory.Delete(root, true); }
    });

    [TestCase("Select")]
    [TestCase("Add")]
    [TestCase("Delete")]
    public void DeclarationNavigationCannotConsumeRenameWhileBusinessInputIsInvalid(string action) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var root = Path.Combine(Path.GetTempPath(), "m26-rename-navigation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var source = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        try
        {
            source.SetDefinition(MultiStepDefinition());
            var business = (ProtocolParameterEditor)((ContentControl)source.FindName("ParameterEditorHost")).Content;
            business.ValueEditor.NumberBox.Text = "unfinished";
            Box(source, "Name").Text = "Voltage";
            await source.CaptureRecoveryAsync(); await source.CaptureRecoveryAsync();
            if (action == "Select") Table(source).SelectedIndex = 1;
            else Click(Editor(source), action == "Add" ? "Test.AddParameter" : "Test.Delete");
            Assert.Multiple(() =>
            {
                Assert.That(Table(source).SelectedIndex, Is.Zero);
                Assert.That(Table(source).Items.Count, Is.EqualTo(2));
                Assert.That(Box(source, "Name").Text, Is.EqualTo("Voltage"));
                Assert.That(business.ValueEditor.NumberBox.Text, Is.EqualTo("unfinished"));
            });
            business.ValueEditor.NumberBox.Text = "10";
            var path = Path.Combine(root, "case.cantest.json");
            await source.SaveDocumentAsync(path); await source.SaveDocumentAsync(path);
            await source.OpenCaseFileAsync(path);
            AssertRenamedReferences(source.Workspace.Document.Definition, "Voltage");
        }
        finally { await source.DisposeForTestsAsync(); source.Close(); Directory.Delete(root, true); }
    });

    [TestCase(" ")]
    [TestCase("duration")]
    [TestCase("spare")]
    public void InvalidNameBlocksSaveAndDeclarationSwitch(string text) => OnWindow(async window =>
    {
        window.SetDefinition(Definition());
        Box(window, "Name").Text = text;
        Table(window).SelectedIndex = 1;
        Assert.That(Table(window).SelectedIndex, Is.Zero);
        Assert.That(Box(window, "Name").Text, Is.EqualTo(text));
        Assert.That(window.Workspace.Document.Definition.InjectionSuite!.Parameters[0].Name, Is.EqualTo("voltage"));
        Assert.That(window.InjectionEditor!.SelectTest(window.Workspace.Document.Definition.InjectionSuite.Tests[1].Id), Is.False);
        Assert.ThrowsAsync<InvalidOperationException>(() => window.SaveDocumentAsync("unused.cantest.json"));
        await Task.CompletedTask;
    });

    [TestCase("DefaultValue", "2.00000000000000000000000000001")]
    [TestCase("DefaultValue", "1e-100")]
    [TestCase("Minimum", "bad minimum")]
    [TestCase("Maximum", "1")]
    [TestCase("Name", "duration")]
    public void InvalidSelectedDeclarationSurvivesRecoveryWithoutChangingFormalFile(string field, string text) => OnWindow(async window =>
    {
        var root = Path.Combine(Path.GetTempPath(), "m26-declarations-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new TestCaseRevisionStore(Path.Combine(root, "drafts"));
        var source = new ProtocolTestWindow(new(document: new(revisions: store)));
        ProtocolTestWindow? restored = null;
        try
        {
            source.SetDefinition(Definition());
            Table(source).SelectedIndex = 1;
            var path = Path.Combine(root, "source.cantest.json");
            await source.SaveDocumentAsync(path);
            var bytes = await File.ReadAllBytesAsync(path);
            Box(source, field).Text = text;
            Assert.ThrowsAsync<InvalidOperationException>(() => source.SaveDocumentAsync(path));
            await source.CaptureRecoveryAsync();
            var draft = (await store.GetRecoveryAsync()).Drafts.Single();
            Assert.That(draft.RecoveryFields.Values, Does.Contain(text));
            restored = new(new(document: new(revisions: store)));
            await restored.RestoreRevisionAsync(draft, true);
            Assert.That(Table(restored).SelectedIndex, Is.EqualTo(1));
            Assert.That(Box(restored, field).Text, Is.EqualTo(text));
            Assert.ThrowsAsync<InvalidOperationException>(() => restored.SaveDocumentAsync(path));
            await restored.CaptureRecoveryAsync();
            Assert.That((await store.GetRecoveryAsync()).Drafts.Single().RecoveryFields, Is.EquivalentTo(draft.RecoveryFields));
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(bytes));
        }
        finally
        {
            if (restored is not null) { await restored.DisposeForTestsAsync(); restored.Close(); }
            await source.DisposeForTestsAsync(); source.Close();
            Directory.Delete(root, true);
        }
    });

    [Test]
    public void UnitChoicesUsePhysicalCatalogAndPreserveUnknownImportedText() => OnWindow(async window =>
    {
        window.SetDefinition(Definition() with { InjectionSuite = Definition().InjectionSuite! with
        { Parameters = [new() { Name = "imported", Unit = "custom-unit", DefaultValue = 2m }] } });
        var units = Descendants(Editor(window)).OfType<ComboBox>().Single();
        Assert.That(units.IsEditable, Is.True);
        Assert.That(units.Text, Is.EqualTo("custom-unit"));
        Assert.That(units.Items.Cast<string>(), Is.EquivalentTo(BmsInjectionParameters.All
            .Where(p => p.Kind != BmsInjectionValueKind.RawBytes).Select(p => p.Unit).Prepend("mV").Distinct(StringComparer.Ordinal)));
        Box(window, "Description").Text = "Metadata unchanged";
        Assert.That(window.Workspace.Document.Definition.InjectionSuite!.Parameters[0].Unit, Is.EqualTo("custom-unit"));
        await Task.CompletedTask;
    });

    [Test]
    public void AddingBusinessParameterAvoidsInjectionNameCollision() => OnWindow(async window =>
    {
        window.SetDefinition(Definition());
        Box(window, "Name").Text = "parameter2";
        Click((DependencyObject)window.FindName("ParameterCommands"), "Test.AddParameter");
        var definition = window.Workspace.Document.Definition;
        var names = definition.Parameters.Select(p => p.Name).Concat(definition.InjectionSuite!.Parameters.Select(p => p.Name)).ToArray();
        Assert.That(names.Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(names.Length));
        Assert.That(definition.Parameters, Has.Count.EqualTo(2));
        await Task.CompletedTask;
    });

    [Test]
    public void DeclarationRefreshPreservesInvalidStepTextAndSelectionAndPublishesNewReferenceChoices() => OnWindow(async window =>
    {
        window.SetDefinition(Definition());
        window.InjectionEditor!.SelectTest(window.Workspace.Document.Definition.InjectionSuite!.Tests[1].Id);
        var steps = window.InjectionEditor.StepsEditor!;
        Descendants(steps).OfType<ComboBox>().Single(c => Equals(c.SelectedValue, "Parameter")).SelectedValue = "Fixed";
        steps.ValueBox!.Text = "unfinished";
        Box(window, "Name").Text = "renamed";
        Assert.That(window.InjectionEditor.StepsEditor, Is.SameAs(steps));
        Assert.That(steps.ValueBox.Text, Is.EqualTo("unfinished"));
        Assert.That(Descendants(steps).OfType<ComboBox>().Single(c => c.ItemsSource is IEnumerable<string>).Items.Cast<string>(), Does.Contain("renamed"));
        Assert.That(window.InjectionEditor.SelectedTestId, Is.EqualTo(window.Workspace.Document.Definition.InjectionSuite.Tests[1].Id));
        Assert.ThrowsAsync<InvalidOperationException>(() => window.SaveDocumentAsync("unused.cantest.json"));
        await Task.CompletedTask;
    });

    [Test]
    public void RefreshedChoicesSurviveStepNavigationAndStepCommands() => OnWindow(async window =>
    {
        window.SetDefinition(Definition());
        var steps = window.InjectionEditor!.StepsEditor!;
        Click(Editor(window), "Test.AddParameter");
        Box(window, "Name").Text = "new choice";
        var add = Descendants(steps).OfType<Button>().Single(b => Equals(b.Content, BmsInjectionDesignUi.Text("AddStep")));
        add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AssertChoices();
        steps.Table.SelectedIndex = 0;
        AssertChoices();
        steps.Table.SelectedIndex = 1;
        AssertChoices();
        await Task.CompletedTask;
        void AssertChoices() => Assert.That(Descendants(steps).OfType<ComboBox>().Single(c => c.ItemsSource is IEnumerable<string>).Items.Cast<string>(), Does.Contain("new choice"));
    });

    [Test]
    public void ExactValuesAndMetadataSurviveSelectionSaveAndReload() => OnWindow(async window =>
    {
        var root = Path.Combine(Path.GetTempPath(), "m26-declaration-metadata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            window.SetDefinition(Definition());
            Table(window).SelectedIndex = 1;
            Assert.That(Table(window).SelectedIndex, Is.EqualTo(1));
            Box(window, "Name").Text = "Voltage";
            Box(window, "DefaultValue").Text = "0.1234567890123456789012345678";
            Box(window, "Minimum").Text = "-1.234567890123456789012345678";
            Box(window, "Maximum").Text = "10.00000000000000000000000001";
            Box(window, "Description").Text = "Imported metadata / \u6ce8\u5165\u53c2\u6570";
            var units = Descendants(Editor(window)).OfType<ComboBox>().Single();
            units.Text = "unknown physical unit";
            var path = Path.Combine(root, "metadata.cantest.json");
            await window.SaveDocumentAsync(path);
            var saved = TestCaseSerializer.Deserialize(await File.ReadAllBytesAsync(path));
            var parameter = saved.InjectionSuite!.Parameters[1];
            Assert.Multiple(() =>
            {
                Assert.That(parameter.Name, Is.EqualTo("Voltage"), "Names are case-sensitive.");
                Assert.That(parameter.DefaultValue, Is.EqualTo(0.1234567890123456789012345678m));
                Assert.That(parameter.Minimum, Is.EqualTo(-1.234567890123456789012345678m));
                Assert.That(parameter.Maximum, Is.EqualTo(10.00000000000000000000000001m));
                Assert.That(parameter.Unit, Is.EqualTo("unknown physical unit"));
                Assert.That(parameter.Description, Is.EqualTo(Box(window, "Description").Text));
            });
            window.SetDefinition(saved);
            Table(window).SelectedIndex = 1;
            Assert.That(Box(window, "Description").Text, Is.EqualTo(parameter.Description));
            Assert.That(Descendants(Editor(window)).OfType<ComboBox>().Single().Text, Is.EqualTo(parameter.Unit));
        }
        finally { Directory.Delete(root, true); }
    });

    [TestCase("InjectionSuite.Parameters[9].DefaultValue", "invalid")]
    [TestCase("InjectionSuite.Parameters[0].Unknown", "invalid")]
    [TestCase("InjectionSuite.Parameters[0].DefaultValue", "2")]
    [TestCase("InjectionSuite.Parameters[-1].DefaultValue", "invalid")]
    public void UnsupportedRecoveryFieldsAreRejectedBeforeDocumentMutation(string path, string text) => OnWindow(async window =>
    {
        window.SetDefinition(Definition());
        var before = window.Workspace.Document.Definition;
        var revision = new TestCaseRevision(Guid.NewGuid(), "unused", null, 1, DateTimeOffset.UtcNow, null, "unused",
            Definition() with { Name = "Must not replace document" })
        { RecoveryFields = new Dictionary<string, string>(StringComparer.Ordinal) { [path] = text } };
        Assert.ThrowsAsync<InvalidDataException>(() => window.RestoreRevisionAsync(revision, true));
        Assert.That(window.Workspace.Document.Definition, Is.SameAs(before));
        Assert.That(Box(window, "Name").Text, Is.EqualTo("voltage"));
        await Task.CompletedTask;
    });

    [TestCase(false)]
    [TestCase(true)]
    public void DeclarationTabRendersAtMinimumSizeAndLanguageChangeKeepsInvalidText(bool english) => OnWindow(async window =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        window.SetDefinition(Definition());
        ((TabControl)window.FindName("WorkspaceTabs")).SelectedItem = window.FindName("RulesTab");
        ((TabControl)window.FindName("DesignTabs")).SelectedItem = window.FindName("InjectionParametersTab");
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-declarations");
        Directory.CreateDirectory(output);
        ProtocolTestWindowTests.Render(window, 980, 650, Path.Combine(output, english ? "declarations-en.png" : "declarations-zh.png"));
        Assert.That(Editor(window).ActualWidth, Is.GreaterThan(800));
        Assert.That(Box(window, "Name").ActualWidth, Is.GreaterThan(200));
        var units = Descendants(Editor(window)).OfType<ComboBox>().Single();
        Assert.That(units.Text, Is.EqualTo("V"));
        var editableUnit = units.Template.FindName("PART_EditableTextBox", units) as TextBox;
        Assert.That(editableUnit, Is.Not.Null, "The actual template must allow editing imported unit text.");
        Assert.That(editableUnit!.Text, Is.EqualTo("V"));
        editableUnit.Text = "custom-unit";
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        Assert.That(window.Workspace.Document.Definition.InjectionSuite!.Parameters[0].Unit, Is.EqualTo("custom-unit"));
        Box(window, "Minimum").Text = "unfinished";
        LocalizationRuntime.ChangeLanguage(english ? AppLanguage.SimplifiedChinese : AppLanguage.English);
        Assert.That(Box(window, "Minimum").Text, Is.EqualTo("unfinished"));
        await Task.CompletedTask;
    });

    private static TestCaseDefinition Definition()
    {
        TestInjectionStep Step() => new() { ParameterId = 0x0101, Value = new() { Parameter = "voltage" } };
        return new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Declarations", Parameters = [new() { Name = "duration", Type = TestParameterType.Duration, DefaultValue = TestOperand.Numeric(10), Unit = "ms" }],
            InjectionSuite = new() { Parameters = [new() { Name = "voltage", Unit = "V", DefaultValue = 2m }, new() { Name = "spare", Unit = "V", DefaultValue = 2m }],
                Tests = [new() { Name = "Enabled", Preparation = [Step()], Steps = [Step()] }, new() { Name = "Disabled", Enabled = false, Preparation = [Step()], Steps = [Step()] }] } };
    }

    private static TestCaseDefinition MultiStepDefinition()
    {
        var definition = Definition();
        return definition with { InjectionSuite = definition.InjectionSuite! with { Tests = definition.InjectionSuite.Tests.Select(t => t with
        { Preparation = t.Preparation.Concat(t.Preparation.Select(s => s with { Id = Guid.NewGuid() })).ToArray(),
            Steps = t.Steps.Concat(t.Steps.Select(s => s with { Id = Guid.NewGuid() })).ToArray() }).ToArray() } };
    }

    private static void AssertRenamedReferences(TestCaseDefinition definition, string name)
    {
        Assert.That(definition.InjectionSuite!.Parameters[0].Name, Is.EqualTo(name));
        Assert.That(definition.InjectionSuite.Tests.SelectMany(t => t.Preparation.Concat(t.Steps)).Select(s => s.Value!.Parameter),
            Is.All.EqualTo(name), "All preparation and formal references, including disabled tests, must survive subsequent reads.");
    }

    private static void OnWindow(Func<ProtocolTestWindow, Task> action) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow();
        try { await action(window); }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });
    private static UserControl Editor(ProtocolTestWindow window)
    {
        var host = window.FindName("InjectionParametersEditorHost") as ContentControl;
        Assert.That(host?.Content, Is.InstanceOf<UserControl>(), "V2 injection declarations need a real desktop editor.");
        return (UserControl)host!.Content;
    }
    private static TextBox Box(ProtocolTestWindow window, string name) => Descendants(Editor(window)).OfType<TextBox>().Single(b => b.Name == "InjectionParameter" + name + "Box");
    private static DataGrid Table(ProtocolTestWindow window) => Descendants(Editor(window)).OfType<DataGrid>().Single();
    private static void Click(DependencyObject editor, string key) => Descendants(editor).OfType<Button>().Single(b => Equals(b.Content, ProtocolTestUi.Text(key))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root) => BmsInjectionDesignWindowTests.Descendants(root);
}
