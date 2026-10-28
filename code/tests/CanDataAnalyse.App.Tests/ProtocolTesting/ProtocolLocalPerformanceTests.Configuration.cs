using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed partial class ProtocolLocalPerformanceTests
{
    [Test]
    [Explicit]
    [Category("M24Local")]
    public void MaximumRunConfigurationOpensAndConfirmsWithoutBlockingTheUi() => OnDispatcher(async () =>
    {
        var root = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-phase-17", "configuration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); TestContext.Progress.WriteLine("M24 configuration artifacts: " + root);
        var input = await CreateMixedScaleAsync(root, 128, 1);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        await using var workspace = new ProtocolTestWorkspaceModel(document: new(revisions: new(Path.Combine(root, "drafts"))));
        workspace.Document.New(input.Definition); await workspace.LoadDbcAsync(input.Dbc);
        var owner = new ProtocolTestWindow(workspace); owner.Show();
        await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var clock = Stopwatch.StartNew();
        _ = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(workspace.Document.Definition));
        var snapshot = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var empty = new ProtocolRunConfigurationWindow(workspace.Document.Definition with { Rules = [], Parameters = [] }, workspace.Signals, root, workspace.Database!, workspace.DbcHash!);
        var emptyConstruction = clock.Elapsed.TotalMilliseconds; empty.Close();
        clock.Restart();
        var dialog = new ProtocolRunConfigurationWindow(workspace.Document.Definition, workspace.Signals, root, workspace.Database!, workspace.DbcHash!) { Owner = owner };
        var construction = clock.Elapsed.TotalMilliseconds;
        try
        {
            dialog.Show(); await dialog.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            dialog.OutputBox.Text = " ";
            var start = ((DockPanel)dialog.Content).Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault);
            clock.Restart(); start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var firstYield = clock.Elapsed.TotalMilliseconds;
            while (dialog.Issues.Count == 0) { await Task.Delay(10); Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5))); }
            Assert.That(dialog.Issues.Single().Code, Is.EqualTo("OUTPUT_DIRECTORY_INVALID"));
            Assert.That(dialog.ResultDirectory, Is.Empty);
            await File.WriteAllTextAsync(Path.Combine(root, "metrics.json"), JsonSerializer.Serialize(new
            { ConstructionMilliseconds = construction, EmptyConstructionMilliseconds = emptyConstruction, SnapshotMilliseconds = snapshot,
                ConfirmationFirstYieldMilliseconds = firstYield, Rules = 512, ConditionReferences = 4096 }, new JsonSerializerOptions { WriteIndented = true }));
            TestContext.Progress.WriteLine($"Configuration construction {construction:F1} ms; confirmation first yield {firstYield:F1} ms");
            Assert.That(construction, Is.LessThan(100), "Opening the run configuration must stay within the local UI budget.");
            Assert.That(firstYield, Is.LessThan(100), "Confirmation validation must yield the UI within the local budget.");
        }
        finally { dialog.Close(); await owner.DisposeForTestsAsync(); owner.Close(); }
    });
}
