using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Tests.ProtocolTesting;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("Exercises real WPF exit prompts with virtual CAN devices only.")]
public sealed class WorkbenchShutdownTests
{
    [Test]
    public void NativeCloseFailureKeepsTheShellAndDeviceOwnershipUntilAnExplicitRetry() => WorkbenchDevicePageTests.Run(async (app, main, workspace, scenario) =>
    {
        scenario.SetCloseResult(CanOperationResult.Failure(CanDeviceErrorCode.CloseFailed, "Synthetic native failure"));
        var session = workspace.ActiveSession;
        try
        {
            main.Close();
            await Until(() => ((Button)main.FindName("RetryExitButton")).Visibility == Visibility.Visible);
            Assert.That(main.IsVisible, Is.True);
            Assert.That(workspace.ActiveSession, Is.SameAs(session));
            Assert.That(session!.GetSnapshot().DeviceState, Is.EqualTo(CanDeviceSessionState.Faulted));
            Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
            Assert.That(scenario.DisposeCallCount, Is.Zero);
            Assert.That(((TextBlock)main.FindName("ExitStatusText")).Text, Does.Contain("CloseFailed"));
            main.Width = 980; main.Height = 650;
            await main.Dispatcher.InvokeAsync(() => main.UpdateLayout(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var retry = (Button)main.FindName("RetryExitButton");
            var content = (FrameworkElement)main.Content;
            var retryBounds = retry.TransformToAncestor(content).TransformBounds(new Rect(retry.RenderSize));
            Assert.That(retryBounds.Right, Is.LessThanOrEqualTo(content.ActualWidth));
            Assert.That(retryBounds.Bottom, Is.LessThanOrEqualTo(content.ActualHeight));
            Assert.That(retryBounds.Width, Is.GreaterThan(50));
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "workbench-p4"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(main, 980, 650, Path.Combine(output, "close-failed-980.png"));
        }
        finally { scenario.SetCloseResult(CanOperationResult.Success()); }
        await WorkbenchDevicePageTests.CloseMainAsync(main);
        Assert.That(workspace.ActiveSession, Is.Null);
        Assert.That(scenario.CloseCallCount, Is.EqualTo(2));
        Assert.That(scenario.DisposeCallCount, Is.EqualTo(1));
        Assert.That(scenario.SendCallCount, Is.Zero);
    });

    [Test]
    public void RepeatedCloseRequestsShareTheAttemptAndDoNotBlockTheDispatcher() => WorkbenchDevicePageTests.Run(async (app, main, workspace, scenario) =>
    {
        scenario.SetCloseDelay(TimeSpan.FromMilliseconds(400));
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        main.Closed += (_, _) => closed.TrySetResult();
        main.Close(); await Until(() => scenario.CloseCallCount == 1);
        var latency = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(10);
        Assert.That(latency.ElapsedMilliseconds, Is.LessThan(300));
        Assert.That(((FrameworkElement)main.FindName("WorkbenchNavigation")).IsEnabled, Is.False);
        for (var i = 0; i < 8; i++) main.Close();
        Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
        if (await Task.WhenAny(closed.Task, Task.Delay(5000)) != closed.Task)
            Assert.Fail($"Exit stalled: {((TextBlock)main.FindName("ExitStatusText")).Text}; session={workspace.ActiveSession?.GetSnapshot().DeviceState}; close={scenario.CloseCallCount}; dispose={scenario.DisposeCallCount}; pending={typeof(MainWindow).GetField("_closePending", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(main)}; approved={typeof(MainWindow).GetField("_exitApproved", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(main)}");
        Assert.That(scenario.DisposeCallCount, Is.EqualTo(1));
    });

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void ExitDecisionRespectsSdkCleanupAndManualRecording(bool stop, bool manualRecording) => WorkbenchDevicePageTests.Run(async (app, main, workspace, scenario) =>
    {
        ((Button)main.FindName("ProtocolTestButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var page = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
        var root = Path.Combine(Path.GetTempPath(), "shutdown-injection-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<StoredBmsInjectionRun>? running = null;
        try
        {
            await WorkbenchInjectionPageTests.ConfigureCase(page, root, true);
            if (manualRecording) Assert.That((await workspace.StartRecordingAsync(new(Path.Combine(root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
            scenario.SendSubmitted = (send, _) =>
            {
                entered.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("The virtual SDK was not released.");
                WorkbenchInjectionPageTests.Reply(scenario, send);
            };
            running = page.RunInjectionTestsAsync(WorkbenchInjectionPageTests.Request(page, root, workspace));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var prompt = InjectionWindowLifecycleTests.AnswerPromptAsync(new WindowInteropHelper(main).Handle, stop ? 6 : 7);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            main.Closed += (_, _) => closed.TrySetResult();
            main.Close(); await prompt;
            if (stop)
            {
                await Task.Delay(50);
                Assert.That(main.IsVisible, Is.True, "The SDK must finish before the shell is closed.");
                Assert.That(((FrameworkElement)main.FindName("WorkspacePages")).IsEnabled, Is.False);
                for (var i = 0; i < 3; i++) main.Close();
            }
            else
            {
                await Until(() => ((FrameworkElement)main.FindName("WorkspacePages")).IsEnabled);
                Assert.That(workspace.ActiveSession!.GetSnapshot().DeviceState, Is.EqualTo(CanDeviceSessionState.Open));
            }
            Assert.That(scenario.CloseCallCount, Is.Zero);
            Assert.That(scenario.SendCallCount, Is.EqualTo(1));
            Assert.That(workspace.RecordingSnapshot!.IsRecording, Is.True);
            release.Set();
            var saved = await running.WaitAsync(TimeSpan.FromSeconds(8));
            if (stop)
            {
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.That(saved.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Canceled));
                Assert.That(saved.Execution.Tests.All(item => item.Response?.State != BmsInjectionResponseState.Passed), Is.True);
                Assert.That(scenario.SendCallCount, Is.EqualTo(1), "Exit must not send clear-all, restoration or later steps.");
                Assert.That(workspace.RecordingSnapshot.IsRecording, Is.False);
                Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
                Assert.That(scenario.DisposeCallCount, Is.EqualTo(1));
            }
            else
            {
                Assert.That(saved.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
                Assert.That(scenario.SendCallCount, Is.EqualTo(4));
                Assert.That(workspace.RecordingSnapshot.IsRecording, Is.EqualTo(manualRecording));
                Assert.That(main.IsVisible, Is.True);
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
    public void SavingFailureFromAHiddenPagePreservesTheDocumentAndConnection() => WorkbenchDevicePageTests.Run(async (app, main, workspace, scenario) =>
    {
        ((Button)main.FindName("ProtocolTestButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var page = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
        var root = Path.Combine(Path.GetTempPath(), "shutdown-save-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            await WorkbenchInjectionPageTests.ConfigureCase(page, root, false);
            ((TextBox)page.FindName("CaseNameBox")).Text = "需要保留的编辑";
            ((Button)main.FindName("CurveWorkspaceButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using (var held = new FileStream(page.Workspace.Document.FilePath!, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var prompt = InjectionWindowLifecycleTests.AnswerPromptAsync(new WindowInteropHelper(main).Handle, 6);
                main.Close(); await prompt;
                await Until(() => ((Button)main.FindName("RetryExitButton")).Visibility == Visibility.Visible);
                Assert.That(page.Workspace.Document.IsDirty, Is.True);
                Assert.That(page.IsClosed, Is.False);
                Assert.That(((TextBox)page.FindName("CaseNameBox")).Text, Is.EqualTo("需要保留的编辑"));
                Assert.That(workspace.ActiveSession!.GetSnapshot().DeviceState, Is.EqualTo(CanDeviceSessionState.Open));
                Assert.That(scenario.CloseCallCount, Is.Zero);
            }
            var discard = InjectionWindowLifecycleTests.AnswerPromptAsync(new WindowInteropHelper(main).Handle, 7);
            var closing = WorkbenchDevicePageTests.CloseMainAsync(main); await discard; await closing;
        }
        finally { await page.DisposeAsync(); Directory.Delete(root, true); }
    });

    private static async Task Until(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!ready()) await Task.Delay(10, timeout.Token);
    }
}
