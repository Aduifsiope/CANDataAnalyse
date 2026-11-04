using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class OnlineProtocolWindowTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void RealWindowShowsLiveProblemsWithoutAnAscAndStopsOnlyItsOwnRecording(bool manual)
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        if (manual) Assert.That((await input.Workspace.StartRecordingAsync(input.Options("manual.asc"))).Succeeded, Is.True);
        var window = input.Window;
        window.Show();
        Assert.That(((Button)window.FindName("SelectLogButton")).Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(((Border)window.FindName("InputNotice")).Visibility, Is.EqualTo(Visibility.Collapsed));
        var running = window.RunOnlineTestsAsync(input.Request());
        await input.Model.OnlineStarted;
        input.Scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 5), Frame(110, 1, 0), Frame(120, 0, 5), Frame(130, 1, 5), Frame(140, 0, 5)]);
        await Until(() => window.DisplayedAssertions.Count == 2);
        Assert.That(((TextBlock)window.FindName("OnlineSourceText")).Text, Does.Contain("M25 software CAN / CAN1"));
        Assert.That(((TextBlock)window.FindName("RunVerdictText")).Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(((DataGrid)window.FindName("SummaryGrid")).Items.Count, Is.EqualTo(1));
        Assert.That(((Button)window.FindName("SaveCaseButton")).IsEnabled, Is.False);
        Assert.That(((ComboBox)window.FindName("ResultStateBox")).IsEnabled, Is.True);
        Assert.That(Grid.GetColumnSpan((DataGrid)window.FindName("InstanceGrid")), Is.EqualTo(3));
        Assert.That(running.IsCompleted, Is.False);
        ((ComboBox)window.FindName("ResultStateBox")).SelectedIndex = 2;
        await Until(() => window.DisplayedAssertions.Count == 1 && window.DisplayedAssertions[0].Verdict == ProtocolAssertionVerdict.Violation);
        if (!manual)
        {
            LocalizationRuntime.ChangeLanguage(AppLanguage.English);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.That(((TextBlock)window.FindName("RunVerdictText")).Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(((ComboBox)window.FindName("ResultStateBox")).SelectedIndex, Is.EqualTo(2));
            LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese);
            var path = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m25-phase-3"); Directory.CreateDirectory(path);
            ProtocolTestWindowTests.Render(window, 1420, 900, Path.Combine(path, "online-running-zh.png"));
        }
        ((Button)window.FindName("StopCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var saved = await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(saved.IsFinalized, Is.True);
        Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
        Assert.That(saved.Summary.Rules.Single().Violations, Is.EqualTo(1));
        Assert.That(saved.Summary.Rules.Single().Passed, Is.EqualTo(1));
        Assert.That(window.DisplayedAssertions, Has.Count.EqualTo(2));
        Assert.That(((TextBlock)window.FindName("RunVerdictText")).Foreground, Is.EqualTo(Brushes.Firebrick));
        Assert.That(Grid.GetColumnSpan((DataGrid)window.FindName("InstanceGrid")), Is.EqualTo(1));
        Assert.That(((Button)window.FindName("ViewSourceButton")).IsEnabled, Is.True);
        Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)window.FindName("EvidenceText")),
            Does.Contain(ProtocolTestUi.Format("Test.Online.FrameSequence", 2)).And.Not.Contain(".asc : 0"));
        Assert.That(input.Workspace.RecordingSnapshot!.IsRecording, Is.EqualTo(manual));
        Assert.That(input.Workspace.ActiveSession!.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
        Assert.That(input.Scenario.SendCallCount, Is.Zero);
    });

    [TestCase(false)]
    [TestCase(true)]
    public void ConfigurationFreezesRuleSelectionRejectsExtremeTimesAndFitsASmallWindow(bool english)
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        LocalizationRuntime.ChangeLanguage(english ? AppLanguage.English : AppLanguage.SimplifiedChinese);
        var definition = input.Model.Document.Definition;
        var other = definition.Rules[0] with { Id = Guid.NewGuid(), Name = "Second rule" };
        definition = definition with { Rules = [definition.Rules[0], other] };
        var dialog = new ProtocolRunConfigurationWindow(definition, input.Model.Signals, Path.Combine(input.Root, "runs"),
            input.Model.Database!, input.Model.DbcHash!, new(input.Workspace, input.Model.DbcPath!)) { Width = 520, Height = 600 };
        try
        {
            dialog.Show();
            Assert.That(dialog.OnlineChannelBox.Items.Count, Is.EqualTo(1));
            dialog.SelectOnlineRules([]);
            Assert.That(await dialog.ValidateConfigurationAsync(), Is.False);
            Assert.That(dialog.Issues.Single().Code, Is.EqualTo("ONLINE_RULE_SELECTION_REQUIRED"));
            dialog.SelectOnlineRules([other.Id]);
            dialog.NoFramesBox.Text = "1e300";
            Assert.That(await dialog.ValidateConfigurationAsync(), Is.False);
            Assert.That(dialog.OnlineRequest, Is.Null);
            dialog.NoFramesBox.Text = "5"; dialog.DurationBox.IsChecked = true; dialog.DurationSecondsBox.Text = "60";
            dialog.EvidenceBeforeBox.Text = "0";
            Assert.That(await dialog.ValidateConfigurationAsync(), Is.True);
            Assert.That(dialog.OnlineRequest!.SelectedRuleIds, Is.EqualTo(new[] { other.Id }));
            Assert.That(dialog.OnlineRequest.ChannelIndex, Is.Zero);
            Assert.That(dialog.OnlineRequest.MaximumDuration, Is.EqualTo(TimeSpan.FromMinutes(1)));
            Assert.That(dialog.OnlineRequest.EvidenceBeforeMilliseconds, Is.Zero);
            Assert.That(dialog.OnlineRequest.EvidenceAfterMilliseconds, Is.EqualTo(5000));
            dialog.OnlineChannelBox.BringIntoView();
            await dialog.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var path = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m25-phase-3"); Directory.CreateDirectory(path);
            ProtocolTestWindowTests.Render(dialog, 520, 600, Path.Combine(path, english ? "configuration-en-520.png" : "configuration-zh-520.png"));
            Assert.That(dialog.OnlineChannelBox.ActualWidth, Is.GreaterThan(250));
            Assert.That(dialog.NoFramesBox.TranslatePoint(new(dialog.NoFramesBox.ActualWidth, 0), dialog).X,
                Is.LessThanOrEqualTo(dialog.ActualWidth - 16));
        }
        finally { dialog.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    [Test]
    public void ToolbarStartUsesTheModalConfigurationAndToolbarStopSavesTheRealResult()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync(); var window = input.Window;
        var rule = input.Model.Document.Definition.Rules[0];
        window.SetDefinition(input.Model.Document.Definition with { Rules = [rule, rule with { Id = Guid.NewGuid(), Name = "Unselected rule" }] });
        await window.LoadDbcAsync(Path.Combine(input.Root, "input.dbc")); await window.SaveDocumentAsync(Path.Combine(input.Root, "case.cantest.json"));
        window.Show();
        var configure = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background, (_, _) => { }, window.Dispatcher);
        configure.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<ProtocolRunConfigurationWindow>().SingleOrDefault();
            if (dialog is null) return;
            configure.Stop(); dialog.NoFramesBox.Text = "30"; dialog.SelectOnlineRules([rule.Id]);
            ((DockPanel)dialog.Content).Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        configure.Start();
        try
        {
            ((Button)window.FindName("RunCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => input.Model.OnlineRun is not null);
            input.Scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 5), Frame(110, 1, 5), Frame(120, 0, 5)]);
            await Until(() => window.DisplayedAssertions.Count == 1);
            ((Button)window.FindName("StopCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => input.Model.LastRun is not null && !input.Model.IsBusy && ((Button)window.FindName("RunCaseButton")).IsEnabled);
            Assert.That(input.Model.LastRun!.IsFinalized, Is.True);
            Assert.That(input.Model.LastRun.Summary.Rules.Single().Passed, Is.EqualTo(1));
            Assert.That(input.Model.Results!.Definition.Rules.Count(r => r.Enabled), Is.EqualTo(1));
            Assert.That(input.Model.LogPath, Is.Null);
            Assert.That(input.Workspace.ActiveSession!.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
        }
        finally { configure.Stop(); }
    });

    [Test]
    public void SourcePreflightRejectionKeepsThePreviousVerifiedOnlineResultsAndTheirView()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var first = input.Window.RunOnlineTestsAsync(input.Request());
        Assert.That(await input.Model.OnlineStarted, Is.True);
        input.Scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 5), Frame(110, 1, 5), Frame(120, 0, 5)]);
        await Until(() => input.Window.DisplayedAssertions.Count == 1);
        input.Model.Cancel(); var saved = await first;
        var reader = input.Model.Results;
        var verdict = ((TextBlock)input.Window.FindName("RunVerdictText")).Text;
        await File.AppendAllTextAsync(input.Model.Document.FilePath!, " ");
        try
        {
            await input.Window.RunOnlineTestsAsync(input.Request() with { ResultDirectory = Path.Combine(input.Root, "rejected") });
            Assert.Fail("The changed source case must be rejected.");
        }
        catch (InvalidDataException error) { Assert.That(error.Message, Is.EqualTo("TEST_SOURCE_CASE_CHANGED")); }
        Assert.That(input.Model.Results, Is.SameAs(reader));
        Assert.That(input.Model.LastRun!.Summary.RunId, Is.EqualTo(saved.Summary.RunId));
        Assert.That(((TextBlock)input.Window.FindName("RunVerdictText")).Text, Is.EqualTo(verdict));
        Assert.That((await reader!.ReadAssertionsPageAsync(0, 10)).Entries, Has.Count.EqualTo(1));
        Assert.That(((Border)input.Window.FindName("InputNotice")).Visibility, Is.EqualTo(Visibility.Visible));
    });

    [Test]
    public void ChannelFailureShowsAnInlineErrorAndFinalizesPendingChecksAsIndeterminate()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var rule = input.Model.Document.Definition.Rules[0] with { AssertionMode = TestAssertionMode.TimedResponse,
            ResponseMilliseconds = TestOperand.Numeric(100), ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue,
            RetriggerPolicy = TestRetriggerPolicy.Independent };
        input.Window.SetDefinition(input.Model.Document.Definition with { Rules = [rule] });
        await input.Window.LoadDbcAsync(Path.Combine(input.Root, "input.dbc")); await input.Window.SaveDocumentAsync(Path.Combine(input.Root, "case.cantest.json"));
        var running = input.Window.RunOnlineTestsAsync(input.Request());
        Assert.That(await input.Model.OnlineStarted, Is.True);
        input.Scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 0), Frame(110, 1, 0)]);
        await Until(() => input.Model.OnlineRun!.GetSnapshot().Execution!.Rules.Single().PendingCount == 1);
        input.Scenario.FaultChannel(0);
        var saved = await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(saved.IsFinalized, Is.True);
        Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(saved.Summary.Rules.Single().Indeterminate, Is.EqualTo(1));
        Assert.That(((Border)input.Window.FindName("InputNotice")).Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(((TextBlock)input.Window.FindName("ProgressText")).Foreground, Is.EqualTo(Brushes.Firebrick));
        Assert.That(((Button)input.Window.FindName("RunCaseButton")).IsEnabled, Is.True);
    });

    [Test]
    public void DisposingTheWindowDuringReceptionStopsTheTestButPreservesManualRecording()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        Assert.That((await input.Workspace.StartRecordingAsync(input.Options("manual.asc"))).Succeeded, Is.True);
        var running = input.Window.RunOnlineTestsAsync(input.Request());
        Assert.That(await input.Model.OnlineStarted, Is.True);
        input.Scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 5), Frame(110, 1, 5)]);
        await Until(() => input.Model.OnlineRun!.GetSnapshot().Execution!.AcceptedRecords == 2);
        await input.Window.DisposeForTestsAsync();
        var saved = await running;
        Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(input.Workspace.RecordingSnapshot!.IsRecording, Is.True);
        Assert.That(input.Workspace.ActiveSession!.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
    });

    [Test]
    public void StopButtonCancelsPreparationBeforeAnyTestRecordingIsCreated()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var files = new BlockedResultFiles();
        await using var input = await Input.CreateAsync(files);
        var running = input.Window.RunOnlineTestsAsync(input.Request());
        try
        {
            await files.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var stop = (Button)input.Window.FindName("StopCaseButton");
            Assert.That(stop.IsEnabled, Is.True);
            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.That(input.Model.IsBusy, Is.True);
        }
        finally { files.Release.Set(); }
        try { await running; Assert.Fail("Preparation must be canceled."); }
        catch (OperationCanceledException) { }
        Assert.That(input.Model.IsBusy, Is.False);
        Assert.That(input.Workspace.RecordingSnapshot, Is.Null);
        Assert.That(input.Workspace.ActiveSession!.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
    });

    [Test]
    public void ReceiveBurstsKeepDispatcherResponsiveAndPreserveTheCurrentResultPageSelection()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync(); input.Window.Show();
        var running = input.Window.RunOnlineTestsAsync(input.Request());
        Assert.That(await input.Model.OnlineStarted, Is.True);
        input.Scenario.EnqueueReceiveBatch(0, Enumerable.Range(0, 1000).Select(i => Frame((ulong)(100 + i), (byte)(i % 2), 5)));
        await Until(() => input.Window.DisplayedAssertions.Count == 100 && input.Model.OnlineRun!.GetSnapshot().Execution!.AcceptedRecords == 1000);
        var grid = (DataGrid)input.Window.FindName("InstanceGrid");
        var firstPage = grid.ItemsSource; grid.SelectedIndex = 50;
        input.Scenario.EnqueueReceiveBatch(0, Enumerable.Range(1000, 3000).Select(i => Frame((ulong)(100 + i), (byte)(i % 2), 5)));
        await input.Window.Dispatcher.InvokeAsync(() => Assert.That(grid.IsEnabled, Is.True), DispatcherPriority.Input)
            .Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Until(() => ((TextBlock)input.Window.FindName("PageText")).Text == ProtocolTestUi.Format("Test.PageRange", 1, 100, 2000));
        Assert.That(grid.ItemsSource, Is.SameAs(firstPage));
        Assert.That(grid.SelectedIndex, Is.EqualTo(50));
        Assert.That(input.Model.OnlineRun!.GetSnapshot().Execution!.AcceptedRecords, Is.EqualTo(4000));
        input.Model.Cancel(); var saved = await running;
        Assert.That(saved.IsFinalized, Is.True);
        Assert.That(saved.Summary.Rules.Single().Passed, Is.EqualTo(2000));
        Assert.That(input.Scenario.SendCallCount, Is.Zero);
    }, TimeSpan.FromSeconds(40));

    [Test]
    public void SwitchingModesPreservesTheOfflineLogAndShowsAnActionableMissingSourceNotice()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow();
        try
        {
            window.SetInput(Path.Combine(Path.GetTempPath(), "kept-offline.asc"));
            ((RadioButton)window.FindName("OnlineModeButton")).IsChecked = true;
            var notice = ((TextBlock)window.FindName("InputNoticeText")).Text;
            Assert.That(notice, Does.Contain(ProtocolTestUi.Text("Test.Online.SourceRequired")));
            Assert.That(notice, Does.Not.Contain(ProtocolTestUi.Text("Test.Input.LogRequired")));
            Assert.That(window.Workspace.LogPath, Does.EndWith("kept-offline.asc"));
            ((RadioButton)window.FindName("OfflineModeButton")).IsChecked = true;
            Assert.That(((TextBlock)window.FindName("LogText")).Text, Is.EqualTo("kept-offline.asc"));
            Assert.That(((Button)window.FindName("SelectLogButton")).Visibility, Is.EqualTo(Visibility.Visible));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    private static CanDeviceFrame Frame(ulong raw, byte a, byte b) =>
        CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [a, b], raw);
    internal static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed record Input(string Root, VirtualDeviceScenario Scenario, OnlineCanCompositionRoot Composition,
        ProtocolTestWorkspaceModel Model, ProtocolTestWindow Window) : IAsyncDisposable
    {
        public OnlineCanWorkspaceService Workspace => Composition.Workspace;
        public OnlineAscRecordingOptions Options(string name) => new(Path.Combine(Root, name), MinimumFreeBytes: 0);
        public OnlineProtocolTestRequest Request() => new(Model.Document.Definition, Model.DbcPath!, Path.Combine(Root, "result"),
            Workspace.ActiveSession!.SessionId, 0) { NoFramesTimeout = TimeSpan.FromSeconds(30), RecordingOptions = Options("test.asc") };
        public static async Task<Input> CreateAsync(IProtocolResultFileFactory? resultFiles = null)
        {
            ProtocolTestWindowTests.LoadStylesAndLanguage(false);
            var root = Path.Combine(Path.GetTempPath(), "m25-live-window-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            var dbc = Path.Combine(root, "input.dbc");
            await File.WriteAllTextAsync(dbc, "BO_ 256 Control: 2 ECU\n SG_ A : 0|8@1+ (1,0) [0|1] \"\" ECU\n SG_ B : 8|8@1+ (2,3) [3|513] \"V\" ECU\n");
            var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
                new HashSet<CanChannelMode> { CanChannelMode.Normal }, CanBitrateCapabilities.Fixed([500_000]),
                CanDeviceTimestampCapability.CreateCounter(true, false, 1, 1000, 32,
                    CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen));
            var scenario = new VirtualDeviceScenario("M25 software CAN", capabilities);
            var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], clock: scenario.Clock);
            var workspace = composition.Workspace;
            Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
            Assert.That((await workspace.ConfigureAndStartChannelAsync(new(0, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal))).Succeeded, Is.True);
            var model = new ProtocolTestWorkspaceModel(resultFiles: resultFiles, onlineWorkspace: workspace);
            var window = new ProtocolTestWindow(model);
            window.SetDefinition(new() { Name = "Live battery check", Rules = [new()
            {
                Name = "Pack voltage", Trigger = new() { Signal = new(256, CanFrameFormat.Standard, null, "Control", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(256, CanFrameFormat.Standard, null, "Control", "B", "V"), Value = TestOperand.Numeric(13) }
            }] });
            await window.LoadDbcAsync(dbc); await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json"));
            ((RadioButton)window.FindName("OnlineModeButton")).IsChecked = true;
            return new(root, scenario, composition, model, window);
        }
        public async ValueTask DisposeAsync()
        {
            await Window.DisposeForTestsAsync(); Window.Close();
            await Composition.DisposeAsync(); Directory.Delete(Root, true);
        }
    }

    private sealed class BlockedResultFiles : IProtocolResultFileFactory, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public Stream CreateNew(string path)
        {
            Entered.TrySetResult();
            if (!Release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        }
        public void Dispose() => Release.Dispose();
    }
}
