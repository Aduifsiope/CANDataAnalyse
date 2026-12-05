using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.IO;
using System.Windows.Threading;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.Tests.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("Exercises the actual workbench with virtual devices only.")]
public sealed class WorkbenchInjectionPageTests
{
    [Test]
    public void InjectionNavigationEmbedsAndReusesTheEditorWithoutOpeningABusinessWindow() => Run(async (app, main) =>
    {
        Click(main, "ProtocolTestButton"); var page = Page(main);
        Assert.That(Window.GetWindow(page), Is.SameAs(main));
        Assert.That(app.Windows.OfType<ProtocolTestWindow>(), Is.Empty);
        var model = (ProtocolTestWorkspaceModel)page.GetType().GetProperty("Workspace", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        var name = (TextBox)page.FindName("CaseNameBox"); name.Text = "保留未保存编辑";
        var tabs = (TabControl)page.FindName("WorkspaceTabs"); tabs.SelectedItem = page.FindName("RulesTab");
        var editor = page.NativeAuthoring!;
        Assert.That(editor, Is.Not.Null);
        editor.Stages.SelectedIndex = 2;
        for (var i = 0; i < 30; i++)
        {
            Click(main, "OnlineCanButton"); Click(main, "CurveWorkspaceButton"); Click(main, "ProtocolTestButton");
        }
        Assert.That(Page(main), Is.SameAs(page));
        Assert.That(name.Text, Is.EqualTo("保留未保存编辑"));
        Assert.That(model.Document.IsDirty, Is.True);
        Assert.That(page.NativeAuthoring, Is.SameAs(editor));
        Assert.That(editor.Stages.SelectedIndex, Is.EqualTo(2));
        Assert.That(tabs.SelectedItem, Is.SameAs(page.FindName("RulesTab")));
        var design = (TabControl)page.FindName("DesignTabs");
        foreach (var (tab, panel) in new (string, FrameworkElement)[]
        {
            ("InjectionParametersTab", page.NativeInjectionParameters!),
            ("ParametersTab", page.NativeBusinessParameters!),
            ("InjectionAuthoringTab", editor)
        })
        {
            design.SelectedItem = page.FindName(tab);
            main.UpdateLayout();
            Assert.That(panel.IsVisible, Is.True, tab);
            Assert.That(panel.ActualHeight, Is.GreaterThan(100), tab);
        }
        Assert.That(app.Windows.OfType<ProtocolTestWindow>(), Is.Empty);
        main.WindowState = WindowState.Minimized;
        Assert.That(Timer(page).IsEnabled, Is.False);
        main.WindowState = WindowState.Normal;
        Assert.That(Timer(page).IsEnabled, Is.True);
        await Task.CompletedTask;
    });

    [TestCase(980, 650)]
    [TestCase(1440, 880)]
    public void InjectionPageFitsTheShellAndItsHelpBelongsToTheShell(int width, int height) => Run(async (app, main) =>
    {
        main.Width = width; main.Height = height; Click(main, "ProtocolTestButton"); var page = Page(main);
        ((Button)page.FindName("ProtocolHelpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var help = main.OwnedWindows.OfType<Window>().Single();
        Assert.That(help.Owner, Is.SameAs(main)); help.Close();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.That(((TabControl)page.FindName("WorkspaceTabs")).ActualHeight, Is.GreaterThan(180));
        var output = System.IO.Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "workbench-p3");
        System.IO.Directory.CreateDirectory(output);
        var content = (FrameworkElement)main.Content;
        ProtocolTestWindowTests.Render(main, (int)content.ActualWidth, (int)content.ActualHeight, System.IO.Path.Combine(output, $"injection-{width}.png"));
    });

    [TestCase(false)]
    [TestCase(true)]
    public void RunningSuiteContinuesAcrossAllPagesAndHistoryReopensWithoutResending(bool manualRecording) => RunDevice(async (app, main, workspace, scenario) =>
    {
        Click(main, "ProtocolTestButton"); var page = Page(main);
        var root = Path.Combine(Path.GetTempPath(), "workbench-injection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<StoredBmsInjectionRun>? running = null;
        try
        {
            await ConfigureCase(page, root, twoCases: true);
            if (manualRecording) Assert.That((await workspace.StartRecordingAsync(new(Path.Combine(root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
            var submissions = 0;
            var wireValues = new System.Collections.Concurrent.ConcurrentQueue<uint>();
            scenario.SendSubmitted = (send, _) =>
            {
                wireValues.Enqueue(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(send.Frame.Data.ToArray().AsSpan(2, 4)));
                if (Interlocked.Increment(ref submissions) == 1)
                {
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Virtual SDK gate was not released.");
                }
                Reply(scenario, send);
            };
            var definition = page.Workspace.Document.Definition;
            running = page.RunInjectionTestsAsync(Request(page, root, workspace));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Click(main, "OnlineCanButton");
            Assert.That(((Button)main.FindName("SendOnceButton")).IsEnabled, Is.False, "Embedding must retain injection ownership of sending.");
            Assert.That(workspace.IsInjectionChannelReserved(0), Is.True);
            var denied = await workspace.ActiveSession!.SendAsync(new(0, CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, [1])));
            Assert.That(denied.Error!.Code, Is.EqualTo(CanDataAnalyse.Devices.Errors.CanDeviceErrorCode.DeviceBusy));
            Click(main, "CurveWorkspaceButton");
            Assert.That(page.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(Timer(page).IsEnabled, Is.False);
            Assert.That(page.Workspace.Document.Definition, Is.SameAs(definition));
            await Wait(() => ((TextBlock)main.FindName("GlobalTestText")).Text.Contains("运行中"));
            Assert.That(scenario.SendCallCount, Is.EqualTo(1));
            release.Set();
            var saved = await running.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.That(saved.IsFinalized, Is.True, saved.ErrorCode);
            Assert.That(saved.Execution.Tests.Count, Is.EqualTo(2));
            Assert.That(saved.Execution.Tests.All(item => item.Response?.State == BmsInjectionResponseState.Passed && item.Response.Target?.NumericValue == 13), Is.True);
            Assert.That(scenario.SendCallCount, Is.EqualTo(4));
            Assert.That(wireValues, Is.EqualTo(new uint[] { 3600, 2000, 3600, 2000 }), "Cell-voltage wire values must be millivolts.");
            Assert.That(workspace.IsInjectionChannelReserved(0), Is.False);
            Assert.That(workspace.RecordingSnapshot!.IsRecording, Is.EqualTo(manualRecording));
            Click(main, "ProtocolTestButton");
            Assert.That(Page(main), Is.SameAs(page));
            Assert.That(((ProgressBar)page.FindName("RunProgressBar")).Value, Is.EqualTo(100));
            await page.OpenInjectionResultsAsync(saved.DirectoryPath);
            Assert.That(page.InjectionHistory!.TargetText, Does.Contain("13 V"));
            Assert.That(scenario.SendCallCount, Is.EqualTo(4));
            Assert.That(((TextBox)page.FindName("CaseNameBox")).Text, Is.EqualTo("工作台注入验证"));
            Assert.That(main.AnalysisWorkspace.Database, Is.Null);
            if (!manualRecording)
            {
                main.Width = 980; main.Height = 700; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var content = (FrameworkElement)main.Content;
                ProtocolTestWindowTests.Render(main, (int)content.ActualWidth, (int)content.ActualHeight,
                    Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "workbench-p3", "injection-completed-980.png"));
            }
        }
        finally
        {
            release.Set();
            if (running is { IsCompleted: false }) { page.Workspace.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
            if (workspace.RecordingSnapshot is { IsRecording: true } recording) await workspace.StopRecordingAsync(recording.RecordingId);
            await page.DisposeAsync(); Directory.Delete(root, true);
        }
    });

    [Test]
    public void AnInternalPreparedRunCanWaitAcrossNavigationWithoutOfferingAnotherUiRun() => RunDevice(async (app, main, workspace, scenario) =>
    {
        Click(main, "ProtocolTestButton"); var page = Page(main);
        var root = Path.Combine(Path.GetTempPath(), "workbench-ready-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        Task<StoredBmsInjectionRun>? running = null;
        try
        {
            await ConfigureCase(page, root, twoCases: false);
            scenario.SendSubmitted = (send, _) => Reply(scenario, send);
            var start = new BmsInjectionManualStart();
            var id = page.Workspace.Document.Definition.InjectionSuite!.Tests.Single().Id;
            running = page.RunInjectionTestsAsync(Request(page, root, workspace) with { SelectedTestIds = [id], ManualStart = start });
            await Wait(() => start.IsReady);
            Click(main, "OnlineCanButton"); Click(main, "CurveWorkspaceButton");
            await Task.Delay(100);
            Assert.That(scenario.SendCallCount, Is.EqualTo(1));
            Click(main, "ProtocolTestButton");
            Assert.That(page.FindName("RunInjectionSelectionButton"), Is.Null);
            var command = InjectionCaseRunButtonTests.RowButton(InjectionCaseRunButtonTests.Cases(page.InjectionExecution!), 0);
            Assert.That(command.IsEnabled, Is.False);
            Assert.That(start.RequestStart(), Is.True);
            var result = await running.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.That(result.Execution.Tests.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
            Assert.That(scenario.SendCallCount, Is.EqualTo(2));
        }
        finally
        {
            if (running is { IsCompleted: false }) { page.Workspace.Cancel(); await running.WaitAsync(TimeSpan.FromSeconds(8)); }
            await page.DisposeAsync(); Directory.Delete(root, true);
        }
    });

    [Test]
    public void InvalidNumericEditsAndIndependentDbcContextsSurviveNavigation() => RunDevice(async (app, main, workspace, scenario) =>
    {
        Click(main, "ProtocolTestButton"); var page = Page(main);
        var root = Path.Combine(Path.GetTempPath(), "workbench-contexts-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            await ConfigureCase(page, root, twoCases: false);
            var injectionDbc = page.Workspace.Database;
            var analysisPath = Path.Combine(root, "analysis.dbc");
            await File.WriteAllTextAsync(analysisPath, "BO_ 512 Analysis: 1 ECU\n SG_ Voltage : 0|8@1+ (1,0) [0|255] \"V\" ECU\n");
            var analysis = main.AnalysisWorkspace;
            await (Task)typeof(AnalysisWorkspaceControl).GetMethod("ImportFromFileButtonAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(analysis, [new[] { analysisPath }])!;
            var analysisDbc = analysis.Database;
            Assert.That(analysisDbc, Is.Not.Null.And.Not.SameAs(injectionDbc));
            ((TabControl)page.FindName("WorkspaceTabs")).SelectedItem = page.FindName("RulesTab");
            var editor = page.InjectionEditor!;
            var hash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(page.Workspace.Document.Definition));
            editor.StepsEditor!.ValueBox!.Text = "无效数值";
            ((Button)page.FindName("OpenOnlineDevicesButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var devices = (OnlineCanWorkspaceControl)main.FindName("OnlineDeviceWorkspace");
            Assert.That(typeof(OnlineCanWorkspaceControl).GetField("_database", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(devices), Is.SameAs(injectionDbc));
            Click(main, "CurveWorkspaceButton"); Click(main, "ProtocolTestButton");
            Assert.That(page.InjectionEditor, Is.SameAs(editor));
            Assert.That(editor.StepsEditor.ValueBox.Text, Is.EqualTo("无效数值"));
            Assert.That(TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(page.Workspace.Document.Definition)), Is.EqualTo(hash));
            Assert.ThrowsAsync<InvalidOperationException>(() => page.SaveDocumentAsync());
            Assert.That(page.Workspace.Database, Is.SameAs(injectionDbc));
            Assert.That(analysis.Database, Is.SameAs(analysisDbc));
            Assert.That(scenario.SendCallCount, Is.Zero);
        }
        finally { await page.DisposeAsync(); Directory.Delete(root, true); }
    });

    internal static async Task ConfigureCase(InjectionTestWorkspaceControl page, string root, bool twoCases)
    {
        var dbc = Path.Combine(root, "status.dbc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Status: 1 ECU\n SG_ Fault : 0|8@1+ (2,3) [0|513] \"V\" ECU\n");
        TestInjectionDefinition Item(string name)
        {
            var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
            return new() { Name = name, Preparation = [step with { Id = Guid.NewGuid(), Value = new() { PhysicalValue = 3.6m } }],
                Steps = [step], Response = new() { TriggerStepId = step.Id, ResponseMilliseconds = TestOperand.Numeric(100),
                    Target = new() { Signal = new(256, CanFrameFormat.Standard, null, "Status", "Fault", "V"), Value = TestOperand.Numeric(13) } } };
        }
        page.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "工作台注入验证", InjectionSuite = new() { Tests = twoCases ? [Item("第一项"), Item("第二项")] : [Item("第一项")] } });
        await page.LoadDbcAsync(dbc); await page.SaveDocumentAsync(Path.Combine(root, "case.cantest.json"));
    }
    internal static BmsInjectionRunRequest Request(InjectionTestWorkspaceControl page, string root, OnlineCanWorkspaceService workspace) =>
        new(page.Workspace.Document.Definition, page.Workspace.DbcPath!, Path.Combine(root, "result"), workspace.ActiveSession!.SessionId, 0)
        { RecordingOptions = new(Path.Combine(root, "evidence.asc"), MinimumFreeBytes: 0) };
    internal static void Reply(VirtualDeviceScenario scenario, CanSendRequest send)
    {
        var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
        scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [5]).WithDeviceTimestamp(0),
            CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
    }
    private static DispatcherTimer Timer(InjectionTestWorkspaceControl page) => (DispatcherTimer)typeof(InjectionTestWorkspaceControl).GetField("timer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
    private static async Task Wait(Func<bool> ready)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (!ready()) { if (DateTime.UtcNow >= end) Assert.Fail("The virtual injection operation did not reach its expected state."); await Task.Delay(10); }
    }

    private static InjectionTestWorkspaceControl Page(MainWindow main)
    {
        var page = main.FindName("InjectionWorkspace") as InjectionTestWorkspaceControl;
        Assert.That(page, Is.Not.Null, "Injection must be an embedded page, not a separate business window.");
        return page!;
    }
    private static void Click(MainWindow main, string name) => ((Button)main.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Run(Func<App, MainWindow, Task> exercise) => RunDevice((app, main, _, _) => exercise(app, main));
    private static void RunDevice(Func<App, MainWindow, OnlineCanWorkspaceService, VirtualDeviceScenario, Task> exercise) => WorkbenchDevicePageTests.Run(async (app, main, workspace, scenario) =>
    {
        try { await exercise(app, main, workspace, scenario); }
        finally
        {
            if (main.FindName("InjectionWorkspace") is IAsyncDisposable page) await page.DisposeAsync();
            foreach (var window in app.Windows.OfType<ProtocolTestWindow>().ToArray()) { await window.DisposeForTestsAsync(); window.Close(); }
        }
    });
}
