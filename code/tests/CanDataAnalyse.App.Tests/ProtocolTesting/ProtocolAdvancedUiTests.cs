using System.IO;
using System.Windows;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolAdvancedUiTests
{
    private string directory = null!;
    [SetUp] public void SetUp() { directory = Path.Combine(Path.GetTempPath(), "advanced-ui-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory); }
    [TearDown] public void TearDown() => Directory.Delete(directory, true);

    [Test]
    public void OverrideErrorsAreReportedInTheRunDialogBeforeAnyRunDirectoryIsCreated() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput();
        var output = Path.Combine(directory, "not-created");
        var dialog = new ProtocolRunConfigurationWindow(input.Definition, [], output, input.Database, input.Hash);
        try
        {
            var control = dialog.ParameterControl("expected"); control.Enabled.IsChecked = true; control.Editor.NumberBox.Text = "4.9999999";
            Assert.That(await dialog.ValidateConfigurationAsync(), Is.False);
            Assert.That(dialog.Issues.Single().Code, Is.EqualTo("PARAMETER_OUT_OF_RANGE"));
            Assert.That(dialog.Issues.Single().FieldPath, Is.EqualTo("ParameterOverrides[expected]"));
            Assert.That(dialog.IssueFocusTarget, Is.SameAs(control.Editor.NumberBox));
            Assert.That(Directory.Exists(output), Is.False);
            Assert.That(input.Definition.Parameters[0].DefaultValue.Number, Is.EqualTo(5));
        }
        finally { dialog.Close(); }
    });

    [TestCase("NaN")]
    [TestCase("1e999999")]
    [TestCase("not-a-number")]
    public void InvalidOverrideTextIsRetainedAndIdentifiesItsOwnEditor(string text) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput();
        var dialog = new ProtocolRunConfigurationWindow(input.Definition, [], Path.Combine(directory, "results"), input.Database, input.Hash);
        try
        {
            var control = dialog.ParameterControl("expected"); control.Enabled.IsChecked = true; control.Editor.NumberBox.Text = text;
            Assert.That(await dialog.ValidateConfigurationAsync(), Is.False); Assert.That(dialog.Issues.Single().Code, Is.EqualTo("VALUE_INVALID"));
            Assert.That(control.Editor.NumberBox.Text, Is.EqualTo(text)); Assert.That(dialog.IssueFocusTarget, Is.SameAs(control.Editor.NumberBox));
            control.Editor.NumberBox.Text = "5"; Assert.That(await dialog.ValidateConfigurationAsync(), Is.True);
            Assert.That(dialog.Issues, Is.Empty); Assert.That(dialog.Overrides["expected"].Number, Is.EqualTo(5));
        }
        finally { dialog.Close(); }
    });

    [TestCase(4.9999999, false)]
    [TestCase(5.0, true)]
    [TestCase(5.0000001, true)]
    [TestCase(9.9999999, true)]
    [TestCase(10.0, true)]
    [TestCase(10.0000001, false)]
    public void RunDialogAcceptsOnlyOverridesWithinTheDeclaredRange(double value, bool accepted) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput();
        var dialog = new ProtocolRunConfigurationWindow(input.Definition, [], Path.Combine(directory, "run-output"), input.Database, input.Hash);
        try
        {
            var control = dialog.ParameterControl("expected"); control.Enabled.IsChecked = true;
            control.Editor.NumberBox.Text = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            Assert.That(await dialog.ValidateConfigurationAsync(), Is.EqualTo(accepted));
            if (!accepted) Assert.That(dialog.Issues.Single().Code, Is.EqualTo("PARAMETER_OUT_OF_RANGE"));
            else
            {
                var window = new ProtocolTestWindow();
                try
                {
                    window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
                    await window.SaveDocumentAsync(Path.Combine(directory, "range.cantest.json"));
                    var run = await window.RunTestsAsync(dialog.ResultDirectory, dialog.Overrides);
                    Assert.That(run.Summary.Verdict, Is.EqualTo(value == 5 ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Fail));
                    Assert.That(window.Workspace.Results!.Definition.Parameters[0].DefaultValue.Number, Is.EqualTo(5));
                    AssertIndependentEvidence(window);
                }
                finally { await window.DisposeForTestsAsync(); window.Close(); }
            }
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void CaseSettingsAreSavedAndFrozenWithoutChangingTheInjectionOrItsResult() => RunOnDispatcher(async () =>
    {
        await using var harness = await BmsInjectionExecutionWindowTests.Harness.CreateAsync();
        var window = harness.Window;
        var original = harness.Definition.InjectionSuite!;
        ProtocolCaseSettingsWindow? settings = null;
        try
        {
            settings = window.CreateCaseSettingsEditor();
            settings.DescriptionBox.Text = "Independent metadata"; settings.BeforeBox.Text = "5"; settings.AfterBox.Text = "10";
            Assert.That(window.ApplyCaseSettings(settings), Is.True);
            await window.SaveDocumentAsync();
            var frozen = window.Workspace.Document.Definition;
            var result = await window.RunInjectionTestsAsync(harness.Request() with { Definition = frozen });
            Assert.That(result.Execution.End, Is.EqualTo(CanDataAnalyse.Devices.Injection.BmsInjectionSuiteEnd.Completed));
            Assert.That(result.Execution.Tests.All(test => test.Response?.Target?.NumericValue == 13), Is.True);
            var reopened = await BmsInjectionOnlineRunService.OpenAsync(result.DirectoryPath);
            Assert.That(reopened.Items.Count, Is.EqualTo(2));
            var saved = TestCaseSerializer.Deserialize(await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, "case.snapshot.json")));
            Assert.That(saved.Description, Is.EqualTo("Independent metadata"));
            Assert.That(saved.EvidenceBeforeMilliseconds, Is.EqualTo(5));
            Assert.That(saved.EvidenceAfterMilliseconds, Is.EqualTo(10));
            Assert.That(saved.Dbc, Is.EqualTo(frozen.Dbc));
            Assert.That(saved.InjectionSuite!.Tests.Select(test => test.Id), Is.EqualTo(original.Tests.Select(test => test.Id)));
            Assert.That(saved.InjectionSuite.Tests[0].Response, Is.EqualTo(original.Tests[0].Response));
        }
        finally { settings?.Close(); }
    });

    [TestCase(true, "min-before", false)]
    [TestCase(true, "min-at", true)]
    [TestCase(true, "min-after", true)]
    [TestCase(true, "max-before", true)]
    [TestCase(true, "max-at", true)]
    [TestCase(true, "max-after", false)]
    [TestCase(false, "min-before", false)]
    [TestCase(false, "min-at", true)]
    [TestCase(false, "min-after", true)]
    [TestCase(false, "max-before", true)]
    [TestCase(false, "max-at", true)]
    [TestCase(false, "max-after", false)]
    public void EvidenceContextBoundariesAreSavedAsDraftsButOnlyValidSettingsCanRun(bool before, string boundary, bool accepted) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput(); var window = new ProtocolTestWindow(); ProtocolCaseSettingsWindow? settings = null;
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            settings = window.CreateCaseSettingsEditor();
            var value = boundary switch { "min-before" => -0.0000001, "min-at" => 0, "min-after" => 0.0000001,
                "max-before" => TimeSpan.MaxValue.TotalMilliseconds - 1, "max-at" => TimeSpan.MaxValue.TotalMilliseconds,
                _ => TimeSpan.MaxValue.TotalMilliseconds + 1 };
            (before ? settings.BeforeBox : settings.AfterBox).Text = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            Assert.That(window.ApplyCaseSettings(settings), Is.True);
            await window.SaveDocumentAsync(Path.Combine(directory, "boundary.cantest.json"));
            if (!accepted)
            {
                var issue = window.Workspace.Validate().Single(); Assert.That(issue.Code, Is.EqualTo("EVIDENCE_WINDOW_INVALID"));
                Assert.That(issue.FieldPath, Is.EqualTo(before ? "EvidenceBeforeMilliseconds" : "EvidenceAfterMilliseconds"));
                Assert.ThrowsAsync<ProtocolTestConfigurationException>(() => window.RunTestsAsync(Path.Combine(directory, "rejected-run")));
                Assert.That(Directory.Exists(Path.Combine(directory, "rejected-run")), Is.False);
            }
            else
            {
                var run = await window.RunTestsAsync(Path.Combine(directory, "valid-run"));
                Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
                AssertIndependentEvidence(window);
                var frozen = window.Workspace.Results!.Definition;
                Assert.That(before ? frozen.EvidenceBeforeMilliseconds : frozen.EvidenceAfterMilliseconds, Is.EqualTo(value));
            }
        }
        finally { settings?.Close(); await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase(true)]
    [TestCase(false)]
    public void InvalidCaseSettingsTextSurvivesRecoveryUntilTheSettingsEditorCorrectsIt(bool before) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput(); var store = new TestCaseRevisionStore(Path.Combine(directory, "recovery"));
        var window = new ProtocolTestWindow(new(document: new(revisions: store)));
        ProtocolCaseSettingsWindow? settings = null; ProtocolTestWindow? restored = null;
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); await window.SaveDocumentAsync(Path.Combine(directory, "original.cantest.json"));
            settings = window.CreateCaseSettingsEditor(); (before ? settings.BeforeBox : settings.AfterBox).Text = "not-a-duration";
            settings.DescriptionBox.Text = "Uncommitted description";
            var fields = new Dictionary<string, string>(); var snapshot = settings.ReadRecovery(window.Workspace.Document.Definition, fields);
            await window.Workspace.Document.WriteRecoveryAsync(editorSnapshot: snapshot, recoveryFields: fields);
            var draft = (await store.GetRecoveryAsync()).Drafts.Single();
            restored = new(new(document: new(revisions: store))); await restored.RestoreRevisionAsync(draft, true);
            Assert.ThrowsAsync<InvalidOperationException>(() => restored.SaveDocumentAsync());
            using var editor = new WindowCloseScope(restored.CreateCaseSettingsEditor());
            Assert.That((before ? editor.Window.BeforeBox : editor.Window.AfterBox).Text, Is.EqualTo("not-a-duration"));
            Assert.That(editor.Window.DescriptionBox.Text, Is.EqualTo("Uncommitted description"));
            (before ? editor.Window.BeforeBox : editor.Window.AfterBox).Text = "10"; Assert.That(restored.ApplyCaseSettings(editor.Window), Is.True);
            await restored.LoadDbcAsync(input.Dbc); restored.SetInput(input.Log); await restored.SaveDocumentAsync();
            var run = await restored.RunTestsAsync(Path.Combine(directory, "recovered-run")); Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            AssertIndependentEvidence(restored);
            Assert.That((await store.GetRecoveryAsync()).Drafts, Is.Empty);
        }
        finally
        {
            settings?.Close(); if (restored is not null) { await restored.DisposeForTestsAsync(); restored.Close(); }
            await window.DisposeForTestsAsync(); window.Close();
        }
    });

    private sealed class WindowCloseScope(ProtocolCaseSettingsWindow window) : IDisposable
    { public ProtocolCaseSettingsWindow Window => window; public void Dispose() => window.Close(); }

    [Test]
    public void InvalidRevalidationCannotLeaveAPreviouslyAcceptedRunConfiguration() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput();
        using var dialog = new RunWindowScope(new(input.Definition, [], Path.Combine(directory, "results"), input.Database, input.Hash));
        var control = dialog.Window.ParameterControl("expected"); control.Enabled.IsChecked = true; control.Editor.NumberBox.Text = "5";
        Assert.That(await dialog.Window.ValidateConfigurationAsync(), Is.True); Assert.That(dialog.Window.ResultDirectory, Is.Not.Empty);
        control.Editor.NumberBox.Text = "not-a-number";
        Assert.That(await dialog.Window.ValidateConfigurationAsync(), Is.False); Assert.That(dialog.Window.ResultDirectory, Is.Empty);
        Assert.That(dialog.Window.Overrides, Is.Empty);
    });

    [TestCase(false)]
    [TestCase(true)]
    public void CancelingSettingsRemovesOnlyTheAbandonedModalDraft(bool priorDirty) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput(); var store = new TestCaseRevisionStore(Path.Combine(directory, "modal-recovery"));
        var window = new ProtocolTestWindow(new(document: new(revisions: store)));
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc);
            await window.SaveDocumentAsync(Path.Combine(directory, "modal.cantest.json"));
            if (priorDirty) ((System.Windows.Controls.TextBox)window.FindName("CaseNameBox")).Text = "Keep earlier edit";
            window.Show();
            var exercise = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = window.Dispatcher.BeginInvoke(async () =>
            {
                ProtocolCaseSettingsWindow? editor = null;
                try
                {
                    editor = window.OwnedWindows.OfType<ProtocolCaseSettingsWindow>().Single();
                    editor.BeforeBox.Text = "invalid-modal-duration"; editor.DescriptionBox.Text = "Abandoned modal edit";
                    await window.CaptureRecoveryAsync();
                    var draft = (await store.GetRecoveryAsync()).Drafts.Single();
                    Assert.That(draft.RecoveryFields["EvidenceBeforeMilliseconds"], Is.EqualTo("invalid-modal-duration"));
                    Assert.That(draft.Definition.Description, Is.EqualTo("Abandoned modal edit"));
                    exercise.TrySetResult();
                }
                catch (Exception exception) { exercise.TrySetException(exception); }
                finally { editor?.Close(); }
            });
            ((System.Windows.Controls.Button)window.FindName("CaseSettingsButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await exercise.Task;
            await WaitUntil(() => ((System.Windows.Controls.Button)window.FindName("CaseSettingsButton")).IsEnabled);
            var drafts = (await store.GetRecoveryAsync()).Drafts;
            if (priorDirty)
            {
                Assert.That(drafts.Single().Definition.Name, Is.EqualTo("Keep earlier edit"));
                Assert.That(drafts.Single().Definition.Description, Is.EqualTo(input.Definition.Description));
                Assert.That(drafts.Single().RecoveryFields, Is.Empty);
            }
            else Assert.That(drafts, Is.Empty);
            Assert.That(window.Workspace.Document.Definition.Description, Is.EqualTo(input.Definition.Description));
            Assert.That(window.Workspace.Document.IsDirty, Is.EqualTo(priorDirty));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    private sealed class RunWindowScope(ProtocolRunConfigurationWindow window) : IDisposable
    { public ProtocolRunConfigurationWindow Window => window; public void Dispose() => window.Close(); }

    [Test]
    public void AnUntitledCaseRecoversModalSettingsButCancelDoesNotCreateAnEmptyDraft() => RunOnDispatcher(async () =>
    {
        var store = new TestCaseRevisionStore(Path.Combine(directory, "untitled-recovery"));
        var window = new ProtocolTestWindow(new(document: new(revisions: store)));
        try
        {
            window.Show(); var exercise = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = window.Dispatcher.BeginInvoke(async () =>
            {
                ProtocolCaseSettingsWindow? editor = null;
                try
                {
                    editor = window.OwnedWindows.OfType<ProtocolCaseSettingsWindow>().Single();
                    editor.DescriptionBox.Text = "Recover unnamed settings"; editor.AfterBox.Text = "15";
                    await window.CaptureRecoveryAsync(); var draft = (await store.GetRecoveryAsync()).Drafts.Single();
                    Assert.That(draft.Definition.Description, Is.EqualTo("Recover unnamed settings"));
                    Assert.That(draft.Definition.EvidenceAfterMilliseconds, Is.EqualTo(15));
                    exercise.TrySetResult();
                }
                catch (Exception exception) { exercise.TrySetException(exception); }
                finally { editor?.Close(); }
            });
            ((System.Windows.Controls.Button)window.FindName("CaseSettingsButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await exercise.Task; await WaitUntil(() => ((System.Windows.Controls.Button)window.FindName("CaseSettingsButton")).IsEnabled);
            Assert.That((await store.GetRecoveryAsync()).Drafts, Is.Empty);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void DurationPrecisionErrorLocatesTheReferencedOverrideInsteadOfAnotherParameter() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput();
        var definition = input.Definition with { Parameters = [input.Definition.Parameters[0], new()
            { Name = "window", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(10) }],
            Rules = [input.Definition.Rules[0] with { AssertionMode = TestAssertionMode.TimedResponse,
                ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue, RetriggerPolicy = TestRetriggerPolicy.Independent,
                ResponseMilliseconds = TestOperand.Reference("window") }] };
        using var dialog = new RunWindowScope(new(definition, [], Path.Combine(directory, "results"), input.Database, input.Hash));
        var control = dialog.Window.ParameterControl("window"); control.Enabled.IsChecked = true; control.Editor.NumberBox.Text = "1e-26";
        Assert.That(await dialog.Window.ValidateConfigurationAsync(), Is.False);
        Assert.That(dialog.Window.Issues.Single().Code, Is.EqualTo("DURATION_PRECISION_UNSUPPORTED"));
        Assert.That(dialog.Window.IssueFocusTarget, Is.SameAs(control.Editor.NumberBox));
        Assert.That(dialog.Window.ResultDirectory, Is.Empty);
    });

    [TestCase(true)]
    [TestCase(false)]
    public void RootValidationIssueOpensSettingsAndFocusesTheCorrespondingEvidenceField(bool before) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput(); var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(before ? input.Definition with { EvidenceBeforeMilliseconds = -1 } : input.Definition with { EvidenceAfterMilliseconds = -1 });
            await window.LoadDbcAsync(input.Dbc); window.Show();
            ((System.Windows.Controls.Button)window.FindName("ValidateCaseButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var issues = (System.Windows.Controls.ListBox)window.FindName("IssueList");
            await WaitUntil(() => issues.Items.Count > 0 && ((System.Windows.Controls.Button)window.FindName("ValidateCaseButton")).IsEnabled);
            Assert.That(((ProtocolIssueRow)issues.Items[0]).Issue.FieldPath, Is.EqualTo(before ? "EvidenceBeforeMilliseconds" : "EvidenceAfterMilliseconds"));
            var exercise = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = window.Dispatcher.BeginInvoke(() =>
            {
                ProtocolCaseSettingsWindow? editor = null;
                try
                {
                    editor = window.OwnedWindows.OfType<ProtocolCaseSettingsWindow>().Single();
                    editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    Assert.That((before ? editor.BeforeBox : editor.AfterBox).IsKeyboardFocusWithin, Is.True);
                    exercise.TrySetResult();
                }
                catch (Exception exception) { exercise.TrySetException(exception); }
                finally { editor?.Close(); }
            });
            issues.SelectedIndex = 0; await exercise.Task;
            await WaitUntil(() => ((System.Windows.Controls.Button)window.FindName("CaseSettingsButton")).IsEnabled);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void AdvancedDialogsRenderLocalizedLabelsAndErrorsWithTheApplicationStyles(bool english) => RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var input = await CreateInput(); var bytes = TestCaseSerializer.Serialize(input.Definition);
        using var settings = new WindowCloseScope(new(input.Definition));
        using var run = new RunWindowScope(new(input.Definition, [], Path.Combine(directory, "results"), input.Database, input.Hash));
        try
        {
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-phase-12"); Directory.CreateDirectory(output);
            var suffix = english ? "en" : "zh";
            ProtocolTestWindowTests.Render(settings.Window, 660, 480, Path.Combine(output, "case-settings-" + suffix + ".png"));
            ProtocolTestWindowTests.Render(settings.Window, 480, 350, Path.Combine(output, "case-settings-small-" + suffix + ".png"));
            var parameter = run.Window.ParameterControl("expected"); parameter.Enabled.IsChecked = true; parameter.Editor.NumberBox.Text = "4";
            Assert.That(await run.Window.ValidateConfigurationAsync(), Is.False);
            ProtocolTestWindowTests.Render(run.Window, 640, 550, Path.Combine(output, "override-error-" + suffix + ".png"));
            ProtocolTestWindowTests.Render(run.Window, 520, 400, Path.Combine(output, "override-error-small-" + suffix + ".png"));
            Assert.That(settings.Window.Title, Is.EqualTo(english ? "Case Settings" : "用例设置"));
            Assert.That(ProtocolIssueText.Description("PARAMETER_OUT_OF_RANGE"), Does.Not.Contain("Test.Error."));
            Assert.That(ProtocolIssueText.Reason("IMMEDIATE_TARGET_MATCHED"), Does.StartWith(english ? "Target matched" : "触发时"));
            Assert.That(ProtocolIssueText.Reason("IMMEDIATE_TARGET_MATCHED"), Does.Contain("IMMEDIATE_TARGET_MATCHED"));
            Assert.That(TestCaseSerializer.Serialize(input.Definition), Is.EqualTo(bytes));
        }
        finally { LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    [TestCase("zh-CN")]
    [TestCase("en-US")]
    public void EveryKnownConfigurationDiagnosticHasAMatchingLocalizedMessage(string language)
    {
        var root = ProtocolTestWindowTests.RepositoryRoot();
        var sources = new[] { "code/src/CanDataAnalyse.Core/ProtocolTesting/TestCaseValidator.cs",
            "code/src/CanDataAnalyse.Core/ProtocolTesting/ProtocolRunConfigurationValidator.cs",
            "code/src/CanDataAnalyse.Core/ProtocolTesting/ProtocolRunParameters.cs",
            "code/src/CanDataAnalyse.Devices/Injection/BmsInjectionSuitePreflight.cs",
            "code/src/CanDataAnalyse.App/ProtocolTesting/ProtocolTestWorkspaceModel.cs",
            "code/src/CanDataAnalyse.App/ProtocolTesting/ProtocolRunConfigurationWindow.cs" };
        var codes = sources.SelectMany(path => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(root, path)),
            "(?:Add|new)\\(\"([A-Z][A-Z0-9_]+)\"").Select(m => m.Groups[1].Value)).Distinct().ToArray();
        var xml = System.Xml.Linq.XDocument.Load(Path.Combine(root, "code", "src", "CanDataAnalyse.App", "Resources", "Localization", $"Strings.{language}.xaml"));
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var messages = xml.Root!.Elements().ToDictionary(e => e.Attribute(x + "Key")!.Value, e => e.Value);
        Assert.That(codes.Length, Is.GreaterThan(40));
        foreach (var code in codes) Assert.That(messages.GetValueOrDefault("Test.Error." + code), Is.Not.Null.And.Not.Empty, code);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SelectingParameterOrRuleIssuesFocusesTheActualEditor(bool parameter) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput(); var window = new ProtocolTestWindow();
        var definition = parameter ? input.Definition with { Parameters = [input.Definition.Parameters[0] with { DefaultValue = TestOperand.Numeric(4) }] }
            : input.Definition with { Rules = [input.Definition.Rules[0] with { HoldMilliseconds = TestOperand.Numeric(1e-26) }] };
        try
        {
            window.SetDefinition(definition); await window.LoadDbcAsync(input.Dbc); window.Show();
            ((System.Windows.Controls.Button)window.FindName("ValidateCaseButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var list = (System.Windows.Controls.ListBox)window.FindName("IssueList");
            await WaitUntil(() => list.Items.Count > 0 && ((System.Windows.Controls.Button)window.FindName("ValidateCaseButton")).IsEnabled);
            list.SelectedIndex = 0;
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var expected = parameter ? ((ProtocolParameterEditor)((System.Windows.Controls.ContentControl)window.FindName("ParameterEditorHost")).Content).ValueEditor.NumberBox
                : window.CurrentRuleEditor!.HoldEditor.NumberBox;
            Assert.That(expected.IsKeyboardFocusWithin, Is.True);
            Assert.That(((ProtocolIssueRow)list.Items[0]).Issue.Code, Is.EqualTo(parameter ? "PARAMETER_OUT_OF_RANGE" : "DURATION_PRECISION_UNSUPPORTED"));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase(0, false)]
    [TestCase(5, true)]
    public void EnumRunOverridesUseTheBoundDropdownAndDoNotChangeSavedDefaults(int raw, bool passes) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput();
        await File.AppendAllTextAsync(input.Dbc, "\nVAL_ 257 B 0 \"off\" 5 \"on\";\n");
        var definition = input.Definition with { Dbc = new("independent.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(input.Dbc))),
            Parameters = [new() { Name = "expected", Type = TestParameterType.DbcEnum, EnumSignal = input.Definition.Rules[0].Target.Signal, DefaultValue = TestOperand.Enum(0, "off") }] };
        var window = new ProtocolTestWindow(); ProtocolRunConfigurationWindow? dialog = null;
        try
        {
            window.SetDefinition(definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            dialog = new(definition, window.Workspace.Signals, Path.Combine(directory, "enum-results"), window.Workspace.Database!, window.Workspace.DbcHash!);
            var control = dialog.ParameterControl("expected"); control.Enabled.IsChecked = true;
            control.Editor.EnumBox.SelectedItem = control.Editor.EnumBox.Items.Cast<object>().Single(item => item.ToString() == (raw == 5 ? "on (5)" : "off (0)"));
            Assert.That(control.Editor.NumberBox.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(await dialog.ValidateConfigurationAsync(), Is.True);
            await window.SaveDocumentAsync(Path.Combine(directory, "enum.cantest.json"));
            var run = await window.RunTestsAsync(dialog.ResultDirectory, dialog.Overrides);
            Assert.That(run.Summary.Verdict, Is.EqualTo(passes ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Fail));
            Assert.That(window.DisplayedAssertions.Single().Target!.EnumRawValue, Is.EqualTo(5));
            AssertIndependentEvidence(window);
            Assert.That(window.Workspace.Results!.Definition.Parameters[0].DefaultValue.Enumeration!.RawValue, Is.Zero);
            Assert.That(window.Workspace.Results.Summary!.Parameters[0].Value.Enumeration!.RawValue, Is.EqualTo(raw));
        }
        finally { dialog?.Close(); await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void SelectingAnEnumSignalWithAPhysicalUnitDoesNotCreateAnInvalidParameter() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput(); await File.AppendAllTextAsync(input.Dbc, "\nVAL_ 257 B 0 \"off\" 5 \"on\";\n");
        var definition = input.Definition with { Dbc = new("independent.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(input.Dbc))) };
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            var editor = (ProtocolParameterEditor)((System.Windows.Controls.ContentControl)window.FindName("ParameterEditorHost")).Content;
            editor.TypeBox.SelectedValue = TestParameterType.DbcEnum;
            editor.EnumSignalBox.SelectedItem = editor.EnumSignalBox.Items.OfType<ProtocolSignalChoice>().Single(p => p.Reference.SignalName == "B");
            editor.ValueEditor.EnumBox.SelectedItem = editor.ValueEditor.EnumBox.Items.Cast<object>().Single(p => p.ToString() == "on (5)");
            Assert.That(editor.TryRead(out var parameter), Is.True); Assert.That(parameter.Unit, Is.Empty);
            Assert.That(editor.UnitBox.IsEnabled, Is.False);
            Assert.That(parameter.Minimum, Is.Null); Assert.That(parameter.Maximum, Is.Null);
            await window.SaveDocumentAsync(Path.Combine(directory, "enum-editor.cantest.json"));
            var run = await window.RunTestsAsync(Path.Combine(directory, "enum-editor-result"));
            Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass)); AssertIndependentEvidence(window);
            Assert.That(window.Workspace.Results!.Definition.Parameters[0].Type, Is.EqualTo(TestParameterType.DbcEnum));
            Assert.That(window.DisplayedAssertions.Single().Target!.EnumRawValue, Is.EqualTo(5));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase("input/independent.dbc", true)]
    [TestCase("C:/absolute/independent.dbc", false)]
    public void RelativeDbcSettingCannotSilentlyAcceptAnAbsolutePath(string path, bool accepted) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput(); var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            using var settings = new WindowCloseScope(window.CreateCaseSettingsEditor()); settings.Window.RelativeDbcBox.Text = path;
            Assert.That(window.ApplyCaseSettings(settings.Window), Is.True);
            await window.SaveDocumentAsync(Path.Combine(directory, "relative.cantest.json"));
            if (accepted)
            {
                var run = await window.RunTestsAsync(Path.Combine(directory, "relative-result"));
                Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
                AssertIndependentEvidence(window);
                Assert.That(window.Workspace.Results!.Definition.Dbc!.RelativePath, Is.EqualTo(path));
            }
            else
            {
                var issue = window.Workspace.Validate().Single(); Assert.That(issue.FieldPath, Is.EqualTo("Dbc.RelativePath"));
                Assert.That(issue.Code, Is.EqualTo("DBC_BINDING_INVALID"));
                Assert.ThrowsAsync<ProtocolTestConfigurationException>(() => window.RunTestsAsync(Path.Combine(directory, "rejected-result")));
                Assert.That(Directory.Exists(Path.Combine(directory, "rejected-result")), Is.False);
            }
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    private static async Task WaitUntil(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!ready()) { if (DateTime.UtcNow >= deadline) Assert.Fail("Modal operation did not finish."); await Task.Delay(10); }
    }

    private static void AssertIndependentEvidence(ProtocolTestWindow window)
    {
        var assertion = window.DisplayedAssertions.Single();
        Assert.That(assertion.TriggerSeconds, Is.EqualTo(1m));
        Assert.That(assertion.TriggerSource.FirstLine, Is.EqualTo(4));
        Assert.That(assertion.Target!.Source.FirstLine, Is.EqualTo(3));
    }

    private async Task<(TestCaseDefinition Definition, CanDatabase Database, string Dbc, string Log, string Hash)> CreateInput()
    {
        var dbc = Path.Combine(directory, "independent.dbc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "V" ECU
            """);
        var log = Path.Combine(directory, "independent.asc");
        await File.WriteAllTextAsync(log, "base hex timestamps absolute\n0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 05\n1 1 100 Rx d 1 01\n");
        var hash = TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc));
        var definition = new TestCaseDefinition { Name = "Independent settings", Dbc = new("independent.dbc", hash),
            Parameters = [new() { Name = "expected", Unit = "V", Minimum = 5, Maximum = 10, DefaultValue = TestOperand.Numeric(5) }],
            Rules = [new() { Name = "A enters then B equals expected",
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", "V"), Value = TestOperand.Reference("expected") } }] };
        return (definition, new CustomDbcParser().ParseFile(dbc).Database, dbc, log, hash);
    }
    private static void RunOnDispatcher(Func<Task> exercise)
    {
        var original = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var task = exercise(); var frame = new DispatcherFrame(); var dispatcher = Dispatcher.CurrentDispatcher;
            _ = Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(20))).ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false));
            Dispatcher.PushFrame(frame); Assert.That(task.IsCompleted, Is.True); task.GetAwaiter().GetResult();
        }
        finally { SynchronizationContext.SetSynchronizationContext(original); }
    }
}
