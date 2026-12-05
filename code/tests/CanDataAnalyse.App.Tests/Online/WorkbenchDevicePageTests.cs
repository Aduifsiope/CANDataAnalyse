using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.Tests.ProtocolTesting;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("Shows the real application shell with a virtual device only.")]
public sealed class WorkbenchDevicePageTests
{
    [TestCase(0, true)]
    [TestCase(1, true)]
    [TestCase(1, false)]
    public void FirstDeviceNavigationPreservesTheExistingDisplayChannelAndHistory(int channel, bool can1Running) => Run(async (_, main, workspace, scenario) =>
    {
        Assert.That(main.FindName("OnlineDeviceWorkspace"), Is.Null);
        if (channel == 1)
            Assert.That((await workspace.ConfigureAndStartChannelAsync(new(1, CanProtocolType.ClassicCan, 500000, null, CanChannelMode.Normal))).Succeeded, Is.True);
        if (!can1Running) Assert.That((await workspace.StopChannelAsync(0)).Succeeded, Is.True);
        Assert.That(workspace.SelectDisplayChannel(channel), Is.True);
        var source = workspace.DisplaySource;
        Assert.That(source, Is.Not.Null);
        var pump = workspace.DisplayPump;
        scenario.EnqueueReceiveBatch(channel, Enumerable.Range(1, 12).Select(value =>
            CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, [(byte)value]).WithDeviceTimestamp((ulong)value)).ToArray());
        await Wait(() => pump.Latest?.RetainedCount == 12);
        var frames = pump.Latest!.Frames;
        Assert.That(frames.Length, Is.EqualTo(12));
        var configured = scenario.ConfigureCallCount; var started = scenario.StartCallCount;
        Click(main, "OnlineCanButton"); var page = Page(main);
        Assert.That(workspace.SelectedDisplayChannelIndex, Is.EqualTo(channel));
        Assert.That(((ComboBox)page.FindName("ChannelFilterBox")).SelectedValue, Is.EqualTo(channel));
        Assert.That(workspace.DisplaySource, Is.EqualTo(source));
        await Wait(() => Member<IList>(page, "_frames").Count == 12);
        Assert.That(pump.Latest!.Frames.Select(frame => frame.SessionSequence), Is.EqualTo(frames.Select(frame => frame.SessionSequence)));
        Assert.That(pump.Latest.Frames.Select(frame => frame.Frame.Data[0]), Is.EqualTo(Enumerable.Range(1, 12).Select(value => (byte)value)));
        Click(main, "CurveWorkspaceButton");
        Assert.That(workspace.DisplaySource, Is.EqualTo(source));
        Assert.That(pump.Latest.RetainedCount, Is.EqualTo(12));
        Assert.That(workspace.DisplayPump, Is.SameAs(pump));
        Assert.That(scenario.ConfigureCallCount, Is.EqualTo(configured));
        Assert.That(scenario.StartCallCount, Is.EqualTo(started));
        Assert.That(scenario.SendCallCount, Is.Zero);
    });

    [Test]
    public void DeviceNavigationReusesOnePageAndOneSessionWithoutAConsoleWindow() => Run(async (app, main, workspace, scenario) =>
    {
        var session = workspace.ActiveSession!;
        Click(main, "OnlineCanButton");
        var page = Page(main);
        Assert.That(page.GetType().FullName, Is.EqualTo("CanDataAnalyse.App.Online.OnlineCanWorkspaceControl"));
        Assert.That(app.Windows.OfType<OnlineCanConsoleWindow>(), Is.Empty);
        Assert.That(Member<OnlineCanWorkspaceService>(page, "_workspace"), Is.SameAs(workspace));
        Assert.That(((ComboBox)page.FindName("DeviceComboBox")).SelectedItem, Is.EqualTo(session.Device));
        Assert.That(((TextBlock)page.FindName("ConsoleStatusText")).Text, Does.Contain("已连接"));
        var switches = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 30; i++) { Click(main, "CurveWorkspaceButton"); Click(main, "OnlineCanButton"); }
        TestContext.WriteLine($"30 analysis/device navigation cycles: {switches.Elapsed.TotalMilliseconds:F1} ms");
        Assert.That(Page(main), Is.SameAs(page));
        Assert.That(workspace.ActiveSession, Is.SameAs(session));
        Assert.That(scenario.ConfigureCallCount, Is.EqualTo(1));
        Assert.That(scenario.StartCallCount, Is.EqualTo(1));
        Assert.That(scenario.SendCallCount, Is.Zero);
        await Task.CompletedTask;
    });

    [Test]
    public void DeviceFailureIsVisibleFromAnalysisWithoutOpeningTheDevicePage() => Run(async (app, main, workspace, scenario) =>
    {
        scenario.Disconnect(0);
        await Wait(() => ((TextBlock)main.FindName("GlobalDeviceText")).Text.Contains("设备故障"));
        Assert.That(main.AnalysisWorkspace.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(main.FindName("OnlineDeviceWorkspace"), Is.Null);
        Assert.That(workspace.ActiveSession!.GetSnapshot().Channels.All(channel => channel.State == CanChannelState.Faulted), Is.True);
    });

    [Test]
    public void HiddenDevicePageKeepsReceivingAndRecordingThenDisplaysTheLatestFrames() => Run(async (app, main, workspace, scenario) =>
    {
        Click(main, "OnlineCanButton"); var page = Page(main);
        var directory = Path.Combine(Path.GetTempPath(), "workbench-hidden-recording-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Assert.That((await workspace.StartRecordingAsync(new(Path.Combine(directory, "receive.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
            var recording = workspace.RecordingSnapshot!.RecordingId;
            Click(main, "CurveWorkspaceButton");
            Assert.That(page.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(Member<DispatcherTimer>(page, "_refreshTimer").IsEnabled, Is.False);
            scenario.EnqueueReceiveBatch(0, Enumerable.Range(1, 100).Select(i =>
                CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
            await Wait(() => workspace.ActiveSession!.GetSnapshot().TotalReceivedFrames == 100 &&
                workspace.RecordingSnapshot!.FrameCount == 100 && workspace.DisplayPump.LastSequence == 100);
            Assert.That(workspace.RecordingSnapshot!.IsRecording, Is.True);
            Assert.That(Member<bool>(page, "_disposed"), Is.False);
            Click(main, "OnlineCanButton");
            await Wait(() => Member<IList>(page, "_frames").Count > 0);
            var rows = Member<IList>(page, "_frames");
            Assert.That((long)rows[^1]!.GetType().GetProperty("Sequence")!.GetValue(rows[^1])!, Is.EqualTo(100));
            Assert.That((await workspace.StopRecordingAsync(recording)).Succeeded, Is.True);
            Assert.That(workspace.RecordingSnapshot!.IsComplete, Is.True);
        }
        finally
        {
            if (workspace.RecordingSnapshot is { IsRecording: true } recording) await workspace.StopRecordingAsync(recording.RecordingId);
            Directory.Delete(directory, true);
        }
    });

    [Test]
    public void EmbeddedDevicePageKeepsAResponsiveDispatcherDuringLiveReception() => Run(async (app, main, workspace, scenario) =>
    {
        Click(main, "OnlineCanButton"); var page = Page(main);
        var producer = Task.Run(async () =>
        {
            for (var batch = 0; batch < 60; batch++)
            {
                scenario.EnqueueReceiveBatch(0, Enumerable.Range(batch * 200 + 1, 200).Select(i =>
                    CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
                await Task.Delay(20);
            }
        });
        var delays = new List<double>();
        var cycle = 0;
        while (!producer.IsCompleted)
        {
            var wait = System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(10);
            delays.Add(wait.Elapsed.TotalMilliseconds);
            if (cycle++ < 30) { Click(main, "CurveWorkspaceButton"); Click(main, "OnlineCanButton"); }
        }
        await producer;
        await Wait(() => workspace.DisplayPump.LastSequence == 12_000 && Member<IList>(page, "_frames").Count > 0 &&
            (long)Member<IList>(page, "_frames")[^1]!.GetType().GetProperty("Sequence")!.GetValue(Member<IList>(page, "_frames")[^1])! == 12_000);
        delays.Sort();
        TestContext.WriteLine($"Embedded page: 12,000 received frames; input p95={delays[(int)((delays.Count - 1) * 0.95)]:F1} ms, maximum={delays[^1]:F1} ms; visible rows={Member<IList>(page, "_frames").Count}.");
        Assert.That(workspace.ActiveSession!.GetSnapshot().TotalReceivedFrames, Is.EqualTo(12_000));
        Assert.That(workspace.ActiveSession.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.Complete));
        Assert.That(Member<IList>(page, "_frames").Count,
            Is.LessThanOrEqualTo(OnlineCanWorkspaceControl.VisibleRowCapacity((DataGrid)page.FindName("FrameGrid"))));
        Assert.That(delays[^1], Is.LessThan(500), "Device-page projection and the global status bar must not starve input.");
        main.WindowState = WindowState.Minimized;
        Assert.That(Member<DispatcherTimer>(page, "_refreshTimer").IsEnabled, Is.False);
        main.WindowState = WindowState.Normal;
        Assert.That(Member<DispatcherTimer>(page, "_refreshTimer").IsEnabled, Is.True);
    });

    [Test]
    public void GlobalNavigationDoesNotReplaceAnExplicitDeviceDbcContext() => Run(async (app, main, workspace, scenario) =>
    {
        var database = new CanDatabase([]);
        app.ShowOnlineCanConsole(main, database);
        var page = Page(main);
        Assert.That(Member<CanDatabase>(page, "_database"), Is.SameAs(database));
        Click(main, "CurveWorkspaceButton"); Click(main, "OnlineCanButton");
        Assert.That(Member<CanDatabase>(page, "_database"), Is.SameAs(database));
        Assert.That(((TextBlock)page.FindName("SendDbcSourceText")).Text, Does.Contain("曲线分析"));
        Assert.That(main.AnalysisWorkspace.Database, Is.Null);
        await Task.CompletedTask;
    });

    [Test]
    public void GlobalIntegrityAlertRemainsVisibleOnAnalysisAndNavigationDoesNotAcknowledgeIt() => Run(async (app, main, workspace, scenario) =>
    {
        workspace.ActiveSession!.ReportRecordingFailure(new(CanSessionDiagnosticCode.RecordingFailed,
            "Synthetic write failure", DateTimeOffset.Now, Guid.NewGuid()));
        await Wait(() => (main.FindName("GlobalIntegrityText") as TextBlock)?.Text.Contains("待确认") == true);
        Assert.That(main.AnalysisWorkspace.Visibility, Is.EqualTo(Visibility.Visible));
        Click(main, "GlobalIntegrityButton"); var page = Page(main);
        Assert.That(workspace.IntegrityAlert.RequiresAcknowledgement, Is.True);
        ((Button)page.FindName("AcknowledgeIntegrityAlertButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(() => ((TextBlock)main.FindName("GlobalIntegrityText")).Text.Contains("已确认"));
        Assert.That(workspace.ActiveSession.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.Incomplete));
    });

    [TestCase(980, 650)]
    [TestCase(1440, 880)]
    public void DevicePageFitsTheShellAndConfigurationBelongsToTheShell(int width, int height) => Run(async (app, main, workspace, scenario) =>
    {
        main.Width = width; main.Height = height; Click(main, "OnlineCanButton"); var page = Page(main);
        var closed = false;
        _ = main.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var dialog = main.OwnedWindows.OfType<OnlineHistorySettingsWindow>().Single();
            Assert.That(dialog.Owner, Is.SameAs(main)); dialog.Close(); closed = true;
        });
        ((Button)page.FindName("ConsoleSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(closed, Is.True);
        scenario.EnqueueReceiveBatch(0, Enumerable.Range(1, 20).Select(i =>
            CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, BitConverter.GetBytes(i))).ToArray());
        await Wait(() => Member<IList>(page, "_frames").Count > 0);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "workbench-p2");
        Directory.CreateDirectory(output); var content = (FrameworkElement)main.Content;
        ProtocolTestWindowTests.Render(main, (int)content.ActualWidth, (int)content.ActualHeight, Path.Combine(output, $"devices-{width}.png"));
        var frames = (DataGrid)page.FindName("FrameGrid");
        Assert.That(frames.ActualHeight, Is.GreaterThan(80));
        Assert.That(frames.Columns[2].ActualWidth, Is.GreaterThanOrEqualTo(62), "Channel names must not be squeezed into two characters.");
        Assert.That(frames.Columns[3].ActualWidth, Is.GreaterThanOrEqualTo(52));
        Assert.That(app.Windows.OfType<OnlineCanConsoleWindow>(), Is.Empty);
    });

    private static UserControl Page(MainWindow main)
    {
        var page = main.FindName("OnlineDeviceWorkspace") as UserControl;
        Assert.That(page, Is.Not.Null, "Device navigation must select an embedded workspace, not open a business window.");
        return page!;
    }
    private static void Click(MainWindow main, string name) => ((Button)main.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static T Member<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static async Task Wait(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!ready()) { if (DateTime.UtcNow >= deadline) Assert.Fail("The virtual workspace did not reach the required state."); await Task.Delay(10); }
    }
    internal static void Run(Func<App, MainWindow, OnlineCanWorkspaceService, VirtualDeviceScenario, Task> exercise, TimeSpan? timeout = null,
        bool sendTimestampAvailable = true) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        if (Application.Current is null) _ = new VirtualWorkbenchApp();
        Assert.That(Application.Current, Is.InstanceOf<App>());
        var app = (App)Application.Current!; app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var timestamp = CanDeviceTimestampCapability.CreateCounter(true, sendTimestampAvailable, 1, 1000, 32, CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen);
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan, new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed([500000]), timestamp);
        var scenario = new VirtualDeviceScenario("workbench-device", capabilities);
        await using var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], clock: scenario.Clock);
        var runtime = typeof(App).GetField("_onlineCan", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var previous = runtime.GetValue(app); runtime.SetValue(app, composition);
        var workspace = composition.Workspace;
        Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        Assert.That((await workspace.ConfigureAndStartChannelAsync(new(0, CanProtocolType.ClassicCan, 500000, null, CanChannelMode.Normal))).Succeeded, Is.True);
        var main = new MainWindow(workspace);
        typeof(MainWindow).GetField("_protocolRecoveryChecked", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, true);
        try { main.Show(); app.MainWindow = main; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await exercise(app, main, workspace, scenario); }
        finally
        {
            foreach (var console in app.Windows.OfType<OnlineCanConsoleWindow>().ToArray()) { console.AllowApplicationClose(); console.Close(); }
            await CloseMainAsync(main); runtime.SetValue(app, previous);
        }
    }, timeout);

    internal static async Task CloseMainAsync(MainWindow main)
    {
        if ((bool)typeof(MainWindow).GetField("_workbenchClosed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!) return;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        main.Closed += (_, _) => closed.TrySetResult();
        main.Close();
        try { await closed.Task.WaitAsync(TimeSpan.FromSeconds(8)); }
        catch (TimeoutException exception)
        {
            throw new TimeoutException($"Shell did not close: {((TextBlock)main.FindName("ExitStatusText")).Text}", exception);
        }
    }

    private sealed class VirtualWorkbenchApp : App
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // WPF startup must not replace the deliberately injected virtual runtime or create a second shell.
        }
    }
}
