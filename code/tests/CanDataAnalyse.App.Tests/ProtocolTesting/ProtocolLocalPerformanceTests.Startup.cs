using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed partial class ProtocolLocalPerformanceTests
{
    [Test]
    [Explicit]
    [Category("M24Local")]
    public void MaximumConfigurationYieldsDuringStartupWithoutChangingEvidence() => OnDispatcher(async () =>
    {
        var root = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-phase-16", "startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); TestContext.Progress.WriteLine("M24 startup artifacts: " + root);
        var input = await CreateMixedScaleAsync(root, 128, 1);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))));
        await using var probe = new UiProbe(window);
        try
        {
            window.SetDefinition(input.Definition); await window.LoadDbcAsync(input.Dbc); window.SetInput(input.Log);
            await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json")); window.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var clock = Stopwatch.StartNew(); window.Workspace.Document.Edit(window.Workspace.Document.Definition);
            var unchangedEdit = clock.Elapsed.TotalMilliseconds;
            clock.Restart(); Assert.That(window.Workspace.Validate(), Is.Empty);
            var validation = clock.Elapsed.TotalMilliseconds;
            clock.Restart(); _ = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(window.Workspace.Document.Definition));
            var snapshot = clock.Elapsed.TotalMilliseconds;
            clock.Restart(); var preparation = new OfflineProtocolTestService().RunToStoreAsync(window.Workspace.Document.Definition,
                input.Dbc, new(input.Log), Path.Combine(root, "service-result"));
            var serviceFirstYield = clock.Elapsed.TotalMilliseconds;
            await preparation;
            await probe.StartAsync(input.Dbc, input.Log);
            probe.Measure("UnchangedDocumentEditMilliseconds", unchangedEdit); probe.Measure("ConfigurationValidationMilliseconds", validation);
            probe.Measure("SnapshotRoundTripMilliseconds", snapshot); probe.Measure("ServiceFirstYieldMilliseconds", serviceFirstYield);
            clock.Restart(); var run = window.RunTestsAsync(Path.Combine(root, "result"));
            var firstYield = clock.Elapsed.TotalMilliseconds;
            probe.Measure("StartupFirstYieldMilliseconds", firstYield);
            var saved = await run;
            Assert.That(saved.IsFinalized, Is.True); Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            Assert.That(saved.RetainedAssertionCount, Is.EqualTo(512));
            clock.Restart(); window.UpdateLayout();
            probe.Measure("FirstResultLayoutMilliseconds", clock.Elapsed.TotalMilliseconds);
            clock.Restart();
            typeof(ProtocolTestWindow).GetMethod("RefreshResultLabels", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            probe.Measure("ResultSummaryRebindingMilliseconds", clock.Elapsed.TotalMilliseconds);
            var identities = input.Definition.Rules.Select((r, index) => (r.Id, Group: index / 4)).ToDictionary(i => i.Id);
            long offset = 0;
            while (offset < 512)
            {
                var page = await window.Workspace.Results!.ReadAssertionsPageAsync(offset, 100);
                Assert.That(page.TotalCount, Is.EqualTo(512)); Assert.That(page.Entries, Is.Not.Empty);
                foreach (var row in page.Entries) { AssertMixedScaleRow(row, identities[row.RuleId].Group, 0, 128); offset++; }
            }
            await probe.FinishAsync(root, saved);
            TestContext.Progress.WriteLine($"Startup first yield: {firstYield:F1} ms; unchanged edit: {unchangedEdit:F1} ms; validation: {validation:F1} ms");
            Assert.That(firstYield, Is.LessThan(100), "Startup preparation must yield the UI within the local 100 ms budget.");
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });
}
