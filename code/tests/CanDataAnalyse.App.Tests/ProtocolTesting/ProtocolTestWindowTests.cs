using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolTestWindowTests
{
    private string directory = null!;
    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "protocol-window-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }
    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [Test]
    public void EditingASignalRuleAndRunningSyntheticFramesDisplaysTheActualStoredResult()
        => RunOnDispatcher(ExerciseWindowAsync);

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void ScaledNumericEvidenceShowsPhysicalValuesForTargetsAndPreconditions(bool precondition, bool parameter) => RunOnDispatcher(async () =>
    {
        var dbc = Path.Combine(directory, "scaled-evidence.dbc");
        await File.WriteAllTextAsync(dbc, precondition ? """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 258 Gate: 8 ECU
             SG_ P : 0|8@1+ (2,3) [3|513] "V" ECU
            """ : """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (2,3) [3|513] "V" ECU
            """);
        var log = Path.Combine(directory, "scaled-evidence.asc");
        await File.WriteAllTextAsync(log, "date Wed Oct 14 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" +
            (precondition ? "0.99 1 100 Rx d 1 00\n0.994 1 102 Rx d 1 05\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n"
                : "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 05\n1 1 100 Rx d 1 01\n"));
        var rule = new TestRuleDefinition
        {
            Name = "Scaled evidence",
            Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
            Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", precondition ? "" : "V"), Value = TestOperand.Numeric(precondition ? 1 : 13) },
            Preconditions = precondition ? [new() { Signal = new(0x102, CanFrameFormat.Standard, null, "Gate", "P", "V"), Value = TestOperand.Numeric(13) }] : []
        };
        if (parameter)
            rule = precondition ? rule with { Preconditions = [rule.Preconditions[0] with { Value = TestOperand.Reference("expected") }] }
                : rule with { Target = rule.Target with { Value = TestOperand.Reference("expected") } };
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(new() { Name = "Independent scaled display", Dbc = new("scaled-evidence.dbc",
                TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))), Rules = [rule],
                Parameters = parameter ? [new() { Name = "expected", Type = TestParameterType.Number, Unit = "V", DefaultValue = TestOperand.Numeric(13) }] : [] });
            await window.LoadDbcAsync(dbc); window.SetInput(log);
            await window.SaveDocumentAsync(Path.Combine(directory, "scaled-evidence.cantest.json"));
            var run = await window.RunTestsAsync(Path.Combine(directory, "scaled-result"));
            Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            var result = window.DisplayedAssertions.Single();
            var sample = precondition ? result.Preconditions.Single()! : result.Target!;
            Assert.That(sample.NumericValue, Is.EqualTo(13m));
            Assert.That(sample.EnumRawValue, Is.EqualTo(5));
            Assert.That(sample.Source.FirstLine, Is.EqualTo(5));
            Assert.That(result.TriggerSeconds, Is.EqualTo(1m));
            var text = ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText"));
            Assert.That(text, Does.Contain(ProtocolTestUi.Text("Test.ActualValue") + ": 13"),
                "Physical value 5 * 2 + 3 must be displayed as 13, not as an unnamed enum (5).");
            if (!precondition) Assert.That(text, Does.Contain(ProtocolTestUi.Text("Test.ExpectedValue") + ": 13"));
            if (parameter)
            {
                window.SetDefinition(new() { Name = "Unrelated editable case", Parameters =
                    [new() { Name = "expected", Type = TestParameterType.DbcEnum, DefaultValue = TestOperand.Enum(1, "unrelated") }] });
                var grid = (DataGrid)window.FindName("InstanceGrid"); grid.SelectedIndex = -1; grid.SelectedIndex = 0;
                Assert.That(window.Workspace.Database, Is.Null);
                Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText")),
                    Does.Contain(ProtocolTestUi.Text("Test.ActualValue") + ": 13"),
                    "Evidence type must come from the saved run, not an unrelated active case or DBC.");
            }
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase(1)]
    [TestCase(2)]
    public void EnumEvidenceStillShowsRawValuesInsteadOfScaledPhysicalValues(int rawValue) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput($"0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 {rawValue:X2}\n1 1 100 Rx d 1 01");
        var dbc = (await File.ReadAllTextAsync(input.Dbc)).Replace("SG_ B : 0|8@1+ (1,0)", "SG_ B : 0|8@1+ (2,3)") +
            "\nVAL_ 257 B 0 \"off\" 1 \"on\";";
        await File.WriteAllTextAsync(input.Dbc, dbc);
        var definition = input.Definition with
        {
            Dbc = new("input.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(input.Dbc))),
            Rules = [input.Definition.Rules[0] with { Target = input.Definition.Rules[0].Target with { Value = TestOperand.Enum(1, "on") } }]
        };
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(directory, "enum-display.cantest.json"));
            var run = await window.RunTestsAsync(Path.Combine(directory, "enum-display-result"));
            Assert.That(run.Summary.Verdict, Is.EqualTo(rawValue == 1 ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Fail));
            Assert.That(window.DisplayedAssertions.Single().Target!.EnumRawValue, Is.EqualTo(rawValue));
            var actual = rawValue == 1 ? "on (1)" : "(2)";
            Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText")),
                Does.Contain(ProtocolTestUi.Text("Test.ActualValue") + ": " + actual));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    internal static void RunOnDispatcher(Func<Task> exercise, TimeSpan? timeout = null)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var task = exercise();
            var frame = new DispatcherFrame();
            var dispatcher = Dispatcher.CurrentDispatcher;
            _ = Task.WhenAny(task, Task.Delay(timeout ?? TimeSpan.FromSeconds(20))).ContinueWith(_ =>
                dispatcher.BeginInvoke(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Assert.That(task.IsCompleted, Is.True, "The UI operation must complete while its dispatcher is pumping.");
            task.GetAwaiter().GetResult();
        }
        finally { SynchronizationContext.SetSynchronizationContext(context); }
    }

    [Test]
    public void InvalidNumericTextCannotBeSavedOrLostWhenSelectingAnotherRule() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(input.Definition with { Rules = [input.Definition.Rules[0], TestCaseIdentity.CopyRule(input.Definition.Rules[0])] });
            await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(directory, "original.cantest.json"));
            var editor = window.CurrentRuleEditor!;
            editor.TargetEditor.ValueEditor.NumberBox.Text = "1e999999";
            ((DataGrid)window.FindName("RuleGrid")).SelectedIndex = 1;
            Assert.That(window.CurrentRuleEditor, Is.SameAs(editor));
            Assert.That(editor.TargetEditor.ValueEditor.NumberBox.Text, Is.EqualTo("1e999999"));
            Assert.ThrowsAsync<InvalidOperationException>(async () => await window.SaveDocumentAsync(Path.Combine(directory, "invalid.cantest.json")));
            Assert.That(File.Exists(Path.Combine(directory, "invalid.cantest.json")), Is.False);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void RecoveryRetainsRawInvalidRuleOrParameterTextAndOnlyCorrectedDefinitionsCanRun(bool parameter) => RunOnDispatcher(async () =>
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var store = new TestCaseRevisionStore(Path.Combine(directory, "drafts"));
        var window = new ProtocolTestWindow(new(document: new(revisions: store)));
        ProtocolTestWindow? restored = null;
        var path = Path.Combine(directory, "formal.cantest.json");
        try
        {
            window.SetDefinition(input.Definition with { Parameters = [new() { Name = "limit", DefaultValue = TestOperand.Numeric(1) }] });
            await window.LoadDbcAsync(input.Dbc); await window.SaveDocumentAsync(path);
            var original = await File.ReadAllBytesAsync(path);
            if (parameter)
            {
                var editor = (ProtocolParameterEditor)((ContentControl)window.FindName("ParameterEditorHost")).Content;
                editor.MinimumBox.Text = "bad-bound"; editor.NameBox.Text = "renamed while invalid";
            }
            else
            {
                window.CurrentRuleEditor!.TargetEditor.ValueEditor.NumberBox.Text = "bad-value";
                window.CurrentRuleEditor.NameBox.Text = "renamed while invalid";
            }
            Assert.That(ProtocolTestWindow.RecoveryInterval, Is.EqualTo(TimeSpan.FromSeconds(30)));
            await window.CaptureRecoveryAsync(); var draft = (await store.GetRecoveryAsync()).Drafts.Single();
            Assert.That(draft.RecoveryFields.Values.Single(), Is.EqualTo(parameter ? "bad-bound" : "bad-value"));
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(original));
            restored = new(new(document: new(revisions: store))); await restored.RestoreRevisionAsync(draft, true);
            if (parameter)
            {
                var editor = (ProtocolParameterEditor)((ContentControl)restored.FindName("ParameterEditorHost")).Content;
                Assert.That(editor.NameBox.Text, Is.EqualTo("renamed while invalid")); Assert.That(editor.MinimumBox.Text, Is.EqualTo("bad-bound"));
                Assert.ThrowsAsync<InvalidOperationException>(() => restored.SaveDocumentAsync()); editor.MinimumBox.Text = "0";
            }
            else
            {
                Assert.That(restored.CurrentRuleEditor!.NameBox.Text, Is.EqualTo("renamed while invalid"));
                Assert.That(restored.CurrentRuleEditor.TargetEditor.ValueEditor.NumberBox.Text, Is.EqualTo("bad-value"));
                Assert.ThrowsAsync<InvalidOperationException>(() => restored.SaveDocumentAsync());
                restored.CurrentRuleEditor.TargetEditor.ValueEditor.NumberBox.Text = "1";
            }
            await restored.LoadDbcAsync(input.Dbc); restored.SetInput(input.Log); await restored.SaveDocumentAsync();
            Assert.That((await store.GetRecoveryAsync()).Drafts, Is.Empty);
            var run = await restored.RunTestsAsync(Path.Combine(directory, "recovered-run"));
            Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            Assert.That(restored.DisplayedAssertions.Single().TriggerSeconds, Is.EqualTo(1m));
            Assert.That(restored.DisplayedAssertions.Single().TriggerSource.FirstLine, Is.EqualTo(6));
        }
        finally
        {
            if (restored is not null) { await restored.DisposeForTestsAsync(); restored.Close(); }
            await window.DisposeForTestsAsync(); window.Close();
        }
    });

    [Test]
    public void RestoringAHistoricalExpectedValueDoesNotOverwriteTheFileAndReplaysItsOriginalVerdict() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var store = new TestCaseRevisionStore(Path.Combine(directory, "drafts"));
        var window = new ProtocolTestWindow(new(document: new(revisions: store)));
        var path = Path.Combine(directory, "history.cantest.json");
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc);
            window.CurrentRuleEditor!.TargetEditor.ValueEditor.NumberBox.Text = "0"; await window.SaveDocumentAsync(path);
            window.CurrentRuleEditor.TargetEditor.ValueEditor.NumberBox.Text = "1"; await window.SaveDocumentAsync();
            var formal = await File.ReadAllBytesAsync(path); var old = (await store.GetHistoryAsync(path)).Single();
            await window.RestoreRevisionAsync(old, false);
            Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(formal)); Assert.That(window.Workspace.Document.IsDirty, Is.True);
            Assert.That(window.CurrentRuleEditor!.TargetEditor.ValueEditor.NumberBox.Text, Is.EqualTo("0"));
            await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log); await window.SaveDocumentAsync();
            var run = await window.RunTestsAsync(Path.Combine(directory, "historic-run"));
            Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
            Assert.That(window.DisplayedAssertions.Single().TriggerSeconds, Is.EqualTo(1m));
            Assert.That(window.DisplayedAssertions.Single().TriggerSource.FirstLine, Is.EqualTo(6));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void UnknownRecoveryEditorFieldsAreRejectedBeforeReplacingTheCurrentDocument() => RunOnDispatcher(async () =>
    {
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(new() { Name = "Keep current" }); var id = window.Workspace.Document.Definition.Id;
            var definition = new TestCaseDefinition { Name = "Unknown recovery" };
            var unknown = new TestCaseRevision(Guid.NewGuid(), "unused", null, 1, DateTimeOffset.UtcNow, null, "unused", definition)
                { RecoveryFields = new Dictionary<string, string> { ["UnknownField"] = "invalid" } };
            Assert.ThrowsAsync<InvalidDataException>(() => window.RestoreRevisionAsync(unknown, true));
            Assert.That(window.Workspace.Document.Definition.Id, Is.EqualTo(id));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void DefaultThirtySecondDispatcherTimerActuallyPersistsUnsavedEdits() => RunOnDispatcher(async () =>
    {
        var store = new TestCaseRevisionStore(Path.Combine(directory, "timed-drafts"));
        var window = new ProtocolTestWindow(new(document: new(revisions: store)));
        try
        {
            window.SetDefinition(new() { Name = "Actual timer snapshot" });
            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.That((await store.GetRecoveryAsync()).Drafts, Is.Empty);
            await Task.Delay(TimeSpan.FromSeconds(29));
            var deadline = DateTime.UtcNow.AddSeconds(5);
            TestCaseRecoveryScan scan;
            do
            {
                scan = await store.GetRecoveryAsync();
                if (scan.Drafts.Count > 0) break;
                await Task.Delay(50);
            } while (DateTime.UtcNow < deadline);
            Assert.That(scan.Drafts.Single().Definition.Name, Is.EqualTo("Actual timer snapshot"));
            Assert.That(window.Workspace.Document.IsDirty, Is.True);
            Assert.That(window.Workspace.Document.FilePath, Is.Null);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    }, TimeSpan.FromSeconds(40));

    [TestCase(TestAssertionMode.TimedResponse)]
    [TestCase(TestAssertionMode.ContinuousHold)]
    public void ModeSpecificTimeFieldsDriveTheActualSyntheticBoundary(TestAssertionMode mode) => RunOnDispatcher(async () =>
    {
        var frames = mode == TestAssertionMode.TimedResponse
            ? "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.02 1 101 Rx d 1 01"
            : "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.02 1 200 Rx d 1 00";
        var input = await CreateInput(frames);
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            var editor = window.CurrentRuleEditor!; editor.AssertionBox.SelectedValue = mode;
            if (mode == TestAssertionMode.TimedResponse) editor.ResponseEditor.NumberBox.Text = "20";
            else { editor.ResponseEditor.NumberBox.Text = "not-a-number"; editor.ContinuousEditor.NumberBox.Text = "20"; }
            await window.SaveDocumentAsync(Path.Combine(directory, "boundary.cantest.json"));
            var stored = await window.RunTestsAsync(Path.Combine(directory, "result"));
            Assert.That(stored.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            Assert.That(window.DisplayedAssertions.Single().DeadlineSeconds, Is.EqualTo(1.02m));
            Assert.That(window.DisplayedAssertions.Single().ObservationSeconds, Is.EqualTo(1.02m));
            Assert.That(window.Workspace.Document.Definition.Rules[0].ContinuousMilliseconds,
                mode == TestAssertionMode.ContinuousHold ? Is.Not.Null : Is.Null);
            Assert.That(window.Workspace.Document.Definition.Rules[0].ResponseMilliseconds,
                mode == TestAssertionMode.TimedResponse ? Is.Not.Null : Is.Null);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void PagingAndOutcomeFilteringDoNotChangeTheOverallStatistics() => RunOnDispatcher(async () =>
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < 150; i++)
        {
            var t = 1m + i * 0.03m;
            text.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"{t - 0.01m} 1 100 Rx d 1 00\n{t - 0.005m} 1 101 Rx d 1 {(i == 149 ? "00" : "01")}\n{t} 1 100 Rx d 1 01\n");
        }
        var input = await CreateInput(text.ToString());
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(directory, "paging.cantest.json"));
            var stored = await window.RunTestsAsync(Path.Combine(directory, "result"));
            Assert.That(window.DisplayedAssertions, Has.Count.EqualTo(100));
            ((Button)window.FindName("NextPageButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntil(() => window.DisplayedAssertions.FirstOrDefault()?.InstanceNumber == 101);
            Assert.That(window.DisplayedAssertions, Has.Count.EqualTo(50));
            ((ComboBox)window.FindName("ResultStateBox")).SelectedIndex = 2;
            await WaitUntil(() => window.DisplayedAssertions.Count == 1 && window.DisplayedAssertions[0].Verdict == ProtocolAssertionVerdict.Violation);
            Assert.That(window.DisplayedAssertions.Single().InstanceNumber, Is.EqualTo(150));
            Assert.That(stored.Summary.Rules.Single().TriggerCount, Is.EqualTo(150));
            Assert.That(stored.Summary.Rules.Single().Passed, Is.EqualTo(149));
            Assert.That(stored.Summary.Rules.Single().Violations, Is.EqualTo(1));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void StopRemainsResponsiveWhilePreparingSlowResultStorage() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new ProtocolTestWindow(new ProtocolTestWorkspaceModel(new SlowFiles(entered)));
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(directory, "cancel.cantest.json"));
            var run = window.RunTestsAsync(Path.Combine(directory, "result"));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var stop = (Button)window.FindName("StopCaseButton");
            await WaitUntil(() => stop.IsEnabled);
            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var canceled = false;
            try { await run; } catch (OperationCanceledException) { canceled = true; }
            Assert.That(canceled, Is.True);
            Assert.That(window.Workspace.IsRunning, Is.False);
            Assert.That(window.DisplayedAssertions, Is.Empty);
            Assert.That(File.Exists(Path.Combine(directory, "result", "completion.json")), Is.False);
        }
        finally { window.Workspace.Cancel(); await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void CsvTemplateMillisecondsProduceTheCorrectSignalTimeAndSourceLine() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput(""); var csv = Path.Combine(directory, "milliseconds.csv");
        await File.WriteAllTextAsync(csv, "990,100,1,00\n995,101,1,01\n1000,100,1,01");
        var template = new CsvTemplate("Milliseconds", CsvFileEncoding.Utf8, ",", 0, new(1, 2, 3, 4),
            CsvTimestampFormat.RelativeNumber, CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal,
            CsvDataFormat.SingleColumnHexBytes, CsvTimeUnit.Milliseconds);
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(csv, template);
            await window.SaveDocumentAsync(Path.Combine(directory, "csv.cantest.json"));
            var stored = await window.RunTestsAsync(Path.Combine(directory, "result"));
            Assert.That(stored.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            Assert.That(window.DisplayedAssertions.Single().TriggerSeconds, Is.EqualTo(1m));
            Assert.That(window.DisplayedAssertions.Single().TriggerSource.FilePath, Is.EqualTo(csv));
            Assert.That(window.DisplayedAssertions.Single().TriggerSource.FirstLine, Is.EqualTo(3));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void EnumParameterBindingAndOverridesUseRawValuesWithoutChangingDefaults() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var dbcText = (await File.ReadAllTextAsync(input.Dbc)).Replace("SG_ B : 0|8@1+ (1,0)", "SG_ B : 0|8@1+ (5,10)") + "\nVAL_ 257 B 0 \"off\" 1 \"on\";";
        await File.WriteAllTextAsync(input.Dbc, dbcText);
        var target = input.Definition.Rules[0].Target.Signal!;
        var definition = input.Definition with
        {
            Dbc = new("input.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(input.Dbc))),
            Parameters = [new() { Name = "expected", Type = TestParameterType.DbcEnum, EnumSignal = target, DefaultValue = TestOperand.Enum(0, "off") }],
            Rules = [input.Definition.Rules[0] with { Target = input.Definition.Rules[0].Target with { Value = TestOperand.Enum(0, "off") } }]
        };
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            var value = window.CurrentRuleEditor!.TargetEditor.ValueEditor;
            value.ModeBox.SelectedValue = "Parameter"; value.ParameterBox.SelectedValue = "expected";
            await window.SaveDocumentAsync(Path.Combine(directory, "enum.cantest.json"));
            var stored = await window.RunTestsAsync(Path.Combine(directory, "result"), new Dictionary<string, TestOperand> { ["expected"] = TestOperand.Enum(1, "on") });
            Assert.That(stored.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            Assert.That(window.DisplayedAssertions.Single().Target!.EnumRawValue, Is.EqualTo(1));
            Assert.That(window.Workspace.Results!.Definition.Parameters.Single().DefaultValue.Enumeration!.RawValue, Is.Zero);
            Assert.That(window.Workspace.Results.Summary!.Parameters.Single().Value.Enumeration!.RawValue, Is.EqualTo(1));
            Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText")),
                Does.Contain(ProtocolTestUi.Text("Test.ActualValue") + ": on (1)"));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void UnresolvedSignalRemainsVisibleAndCannotSilentlyBindToAnotherSignal() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var oldReference = input.Definition.Rules[0].Target.Signal! with { SignalName = "RemovedSignal" };
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(input.Definition with { Rules = [input.Definition.Rules[0] with
                { Target = input.Definition.Rules[0].Target with { Signal = oldReference } }] });
            await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            Assert.That(window.CurrentRuleEditor!.TargetEditor.SignalBox.SelectedItem!.ToString(), Does.Contain("RemovedSignal"));
            await window.SaveDocumentAsync(Path.Combine(directory, "unresolved.cantest.json"));
            Assert.That(window.Workspace.Document.Definition.Rules[0].Target.Signal, Is.EqualTo(oldReference));
            Assert.That(window.Workspace.Validate().Any(i => i.FieldPath.Contains("Target.Signal")), Is.True);
            Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () => await window.RunTestsAsync(Path.Combine(directory, "result")));
            Assert.That(File.Exists(Path.Combine(directory, "result", "completion.json")), Is.False);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void TypedParameterEditorProducesARealNumericReferenceAndSavedDefaults() => RunOnDispatcher(async () =>
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var parameter = new TestParameterDefinition { Name = "expected", Type = TestParameterType.Number, DefaultValue = TestOperand.Numeric(0) };
        var editor = new ProtocolParameterEditor(parameter, []);
        editor.ValueEditor.NumberBox.Text = "1"; editor.MinimumBox.Text = "0"; editor.MaximumBox.Text = "1";
        Assert.That(editor.TryRead(out var configured), Is.True);
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(input.Definition with { Parameters = [configured] }); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            window.CurrentRuleEditor!.TargetEditor.ValueEditor.ModeBox.SelectedValue = "Parameter";
            window.CurrentRuleEditor.TargetEditor.ValueEditor.ParameterBox.SelectedValue = "expected";
            await window.SaveDocumentAsync(Path.Combine(directory, "parameter.cantest.json"));
            var stored = await window.RunTestsAsync(Path.Combine(directory, "result"));
            Assert.That(stored.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            Assert.That(window.Workspace.Results!.Definition.Parameters.Single().Minimum, Is.Zero);
            Assert.That(window.Workspace.Results.Definition.Parameters.Single().Maximum, Is.EqualTo(1));
            Assert.That(window.Workspace.Results.Definition.Rules.Single().Target.Value.Parameter, Is.EqualTo("expected"));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void LiveLanguageChangeKeepsTheCaseHashAndSelectedSignalReference() => RunOnDispatcher(async () =>
    {
        var application = Application.Current ?? new Application(); application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        LocalizationRuntime.Initialize(new LocalizationService(application.Resources, AppLanguage.SimplifiedChinese));
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc);
            var hash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(window.Workspace.Document.Definition));
            var selected = window.CurrentRuleEditor!.TargetEditor.SignalBox.SelectedItem;
            LocalizationRuntime.ChangeLanguage(AppLanguage.English);
            Assert.That(window.Title, Is.EqualTo("Protocol Testing"));
            Assert.That(((Button)window.FindName("RunCaseButton")).Content, Is.EqualTo("Run"));
            Assert.That(window.CurrentRuleEditor.TargetEditor.SignalBox.SelectedItem, Is.SameAs(selected));
            Assert.That(TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(window.Workspace.Document.Definition)), Is.EqualTo(hash));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    [Test]
    public void MainEntryOpensAnIndependentWindowWithoutChangingTheCurveWorkspace() => RunOnDispatcher(async () =>
    {
        var application = Application.Current ?? new Application(); application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        LocalizationRuntime.Initialize(new LocalizationService(application.Resources, AppLanguage.SimplifiedChinese));
        var main = new MainWindow(); ProtocolTestWindow? tests = null;
        try
        {
            main.Show();
            var chart = main.FindName("ChartWorkspace");
            var tree = (TreeView)main.FindName("SignalTree"); var count = tree.Items.Count;
            ((Button)main.FindName("ProtocolTestButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            tests = main.OwnedWindows.OfType<ProtocolTestWindow>().Single();
            Assert.That(tests.IsVisible, Is.True);
            Assert.That(tests.Workspace.Database, Is.Null);
            Assert.That(tests.Workspace.IsRunning, Is.False);
            Assert.That(main.FindName("ChartWorkspace"), Is.SameAs(chart));
            Assert.That(tree.Items.Count, Is.EqualTo(count));
        }
        finally { if (tests is not null) { await tests.DisposeForTestsAsync(); tests.Close(); } main.Close(); }
    });

    [Test]
    public void ClosingBeforeDeferredRenderingCannotTouchAReleasedWindowHandle() => RunOnDispatcher(async () =>
    {
        var window = new ProtocolTestWindow();
        window.Show(); await window.DisposeForTestsAsync(); window.Close();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.That(window.IsClosed, Is.True);
    });

    [TestCase(false, 1420, 900)]
    [TestCase(true, 980, 650)]
    public void LocalizedLayoutsRenderWithoutChangingTheDefinition(bool english, int width, int height) => RunOnDispatcher(async () =>
    {
        var root = RepositoryRoot();
        LoadStylesAndLanguage(english);
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var window = new ProtocolTestWindow { Width = width, Height = height };
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            var hash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(window.Workspace.Document.Definition));
            var output = Path.Combine(root, "outputs", "m24-phase-10"); Directory.CreateDirectory(output);
            Render(window, width, height, Path.Combine(output, english ? "rules-en-980.png" : "rules-zh-1420.png"));
            await window.SaveDocumentAsync(Path.Combine(directory, "layout.cantest.json"));
            await window.RunTestsAsync(Path.Combine(directory, "result"));
            Render(window, width, height, Path.Combine(output, english ? "results-en-980.png" : "results-zh-1420.png"));
            Assert.That(window.Title, Is.EqualTo(english ? "Protocol Testing" : "协议测试"));
            Assert.That(TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(window.Workspace.Document.Definition)), Is.EqualTo(hash));
            Assert.That(((FrameworkElement)window.FindName("RuleEditorHost")).ActualWidth, Is.GreaterThanOrEqualTo(350));
        }
        finally
        { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void VersionAndRecoveryDialogsRenderWithRealStylesAndValidateTheirActions(bool english) => RunOnDispatcher(async () =>
    {
        LoadStylesAndLanguage(english);
        var store = new TestCaseRevisionStore(Path.Combine(directory, "drafts"));
        var path = Path.Combine(directory, "editable.cantest.json");
        var definition = new TestCaseDefinition { Name = "Battery check", Rules = [new() { Name = "Independent rule" }] };
        await store.SaveAsync(path, definition); await store.SaveAsync(path, definition with { UserVersion = "1.1" });
        await store.WriteRecoveryAsync(Guid.NewGuid(), path, 3, definition with { Name = "Unsaved battery check" });
        var output = Path.Combine(RepositoryRoot(), "outputs", "m24-phase-11"); Directory.CreateDirectory(output);
        var history = new ProtocolRevisionWindow(await store.GetHistoryAsync(path), false);
        var recovery = new ProtocolRevisionWindow((await store.GetRecoveryAsync()).Drafts, true);
        var version = new ProtocolNewVersionWindow(definition);
        try
        {
            var suffix = english ? "en" : "zh";
            Render(history, 920, 470, Path.Combine(output, "history-" + suffix + ".png"));
            Render(recovery, 920, 470, Path.Combine(output, "recovery-" + suffix + ".png"));
            version.VersionBox.Text = "1.0"; Assert.That(version.ValidateVersion(), Is.False);
            Render(version, 450, 250, Path.Combine(output, "new-version-" + suffix + ".png"));
            version.VersionBox.Text = "2.0"; Assert.That(version.ValidateVersion(), Is.True);
            Assert.That(history.SelectedRevision!.Definition.UserVersion, Is.EqualTo("1.0"));
            Assert.That(recovery.SelectedRevision!.Definition.Name, Is.EqualTo("Unsaved battery check"));
        }
        finally { history.Close(); recovery.Close(); version.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    internal static void LoadStylesAndLanguage(bool english)
    {
        var application = Application.Current ?? new Application(); application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (!application.Resources.Contains("RoundedButtonStyle"))
        {
            var xml = System.Xml.Linq.XDocument.Load(Path.Combine(RepositoryRoot(), "code", "src", "CanDataAnalyse.App", "App.xaml"));
            System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            var dictionary = xml.Root!.Element(ns + "Application.Resources")!.Elements().Single();
            foreach (var attribute in xml.Root.Attributes().Where(a => a.IsNamespaceDeclaration))
                if (dictionary.Attribute(attribute.Name) is null) dictionary.Add(new System.Xml.Linq.XAttribute(attribute));
            var resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(dictionary.ToString(),
                new System.Windows.Markup.ParserContext { BaseUri = new Uri("pack://application:,,,/CanDataAnalyse.App;component/App.xaml") });
            application.Resources.MergedDictionaries.Add(resources);
        }
        LocalizationRuntime.Initialize(new LocalizationService(application.Resources, english ? AppLanguage.English : AppLanguage.SimplifiedChinese));
    }

    internal static void Render(Window window, int width, int height, string path)
    {
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
        content.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); content.UpdateLayout();
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        var background = new System.Windows.Media.DrawingVisual();
        using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background ?? System.Windows.Media.Brushes.White, null, new Rect(0, 0, width, height));
        image.Render(background);
        image.Render(content);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file = File.Create(path); png.Save(file);
        var pixels = new byte[width * height * 4]; image.CopyPixels(pixels, width * 4, 0);
        var colors = new HashSet<int>();
        for (var i = 0; i < pixels.Length; i += 4) colors.Add(BitConverter.ToInt32(pixels, i));
        Assert.That(colors.Count, Is.GreaterThan(16), "Rendered controls must contain actual text and detail, not a blank background.");
        Assert.That(file.Length, Is.GreaterThan(1000));
    }
    internal static string RepositoryRoot()
    {
        var root = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, ".git"))) root = root.Parent;
        return root?.FullName ?? throw new DirectoryNotFoundException();
    }

    private async Task<(TestCaseDefinition Definition, string Dbc, string Log)> CreateInput(string frames)
    {
        var dbc = Path.Combine(directory, "input.dbc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var log = Path.Combine(directory, "input.asc");
        await File.WriteAllTextAsync(log, "date Tue Oct 13 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" + frames);
        return (new() { Name = "Independent UI boundary", Dbc = new("input.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
            Rules = [new() { Name = "Actual assertion", Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) } }] }, dbc, log);
    }
    private static async Task WaitUntil(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!ready()) { if (DateTime.UtcNow >= deadline) Assert.Fail("UI state did not become ready."); await Task.Delay(10); }
    }
    private sealed class SlowFiles(TaskCompletionSource entered) : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path) => path.EndsWith("assertions.index", StringComparison.Ordinal)
            ? new SlowStream(path, entered) : new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
    }
    private sealed class SlowStream(string path, TaskCompletionSource entered) : FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read)
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken); }
    }

    private async Task ExerciseWindowAsync()
    {
        var dbc = Path.Combine(directory, "synthetic.dbc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var asc = Path.Combine(directory, "synthetic.asc");
        await File.WriteAllTextAsync(asc, "date Tue Oct 13 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" +
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(new()
            {
                Name = "Synthetic UI case",
                Dbc = new("synthetic.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
                Rules = [new()
                {
                    Name = "A enters then B equals one",
                    Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                    Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(0) }
                }]
            });
            await window.LoadDbcAsync(dbc);
            window.SetInput(asc);
            window.CurrentRuleEditor!.TargetEditor.ValueEditor.NumberBox.Text = "1";
            await window.SaveDocumentAsync(Path.Combine(directory, "synthetic.cantest.json"));
            var saved = await window.RunTestsAsync(Path.Combine(directory, "result"));
            Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            Assert.That(window.DisplayedAssertions.Single().TriggerSeconds, Is.EqualTo(1m));
            Assert.That(window.DisplayedAssertions.Single().TriggerSource.FirstLine, Is.EqualTo(6));
            Assert.That(window.Workspace.Document.IsDirty, Is.False);
            Assert.That(window.Workspace.Results!.Summary!.Rules.Single().Passed, Is.EqualTo(1));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    }
}
