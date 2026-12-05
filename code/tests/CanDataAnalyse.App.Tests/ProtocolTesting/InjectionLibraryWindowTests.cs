using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class InjectionLibraryWindowTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void InjectionLibraryFiltersLegacyAndShowsTestCountWithoutChangingDefaultScan(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var root = Path.Combine(Path.GetTempPath(), "injection-library-" + Guid.NewGuid().ToString("N"));
        var library = new ProtocolCaseLibrary(root);
        await library.EnsureDirectoryAsync();
        ProtocolCaseLibraryWindow? picker = null;
        try
        {
            var files = new TestCaseFileStore();
            await files.SaveAsync(Path.Combine(library.Root, "legacy.cantest.json"), new() { Name = "Legacy", Rules = [new()] });
            await files.SaveAsync(Path.Combine(library.Root, "mixed.cantest.json"), new()
            { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Mixed", InjectionSuite = new(), Rules = [new()] });
            await files.SaveAsync(Path.Combine(library.Root, "injection.cantest.json"), new()
            { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Injection", InjectionSuite = new() { Tests = [new(), new()] } });
            await File.WriteAllTextAsync(Path.Combine(library.Root, "broken.cantest.json"), "broken");
            Assert.That((await library.ScanAsync()).Count, Is.EqualTo(4));
            var rows = await library.ScanAsync(injectionOnly: true);
            Assert.That(rows.Count, Is.EqualTo(1));
            Assert.That(rows[0].Name, Is.EqualTo("Injection"));
            Assert.That(rows[0].InjectionTestCount, Is.EqualTo(2));
            picker = new(library, injectionOnly: true);
            await picker.RefreshAsync();
            Assert.That(picker.CaseGrid.Items.Count, Is.EqualTo(1));
            var count = picker.CaseGrid.Columns.OfType<DataGridTextColumn>()
                .Single(c => (c.Binding as Binding)?.Path.Path == "InjectionTestCount");
            Assert.That(count.Header, Is.EqualTo(ProtocolTestUi.Text("Injection.Library.CaseCount")));
            Assert.That(picker.CaseGrid.Columns.OfType<DataGridTextColumn>()
                .Any(c => (c.Binding as Binding)?.Path.Path == "RuleCount"), Is.False);
            Assert.That(Directory.GetFiles(library.Root).Length, Is.EqualTo(4));
        }
        finally { picker?.Close(); Directory.Delete(root, true); }
    });

    [Test]
    public void OpenCommandUsesTheInjectionLibraryUnderTheApplicationCaseDirectory() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = Path.Combine(Path.GetTempPath(), "injection-picker-" + Guid.NewGuid().ToString("N"));
        var library = new ProtocolCaseLibrary(root);
        await library.EnsureDirectoryAsync();
        var path = Path.Combine(library.Root, "suite.cantest.json");
        await new TestCaseFileStore().SaveAsync(path, new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Selected injection", InjectionSuite = new() });
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))), library);
        window.Show();
        var selected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = window.Dispatcher.BeginInvoke(async () =>
        {
            ProtocolCaseLibraryWindow? picker = null;
            try
            {
                picker = window.OwnedWindows.OfType<ProtocolCaseLibraryWindow>().Single();
                await picker.RefreshAsync();
                Assert.That(picker.CaseGrid.Items.Cast<ProtocolCaseEntry>().Single().FilePath, Is.EqualTo(path));
                var open = ((DockPanel)picker.Content).Children.OfType<StackPanel>()
                    .SelectMany(p => p.Children.OfType<Button>()).Single(b => b.IsDefault);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                selected.TrySetResult();
            }
            catch (Exception exception) { selected.TrySetException(exception); picker?.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        try
        {
            ((Button)window.FindName("OpenCaseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await selected.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (window.Workspace.Document.FilePath != path) await Task.Delay(10, timeout.Token);
            Assert.That(window.Workspace.Document.Definition.Name, Is.EqualTo("Selected injection"));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });
}
