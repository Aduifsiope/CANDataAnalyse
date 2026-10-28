using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolReviewRegressionTests
{
    [Test]
    public void LargeEvidenceSelectionHasABoundedDocumentAndKeepsEveryPreconditionAccessible() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync(220, 3);
        input.Window.Show(); await input.Window.RunTestsAsync(Path.Combine(input.Root, "run"));
        var grid = (DataGrid)input.Window.FindName("InstanceGrid");
        for (var selection = 0; selection < 3; selection++)
        {
            grid.SelectedIndex = -1;
            var watch = Stopwatch.StartNew(); grid.SelectedIndex = selection;
            await input.Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            TestContext.WriteLine($"Evidence selection {selection}: {watch.Elapsed.TotalMilliseconds:F1} ms");
            var box = (RichTextBox)input.Window.FindName("EvidenceText");
            Assert.That(box.Document.Blocks.Count, Is.LessThan(80), "A legal 220-condition result must not synchronously expand every condition.");
            Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(1.5), "Evidence selection must not block the UI for multiple seconds.");
        }
        Assert.That(input.Window.FindName("NextEvidencePageButton"), Is.InstanceOf<Button>());
        var next = (Button)input.Window.FindName("NextEvidencePageButton");
        var previous = (Button)input.Window.FindName("PreviousEvidencePageButton");
        var seen = new HashSet<int>();
        while (true)
        {
            var box = (RichTextBox)input.Window.FindName("EvidenceText");
            Assert.That(box.Document.Blocks.Count, Is.LessThan(80));
            var prefix = ProtocolTestUi.Text("Test.Preconditions") + " #";
            foreach (var heading in box.Document.Blocks.OfType<Paragraph>())
            {
                var value = new TextRange(heading.ContentStart, heading.ContentEnd).Text.Trim();
                if (value.StartsWith(prefix, StringComparison.Ordinal)) Assert.That(seen.Add(int.Parse(value[prefix.Length..])), Is.True, "Each condition is shown once in a forward traversal.");
            }
            if (!next.IsEnabled) break;
            next.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await input.Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
        Assert.That(seen.Order(), Is.EqualTo(Enumerable.Range(1, 220)));
        previous.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)input.Window.FindName("EvidenceText")), Does.Contain(ProtocolTestUi.Text("Test.Preconditions") + " #211"));
        grid.SelectedIndex = 0;
        Assert.That(previous.IsEnabled, Is.False, "Changing instances resets only the evidence-detail cursor.");
        Assert.That(input.Window.DisplayedAssertions[0].Preconditions, Has.Count.EqualTo(220), "Paging the view must not discard saved evidence.");
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-review-20261016");
        ProtocolTestWindowTests.Render(input.Window, 1420, 900, Path.Combine(output, "bounded-evidence.png"));
    }, TimeSpan.FromSeconds(60));

    [TestCase(false)]
    [TestCase(true)]
    public void ByteLimitedResultPagesReturnToExactlyThePreviousPage(bool filtered) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync(220, 180);
        await input.Window.RunTestsAsync(Path.Combine(input.Root, "run"));
        if (filtered)
        {
            var before = input.Window.DisplayedAssertions;
            ((ComboBox)input.Window.FindName("ResultRuleBox")).SelectedIndex = 1;
            await WaitForRows(before);
            before = input.Window.DisplayedAssertions;
            ((ComboBox)input.Window.FindName("ResultStateBox")).SelectedIndex = 1;
            await WaitForRows(before);
        }
        var next = (Button)input.Window.FindName("NextPageButton"); var previous = (Button)input.Window.FindName("PreviousPageButton");
        var first = input.Window.DisplayedAssertions.Select(row => row.InstanceNumber).ToArray();
        Assert.That(first.Length, Is.LessThan(100).And.GreaterThan(0), "Exercise byte-limited rather than fixed-size pages.");
        await Click(next);
        var second = input.Window.DisplayedAssertions.Select(row => row.InstanceNumber).ToArray();
        await Click(next);
        Assert.That(input.Window.DisplayedAssertions[0].InstanceNumber, Is.EqualTo(second[^1] + 1));
        await Click(previous);
        Assert.That(input.Window.DisplayedAssertions.Select(row => row.InstanceNumber), Is.EqualTo(second));
        await Click(previous);
        Assert.That(input.Window.DisplayedAssertions.Select(row => row.InstanceNumber), Is.EqualTo(first));
        Assert.That(previous.IsEnabled, Is.False);
        await Click(next);
        Assert.That(input.Window.DisplayedAssertions.Select(row => row.InstanceNumber), Is.EqualTo(second));
        var beforeReset = input.Window.DisplayedAssertions;
        ((ComboBox)input.Window.FindName("ResultKindBox")).SelectedIndex = 1;
        await WaitForRows(beforeReset);
        Assert.That(input.Window.DisplayedAssertions, Is.Empty); Assert.That(previous.IsEnabled, Is.False);
        beforeReset = input.Window.DisplayedAssertions;
        ((ComboBox)input.Window.FindName("ResultKindBox")).SelectedIndex = 0;
        await WaitForRows(beforeReset);
        Assert.That(input.Window.DisplayedAssertions.Select(row => row.InstanceNumber), Is.EqualTo(first));
        async Task Click(Button button)
        {
            Assert.That(button.IsEnabled, Is.True); var before = input.Window.DisplayedAssertions;
            button.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await WaitForRows(before);
        }
        async Task WaitForRows(IReadOnlyList<ProtocolAssertionResult> before)
        {
            var timeout = Stopwatch.StartNew();
            while (ReferenceEquals(before, input.Window.DisplayedAssertions) && timeout.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(10);
            Assert.That(input.Window.DisplayedAssertions, Is.Not.SameAs(before));
        }
    }, TimeSpan.FromSeconds(90));

    [Test]
    public void BomAndManualFormattingRetainTheOriginalFileHashSeparatelyFromTheSnapshot() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync(0, 1);
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("\n  " + Encoding.UTF8.GetString(TestCaseSerializer.Serialize(input.Window.Workspace.Document.Definition)) + "\n\n")).ToArray();
        await File.WriteAllBytesAsync(input.CasePath, bytes);
        await input.Window.OpenCaseFileAsync(input.CasePath);
        Assert.That(input.Window.Workspace.Document.IsDirty, Is.False);
        var rawHash = TestCaseSerializer.ContentHash(bytes);
        var run = await input.Window.RunTestsAsync(Path.Combine(input.Root, "run"));
        Assert.That(run.Summary.CaseContentHash, Is.Not.EqualTo(rawHash), "The execution snapshot remains independently identified.");
        var summary = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(run.Summary))!;
        Assert.That(summary["SourceCase"]?["ContentHash"]?.GetValue<string>(), Is.EqualTo(rawHash));
        Assert.That(summary["SourceCase"]?["FilePath"]?.GetValue<string>(), Is.EqualTo(input.CasePath));
        await input.Window.OpenResultsAsync(run.DirectoryPath);
        Assert.That(JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(input.Window.Workspace.Results!.Summary))!["SourceCase"]?["ContentHash"]?.GetValue<string>(), Is.EqualTo(rawHash));
        Assert.That(await File.ReadAllBytesAsync(input.CasePath), Is.EqualTo(bytes), "Running must not silently normalize the source file.");
    });

    [Test]
    public void ASourceFileChangedAfterLoadingIsRejectedBeforeCreatingResults() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync(0, 1);
        await File.AppendAllTextAsync(input.CasePath, "\n");
        var output = Path.Combine(input.Root, "rejected");
        try { await input.Window.RunTestsAsync(output); Assert.Fail("Changed source bytes must not be attributed to the loaded identity."); }
        catch (InvalidDataException exception) { Assert.That(exception.Message, Is.EqualTo("TEST_SOURCE_CASE_CHANGED")); }
        Assert.That(Directory.Exists(output), Is.False);
    });

    [TestCase(false)]
    [TestCase(true)]
    public void RejectedSourcePreflightPreservesThePreviousReaderAndExactView(bool reopenPrevious) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync(6, 130);
        input.Window.Show();
        var originalRun = await input.Window.RunTestsAsync(Path.Combine(input.Root, "original"));
        if (reopenPrevious) await input.Window.OpenResultsAsync(originalRun.DirectoryPath);
        var window = input.Window; var workspace = window.Workspace;
        var grid = (DataGrid)window.FindName("InstanceGrid");
        var rules = (ComboBox)window.FindName("ResultRuleBox"); var states = (ComboBox)window.FindName("ResultStateBox");
        var before = window.DisplayedAssertions; rules.SelectedIndex = 1; await WaitForRows(before);
        before = window.DisplayedAssertions; states.SelectedIndex = 1; await WaitForRows(before);
        before = window.DisplayedAssertions;
        ((Button)window.FindName("NextPageButton")).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await WaitForRows(before);
        grid.SelectedIndex = 2;
        ((Button)window.FindName("NextEvidencePageButton")).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        var sources = (ComboBox)window.FindName("SourceBox"); sources.SelectedIndex = 1;
        var reader = workspace.Results!; var lastRun = workspace.LastRun;
        var assertions = window.DisplayedAssertions; var items = grid.ItemsSource; var selected = grid.SelectedItem;
        var summary = ((TextBlock)window.FindName("ResultSummaryText")).Text;
        var page = ((TextBlock)window.FindName("PageText")).Text;
        var evidencePage = ((TextBlock)window.FindName("EvidencePageText")).Text;
        var evidence = (RichTextBox)window.FindName("EvidenceText"); var document = evidence.Document;
        var detail = ProtocolResultPresentationTests.Text(evidence); var source = sources.SelectedItem;
        var completion = await File.ReadAllBytesAsync(Path.Combine(originalRun.DirectoryPath, "completion.json"));
        await File.AppendAllTextAsync(input.CasePath, "\n");
        var output = Path.Combine(input.Root, "rejected");
        try { await window.RunTestsAsync(output); Assert.Fail("Changed source bytes must be rejected."); }
        catch (InvalidDataException exception) { Assert.That(exception.Message, Is.EqualTo("TEST_SOURCE_CASE_CHANGED")); }
        Assert.Multiple(() =>
        {
            Assert.That(workspace.Results, Is.SameAs(reader)); Assert.That(ReferenceEquals(workspace.LastRun, lastRun), Is.True);
            Assert.That(ReferenceEquals(window.DisplayedAssertions, assertions), Is.True, "The previous assertion page is retained.");
            Assert.That(ReferenceEquals(grid.ItemsSource, items), Is.True); Assert.That(ReferenceEquals(grid.SelectedItem, selected), Is.True);
            Assert.That(evidence.Document, Is.SameAs(document)); Assert.That(ProtocolResultPresentationTests.Text(evidence), Is.EqualTo(detail));
            Assert.That(sources.SelectedItem, Is.SameAs(source)); Assert.That(rules.SelectedIndex, Is.EqualTo(1)); Assert.That(states.SelectedIndex, Is.EqualTo(1));
            Assert.That(((TextBlock)window.FindName("ResultSummaryText")).Text, Is.EqualTo(summary));
            Assert.That(((TextBlock)window.FindName("PageText")).Text, Is.EqualTo(page));
            Assert.That(((TextBlock)window.FindName("EvidencePageText")).Text, Is.EqualTo(evidencePage));
        });
        Assert.That((await reader.ReadAssertionsPageAsync(0, 1)).Entries.Single().RunId, Is.EqualTo(originalRun.Summary.RunId));
        Assert.That(Directory.Exists(output), Is.False);
        Assert.That(await File.ReadAllBytesAsync(Path.Combine(originalRun.DirectoryPath, "completion.json")), Is.EqualTo(completion));
        await window.OpenCaseFileAsync(input.CasePath);
        var retry = await window.RunTestsAsync(Path.Combine(input.Root, "retry"));
        Assert.That(workspace.Results!.RunId, Is.EqualTo(retry.Summary.RunId).And.Not.EqualTo(originalRun.Summary.RunId));
        Assert.That(workspace.LastRun, Is.SameAs(retry));
        Assert.Throws<ObjectDisposedException>(() => reader.ReadAssertionsPageAsync(0, 1));

        async Task WaitForRows(IReadOnlyList<ProtocolAssertionResult> rows)
        {
            var timeout = Stopwatch.StartNew();
            while (ReferenceEquals(rows, window.DisplayedAssertions) && timeout.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10);
            Assert.That(window.DisplayedAssertions, Is.Not.SameAs(rows));
        }
    }, TimeSpan.FromSeconds(40));

    [Test]
    public void CancelingPreparationWithExistingResultsKeepsThePreviousViewAndReleasesTheSource() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var release = new ManualResetEventSlim(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var pause = false;
        var observer = new RunObserver(value =>
        {
            if (!pause || value.Stage != ProtocolRunStage.PreparingInput) return;
            entered.TrySetResult(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Preparation barrier timed out.");
        });
        await using var input = await Input.CreateAsync(0, 3, observer);
        var first = await input.Window.RunTestsAsync(Path.Combine(input.Root, "first"));
        var reader = input.Window.Workspace.Results; var assertions = input.Window.DisplayedAssertions;
        var evidence = ProtocolResultPresentationTests.Text((RichTextBox)input.Window.FindName("EvidenceText"));
        pause = true;
        var pending = input.Window.RunTestsAsync(Path.Combine(input.Root, "canceled"));
        var retainedDuringPreparation = false;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            retainedDuringPreparation = ReferenceEquals(input.Window.Workspace.Results, reader) && ReferenceEquals(input.Window.DisplayedAssertions, assertions);
            input.Window.Workspace.Cancel();
        }
        finally { release.Set(); }
        try { await pending; Assert.Fail("Preparation should honor cancellation."); } catch (OperationCanceledException) { }
        Assert.That(retainedDuringPreparation, Is.True);
        Assert.That(input.Window.Workspace.LastRun, Is.SameAs(first));
        Assert.That(input.Window.Workspace.Results, Is.SameAs(reader));
        Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)input.Window.FindName("EvidenceText")), Is.EqualTo(evidence));
        using var source = new FileStream(input.CasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    });

    [Test]
    public void OutputStartupFailureDoesNotReplaceThePreviousResult() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync(0, 3);
        var first = await input.Window.RunTestsAsync(Path.Combine(input.Root, "first"));
        var reader = input.Window.Workspace.Results!; var assertions = input.Window.DisplayedAssertions;
        var document = ((RichTextBox)input.Window.FindName("EvidenceText")).Document;
        var output = Path.Combine(input.Root, "occupied"); Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "keep.txt"), "original");
        try { await input.Window.RunTestsAsync(output); Assert.Fail("An occupied output directory must be rejected."); }
        catch (IOException exception) { Assert.That(exception.Message, Is.EqualTo("RESULT_DIRECTORY_NOT_EMPTY")); }
        Assert.That(input.Window.Workspace.Results, Is.SameAs(reader)); Assert.That(input.Window.Workspace.LastRun, Is.SameAs(first));
        Assert.That(ReferenceEquals(input.Window.DisplayedAssertions, assertions), Is.True);
        Assert.That(((RichTextBox)input.Window.FindName("EvidenceText")).Document, Is.SameAs(document));
        Assert.That((await reader.ReadAssertionsPageAsync(0, 1)).Entries.Single().RunId, Is.EqualTo(first.Summary.RunId));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(output, "keep.txt")), Is.EqualTo("original"));
    });

    [TestCase(false)]
    [TestCase(true)]
    public void ACompletedRunWithCanceledLoadingDoesNotDisplayThePreviousRunsRows(bool secondPage) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        Input? current = null; var cancelLoading = false;
        var observer = new RunObserver(value => { if (cancelLoading && value.Stage == ProtocolRunStage.Finished) current!.Window.Workspace.Cancel(); });
        await using var input = await Input.CreateAsync(0, 130, observer); current = input;
        var first = await input.Window.RunTestsAsync(Path.Combine(input.Root, "first"));
        var reader = input.Window.Workspace.Results!;
        var next = (Button)input.Window.FindName("NextPageButton"); var previous = (Button)input.Window.FindName("PreviousPageButton");
        var page = (TextBlock)input.Window.FindName("PageText");
        Assert.That(next.IsEnabled, Is.True); Assert.That(page.Text, Does.Contain("130"));
        if (secondPage)
        {
            var before = input.Window.DisplayedAssertions;
            next.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var wait = Stopwatch.StartNew();
            while (ReferenceEquals(before, input.Window.DisplayedAssertions) && wait.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10);
            Assert.That(input.Window.DisplayedAssertions[0].InstanceNumber, Is.EqualTo(101));
            Assert.That(previous.IsEnabled, Is.True);
        }
        cancelLoading = true;
        var second = await input.Window.RunTestsAsync(Path.Combine(input.Root, "second"));
        Assert.That(second.IsFinalized, Is.True); Assert.That(second.Summary.RunId, Is.Not.EqualTo(first.Summary.RunId));
        Assert.That(input.Window.Workspace.LastRun, Is.SameAs(second)); Assert.That(input.Window.Workspace.Results, Is.Null);
        Assert.That(input.Window.Workspace.ResultsLoadCanceled, Is.True);
        Assert.That(input.Window.DisplayedAssertions, Is.Empty);
        Assert.That(ProtocolResultPresentationTests.Text((RichTextBox)input.Window.FindName("EvidenceText")), Is.Empty);
        Assert.That(((TextBlock)input.Window.FindName("ResultSummaryText")).Text, Is.EqualTo(ProtocolTestUi.Text("Test.ResultLoadingCanceled")));
        Assert.Multiple(() =>
        {
            Assert.That(page.Text, Is.Empty, "An unloaded result must not retain the previous row range.");
            Assert.That(previous.IsEnabled, Is.False); Assert.That(next.IsEnabled, Is.False);
        });
        try
        {
            LocalizationRuntime.ChangeLanguage(AppLanguage.English);
            Assert.That(page.Text, Is.Empty); Assert.That(next.IsEnabled, Is.False); Assert.That(previous.IsEnabled, Is.False);
        }
        finally { LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
        Assert.Throws<ObjectDisposedException>(() => reader.ReadAssertionsPageAsync(0, 1));
        await input.Window.OpenResultsAsync(second.DirectoryPath);
        Assert.That(input.Window.DisplayedAssertions.All(row => row.RunId == second.Summary.RunId), Is.True);
        Assert.That(input.Window.DisplayedAssertions[0].InstanceNumber, Is.EqualTo(1));
        Assert.That(next.IsEnabled, Is.True); Assert.That(previous.IsEnabled, Is.False);
        var rows = input.Window.DisplayedAssertions;
        next.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        var timeout = Stopwatch.StartNew();
        while (ReferenceEquals(rows, input.Window.DisplayedAssertions) && timeout.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10);
        Assert.That(input.Window.DisplayedAssertions[0].InstanceNumber, Is.EqualTo(101));
        Assert.That(previous.IsEnabled, Is.True); Assert.That(next.IsEnabled, Is.False);
    });

    [Test]
    public void CancelingStartupAfterCanceledResultLoadingKeepsTheSavedSummary() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var pause = false;
        Input? current = null;
        var observer = new RunObserver(value =>
        {
            if (value.Stage == ProtocolRunStage.Finished) current!.Window.Workspace.Cancel();
            if (!pause || value.Stage != ProtocolRunStage.PreparingInput) return;
            entered.TrySetResult(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Preparation barrier timed out.");
        });
        await using var input = await Input.CreateAsync(0, 1, observer); current = input;
        var saved = await input.Window.RunTestsAsync(Path.Combine(input.Root, "saved"));
        var workspace = input.Window.Workspace;
        var summary = (TextBlock)input.Window.FindName("ResultSummaryText");
        var text = summary.Text; var tooltip = summary.ToolTip;
        var completion = await File.ReadAllBytesAsync(Path.Combine(saved.DirectoryPath, "completion.json"));
        Assert.That(workspace.Results, Is.Null); Assert.That(workspace.ResultsLoadCanceled, Is.True);
        Assert.That(text, Is.EqualTo(ProtocolTestUi.Text("Test.ResultLoadingCanceled")));
        pause = true;
        var rejected = Path.Combine(input.Root, "canceled"); var pending = input.Window.RunTestsAsync(rejected);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            ((Button)input.Window.FindName("StopCaseButton")).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        finally { release.Set(); }
        try { await pending; Assert.Fail("The next startup should be canceled before creating results."); }
        catch (OperationCanceledException) { }
        Assert.Multiple(() =>
        {
            Assert.That(workspace.LastRun, Is.SameAs(saved)); Assert.That(workspace.ResultsLoadCanceled, Is.True);
            Assert.That(summary.Text, Is.EqualTo(text), "The summary belongs to the retained saved run, not the canceled startup.");
            Assert.That(summary.ToolTip, Is.EqualTo(tooltip));
            Assert.That(input.Window.DisplayedAssertions, Is.Empty);
        });
        Assert.That(Directory.Exists(rejected), Is.False);
        Assert.That(await File.ReadAllBytesAsync(Path.Combine(saved.DirectoryPath, "completion.json")), Is.EqualTo(completion));
        try
        {
            LocalizationRuntime.ChangeLanguage(AppLanguage.English);
            Assert.That(summary.Text, Is.EqualTo(ProtocolTestUi.Text("Test.ResultLoadingCanceled")));
            Assert.That(summary.ToolTip, Is.EqualTo(saved.DirectoryPath));
        }
        finally { LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
        Assert.That(summary.Text, Is.EqualTo(text));
        await input.Window.OpenResultsAsync(saved.DirectoryPath);
        Assert.That(input.Window.DisplayedAssertions.Single().RunId, Is.EqualTo(saved.Summary.RunId));
    });

    [Test]
    public void ExplicitSaveAndSaveNewVersionUpdateTheSourceIdentity() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync(0, 1);
        await File.AppendAllTextAsync(input.CasePath, "\n");
        await input.Window.OpenCaseFileAsync(input.CasePath);
        var original = input.Window.Workspace.Document.SourceCase;
        await input.Window.SaveDocumentAsync();
        var document = input.Window.Workspace.Document;
        Assert.That(document.SourceCase!.ContentHash, Is.EqualTo(TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(input.CasePath))));
        Assert.That(document.SourceCase, Is.Not.EqualTo(original));
        var path = Path.Combine(input.Root, "v2.cantest.json"); await document.SaveNewVersionAsync(path, "2.0");
        Assert.That(document.SourceCase, Is.EqualTo(new ProtocolCaseSource(path, TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(path)))));
        document.New(); Assert.That(document.SourceCase, Is.Null);
    });

    private sealed record Input(string Root, string CasePath, ProtocolTestWindow Window) : IAsyncDisposable
    {
        public static async Task<Input> CreateAsync(int preconditions, int triggers, IProgress<ProtocolRunProgress>? observer = null)
        {
            ProtocolTestWindowTests.LoadStylesAndLanguage(false);
            var root = Path.Combine(Path.GetTempPath(), "review-regression-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            var dbc = Path.Combine(root, "independent.dbc"); var log = Path.Combine(root, "independent.asc");
            await File.WriteAllTextAsync(dbc, "BO_ 256 Packed: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\n SG_ B : 8|8@1+ (1,0) [0|255] \"\" ECU\n SG_ P : 16|8@1+ (1,0) [0|255] \"\" ECU\n");
            var text = new StringBuilder("base hex timestamps absolute\n");
            for (var i = 0; i < triggers; i++)
            {
                text.AppendLine(FormattableString.Invariant($"{1 + i * .002m:F3} 1 100 Rx d 3 00 01 01"));
                text.AppendLine(FormattableString.Invariant($"{1.001m + i * .002m:F3} 1 100 Rx d 3 01 01 01"));
            }
            await File.WriteAllTextAsync(log, text.ToString());
            TestSignalCondition Condition(string name) => new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Packed", name, ""), Value = TestOperand.Numeric(1) };
            var window = new ProtocolTestWindow(new ProtocolTestWorkspaceModel(runObserver: observer));
            window.SetDefinition(new() { Name = "Independent review regression", Rules = [new() { Name = "Independent rule", Trigger = Condition("A"), Target = Condition("B"), Preconditions = Enumerable.Range(0, preconditions).Select(_ => Condition("P")).ToArray() }] });
            await window.LoadDbcAsync(dbc); window.SetInput(log);
            var path = Path.Combine(root, "case.cantest.json"); await window.SaveDocumentAsync(path);
            return new(root, path, window);
        }
        public async ValueTask DisposeAsync() { await Window.DisposeForTestsAsync(); Window.Close(); Directory.Delete(Root, true); }
    }

    private sealed class RunObserver(Action<ProtocolRunProgress> report) : IProgress<ProtocolRunProgress>
    { public void Report(ProtocolRunProgress value) => report(value); }
}
