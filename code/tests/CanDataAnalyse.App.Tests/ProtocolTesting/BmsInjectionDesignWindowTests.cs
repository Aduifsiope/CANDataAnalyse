using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionDesignWindowTests
{
    [TestCase(false, "CAN-INJ-001/V1.2")]
    [TestCase(true, "CAN-INJ-001/V1.2")]
    [TestCase(false, "CAN-INJ-001/V1.3")]
    [TestCase(true, "CAN-INJ-001/V1.3")]
    public void SelectingAllCellVoltagesUsesMillivoltsAndExplicitlyAdoptsVersion14(bool preparation, string version) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } };
        var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new() { ProtocolVersion = version,
            Tests = [new() { Preparation = [step with { Id = Guid.NewGuid() }], Steps = [step] }] } };
        var editor = new BmsInjectionSuiteEditor(definition, []);
        Assert.That(editor.TryRead(out var suite), Is.True); Assert.That(suite!.ProtocolVersion, Is.EqualTo(version));
        var steps = preparation ? editor.PreparationEditor! : editor.StepsEditor!;
        steps.ParameterBox!.SelectedValue = BmsInjectionRequest.SetAllCellVoltagesCommandId;
        Assert.That(steps.ValueUnit, Is.EqualTo("mV")); Assert.That(steps.ValueBox!.Text, Is.EqualTo("3600"));
        Assert.That(steps.OperationBox!.SelectedValue, Is.EqualTo(TestInjectionOperation.Set));
        Assert.That(steps.OperationBox.IsEnabled, Is.False);
        steps.ValueBox.Text = "3700";
        Assert.That(editor.TryRead(out suite), Is.True); Assert.That(suite!.ProtocolVersion, Is.EqualTo("CAN-INJ-001/V1.4"));
        var command = (preparation ? suite.Tests[0].Preparation : suite.Tests[0].Steps).Single();
        Assert.That(command.ParameterId, Is.EqualTo(0xFFFE)); Assert.That(command.Value!.PhysicalValue, Is.EqualTo(3.7m));
        var saved = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(definition with { InjectionSuite = suite }));
        var reopened = new BmsInjectionSuiteEditor(saved, []);
        Assert.That((preparation ? reopened.PreparationEditor! : reopened.StepsEditor!).ValueBox!.Text, Is.EqualTo("3700"));
        Assert.That(BmsInjectionDesignUi.Parameter(0xFFFE), Is.EqualTo("全部单体电压（0xFFFE）"));
        return Task.CompletedTask;
    });

    [Test]
    public void ClearAllCommandLabelContainsOnlyItsNameAndId() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        Assert.That(BmsInjectionDesignUi.Parameter(BmsInjectionRequest.ClearAllCommandId), Is.EqualTo("全部清除注入（0xFFFF）"));
        return Task.CompletedTask;
    });

    [Test]
    public void ReadingALegacyCaseCannotSilentlyEnableItsUnsupportedClearAllCommand() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new()
            { ProtocolVersion = BmsInjectionParameters.LegacyProtocolVersion, Tests = [new() { Steps =
                [new() { ParameterId = 0xFFFF, Operation = TestInjectionOperation.Cancel }] }] } };
        var editor = new BmsInjectionSuiteEditor(definition, []);
        Assert.That(editor.TryRead(out var suite), Is.True);
        Assert.That(suite!.ProtocolVersion, Is.EqualTo(BmsInjectionParameters.LegacyProtocolVersion));
        return Task.CompletedTask;
    });

    [Test]
    public void ChoosingClearAllProducesANoValueCancelStepAndUpgradesTheCaseProtocol() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } };
        var editor = new BmsInjectionSuiteEditor(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new()
            { ProtocolVersion = BmsInjectionParameters.LegacyProtocolVersion, Tests = [new() { Steps = [step] }] } }, []);
        editor.StepsEditor!.ParameterBox!.SelectedValue = BmsInjectionRequest.ClearAllCommandId;
        Assert.That(editor.TryRead(out var suite), Is.True);
        Assert.That(suite!.ProtocolVersion, Is.EqualTo(BmsInjectionParameters.Version13));
        Assert.That(suite.Tests[0].Steps[0].Operation, Is.EqualTo(TestInjectionOperation.Cancel));
        Assert.That(suite.Tests[0].Steps[0].Value, Is.Null);
        Assert.That(editor.StepsEditor.ValueBox!.IsVisible, Is.False);
        var saved = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = suite }));
        Assert.That(saved.InjectionSuite!.Tests[0].Steps[0].ParameterId, Is.EqualTo(0xFFFF));
        return Task.CompletedTask;
    });

    [Test]
    public void PreparationWaitCanBeEditedSavedAndReopened() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new() { Tests = [new() { Name = "Preparation" }] } };
        var editor = new BmsInjectionSuiteEditor(definition, []);
        Assert.That(editor.PreparationTimeoutEditor!.NumberBox.Text, Is.EqualTo("3000"));
        editor.PreparationTimeoutEditor.NumberBox.Text = "750";
        Assert.That(editor.TryRead(out var suite), Is.True);
        var saved = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(definition with { InjectionSuite = suite }));
        var reopened = new BmsInjectionSuiteEditor(saved, []);
        Assert.That(reopened.PreparationTimeoutEditor!.NumberBox.Text, Is.EqualTo("750"));
        reopened.PreparationTimeoutEditor.NumberBox.Text = "not a duration";
        Assert.That(reopened.TryRead(out _), Is.False);
        return Task.CompletedTask;
    });

    [TestCase(0)]
    [TestCase(1)]
    public void ExternalSignalEditorUsesOnlyZeroAndOne(int value) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var editor = new BmsInjectionStepListEditor([new() { ParameterId = 0x0301, Value = new() { RawBytes = new byte[4] } }], false, [], []);
        Assert.That(editor.ExternalValueBox, Is.Not.Null);
        Assert.That(editor.ExternalValueBox!.IsEditable, Is.False);
        Assert.That(editor.ExternalValueBox.Items.Count, Is.EqualTo(2));
        Assert.That(editor.ValueBox!.Visibility, Is.EqualTo(Visibility.Collapsed));
        editor.ExternalValueBox.SelectedIndex = value;
        Assert.That(editor.TryRead(out var steps), Is.True);
        Assert.That(steps[0].Value!.RawBytes, Is.EqualTo(new byte[] { (byte)value, 0, 0, 0 }));
        if (value == 1)
        {
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-external"); Directory.CreateDirectory(output);
            var window = new Window { Content = editor };
            try { ProtocolTestWindowTests.Render(window, 620, 400, Path.Combine(output, "binary-editor.png")); }
            finally { window.Close(); }
        }
        return Task.CompletedTask;
    });

    [TestCase("4350", 4.35, "FE100000")]
    [TestCase("3700", 3.7, "740E0000")]
    [TestCase("1", 0.001, "01000000")]
    [TestCase("0", 0, "00000000")]
    [TestCase("4294967295", 4294967.295, "FFFFFFFF")]
    public void CellVoltageEditorUsesProtocolMillivoltsAndPreservesStoredVolts(string input, double stored, string payload) =>
        ProtocolTestWindowTests.RunOnDispatcher(() =>
        {
            ProtocolTestWindowTests.LoadStylesAndLanguage(false);
            var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } };
            var editor = new BmsInjectionStepListEditor([step], false, [], []);
            Assert.That(editor.ValueBox!.Text, Is.EqualTo("3600"));
            Assert.That(editor.ValueUnit, Is.EqualTo("mV"));
            editor.ValueBox.Text = input;
            Assert.That(editor.TryRead(out var steps), Is.True);
            Assert.That(steps[0].Value!.PhysicalValue, Is.EqualTo((decimal)stored));
            var request = BmsInjectionRequest.Set(0x0101, steps[0].Value!.PhysicalValue!.Value, 0);
            Assert.That(Convert.ToHexString(request.Frame.Data.Skip(2).Take(4).ToArray()), Is.EqualTo(payload));
            var reopened = new BmsInjectionStepListEditor(steps, false, [], []);
            Assert.That(decimal.Parse(reopened.ValueBox!.Text), Is.EqualTo(decimal.Parse(input)));
            return Task.CompletedTask;
        });

    [Test]
    public void ImportedNonBinaryExternalValueIsNotSilentlyReplaced() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var original = new byte[] { 2, 0, 0, 0 };
        var editor = new BmsInjectionStepListEditor([new() { ParameterId = 0x0301, Value = new() { RawBytes = original } }], false, [], []);
        Assert.That(editor.ExternalValueBox!.SelectedIndex, Is.EqualTo(2));
        Assert.That(editor.ExternalValueBox.Text, Does.Contain("02 00 00 00"));
        Assert.That(editor.TryRead(out var invalid), Is.True);
        Assert.That(invalid[0].Value!.RawBytes, Is.EqualTo(original));
        Assert.Throws<ArgumentOutOfRangeException>(() => BmsInjectionRequest.SetRaw(0x0301, invalid[0].Value!.RawBytes!.ToArray(), 0));
        editor.ExternalValueBox.SelectedIndex = 1;
        Assert.That(editor.TryRead(out var corrected), Is.True);
        Assert.That(corrected[0].Value!.RawBytes, Is.EqualTo(new byte[] { 1, 0, 0, 0 }));
        return Task.CompletedTask;
    });

    [TestCase("4350.1")]
    [TestCase("-1")]
    [TestCase("4294967296")]
    public void MillivoltFixedInputCannotProduceRoundedOrOverflowingRequests(string input) =>
        ProtocolTestWindowTests.RunOnDispatcher(() =>
        {
            var editor = new BmsInjectionStepListEditor([new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 0 } }], false, [], []);
            editor.ValueBox!.Text = input;
            Assert.That(editor.TryRead(out var steps), Is.True);
            Assert.Catch<ArgumentException>(() => BmsInjectionRequest.Set(0x0101, steps[0].Value!.PhysicalValue!.Value, 0));
            return Task.CompletedTask;
        });

    [TestCase("0.001", true)]
    [TestCase("-12.3", true)]
    [TestCase("1e-3", true)]
    [TestCase("2.00000000000000000000000000001", false)]
    [TestCase("1e-100", false)]
    public void DecimalEditorNeverSilentlyRounds(string value, bool valid)
        => Assert.That(TestCaseSerializer.TryParseExactDecimal(value, out _), Is.EqualTo(valid));

    [TestCase((ushort)0x0201, "-12.3", -12.3)]
    [TestCase((ushort)0x0501, "-1234", -1234)]
    [TestCase((ushort)0x0301, "1", 0)]
    public void ActualStepEditorPreservesSignedAndRawValues(ushort parameter, string input, double expected) =>
        ProtocolTestWindowTests.RunOnDispatcher(() =>
        {
            var step = new TestInjectionStep { ParameterId = parameter, Value = parameter == 0x0301 ? new() { RawBytes = new byte[4] } : new() { PhysicalValue = 0m } };
            var editor = new BmsInjectionStepListEditor([step], false, [], []);
            if (parameter == 0x0301) editor.ExternalValueBox!.SelectedIndex = int.Parse(input);
            else editor.ValueBox!.Text = input;
            Assert.That(editor.TryRead(out var steps), Is.True);
            Assert.That(steps[0].Id, Is.EqualTo(step.Id));
            if (parameter == 0x0301) Assert.That(steps[0].Value!.RawBytes, Is.EqualTo(new byte[] { 1, 0, 0, 0 }));
            else Assert.That(steps[0].Value!.PhysicalValue, Is.EqualTo((decimal)expected));
            editor.OperationBox!.SelectedValue = TestInjectionOperation.Cancel;
            Assert.That(editor.TryRead(out steps), Is.True);
            Assert.That(steps[0].Operation, Is.EqualTo(TestInjectionOperation.Cancel));
            Assert.That(steps[0].Value, Is.Null);
            return Task.CompletedTask;
        });

    [Test]
    public void UnknownImportedParameterIsVisibleWithoutCrashingOrRebinding() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var step = new TestInjectionStep { ParameterId = 0x9999, Value = new() { PhysicalValue = 1m } };
        var editor = new BmsInjectionStepListEditor([step], false, [], []);
        Assert.That(editor.TryRead(out var steps), Is.True);
        Assert.That(steps.Single().ParameterId, Is.EqualTo(0x9999));
        Assert.That(editor.ParameterBox!.Text, Does.Contain("9999"));
        return Task.CompletedTask;
    });

    [Test]
    public void LegacyAuthoringCannotBeReactivatedByTheRetiredUpgradeCommand() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var rule = new TestRuleDefinition { Name = "Existing rule" };
        var original = new TestCaseDefinition { Name = "Legacy", Rules = [rule] };
        var window = new ProtocolTestWindow();
        try
        {
            var current = window.Workspace.Document.Definition;
            Assert.Throws<InvalidDataException>(() => window.SetDefinition(original));
            ((Button)window.FindName("UpgradeInjectionButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var changed = window.Workspace.Document.Definition;
            Assert.That(changed, Is.SameAs(current));
            Assert.That(changed.InjectionSuite!.Tests, Is.Empty);
            Assert.That(changed.Rules, Is.Empty);
            Assert.That(window.InjectionEditor, Is.Not.Null);
            Assert.That(((TabItem)window.FindName("ObservationRulesTab")).Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(((Button)window.FindName("RunCaseButton")).IsEnabled, Is.False);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void PreparationConditionListReflectsTheEditedSignalWithoutRebuildingItsEditor() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var signal = new CanSignalDefinition("Fault", 0, 1, SignalByteOrder.Intel, false, 1, 0, 0, 1, "", [], []);
        var message = new CanMessageDefinition(0x101, CanFrameFormat.Standard, "Status", 8, "BMS", [signal]);
        var choice = new ProtocolSignalChoice(new(0x101, CanFrameFormat.Standard, null, "Status", "Fault", ""), message, signal);
        var editor = new BmsInjectionConditionListEditor([new()], [choice], []);
        var details = editor.Editor!;
        details.SignalBox.SelectedItem = choice;
        Assert.That(editor.TryRead(out var conditions), Is.True);
        Assert.That(conditions.Single().Signal, Is.EqualTo(choice.Reference));
        Assert.That(Descendants(editor).OfType<ListBox>().Single().Items[0]!.ToString(), Does.Contain("Fault"));
        Assert.That(editor.Editor, Is.SameAs(details), "Updating a caption must not discard the active condition editor.");
        return Task.CompletedTask;
    });

    [Test]
    public void SelectingAnInjectionIssueShowsItsCaseRatherThanLegacyRules() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var first = new TestInjectionDefinition { Name = "First" }; var second = new TestInjectionDefinition { Name = "Second" };
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new() { Tests = [first, second] } });
            var tabs = (TabControl)window.FindName("DesignTabs");
            tabs.SelectedItem = window.FindName("ObservationRulesTab");
            var issues = (ListBox)window.FindName("IssueList");
            issues.ItemsSource = new[] { new ProtocolIssueRow(new("INJECTION_RESPONSE_REQUIRED", second.Id, "InjectionSuite.Tests[1].Response")) };
            issues.SelectedIndex = 0;
            Assert.That(tabs.SelectedItem, Is.SameAs(window.FindName("InjectionAuthoringTab")));
            Assert.That(window.InjectionEditor!.SelectedTestId, Is.EqualTo(second.Id));
            for (var parent = LogicalTreeHelper.GetParent(issues); parent is not null; parent = LogicalTreeHelper.GetParent(parent))
                Assert.That(parent, Is.Not.SameAs(window.FindName("ObservationRulesTab")), "Injection issues must remain visible outside the legacy rules tab.");
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void LanguageSwitchKeepsTheSelectedInjectionCase() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var first = new TestInjectionDefinition { Name = "First" }; var second = new TestInjectionDefinition { Name = "Second" };
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Language", InjectionSuite = new() { Tests = [first, second] } });
            Descendants(window.InjectionEditor!).OfType<ListBox>().First().SelectedIndex = 1;
            LocalizationRuntime.ChangeLanguage(AppLanguage.English);
            Assert.That(window.InjectionEditor!.SelectedTestId, Is.EqualTo(second.Id));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    [TestCase(false, 1420, 900)]
    [TestCase(true, 980, 650)]
    public void DesktopDesignRendersAtSupportedSizesAndLeavesDefinitionUnchanged(bool english, int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
        var window = new ProtocolTestWindow { Width = width, Height = height };
        try
        {
            window.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Battery undervoltage", InjectionSuite = new() { Tests =
            [new() { Name = "Cell undervoltage", Preparation = [step with { Id = Guid.NewGuid(), Value = new() { PhysicalValue = 3.6m } }],
                Steps = [step, new() { ParameterId = 0x0201, Value = new() { PhysicalValue = -10m }, DelayAfterPreviousMilliseconds = TestOperand.Numeric(200) }],
                Response = new() { TriggerStepId = step.Id, ResponseMilliseconds = TestOperand.Numeric(100) } }] } });
            var hash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(window.Workspace.Document.Definition));
            ((TabControl)window.FindName("WorkspaceTabs")).SelectedItem = window.FindName("RulesTab");
            var directory = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-design"); Directory.CreateDirectory(directory);
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(directory, english ? "design-en-980.png" : "design-zh-1420.png"));
            Assert.That(window.InjectionEditor!.ActualWidth, Is.GreaterThan(800));
            Assert.That(window.InjectionEditor.PreparationEditor!.Table.ActualWidth, Is.GreaterThan(500));
            Assert.That(((RadioButton)window.FindName("OfflineModeButton")).Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(window.Workspace.Document.Definition)), Is.EqualTo(hash));
            Descendants(window.InjectionEditor).OfType<ScrollViewer>().First().ScrollToEnd();
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(directory, english ? "design-response-en-980.png" : "design-response-zh-1420.png"));
            Assert.That(window.InjectionEditor.StepsEditor!.Table.ActualWidth, Is.GreaterThan(500));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    [Test]
    public void LinkedStepDeletionIsRefusedAndReorderDoesNotChangeTheResponseAnchor() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var first = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
        var second = first with { Id = Guid.NewGuid() };
        var editor = new BmsInjectionSuiteEditor(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new() { Tests =
            [new() { Steps = [first, second], Response = new() { TriggerStepId = first.Id, ResponseMilliseconds = TestOperand.Numeric(100) } }] } }, []);
        var steps = editor.StepsEditor!;
        Descendants(steps).OfType<Button>().Single(b => Equals(b.ToolTip, ProtocolTestUi.Text("Test.Delete"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(editor.TryRead(out var suite), Is.True); Assert.That(suite!.Tests[0].Steps.Count, Is.EqualTo(2));
        Descendants(steps).OfType<Button>().Single(b => Equals(b.ToolTip, ProtocolTestUi.Text("Test.MoveDown"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(editor.TryRead(out suite), Is.True);
        Assert.That(suite!.Tests[0].Steps.Select(s => s.Id), Is.EqualTo(new[] { second.Id, first.Id }));
        Assert.That(suite.Tests[0].Response!.TriggerStepId, Is.EqualTo(first.Id));
        return Task.CompletedTask;
    });

    [Test]
    public void InvalidInjectionTextSurvivesRecoveryAndCannotReplaceTheSavedCase() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var directory = Path.Combine(Path.GetTempPath(), "m26-recovery-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var revisions = new TestCaseRevisionStore(Path.Combine(directory, "drafts"));
        var window = new ProtocolTestWindow(new(document: new(revisions: revisions)));
        ProtocolTestWindow? restored = null;
        try
        {
            var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
            window.SetDefinition(new()
            {
                FormatVersion = TestCaseDefinition.InjectionFormatVersion,
                Name = "Recovery",
                Parameters = [new() { Name = "business", Type = TestParameterType.Number, DefaultValue = TestOperand.Numeric(200) }],
                InjectionSuite = new() { Tests = [new() { Name = "First", Steps = [step] }, new() { Name = "Second" }] }
            });
            var path = Path.Combine(directory, "source.cantest.json"); await window.SaveDocumentAsync(path); var original = await File.ReadAllBytesAsync(path);
            window.InjectionEditor!.StepsEditor!.ValueBox!.Text = "2.00000000000000000000000000001";
            var business = (ProtocolParameterEditor)((ContentControl)window.FindName("ParameterEditorHost")).Content;
            business.ValueEditor.NumberBox.Text = "unfinished business value";
            Assert.ThrowsAsync<InvalidOperationException>(() => window.SaveDocumentAsync(path));
            await window.CaptureRecoveryAsync(); var draft = (await revisions.GetRecoveryAsync()).Drafts.Single();
            Assert.That(draft.RecoveryFields.Values, Is.EquivalentTo(new[]
            {
                "2.00000000000000000000000000001",
                "unfinished business value"
            }));
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(original));
            restored = new(new(document: new(revisions: revisions))); await restored.RestoreRevisionAsync(draft, true);
            Assert.That(restored.InjectionEditor!.StepsEditor!.ValueBox!.Text, Is.EqualTo("2.00000000000000000000000000001"));
            var restoredBusiness = (ProtocolParameterEditor)((ContentControl)restored.FindName("ParameterEditorHost")).Content;
            Assert.That(restoredBusiness.ValueEditor.NumberBox.Text, Is.EqualTo("unfinished business value"));
            var staged = new BmsInjectionSuiteEditor(
                restored.Workspace.Document.Definition,
                restored.Workspace.Signals,
                restored.Workspace.Document.Definition.InjectionSuite!.Tests[0].Id);
            staged.RestoreRecovery(restored.InjectionEditor.CaptureRecoveryFields());
            _ = staged.TakeSection(3);
            Assert.That(staged.StepsEditor!.ValueBox!.Text,
                Is.EqualTo("2.00000000000000000000000000001"),
                "The formal-step repair editor must open with the invalid draft text intact.");
            restored.Show();
            string? repairText = null;
            var monitor = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(10)
            };
            monitor.Tick += (_, _) =>
            {
                var dialog = restored.OwnedWindows.OfType<Window>().FirstOrDefault();
                if (dialog is null) return;
                repairText = Descendants(dialog).OfType<TextBox>()
                    .FirstOrDefault(box => box.Text == "2.00000000000000000000000000001")?.Text;
                if (repairText is null) return;
                Descendants(dialog).OfType<TextBox>().Single(box => box.Text == repairText).Text = "2100";
                Descendants(dialog).OfType<Button>().Single(button => button.IsDefault)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            monitor.Start();
            var opened = (bool)typeof(InjectionTestWorkspaceControl)
                .GetMethod("ApplyAuthoringCommand", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(restored.WorkspaceControl, new object[] { "section", 0, 3 })!;
            monitor.Stop();
            Assert.That(opened, Is.True);
            Assert.That(repairText, Is.EqualTo("2.00000000000000000000000000001"),
                "The actual Edit command must open the repair dialog instead of rejecting the invalid draft first.");
            restoredBusiness = (ProtocolParameterEditor)((ContentControl)restored.FindName("ParameterEditorHost")).Content;
            Assert.That(restoredBusiness.ValueEditor.NumberBox.Text, Is.EqualTo("unfinished business value"),
                "Saving the formal-step repair must not replace another editor's pending recovery text.");
            Assert.ThrowsAsync<InvalidOperationException>(() => restored.SaveDocumentAsync());
            restoredBusiness.ValueEditor.NumberBox.Text = "250"; await restored.SaveDocumentAsync();
            Assert.That(restored.Workspace.Document.Definition.InjectionSuite!.Tests[0].Steps[0].Value!.PhysicalValue, Is.EqualTo(2.1m));
            Assert.That(restored.Workspace.Document.Definition.Parameters[0].DefaultValue.Number, Is.EqualTo(250));
        }
        finally { if (restored is not null) { await restored.DisposeForTestsAsync(); restored.Close(); } await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(directory, true); }
    });

    [Test]
    public void InjectionDesignIsEditableInTheActualDesktopWindowAndSavesStableIdentities() =>
        ProtocolTestWindowTests.RunOnDispatcher(async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "m26-design-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
            var item = new TestInjectionDefinition { Name = "Voltage response", Preparation =
                [new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } }], Steps = [step],
                Response = new() { TriggerStepId = step.Id, ResponseMilliseconds = TestOperand.Numeric(100) } };
            var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Authoring", InjectionSuite = new() { Tests = [item] } };
            var window = new ProtocolTestWindow();
            try
            {
                window.SetDefinition(definition);
                var host = window.FindName("InjectionEditorHost") as ContentControl;
                Assert.That(host?.Content, Is.InstanceOf<UserControl>(), "V2 injection definitions must have a WPF authoring surface, not be silently ignored.");
                var name = Descendants((DependencyObject)host!.Content).OfType<TextBox>().Single(b => b.Name == "InjectionTestNameBox");
                name.Text = "Changed in desktop editor";
                var path = Path.Combine(directory, "authoring.cantest.json");
                await window.SaveDocumentAsync(path);
                var saved = TestCaseSerializer.Deserialize(await File.ReadAllBytesAsync(path));
                Assert.That(saved.InjectionSuite!.Tests[0].Name, Is.EqualTo(name.Text));
                Assert.That(saved.InjectionSuite.Tests[0].Id, Is.EqualTo(item.Id));
                Assert.That(saved.InjectionSuite.Tests[0].Steps[0].Id, Is.EqualTo(step.Id));
                Assert.That(saved.InjectionSuite.Tests[0].Response!.TriggerStepId, Is.EqualTo(step.Id));
                Assert.That(saved.InjectionSuite.Tests[0].Preparation[0].Value!.PhysicalValue, Is.EqualTo(3.6m));
            }
            finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(directory, true); }
        });

    internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in Descendants(child)) yield return nested;
    }
}
