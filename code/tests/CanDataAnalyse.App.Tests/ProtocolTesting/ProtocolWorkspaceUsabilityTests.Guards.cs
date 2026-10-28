using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed partial class ProtocolWorkspaceUsabilityTests
{
    [Test]
    public void DefaultSaveReportsAnUnusableProgramDirectoryWithoutRedirecting() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = NewRoot(); await File.WriteAllTextAsync(Path.Combine(root, "ProtocolTests"), "not a directory");
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var window = CreateWindow(root);
        try
        {
            try { await window.CreateCaseSaveDialogAsync(window.Workspace.Document.Definition); Assert.Fail("The case directory is a file."); }
            catch (IOException) { }
            try { await window.SaveDocumentAsync(); Assert.Fail("Saving must not silently redirect."); }
            catch (IOException) { }
            Assert.That(window.Workspace.Document.FilePath, Is.Null);
            Assert.That(Directory.GetFiles(root, "*.cantest.json", SearchOption.AllDirectories), Is.Empty);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });

    [Test]
    public void CanceledCatalogScanDoesNotCreateTheCaseDirectory()
    {
        var root = NewRoot(); var library = new ProtocolCaseLibrary(root); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        try
        {
            Assert.ThrowsAsync<TaskCanceledException>(async () => await library.ScanAsync(cancellation.Token));
            Assert.That(Directory.Exists(library.Root), Is.False);
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public void OpeningRevalidatesTheSelectedFileWithoutReplacingTheCurrentCaseOnFailure() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = NewRoot(); var library = new ProtocolCaseLibrary(root); await library.EnsureDirectoryAsync();
        var path = Path.Combine(library.Root, "changed.cantest.json"); await new TestCaseFileStore().SaveAsync(path, new() { Name = "Listed" });
        var listed = (await library.ScanAsync()).Single(); Assert.That(listed.Problem, Is.Null);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var window = CreateWindow(root, library);
        try
        {
            window.SetDefinition(new() { Name = "Keep this draft" }); var before = TestCaseSerializer.Serialize(window.Workspace.Document.Definition);
            await File.WriteAllTextAsync(path, "corrupted after enumeration");
            try { await window.OpenCaseFileAsync(listed.FilePath); Assert.Fail("Opening must re-read the selected file."); }
            catch (InvalidDataException) { }
            Assert.That(TestCaseSerializer.Serialize(window.Workspace.Document.Definition), Is.EqualTo(before));
            Assert.That(window.Workspace.Document.FilePath, Is.Null);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });

    [Test]
    public void ActiveRunsRejectDropsButAllowReadOnlyHelp() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = NewRoot(); var input = await SyntheticInput(root, false); using var progress = new PreparationPause();
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts"))), runObserver: progress), new(root)); window.Show();
        Task<StoredProtocolRun>? run = null;
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log); await window.SaveDocumentAsync();
            run = window.RunTestsAsync(Path.Combine(root, "result"));
            var first = await Task.WhenAny(progress.Entered.Task, run).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(first, Is.SameAs(progress.Entered.Task));
            Assert.That(window.CanAcceptInputFiles([input.Dbc, input.Log]), Is.False);
            await window.ImportDroppedFilesAsync([Path.Combine(root, "missing.asc")]);
            Assert.That(window.Workspace.LogPath, Is.EqualTo(input.Log)); Assert.That(window.Workspace.DbcPath, Is.EqualTo(input.Dbc));
            var helpButton = (Button)window.FindName("ProtocolHelpButton"); Assert.That(helpButton.IsEnabled, Is.True);
            helpButton.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            window.OwnedWindows.OfType<ProtocolTestHelpWindow>().Single().Close();
            ((Button)window.FindName("StopCaseButton")).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            progress.Release.Set();
            try { await run; Assert.Fail("The preparing run was canceled."); } catch (OperationCanceledException) { }
            Assert.That(window.Workspace.IsBusy, Is.False); Assert.That(window.Workspace.LastRun, Is.Null);
        }
        finally
        {
            progress.Release.Set(); if (run is not null) { try { await run; } catch (OperationCanceledException) { } }
            await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true);
        }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void HelpTopicsWrapAtTheMinimumWindowSize(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english); var window = new ProtocolTestHelpWindow(); window.Width = 760; window.Height = 500; window.Show();
        try
        {
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.SelectTopic("parameters");
            Assert.That(ScrollViewer.GetHorizontalScrollBarVisibility(window.TopicList), Is.EqualTo(ScrollBarVisibility.Disabled));
            Assert.That(window.TopicList.ItemTemplate, Is.Not.Null);
            Assert.That(window.BodyViewer.ActualWidth, Is.GreaterThan(400)); Assert.That(window.BodyViewer.ActualHeight, Is.GreaterThan(300));
            ProtocolTestWindowTests.Render(window, 760, 500, Path.Combine(Artifacts(), english ? "parameter-help-small-en.png" : "parameter-help-small-zh.png"));
        }
        finally { window.Close(); }
    });

    private sealed class PreparationPause : IProgress<ProtocolRunProgress>, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public void Report(ProtocolRunProgress value)
        {
            if (value.Stage != ProtocolRunStage.PreparingInput) return;
            Entered.TrySetResult(); if (!Release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Import guard test timed out.");
        }
        public void Dispose() => Release.Dispose();
    }
}
