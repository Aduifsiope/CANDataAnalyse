using System.IO;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolManualResultLoadingTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void AllGridHeadersFollowLiveLanguageChanges(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english); var window = new ProtocolTestWindow();
        try
        {
            ((TabControl)window.FindName("WorkspaceTabs")).SelectedItem = window.FindName("ResultsTab"); window.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            LocalizationRuntime.ChangeLanguage(english ? AppLanguage.SimplifiedChinese : AppLanguage.English);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            CheckVisible((DataGrid)window.FindName("SummaryGrid"), "Test.RuleName");
            CheckVisible((DataGrid)window.FindName("InstanceGrid"), "Test.RuleName");
            CheckVisible((DataGrid)window.FindName("InstanceGrid"), "Test.Instance", 1);
            Check("RuleGrid", ["Test.Enabled", "Test.RuleName", "Test.Trigger", "Test.Target", "Test.AssertionMode", "Test.Timing", "Test.Validation"]);
            Check("ParameterGrid", ["Test.ParameterName", "Test.ParameterType", "Test.DefaultValue", "Test.Unit", "Test.Description"]);
            Check("SummaryGrid", ["Test.RuleName", "Test.Verdict", "Test.Count.Triggers", "Test.Count.Passed", "Test.Count.Violations", "Test.Count.Indeterminate", "Test.Count.NotApplicable", "Test.Count.Canceled", "Test.Count.Ignored", "Test.Count.Replaced", "Test.Count.Pending"]);
            Check("InstanceGrid", ["Test.RuleName", "Test.Instance", "Test.Verdict", "Test.TriggerSeconds", "Test.ObservationSeconds", "Test.Reason"]);
            LocalizationRuntime.ChangeLanguage(english ? AppLanguage.English : AppLanguage.SimplifiedChinese);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            CheckVisible((DataGrid)window.FindName("SummaryGrid"), "Test.RuleName");
            CheckVisible((DataGrid)window.FindName("InstanceGrid"), "Test.RuleName");
            CheckVisible((DataGrid)window.FindName("InstanceGrid"), "Test.Instance", 1);
            void Check(string name, string[] keys)
            {
                var grid = (DataGrid)window.FindName(name); Assert.That(grid.Columns.Count, Is.EqualTo(keys.Length));
                for (var i = 0; i < keys.Length; i++) Assert.That(grid.Columns[i].Header, Is.EqualTo(ProtocolTestUi.Text(keys[i])), name + " column " + i);
            }
            void CheckVisible(DataGrid grid, string key, int column = 0)
            {
                var header = Descendants(grid).OfType<DataGridColumnHeader>().Single(h => h.Column == grid.Columns[column]);
                Assert.That(header.Content, Is.EqualTo(ProtocolTestUi.Text(key)), "The actual visible header must refresh without being rebuilt.");
            }
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });
    private static IEnumerable<System.Windows.DependencyObject> Descendants(System.Windows.DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    [TestCase("cancel")]
    [TestCase("concurrent-command")]
    [TestCase("dispose")]
    [TestCase("invalid-result")]
    public void ManualLoadingOwnsItsLifetimeWithoutReplacingResultsEarly(string scenario) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = Path.Combine(Path.GetTempPath(), "manual-result-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var dbc = Path.Combine(root, "independent.dbc"); var log = Path.Combine(root, "independent.asc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (2,3) [3|513] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (2,3) [3|513] "" ECU
            """);
        await File.WriteAllTextAsync(log, "base hex timestamps absolute\n0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n");
        var definition = new TestCaseDefinition { Name = "Independent manual open", Dbc = new("independent.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
            Rules = [new() { Name = "Physical value five",
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(5) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(5) } }] };
        var workspace = new ProtocolTestWorkspaceModel(document: new(revisions: new(Path.Combine(root, "drafts"))));
        Task? pending = null;
        try
        {
            workspace.Document.New(definition); await workspace.LoadDbcAsync(dbc); workspace.SetInput(log);
            await workspace.Document.SaveAsync(Path.Combine(root, "case.cantest.json"));
            var first = await workspace.RunAsync(Path.Combine(root, "first")); var oldReader = workspace.Results!;
            var second = await new OfflineProtocolTestService().RunToStoreAsync(definition, dbc, new(log), Path.Combine(root, "second"));
            var directory = second.DirectoryPath;
            if (scenario == "invalid-result") { directory = Path.Combine(root, "invalid"); Directory.CreateDirectory(directory); }
            var opening = workspace.OpenResultsAsync(directory); pending = opening;
            Assert.That(workspace.IsLoadingResults, Is.True);
            Assert.That(workspace.IsRunning, Is.False, "Opening a saved result is not another test run.");
            Assert.That(workspace.Results, Is.SameAs(oldReader)); Assert.That(workspace.LastRun, Is.SameAs(first));
            Assert.Throws<InvalidOperationException>(() => workspace.SetInput(log));
            if (scenario == "concurrent-command")
            {
                Assert.ThrowsAsync<InvalidOperationException>(async () => await workspace.OpenResultsAsync(directory));
                Assert.ThrowsAsync<InvalidOperationException>(async () => await workspace.RunAsync(Path.Combine(root, "rejected")));
            }
            if (scenario == "dispose")
            {
                var disposal = workspace.DisposeAsync().AsTask();
                try { await opening; Assert.Fail("Disposal must cancel the pending read."); } catch (OperationCanceledException) { }
                await disposal; Assert.That(workspace.IsLoadingResults, Is.False);
                foreach (var path in Directory.EnumerateFiles(first.DirectoryPath).Concat(Directory.EnumerateFiles(second.DirectoryPath)))
                { using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
                return;
            }
            if (scenario is "cancel" or "concurrent-command")
            {
                workspace.Cancel();
                try { await opening; Assert.Fail("The manual read must honor cancellation."); } catch (OperationCanceledException) { }
            }
            else
            {
                try { await opening; Assert.Fail("An empty directory is not a valid result."); } catch (IOException) { }
            }
            Assert.That(workspace.IsLoadingResults, Is.False);
            Assert.That(workspace.Results, Is.SameAs(oldReader)); Assert.That(workspace.LastRun, Is.SameAs(first));
            var original = (await oldReader.ReadAssertionsPageAsync(0, 1)).Entries.Single();
            Assert.That(original.TriggerSeconds, Is.EqualTo(1m)); Assert.That(original.TriggerSource.FirstLine, Is.EqualTo(4));
            Assert.That(original.Target!.NumericValue, Is.EqualTo(5m)); Assert.That(original.Target.Source.FirstLine, Is.EqualTo(3));
            Assert.That(original.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
            await workspace.OpenResultsAsync(second.DirectoryPath);
            Assert.That(workspace.Results!.Summary!.RunId, Is.EqualTo(second.Summary.RunId));
            Assert.That(workspace.LastRun, Is.Null); Assert.That(workspace.ResultsLoadCanceled, Is.False);
            Assert.That(workspace.Document.Definition.Id, Is.EqualTo(definition.Id));
        }
        finally
        {
            workspace.Cancel();
            if (pending is not null) { try { await pending; } catch (Exception) { /* Preserve the test failure while releasing the pending read. */ } }
            await workspace.DisposeAsync(); Directory.Delete(root, true);
        }
    });
}
