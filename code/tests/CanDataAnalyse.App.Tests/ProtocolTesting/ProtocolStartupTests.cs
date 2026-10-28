using System.IO;
using System.Windows.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolStartupTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void BackgroundPreparationRetainsInvocationInputsAndEnablesStop(bool csv) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var preparation = new PreparationBarrier(Environment.CurrentManagedThreadId);
        await using var input = await Input.Create(csv, preparation);
        var originalHash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(input.Window.Workspace.Document.Definition));
        var overrides = new Dictionary<string, TestOperand> { ["expected"] = TestOperand.Numeric(13) };
        var run = input.Window.RunTestsAsync(input.Output, overrides);
        try
        {
            await preparation.WaitForEntryAsync(run);
            Assert.That(preparation.OnUiThread, Is.False);
            Assert.That(((Button)input.Window.FindName("StopCaseButton")).IsEnabled, Is.True);
            Assert.That(((Button)input.Window.FindName("RunCaseButton")).IsEnabled, Is.False);
            Assert.Throws<InvalidOperationException>(() => input.Window.Workspace.SetInput("other.asc"));
            overrides["expected"] = TestOperand.Numeric(999); input.Aliases[0] = "not-data";
            input.Window.Workspace.Document.Edit(input.Window.Workspace.Document.Definition with { Name = "Later revision" });
        }
        finally { preparation.Release.Set(); }
        var saved = await run;
        Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
        Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(saved.Summary.CaseContentHash, Is.EqualTo(originalHash));
        Assert.That(saved.Summary.Parameters.Single().Value.Number, Is.EqualTo(13));
        Assert.That(input.Window.Workspace.Results!.Definition.Name, Is.EqualTo("Startup boundary"));
        var row = input.Window.DisplayedAssertions.Single();
        Assert.That(row.TriggerSeconds, Is.EqualTo(1m)); Assert.That(row.ObservationSeconds, Is.EqualTo(1m));
        Assert.That(row.Target!.NumericValue, Is.EqualTo(13)); Assert.That(row.Target.EnumRawValue, Is.EqualTo(5));
        Assert.That(row.Target.Source.FirstLine, Is.EqualTo(csv ? 2 : 3));
        Assert.That(row.Target.AgeMilliseconds, Is.Zero);
        Assert.That(row.Target.Source.FilePath, Is.EqualTo(Path.Combine(input.Root, "synthetic." + (csv ? "csv" : "asc"))));
    });

    [TestCase(false)]
    [TestCase(true)]
    public void PreparationCanBeCanceledAndClosingWaitsForIt(bool close) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var preparation = new PreparationBarrier(Environment.CurrentManagedThreadId);
        await using var input = await Input.Create(false, preparation);
        var run = input.Window.RunTestsAsync(input.Output);
        Task? closing = null;
        try
        {
            await preparation.WaitForEntryAsync(run);
            Assert.That(preparation.OnUiThread, Is.False);
            if (close)
            {
                closing = input.Window.DisposeForTestsAsync();
                Assert.That(closing.IsCompleted, Is.False, "Closing must await the registered preparation operation.");
            }
            else ((Button)input.Window.FindName("StopCaseButton")).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        finally { preparation.Release.Set(); }
        try { await run; Assert.Fail("Canceling before result creation must not execute the run."); }
        catch (OperationCanceledException) { }
        if (closing is not null) await closing;
        Assert.That(input.Window.Workspace.IsBusy, Is.False);
        Assert.That(input.Window.Workspace.Results, Is.Null);
        Assert.That(File.Exists(Path.Combine(input.Output, "completion.json")), Is.False);
        Assert.That(Directory.Exists(input.Output), Is.False);
        if (!close)
        {
            var retry = await input.Window.RunTestsAsync(input.Output);
            Assert.That(retry.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            Assert.That(retry.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
            var row = input.Window.DisplayedAssertions.Single();
            Assert.That(row.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation)); Assert.That(row.Target!.NumericValue, Is.EqualTo(13));
            Assert.That(row.TriggerSeconds, Is.EqualTo(1m)); Assert.That(row.Target.Source.FirstLine, Is.EqualTo(3));
        }
    });

    [Test]
    public void BackgroundPreflightRejectsInvalidRulesWithoutReplacingThePreviousReader() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var preparation = new PreparationBarrier(Environment.CurrentManagedThreadId); preparation.Release.Set();
        await using var input = await Input.Create(false, preparation);
        var previousRun = await input.Window.RunTestsAsync(input.Output);
        var previousReader = input.Window.Workspace.Results;
        var definition = input.Window.Workspace.Document.Definition;
        input.Window.Workspace.Document.Edit(definition with { Rules = definition.Rules.Concat(definition.Rules).ToArray() });
        await input.Window.SaveDocumentAsync();
        var rejectedOutput = Path.Combine(input.Root, "rejected");
        try { await input.Window.RunTestsAsync(rejectedOutput); Assert.Fail("Duplicate rule identities must be rejected."); }
        catch (ProtocolTestConfigurationException exception) { Assert.That(exception.Issues, Is.Not.Empty); }
        Assert.That(input.Window.Workspace.Results, Is.SameAs(previousReader));
        Assert.That(input.Window.Workspace.LastRun, Is.SameAs(previousRun));
        Assert.That((await previousReader!.ReadAssertionsPageAsync(0, 1)).Entries.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(input.Window.Workspace.IsBusy, Is.False); Assert.That(Directory.Exists(rejectedOutput), Is.False);
    });

    private sealed class PreparationBarrier(int uiThread) : IProgress<ProtocolRunProgress>, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public bool OnUiThread { get; private set; }
        public async Task WaitForEntryAsync(Task run)
        {
            var first = await Task.WhenAny(Entered.Task, run).WaitAsync(TimeSpan.FromSeconds(5));
            if (first == run) { await run; Assert.Fail("Run completed before its preparation barrier."); }
        }
        public void Report(ProtocolRunProgress value)
        {
            if (value.Stage != ProtocolRunStage.PreparingInput) return;
            OnUiThread = Environment.CurrentManagedThreadId == uiThread; Entered.TrySetResult();
            if (!Release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Startup test barrier timed out.");
        }
        public void Dispose() => Release.Dispose();
    }

    private sealed record Input(string Root, ProtocolTestWindow Window, List<string> Aliases) : IAsyncDisposable
    {
        public string Output => Path.Combine(Root, "result");
        public static async Task<Input> Create(bool csv, IProgress<ProtocolRunProgress> progress)
        {
            var root = Path.Combine(Path.GetTempPath(), "startup-boundary-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            var dbc = Path.Combine(root, "synthetic.dbc");
            await File.WriteAllTextAsync(dbc, "BO_ 256 Packed: 8 ECU\n SG_ A : 0|8@1+ (2,3) [3|513] \"V\" ECU\n SG_ B : 8|8@1+ (2,3) [3|513] \"V\" ECU\n");
            var log = Path.Combine(root, "synthetic." + (csv ? "csv" : "asc"));
            await File.WriteAllTextAsync(log, csv ? "0.99,100,2,00 05,2,Tx,data\n1,100,2,01 05,2,Tx,data\n" :
                "base hex timestamps absolute\n0.99 2 100 Tx d 2 00 05\n1 2 100 Tx d 2 01 05\n");
            var aliases = new List<string> { "data" };
            var template = csv ? new CsvTemplate("Startup", CsvFileEncoding.Utf8, ",", 0, new(1, 2, 3, 4, Channel: 5, Direction: 6, FrameKind: 7),
                CsvTimestampFormat.RelativeNumber, CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes,
                FrameTextMappings: CsvFrameTextMappings.Default with { DataFrameAliases = aliases }) : null;
            ProtocolTestWindowTests.LoadStylesAndLanguage(false);
            var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts"))), runObserver: progress));
            window.SetDefinition(new() { Name = "Startup boundary", Dbc = new("synthetic.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
                Parameters = [new() { Name = "expected", Type = TestParameterType.Number, DefaultValue = TestOperand.Numeric(5), Unit = "V" }],
                Rules = [new() { Name = "Physical value", Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Packed", "A", "V"), Value = TestOperand.Numeric(5) },
                    Target = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Packed", "B", "V"), Value = TestOperand.Reference("expected") } }] });
            await window.LoadDbcAsync(dbc); window.SetInput(log, template); await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json"));
            Assert.That(window.Workspace.Validate(), Is.Empty);
            return new(root, window, aliases);
        }
        public async ValueTask DisposeAsync() { await Window.DisposeForTestsAsync(); Window.Close(); Directory.Delete(Root, true); }
    }
}
