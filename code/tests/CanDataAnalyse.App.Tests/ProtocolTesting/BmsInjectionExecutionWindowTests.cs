using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionExecutionWindowTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void IndependentClearAllUsesOneCommandWithoutRequiringADbc(bool reject) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        harness.Window.Workspace.ResetInputs();
        Assert.That(harness.Window.Workspace.Database, Is.Null);
        harness.Scenario.SendSubmitted = (send, _) =>
        {
            var bytes = send.Frame.Data.ToArray(); bytes[6] = reject ? (byte)4 : (byte)0;
            harness.Scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId,
                CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
        };
        var dialog = new BmsInjectionCancellationWindow(harness.Window.Workspace);
        try
        {
            await dialog.ClearAllAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
            Assert.That(dialog.LastExecution!.Request!.Frame.Data, Is.EqualTo(new byte[] { 255, 255, 0, 0, 0, 0, 1, 0 }));
            Assert.That(dialog.StatusText, Does.Contain(ProtocolTestUi.Text(reject ? "Injection.Cancel.ClearAllUnconfirmed" : "Injection.Cancel.ClearAllConfirmed")));
            Assert.That(harness.Window.Workspace.LastInjectionRun, Is.Null);
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-clear-all"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(dialog, 680, 420, Path.Combine(output, reject ? "rejected.png" : "confirmed.png"));
        }
        finally { dialog.Close(); }
    });

    [TestCase("RunCaseButton")]
    [TestCase("CaseRow")]
    public void MissingSuiteNameIsReportedBeforeRunConfiguration(string command) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var window = harness.Window;
        ((TextBox)window.FindName("CaseNameBox")).Text = "";
        await window.SaveDocumentAsync();
        window.Show();
        ((TabControl)window.FindName("WorkspaceTabs")).SelectedItem = window.FindName(command == "CaseRow" ? "InjectionExecutionTab" : "RulesTab");
        var openedConfiguration = false;
        var monitor = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Background, (_, _) =>
        {
            foreach (var dialog in window.OwnedWindows.OfType<BmsInjectionRunConfigurationWindow>().ToArray())
            { openedConfiguration = true; dialog.Close(); }
        }, window.Dispatcher);
        try
        {
            monitor.Start();
            var button = command == "CaseRow" ? SelectedCaseRunButton(window) : (Button)window.FindName(command);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var issues = (ListBox)window.FindName("IssueList");
            await UntilAsync(() => openedConfiguration || issues.Items.Count > 0);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.That(openedConfiguration, Is.False, "Required suite fields must be corrected in the designer, not trapped in the modal run dialog.");
            Assert.That(issues.Items.Cast<ProtocolIssueRow>().Any(row => row.Issue.Code == "NAME_REQUIRED"), Is.True);
            Assert.That(((TextBox)window.FindName("CaseNameBox")).IsKeyboardFocused, Is.True);
            Assert.That(((TextBlock)window.FindName("ProgressText")).Foreground, Is.EqualTo(System.Windows.Media.Brushes.Firebrick));
            Assert.That(harness.Scenario.SendCallCount, Is.Zero);
            Assert.That(harness.Composition.Workspace.RecordingSnapshot, Is.Null);
        }
        finally { monitor.Stop(); }
    });

    [Test]
    public void DraftExecutionIncludesConfiguredPreparationChecks() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var definition = harness.Definition;
        var first = definition.InjectionSuite!.Tests[0];
        harness.Window.SetDefinition(definition with { InjectionSuite = definition.InjectionSuite with
        { Tests = [first with { PreparationConditions = [first.Response!.Target with { Value = TestOperand.Numeric(3) }] }] } });
        var table = ExecutionSteps(harness.Window.InjectionExecution!);
        Assert.That(table.Items.Count, Is.EqualTo(4), "Preparation, status check, formal injection and response check must all be visible.");
        Assert.That(table.Items.Cast<object>().Select(row => row.GetType().GetProperty("Name")!.GetValue(row)?.ToString()),
            Has.Some.Contains("Fault"));
    });

    [Test]
    public void DraftEditsPopulateExecutionBeforeRunningAndPreserveSelection() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var view = harness.Window.InjectionExecution!;
        var cases = (ListBox)((Grid)view.Content).Children[0];
        cases.SelectedIndex = 1;
        var selected = harness.Definition.InjectionSuite!.Tests[1].Id;
        harness.Window.InjectionEditor!.SelectTest(selected);
        harness.Window.InjectionEditor.StepsEditor!.ValueBox!.Text = "4350";
        var steps = ExecutionSteps(view);
        Assert.That(view.SelectedTestId, Is.EqualTo(selected));
        Assert.That(steps.Items.Cast<object>().Select(row => row.GetType().GetProperty("Value")!.GetValue(row)), Does.Contain("4350 mV"));
        Assert.That(steps.Items.Count, Is.EqualTo(3));
        Assert.That(view.ResponseText, Is.EqualTo(BmsInjectionPresentation.Text("NotRun")));
        Assert.That(harness.Scenario.SendCallCount, Is.Zero);
    });

    [Test]
    public void NewDraftShowsAddedCasesWithoutStartingADevice() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow();
        try
        {
            Assert.That(window.InjectionExecution!.VerdictText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.NoTests")));
            var navigation = ((Grid)window.InjectionEditor!.Content).Children.OfType<DockPanel>().First();
            ((WrapPanel)navigation.Children[0]).Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var cases = (ListBox)((Grid)window.InjectionExecution.Content).Children[0];
            Assert.That(cases.Items.Count, Is.EqualTo(1));
            Assert.That(window.InjectionExecution.SelectedTestId, Is.EqualTo(window.Workspace.Document.Definition.InjectionSuite!.Tests.Single().Id));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void OpeningCaseThroughActualLibraryPopulatesExecutionBeforeRun() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var library = new ProtocolCaseLibrary(harness.Root); await library.EnsureDirectoryAsync();
        var path = Path.Combine(library.Root, "suite.cantest.json");
        await new TestCaseFileStore().SaveAsync(path, harness.Definition);
        var window = new ProtocolTestWindow(new(), library); window.Show();
        var picked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = window.Dispatcher.BeginInvoke(async () =>
        {
            ProtocolCaseLibraryWindow? picker = null;
            try
            {
                picker = window.OwnedWindows.OfType<ProtocolCaseLibraryWindow>().Single();
                await picker.RefreshAsync();
                var open = ((DockPanel)picker.Content).Children.OfType<StackPanel>()
                    .SelectMany(panel => panel.Children.OfType<Button>()).Single(button => button.IsDefault);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); picked.TrySetResult();
            }
            catch (Exception error) { picked.TrySetException(error); picker?.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        try
        {
            ((Button)window.FindName("OpenCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await picked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await UntilAsync(() => window.Workspace.Document.FilePath == path);
            Assert.That(((ListBox)((Grid)window.InjectionExecution!.Content).Children[0]).Items.Count, Is.EqualTo(2));
            Assert.That(ExecutionSteps(window.InjectionExecution).Items.Count, Is.EqualTo(3));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    private static DataGrid ExecutionSteps(BmsInjectionExecutionView view) => (DataGrid)view.FindName("ExecutionStepList");

    [TestCase(false, 1420, 900)]
    [TestCase(true, 980, 650)]
    public void DraftExecutionRendersBeforeRunning(bool english, int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        CanDataAnalyse.App.Localization.LocalizationRuntime.ChangeLanguage(english
            ? CanDataAnalyse.App.Localization.AppLanguage.English : CanDataAnalyse.App.Localization.AppLanguage.SimplifiedChinese);
        try
        {
            ((TabControl)harness.Window.FindName("WorkspaceTabs")).SelectedItem = harness.Window.FindName("InjectionExecutionTab");
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-execution"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(harness.Window, width, height,
                Path.Combine(output, english ? "draft-en-980.png" : "draft-zh-1420.png"));
            var view = harness.Window.InjectionExecution!;
            Assert.That(((ListBox)((Grid)view.Content).Children[0]).Items.Count, Is.EqualTo(2));
            Assert.That(ExecutionSteps(view).Items.Count, Is.EqualTo(3));
            Assert.That(view.StepsHeight, Is.GreaterThan(120));
            Assert.That(view.VerdictText, Is.EqualTo(BmsInjectionPresentation.Text("Ready")));
            Assert.That(view.ResponseText, Is.EqualTo(BmsInjectionPresentation.Text("NotRun")));
            Assert.That(harness.Scenario.SendCallCount, Is.Zero);
        }
        finally { CanDataAnalyse.App.Localization.LocalizationRuntime.ChangeLanguage(CanDataAnalyse.App.Localization.AppLanguage.SimplifiedChinese); }
    });

    [TestCase("RunCaseButton", false)]
    [TestCase("CaseRow", true)]
    public void PreflightHonorsSelectedTestScope(string command, bool configurationExpected) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var window = harness.Window;
        var dbc = window.Workspace.DbcPath!;
        var tests = harness.Definition.InjectionSuite!.Tests.ToArray();
        tests[1] = tests[1] with { Steps = [tests[1].Steps[0] with { ParameterId = 0xFFFF }] };
        window.SetDefinition(harness.Definition with { InjectionSuite = harness.Definition.InjectionSuite with { Tests = tests } });
        await window.LoadDbcAsync(dbc);
        await window.SaveDocumentAsync(Path.Combine(harness.Root, "selected.cantest.json"));
        window.Show();
        ((TabControl)window.FindName("WorkspaceTabs")).SelectedItem = window.FindName(command == "CaseRow" ? "InjectionExecutionTab" : "RulesTab");
        var opened = false;
        var monitor = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Background, (_, _) =>
        {
            foreach (var dialog in window.OwnedWindows.OfType<BmsInjectionRunConfigurationWindow>().ToArray())
            { opened = true; dialog.Close(); }
        }, window.Dispatcher);
        try
        {
            monitor.Start();
            var button = command == "CaseRow" ? SelectedCaseRunButton(window) : (Button)window.FindName(command);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => opened || ((ListBox)window.FindName("IssueList")).Items.Count > 0);
            Assert.That(opened, Is.EqualTo(configurationExpected));
            Assert.That(harness.Scenario.SendCallCount, Is.Zero);
        }
        finally { monitor.Stop(); }
    });

    [Test]
    public void ActualRunButtonCanCompleteAfterNameIsCorrected() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var window = harness.Window;
        ((TextBox)window.FindName("CaseNameBox")).Text = "Corrected suite";
        await window.SaveDocumentAsync(); window.Show();
        var configured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(10) };
        monitor.Tick += (_, _) =>
        {
            var dialog = window.OwnedWindows.OfType<BmsInjectionRunConfigurationWindow>().FirstOrDefault();
            if (dialog is null) return;
            monitor.Stop();
            try
            {
                dialog.OutputBox.Text = Path.Combine(harness.Root, "ui-run");
                var start = ((DockPanel)dialog.Content).Children.OfType<StackPanel>()
                    .SelectMany(panel => panel.Children.OfType<Button>()).Single(button => button.Name == "StartInjectionRunButton");
                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                configured.TrySetResult();
            }
            catch (Exception error) { configured.TrySetException(error); dialog.Close(); }
        };
        try
        {
            monitor.Start();
            ((Button)window.FindName("RunCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await configured.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await UntilAsync(() => !window.Workspace.IsBusy && window.Workspace.LastInjectionRun is not null);
            Assert.That(window.Workspace.LastInjectionRun!.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
            Assert.That(window.InjectionExecution!.VerdictText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.Passed")));
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(4));
        }
        finally { monitor.Stop(); }
    });

    [Test]
    public void OrdinaryDraftEditsDoNotEraseAnExistingExecutionResult() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var result = await harness.Window.RunInjectionTestsAsync(harness.Request());
        var view = harness.Window.InjectionExecution!;
        var evidence = view.TechnicalText;
        ((TextBox)harness.Window.FindName("CaseNameBox")).Text = "Next draft";
        harness.Window.InjectionEditor!.StepsEditor!.ValueBox!.Text = "4350";
        Assert.That(view.VerdictText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.Passed")));
        Assert.That(view.TechnicalText, Is.EqualTo(evidence));
        Assert.That(harness.Window.Workspace.LastInjectionRun, Is.SameAs(result));
        Assert.That(await harness.Window.LoadDbcAsync(harness.Window.Workspace.DbcPath!), Is.True);
        Assert.That(view.VerdictText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.Passed")), "Reloading the same DBC is not a document replacement.");
        Assert.That(view.TechnicalText, Is.EqualTo(evidence));
    });

    [Test]
    public void ExplicitNewCaseResetsExecutionButKeepsThePriorHistory() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        await harness.Window.RunInjectionTestsAsync(harness.Request());
        ((Button)harness.Window.FindName("NewCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(harness.Window.InjectionExecution!.VerdictText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.NoTests")));
        Assert.That(ExecutionSteps(harness.Window.InjectionExecution).Items.Count, Is.Zero);
        Assert.That(harness.Window.InjectionHistory!.VerdictText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.Passed")));
    });

    [TestCase("CancelInjectionButton")]
    public void DesktopProvidesIndependentCancellationWithoutTheRetiredPreparationCommand(string name) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        Assert.That(harness.Window.FindName(name), Is.InstanceOf<Button>());
        Assert.That(((Button)harness.Window.FindName(name)).Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(harness.Window.FindName("PrepareInjectionButton"), Is.Null);
        Assert.That(harness.Scenario.SendCallCount, Is.Zero);
    });

    [Test]
    public void InternalPreparationControlUsesTheSameRunWithoutExposingAUiStartCommand() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        harness.Window.Show();
        var control = new BmsInjectionManualStart();
        var request = harness.Request() with { SelectedTestIds = new[] { harness.Definition.InjectionSuite!.Tests[0].Id }, ManualStart = control };
        var running = harness.Window.RunInjectionTestsAsync(request);
        try
        {
            await UntilAsync(() => control.IsReady);
            Assert.That(harness.Window.FindName("RunInjectionSelectionButton"), Is.Null);
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
            Assert.That(running.IsCompleted, Is.False);
            Assert.That(((TextBox)harness.Window.FindName("CaseNameBox")).IsEnabled, Is.False);
            Assert.That(harness.Window.InjectionExecution!.VerdictText, Is.Not.EqualTo(ProtocolTestUi.Text("Injection.Run.Passed")));
            Assert.That(SelectedCaseRunButton(harness.Window).IsEnabled, Is.False);
            Assert.That(control.RequestStart(), Is.True, "Only the deliberately injected internal test control can release this wait.");
            var result = await running.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.That(result.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
            Assert.That(result.Execution.Tests.Count, Is.EqualTo(1));
            Assert.That(result.Execution.Tests[0].Steps.Count, Is.EqualTo(2));
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(2), "The preparation must not be repeated on Start.");
            Assert.That(control.RequestStart(), Is.False);
        }
        finally { harness.Window.Workspace.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    });

    [Test]
    public void InlineRunCannotStartAnotherCaseWhileAnInternalPreparedRunOwnsTheChannel() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        harness.Window.Show();
        var control = new BmsInjectionManualStart();
        var running = harness.Window.RunInjectionTestsAsync(harness.Request() with
        { SelectedTestIds = new[] { harness.Definition.InjectionSuite!.Tests[0].Id }, ManualStart = control });
        try
        {
            await UntilAsync(() => control.IsReady);
            Assert.That(SelectedCaseRunButton(harness.Window).IsEnabled, Is.False);
            var cases = (ListBox)((Grid)harness.Window.InjectionExecution!.Content).Children[0];
            cases.SelectedIndex = 1;
            var start = SelectedCaseRunButton(harness.Window);
            Assert.That(start.IsEnabled, Is.False, "Viewing another case cannot start the prepared case in the background.");
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(30);
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
            cases.SelectedIndex = 0;
            Assert.That(SelectedCaseRunButton(harness.Window).IsEnabled, Is.False);
            Assert.That(control.RequestStart(), Is.True);
            Assert.That((await running.WaitAsync(TimeSpan.FromSeconds(8))).Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(2));
        }
        finally { harness.Window.Workspace.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    });

    [Test]
    public void ManualCancellationEntryDoesNotRequireALoadedCaseOrDbc() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        ((Button)harness.Window.FindName("NewCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(harness.Window.Workspace.DbcPath, Is.Null);
        Assert.That(harness.Window.Workspace.Document.FilePath, Is.Null);
        Assert.That(harness.Window.Workspace.Document.Definition.InjectionSuite!.Tests, Is.Empty);
        var cancel = (Button)harness.Window.FindName("CancelInjectionButton");
        Assert.That(cancel.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(cancel.IsEnabled, Is.True);
        Assert.That(harness.Scenario.SendCallCount, Is.Zero);
    });

    [TestCase(false)]
    [TestCase(true)]
    public void StoppingOrLosingTheSourceWhilePreparedCannotSendFormalInjection(bool stopChannel) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var workspace = harness.Composition.Workspace;
        Assert.That((await workspace.StartRecordingAsync(new(Path.Combine(harness.Root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
        var control = new BmsInjectionManualStart();
        var running = harness.Window.RunInjectionTestsAsync(harness.Request() with
        { SelectedTestIds = new[] { harness.Definition.InjectionSuite!.Tests[0].Id }, ManualStart = control });
        try
        {
            await UntilAsync(() => control.IsReady);
            if (stopChannel) await workspace.StopChannelAsync(0);
            else ((Button)harness.Window.FindName("StopCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var result = await running.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.That(result.Execution.End, Is.Not.EqualTo(BmsInjectionSuiteEnd.Completed));
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
            Assert.That(control.IsReady, Is.False);
            Assert.That(control.RequestStart(), Is.False);
            Assert.That(workspace.RecordingSnapshot!.IsRecording, Is.True, "Test cleanup cannot stop a manually owned recording.");
        }
        finally { harness.Window.Workspace.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
    });

    [Test]
    public void PreparationConfigurationCreatesASingleUseStartGateWithoutSending() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var dialog = new BmsInjectionRunConfigurationWindow(harness.Window.Workspace, [harness.Definition.InjectionSuite!.Tests[0].Id], true);
        try
        {
            dialog.OutputBox.Text = harness.Root;
            Assert.That(await dialog.ValidateAsync(), Is.True);
            Assert.That(dialog.Request!.ManualStart, Is.Not.Null);
            Assert.That(dialog.Request.ManualStart!.RequestStart(), Is.False, "Readiness is set by the live runtime, not by opening configuration.");
            Assert.That(harness.Scenario.SendCallCount, Is.Zero);
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void PreparationModeRejectsMultipleCasesBeforeRecordingOrSending() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var request = harness.Request() with { ManualStart = new() };
        Exception? rejected = null;
        try { await harness.Window.RunInjectionTestsAsync(request); }
        catch (Exception error) { rejected = error; }
        Assert.That(rejected, Is.InstanceOf<InvalidDataException>());
        Assert.That(rejected!.Message, Does.Contain("INJECTION_MANUAL_START_REQUIRES_SINGLE_TEST"));
        Assert.That(harness.Scenario.SendCallCount, Is.Zero);
        Assert.That(harness.Composition.Workspace.RecordingSnapshot?.IsRecording, Is.Not.True);
        Assert.That(Directory.Exists(request.ResultDirectory), Is.False);
    });

    [Test]
    public void IndependentCancelDisplaysBmsConfirmationSeparatelyFromSdkFailure() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        harness.Scenario.SetSendResult(0, CanDataAnalyse.Devices.Errors.CanOperationResult.Failure(CanDataAnalyse.Devices.Errors.CanDeviceErrorCode.SendFailed));
        using var release = new ManualResetEventSlim();
        var reply = harness.Scenario.SendSubmitted!;
        harness.Scenario.SendSubmitted = (send, clock) =>
        {
            reply(send, clock);
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        };
        var dialog = new BmsInjectionCancellationWindow(harness.Window.Workspace);
        var pending = dialog.CancelSelectedAsync();
        try
        {
            await UntilAsync(() => harness.Composition.Workspace.ActiveSession!.GetSnapshot().TotalReceivedFrames >= 2);
            await harness.Composition.Workspace.ActiveSession!.FlushIngressAsync(CancellationToken.None);
            release.Set();
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(dialog.LastExecution!.InjectionConfirmed, Is.True);
            Assert.That(dialog.LastExecution.SendResult?.Succeeded, Is.False);
            Assert.That(dialog.StatusText, Does.Contain(ProtocolTestUi.Text("Injection.Cancel.Confirmed")));
            Assert.That(dialog.StatusText, Does.Not.Contain(ProtocolTestUi.Text("Injection.Cancel.Unconfirmed")));
            Assert.That(dialog.StatusText, Does.Contain("SendFailed"));
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
        }
        finally
        {
            release.Set();
            try { await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
            finally { dialog.Close(); }
        }
    });

    [Test]
    public void AManualCancellationWithoutAReplyRemainsUnconfirmed() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        harness.Scenario.SendSubmitted = null;
        var dialog = new BmsInjectionCancellationWindow(harness.Window.Workspace);
        try
        {
            await dialog.CancelSelectedAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(dialog.LastExecution!.Outcome, Is.EqualTo(BmsInjectionOutcome.TimedOut));
            Assert.That(dialog.StatusText, Does.Contain(ProtocolTestUi.Text("Injection.Cancel.Unconfirmed")));
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1), "A timeout cannot trigger an automatic retry.");
        }
        finally { dialog.Close(); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void ManualCancellationUsesTheSelectedParameterAndOnlyAConfirmedReplyIsSuccess(bool reject) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var workspace = harness.Composition.Workspace;
        Assert.That((await workspace.StartRecordingAsync(new(Path.Combine(harness.Root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
        harness.Window.Workspace.ResetInputs();
        Assert.That(harness.Window.Workspace.Database, Is.Null, "Manual cancel does not require loading a DBC or saved test case.");
        byte[]? requestBytes = null;
        harness.Scenario.SendSubmitted = (send, _) =>
        {
            requestBytes = send.Frame.Data.ToArray();
            var reply = requestBytes.ToArray(); reply[6] = reject ? (byte)1 : (byte)0;
            harness.Scenario.EnqueueReceiveBatch(0,
                [CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, reply).WithDeviceTimestamp(0)]);
        };
        var dialog = new BmsInjectionCancellationWindow(harness.Window.Workspace);
        try
        {
            dialog.ParameterBox.SelectedIndex = 2;
            var parameter = BmsInjectionParameters.All.ElementAt(2).Id;
            await dialog.CancelSelectedAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
            Assert.That(requestBytes![0] | requestBytes[1] << 8, Is.EqualTo(parameter));
            Assert.That(requestBytes[6], Is.EqualTo(1), "Only the explicit cancel opcode is sent.");
            Assert.That(dialog.LastExecution!.Succeeded, Is.EqualTo(!reject));
            Assert.That(dialog.StatusText, Does.Contain(ProtocolTestUi.Text(reject ? "Injection.Cancel.Unconfirmed" : "Injection.Cancel.Confirmed")));
            Assert.That(harness.Window.Workspace.LastInjectionRun, Is.Null);
            Assert.That(workspace.RecordingSnapshot!.IsRecording, Is.True);
        }
        finally { dialog.Close(); }
    });

    [TestCase((ushort)0x0101, "4200", "01 01 68 10 00 00 00")]
    [TestCase((ushort)0x0201, "-10.1", "01 02 9B FF FF FF 00")]
    [TestCase((ushort)0x0301, "1", "01 03 01 00 00 00 00")]
    [TestCase((ushort)0x0501, "-10000", "01 05 F0 D8 FF FF 00")]
    public void ManualInjectionUsesTheSelectedParameterAndDisplayedUnit(
        ushort parameterId, string input, string expectedPrefix) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        byte[]? requestBytes = null;
        harness.Scenario.SendSubmitted = (send, _) =>
        {
            requestBytes = send.Frame.Data.ToArray();
            var reply = requestBytes.ToArray(); reply[6] = 0;
            harness.Scenario.EnqueueReceiveBatch(0,
                [CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, reply).WithDeviceTimestamp(0)]);
        };
        var dialog = new BmsInjectionCancellationWindow(harness.Window.Workspace);
        try
        {
            dialog.ParameterBox.SelectedValue = parameterId;
            dialog.ValueBox.Text = input;
            await dialog.InjectSelectedAsync().WaitAsync(TimeSpan.FromSeconds(5));
            var sent = requestBytes ?? throw new AssertionException("No injection frame was sent.");
            Assert.That(string.Join(" ", sent.Take(7).Select(value => value.ToString("X2"))), Is.EqualTo(expectedPrefix));
            Assert.That(sent[6], Is.Zero, "A manual set must not use the cancel opcode.");
            Assert.That(dialog.LastExecution!.Succeeded, Is.True);
            Assert.That(dialog.StatusText, Does.Contain(ProtocolTestUi.Text("Injection.Manual.Confirmed")));
            Assert.That(dialog.ValueUnitText, Is.EqualTo(parameterId switch
            {
                0x0101 => "mV", 0x0201 => "℃", 0x0501 => "mA", _ => ""
            }));
            Assert.That(harness.Window.Workspace.LastInjectionRun, Is.Null);
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void CancellationCannotUseAnUnavailableSourceOrInterruptAnAutomaticRun() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var control = new BmsInjectionManualStart();
        var running = harness.Window.RunInjectionTestsAsync(harness.Request() with
        { SelectedTestIds = new[] { harness.Definition.InjectionSuite!.Tests[0].Id }, ManualStart = control });
        var dialog = new BmsInjectionCancellationWindow(harness.Window.Workspace);
        try
        {
            await UntilAsync(() => control.IsReady);
            await dialog.CancelSelectedAsync();
            Assert.That(dialog.LastExecution, Is.Null);
            Assert.That(dialog.StatusText, Does.Contain("TEST_ALREADY_RUNNING"));
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
            harness.Window.Workspace.Cancel(); await running;
            await harness.Composition.Workspace.StopChannelAsync(0);
            await dialog.CancelSelectedAsync();
            Assert.That(dialog.LastExecution, Is.Null);
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
        }
        finally { harness.Window.Workspace.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(8)); dialog.Close(); }
    });

    [Test]
    public void ClosingManualCancellationWaitsForSdkCleanupWithoutSendingAnotherFrame() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = harness.Scenario.SendSubmitted!;
        harness.Scenario.SendSubmitted = (send, clock) =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Test send gate timed out.");
            reply(send, clock);
        };
        var dialog = new BmsInjectionCancellationWindow(harness.Window.Workspace);
        var operation = dialog.CancelSelectedAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            dialog.Close(); await Task.Delay(20);
            Assert.That(harness.Window.Workspace.IsBusy, Is.True);
            Assert.That(operation.IsCompleted, Is.False);
        }
        finally { release.Set(); }
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
        await UntilAsync(() => !harness.Window.Workspace.IsBusy);
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
        dialog.Close();
    });

    private static async Task UntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready()) await Task.Delay(10, timeout.Token);
    }

    private static Button SelectedCaseRunButton(ProtocolTestWindow window)
    {
        window.UpdateLayout();
        var cases = InjectionCaseRunButtonTests.Cases(window.InjectionExecution!);
        return InjectionCaseRunButtonTests.RowButton(cases, cases.SelectedIndex);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void InternalPreparedStateAndManualCancellationRenderWithoutOfferingASecondRunCommand(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        harness.Window.Show();
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-execution"); Directory.CreateDirectory(output);
        var control = new BmsInjectionManualStart();
        var running = harness.Window.RunInjectionTestsAsync(harness.Request() with
        { SelectedTestIds = new[] { harness.Definition.InjectionSuite!.Tests[0].Id }, ManualStart = control });
        try
        {
            await UntilAsync(() => control.IsReady && harness.Window.InjectionExecution!.PhaseText.Contains(ProtocolTestUi.Text("Injection.Stage.WaitingForStart")));
            Assert.That(SelectedCaseRunButton(harness.Window).IsEnabled, Is.False);
            ProtocolTestWindowTests.Render(harness.Window, english ? 980 : 1420, english ? 650 : 900,
                Path.Combine(output, english ? "prepared-en-980.png" : "prepared-zh-1420.png"));
            Assert.That(harness.Window.InjectionExecution!.PhaseText, Does.Contain(ProtocolTestUi.Text("Injection.Stage.WaitingForStart")));
            Assert.That(harness.Window.InjectionExecution.SelectedReasonText, Is.EqualTo(ProtocolTestUi.Text("Injection.Stage.WaitingForStart")));
            Assert.That(harness.Window.InjectionExecution.StepsHeight, Is.GreaterThan(120));
        }
        finally { harness.Window.Workspace.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
        var dialog = new BmsInjectionCancellationWindow(harness.Window.Workspace);
        try
        {
            await dialog.CancelSelectedAsync();
            ProtocolTestWindowTests.Render(dialog, 680, 420, Path.Combine(output, english ? "cancel-en.png" : "cancel-zh.png"));
            Assert.That(dialog.LastExecution!.Succeeded, Is.True);
            Assert.That(dialog.StatusText, Does.Not.Contain("[Missing:"));
            var cancel = (Button)LogicalTreeHelper.GetChildren((DockPanel)dialog.Content).OfType<StackPanel>().First().Children.OfType<Button>().First();
            Assert.That(cancel.ActualWidth, Is.GreaterThan(30));
            Assert.That(dialog.ParameterBox.ActualWidth, Is.GreaterThan(150));
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void SavedInjectionSuiteHasADesktopExecutionViewAndCanStart() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        Assert.That(harness.Window.FindName("InjectionExecutionTab"), Is.InstanceOf<TabItem>());
        Assert.That(((Button)harness.Window.FindName("RunCaseButton")).IsEnabled, Is.True);
        Assert.That(((Button)harness.Window.FindName("RunCaseButton")).Content, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.Suite")));
        Assert.That(harness.Scenario.SendCallCount, Is.Zero, "Opening the execution view never sends a frame.");
    });

    [TestCase(false)]
    [TestCase(true)]
    public void CompletedExecutionRefreshesTheFinalProgressWithoutWaitingForTheUiTimer(bool selectedOnly) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var progress = (ProgressBar)harness.Window.FindName("RunProgressBar");
        progress.Value = 50;
        var request = harness.Request();
        if (selectedOnly) request = request with { SelectedTestIds = [harness.Definition.InjectionSuite!.Tests[1].Id] };
        var run = await harness.Window.RunInjectionTestsAsync(request).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(run.Execution.Tests.Count, Is.EqualTo(selectedOnly ? 1 : 2));
        Assert.That(progress.Value, Is.EqualTo(100), "The final result must not retain the last timer tick's partial progress.");
        Assert.That(progress.IsIndeterminate, Is.False);
    });

    [TestCase(false)]
    [TestCase(true)]
    public void DesktopRunsTheSuiteAndReopensActualPhysicalEvidence(bool manualRecording) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var workspace = harness.Composition.Workspace;
        if (manualRecording) Assert.That((await workspace.StartRecordingAsync(new(Path.Combine(harness.Root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request()).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(run.Execution.Tests.Count, Is.EqualTo(2));
        Assert.That(run.Execution.Tests.All(test => test.Steps.Count == 2 && test.Response?.Target?.NumericValue == 13), Is.True);
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(4));
        Assert.That(harness.Window.InjectionExecution!.VerdictText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.Passed")));
        Assert.That(((Button)harness.Window.FindName("StopCaseButton")).IsEnabled, Is.False);
        Assert.That(workspace.RecordingSnapshot!.IsRecording, Is.EqualTo(manualRecording));
        await harness.Window.OpenInjectionResultsAsync(run.DirectoryPath);
        Assert.That(harness.Window.InjectionHistory!.VerdictText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.Passed")));
        Assert.That(harness.Window.InjectionHistory.TargetText, Does.Contain("13 V"));
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(4), "Opening history must never replay injection commands.");
    });

    [Test]
    public void StopIsResponsiveAndDoesNotSendCancellationOrTheNextStep() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var progress = (ProgressBar)harness.Window.FindName("RunProgressBar"); progress.Value = 75;
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = harness.Scenario.SendSubmitted!;
        harness.Scenario.SendSubmitted = (send, clock) =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Test send gate timed out.");
            reply(send, clock);
        };
        var running = harness.Window.RunInjectionTestsAsync(harness.Request());
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(harness.Window.Workspace.IsInjectionOperation, Is.True);
            ((Button)harness.Window.FindName("StopCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(30);
            Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
        }
        finally { release.Set(); }
        var result = await running.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(result.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Canceled));
        var final = harness.Window.Workspace.InjectionProgress!.Latest!;
        Assert.That(progress.Value, Is.EqualTo(100d * final.CompletedTests / final.TotalTests));
        Assert.That(progress.Value, Is.LessThan(100), "Stopping before the second case is not a completed suite.");
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1), "Stop must not inject cancellation, restoration or later steps.");
        Assert.That(((Button)harness.Window.FindName("RunCaseButton")).IsEnabled, Is.True);
    });

    [Test]
    public void SourcePreflightFailureKeepsThePreviousDesktopResult() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var historical = await harness.Window.RunInjectionTestsAsync(harness.Request()).WaitAsync(TimeSpan.FromSeconds(8));
        var previous = await harness.Window.RunInjectionTestsAsync(harness.Request()).WaitAsync(TimeSpan.FromSeconds(8));
        await harness.Window.OpenInjectionResultsAsync(historical.DirectoryPath);
        await File.AppendAllTextAsync(harness.Window.Workspace.Document.FilePath!, " ");
        Exception? rejected = null;
        try { await harness.Window.RunInjectionTestsAsync(harness.Request()); }
        catch (Exception error) { rejected = error; }
        Assert.That(rejected, Is.InstanceOf<InvalidDataException>());
        Assert.That(harness.Window.Workspace.LastInjectionRun, Is.SameAs(previous));
        Assert.That(harness.Window.InjectionExecution!.VerdictText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.Passed")));
        Assert.That(harness.Window.InjectionExecution.ResultDirectory, Is.EqualTo(previous.DirectoryPath));
        Assert.That(harness.Window.InjectionHistory!.ResultDirectory, Is.EqualTo(historical.DirectoryPath));
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(8));
    });

    [Test]
    public void RunConfigurationSelectsARunningChannelAndNeverSendsWhileValidating() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var dialog = new BmsInjectionRunConfigurationWindow(harness.Window.Workspace, [harness.Definition.InjectionSuite!.Tests[1].Id]);
        try
        {
            dialog.OutputBox.Text = harness.Root;
            Assert.That(await dialog.ValidateAsync(), Is.True);
            Assert.That(dialog.Request!.ChannelIndex, Is.Zero);
            Assert.That(dialog.Request.SelectedTestIds, Is.EqualTo(new[] { harness.Definition.InjectionSuite.Tests[1].Id }));
            Assert.That(harness.Scenario.SendCallCount, Is.Zero);
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void EffectiveOverridesMatchExecutionImmediateHistoryAndReopenedHistory() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var definition = harness.Window.Workspace.Document.Definition;
        var item = definition.InjectionSuite!.Tests[0];
        item = item with { Response = item.Response! with { Target = item.Response.Target with { Value = TestOperand.Reference("Expected") } } };
        harness.Window.SetDefinition(definition with { Parameters = [new() { Name = "Expected", Type = TestParameterType.Number,
            Unit = "V", DefaultValue = TestOperand.Numeric(99) }], InjectionSuite = definition.InjectionSuite with { Tests = [item] } });
        await harness.Window.LoadDbcAsync(Path.Combine(harness.Root, "input.dbc"));
        await harness.Window.SaveDocumentAsync(Path.Combine(harness.Root, "override.cantest.json"));
        harness.Window.Show(); var start = new BmsInjectionManualStart();
        var running = harness.Window.RunInjectionTestsAsync(harness.Request() with
            { ParameterOverrides = new Dictionary<string, TestOperand> { ["Expected"] = TestOperand.Numeric(13) }, ManualStart = start });
        StoredBmsInjectionRun run;
        try
        {
            await UntilAsync(() => start.IsReady);
            await UntilAsync(() => ExecutionSteps(harness.Window.InjectionExecution!).Items.Cast<object>().Any(row =>
                row.GetType().GetProperty("Value")!.GetValue(row)?.ToString()?.Contains("等于 13") == true));
            var steps = ExecutionSteps(harness.Window.InjectionExecution!); steps.SelectedIndex = steps.Items.Count - 1;
            Assert.That(harness.Window.InjectionExecution!.TargetText, Does.Contain("期望值: 13 V").And.Not.Contain("99"));
            Assert.That(start.RequestStart(), Is.True);
            run = await running.WaitAsync(TimeSpan.FromSeconds(8));
        }
        finally { harness.Window.Workspace.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
        Assert.That(run.Execution.Tests.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(harness.Window.InjectionExecution!.TargetText, Does.Contain("期望值: 13 V").And.Not.Contain("99"));
        Assert.That(harness.Window.InjectionHistory!.TargetText, Does.Contain("期望值: 13 V").And.Not.Contain("99"));
        Assert.That(harness.Window.Workspace.Document.Definition.Parameters.Single().DefaultValue.Number, Is.EqualTo(99));
        await harness.Window.OpenInjectionResultsAsync(run.DirectoryPath);
        Assert.That(harness.Window.InjectionHistory.TargetText, Does.Contain("期望值: 13 V").And.Not.Contain("99"));
    });

    [Test]
    public void SelectedRunPreservesUnselectedAndDisabledStatesAfterReopening() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var definition = harness.Window.Workspace.Document.Definition;
        var tests = definition.InjectionSuite!.Tests.Append(new TestInjectionDefinition { Name = "禁用草稿", Enabled = false }).ToArray();
        harness.Window.SetDefinition(definition with { InjectionSuite = definition.InjectionSuite with { Tests = tests } });
        await harness.Window.LoadDbcAsync(Path.Combine(harness.Root, "input.dbc"));
        await harness.Window.SaveDocumentAsync(Path.Combine(harness.Root, "selection.cantest.json"));
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request() with { SelectedTestIds = [tests[0].Id] });
        string[] Notes(BmsInjectionExecutionView view) => InjectionCaseRunButtonTests.Cases(view).Items.Cast<object>()
            .Select(row => row.GetType().GetProperty("Note")!.GetValue(row)?.ToString() ?? "").ToArray();
        var live = Notes(harness.Window.InjectionExecution!);
        Assert.That(live[1], Is.EqualTo(BmsInjectionPresentation.Text("NotSelected")));
        Assert.That(live[2], Is.EqualTo(BmsInjectionPresentation.Text("DisabledNote")));
        var cases = InjectionCaseRunButtonTests.Cases(harness.Window.InjectionExecution!); cases.SelectedIndex = 1;
        harness.Window.InjectionExecution!.SetRunAvailability(true);
        Assert.That(cases.Items[1].GetType().GetProperty("RunEnabled")!.GetValue(cases.Items[1]), Is.EqualTo(true));
        await harness.Window.OpenInjectionResultsAsync(run.DirectoryPath);
        Assert.That(Notes(harness.Window.InjectionHistory!), Is.EqualTo(live));
    });

    [Test]
    public void SelectedRunDoesNotExecuteOtherCases() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var selected = harness.Definition.InjectionSuite!.Tests[1].Id;
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request() with { SelectedTestIds = new[] { selected } });
        Assert.That(run.Execution.Tests.Select(test => test.TestId), Is.EqualTo(new[] { selected }));
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(2));
        Assert.That(harness.Window.Workspace.InjectionProgress!.Latest!.CompletedTests, Is.EqualTo(1));
        Assert.That(harness.Window.Workspace.InjectionProgress.Latest.Stage, Is.EqualTo(BmsInjectionRunStage.Finished));
    });

    [Test]
    public void IncompleteHistoryIsNotPresentedAsSuccessfullySaved() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request());
        File.Delete(Path.Combine(run.DirectoryPath, "injection-completion.json"));
        await harness.Window.OpenInjectionResultsAsync(run.DirectoryPath);
        Assert.That(harness.Window.FindName("RunInjectionSelectionButton"), Is.Null);
        harness.Window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var historyCases = InjectionCaseRunButtonTests.Cases(harness.Window.InjectionHistory!);
        Assert.That(InjectionCaseRunButtonTests.RowButton(historyCases, 0).Visibility, Is.EqualTo(Visibility.Collapsed),
            "A historical selection must not execute the current document's different selection.");
        Assert.That(harness.Window.InjectionHistory!.VerdictText, Is.EqualTo(BmsInjectionPresentation.Text("Faulted")));
        Assert.That(harness.Window.InjectionHistory.ResultDirectory, Is.EqualTo(run.DirectoryPath));
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(4));
    });

    [Test]
    public void PreparationFailureShowsItsActualReasonAndNeverSendsFormalInjection() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var item = harness.Definition.InjectionSuite!.Tests[0];
        var definition = harness.Definition with { InjectionSuite = harness.Definition.InjectionSuite with
        { Tests = new[] { item with { PreparationTimeoutMilliseconds = TestOperand.Numeric(50),
            PreparationConditions = new[] { item.Response!.Target with { Value = TestOperand.Numeric(99) } } } } } };
        harness.Window.SetDefinition(definition);
        await harness.Window.LoadDbcAsync(Path.Combine(harness.Root, "input.dbc"));
        await harness.Window.SaveDocumentAsync(Path.Combine(harness.Root, "preparation.cantest.json"));
        var result = await harness.Window.RunInjectionTestsAsync(harness.Request());
        Assert.That(result.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.PreparationFailed));
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
        Assert.That(harness.Window.InjectionExecution!.SelectedStepKind, Is.EqualTo("PreparationCheck"));
        Assert.That(harness.Window.InjectionExecution!.TechnicalText, Does.Contain("INJECTION_PREPARATION_NOT_SATISFIED"));
        Assert.That(harness.Window.InjectionExecution.TargetText, Does.Contain("99"));
        Assert.That(harness.Window.InjectionExecution.TargetText, Does.Contain("13"), "Show physical value, not raw 5.");
        Assert.That(result.Execution.Tests[0].PreparationChecks.Single().State, Is.EqualTo(BmsInjectionPreparationState.Mismatched));
        await harness.Window.OpenInjectionResultsAsync(result.DirectoryPath);
        Assert.That(harness.Window.InjectionHistory!.SelectedStepKind, Is.EqualTo("PreparationCheck"));
        Assert.That(harness.Window.InjectionHistory!.TechnicalText, Does.Contain("INJECTION_PREPARATION_NOT_SATISFIED"));
        Assert.That(harness.Window.InjectionHistory.TargetText, Does.Contain("13"));
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-preparation"); Directory.CreateDirectory(output);
        ProtocolTestWindowTests.Render(harness.Window, 1420, 900, Path.Combine(output, "preparation-failed.png"));
    });

    [Test]
    public void AFinalizedBusinessViolationIsRedAndLanguageChangePreservesItsEvidence() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var actual = await harness.Window.RunInjectionTestsAsync(harness.Request());
        var first = actual.Execution.Tests[0];
        var violated = first with { Response = first.Response! with { State = BmsInjectionResponseState.Violation } };
        var result = actual with { Execution = actual.Execution with { Tests = new[] { violated, actual.Execution.Tests[1] } } };
        harness.Window.InjectionExecution!.Refresh(null, result);
        Assert.That(harness.Window.InjectionExecution.VerdictText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.Failed")));
        Assert.That(harness.Window.InjectionExecution.VerdictBrush, Is.EqualTo(System.Windows.Media.Brushes.Firebrick));
        ProtocolTestWindowTests.LoadStylesAndLanguage(true);
        harness.Window.InjectionExecution.RefreshLanguage();
        Assert.That(harness.Window.InjectionExecution.VerdictText, Is.EqualTo("Failed"));
        Assert.That(harness.Window.InjectionExecution.TargetText, Does.Contain("Actual value: 13 V"));
    });

    [Test]
    public void APostVerdictContextFaultDoesNotReplaceTheBusinessResponseVerdict() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var actual = await harness.Window.RunInjectionTestsAsync(harness.Request());
        var first = actual.Execution.Tests[0];
        var failed = first with { End = BmsInjectionSuiteEnd.ObservationFailed, Code = "INJECTION_SOURCE_UNAVAILABLE",
            Response = first.Response! with { ContextError = "INJECTION_SOURCE_UNAVAILABLE" } };
        var result = actual with { Execution = actual.Execution with { End = BmsInjectionSuiteEnd.ObservationFailed, Tests = new[] { failed } } };
        harness.Window.InjectionExecution!.SetDefinition(harness.Definition);
        harness.Window.InjectionExecution.Refresh(null, result);
        Assert.That(harness.Window.InjectionExecution.VerdictText, Is.EqualTo(BmsInjectionPresentation.Text("Faulted")));
        Assert.That(harness.Window.InjectionExecution.ResponseText, Is.EqualTo(ProtocolTestUi.Text("Injection.Run.Passed")));
        Assert.That(harness.Window.InjectionExecution.TechnicalText, Does.Contain("INJECTION_SOURCE_UNAVAILABLE"));
        Assert.That(harness.Window.InjectionExecution.TargetText, Does.Not.Contain("[Missing:"));
    });

    [TestCase(false, 1420, 900)]
    [TestCase(true, 980, 650)]
    public void ExecutionAndHistoryRenderInTheDesktopWindow(bool english, int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request()).WaitAsync(TimeSpan.FromSeconds(8));
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-execution"); Directory.CreateDirectory(output);
        var suffix = english ? "en-980" : "zh-1420";
        ProtocolTestWindowTests.Render(harness.Window, width, height, Path.Combine(output, "execution-" + suffix + ".png"));
        Assert.That(harness.Window.InjectionExecution!.StepsHeight, Is.GreaterThan(120));
        await harness.Window.OpenInjectionResultsAsync(run.DirectoryPath);
        ProtocolTestWindowTests.Render(harness.Window, width, height, Path.Combine(output, "history-" + suffix + ".png"));
        Assert.That(harness.Window.InjectionHistory!.StepsHeight, Is.GreaterThan(120));
    });

    [Test]
    public void RejectingLegacyInputsPreservesTheDisplayedInjectionRunAndHistory() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await Harness.CreateAsync();
        var window = harness.Window;
        var run = await window.RunInjectionTestsAsync(harness.Request());
        await window.OpenInjectionResultsAsync(run.DirectoryPath);
        var definition = window.Workspace.Document.Definition;
        var history = window.InjectionHistory;
        var verdict = history!.VerdictText;
        var old = Path.Combine(harness.Root, "standalone.cantest.json");
        await new TestCaseFileStore().SaveAsync(old, new() { Name = "Old standalone case" });
        try { await window.OpenCaseFileAsync(old); Assert.Fail("Legacy open must be rejected."); }
        catch (InvalidDataException exception) { Assert.That(exception.Message, Is.EqualTo(ProtocolTestUi.Text("Injection.LegacyUnsupported"))); }
        var revision = new TestCaseRevision(Guid.NewGuid(), old, old, 1, DateTimeOffset.UtcNow,
            null, "", new() { Name = "Old standalone draft" });
        try { await window.RestoreRevisionAsync(revision, true); Assert.Fail("Legacy recovery must be rejected."); }
        catch (InvalidDataException exception) { Assert.That(exception.Message, Is.EqualTo(ProtocolTestUi.Text("Injection.LegacyUnsupported"))); }
        await window.OpenResultsAsync(harness.Root);
        await window.ImportDroppedFilesAsync(new[] { old });
        Assert.That(window.Workspace.Document.Definition, Is.SameAs(definition));
        Assert.That(window.Workspace.LastInjectionRun, Is.SameAs(run));
        Assert.That(window.Workspace.OpenedInjectionRun!.DirectoryPath, Is.EqualTo(run.DirectoryPath));
        Assert.That(window.InjectionHistory, Is.SameAs(history));
        Assert.That(history.VerdictText, Is.EqualTo(verdict));
        Assert.That(((TabControl)window.FindName("WorkspaceTabs")).SelectedItem,
            Is.SameAs(window.FindName("InjectionHistoryTab")));
        Assert.That(File.Exists(old), Is.True);
    });

    internal sealed class Harness : IAsyncDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "m26-window-run-" + Guid.NewGuid().ToString("N"));
        internal OnlineCanCompositionRoot Composition { get; private set; } = null!;
        internal VirtualDeviceScenario Scenario { get; private set; } = null!;
        internal ProtocolTestWindow Window { get; private set; } = null!;
        internal TestCaseDefinition Definition { get; private set; } = null!;
        internal BmsInjectionRunRequest Request()
        {
            var output = Path.Combine(Root, "result-" + Guid.NewGuid().ToString("N"));
            return new(Definition, Window.Workspace.DbcPath!, output, Composition.Workspace.ActiveSession!.SessionId, 0)
            { RecordingOptions = new(Path.Combine(output, "evidence.asc"), MinimumFreeBytes: 0) };
        }
        internal static async Task<Harness> CreateAsync()
        {
            ProtocolTestWindowTests.LoadStylesAndLanguage(false);
            var result = new Harness(); Directory.CreateDirectory(result.Root);
            var dbc = Path.Combine(result.Root, "input.dbc");
            await File.WriteAllTextAsync(dbc, "BO_ 256 Status: 1 ECU\n SG_ Fault : 0|8@1+ (2,3) [0|513] \"V\" ECU\n");
            var caps = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
                new HashSet<CanChannelMode> { CanChannelMode.Normal }, CanBitrateCapabilities.Fixed([500_000]),
                CanDeviceTimestampCapability.CreateCounter(true, false, 1, 1000, 32,
                    CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen));
            result.Scenario = new("m26-window", caps);
            result.Composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(result.Scenario)], clock: result.Scenario.Clock);
            var online = result.Composition.Workspace;
            Assert.That((await online.ConnectAsync((await online.EnumerateAsync()).Single())).Succeeded, Is.True);
            Assert.That((await online.ConfigureAndStartChannelAsync(new(0, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal))).Succeeded, Is.True);
            TestInjectionDefinition Item(string name)
            {
                var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
                return new() { Name = name, Preparation = [step with { Id = Guid.NewGuid(), Value = new() { PhysicalValue = 3.6m } }],
                    Steps = [step], Response = new() { TriggerStepId = step.Id, ResponseMilliseconds = TestOperand.Numeric(100),
                        Target = new() { Signal = new(256, CanFrameFormat.Standard, null, "Status", "Fault", "V"), Value = TestOperand.Numeric(13) } } };
            }
            result.Definition = new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Undervoltage suite", InjectionSuite = new() { Tests = [Item("First"), Item("Second")] } };
            result.Window = new(new(onlineWorkspace: online));
            result.Window.SetDefinition(result.Definition);
            await result.Window.LoadDbcAsync(dbc);
            await result.Window.SaveDocumentAsync(Path.Combine(result.Root, "case.cantest.json"));
            result.Definition = result.Window.Workspace.Document.Definition;
            result.Scenario.SendSubmitted = (send, _) =>
            {
                var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
                result.Scenario.EnqueueReceiveBatch(0,
                    [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [5]).WithDeviceTimestamp(0),
                        CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
            };
            return result;
        }
        public async ValueTask DisposeAsync()
        {
            await Window.DisposeForTestsAsync(); Window.Close(); await Composition.DisposeAsync(); Directory.Delete(Root, true);
        }
    }
}
