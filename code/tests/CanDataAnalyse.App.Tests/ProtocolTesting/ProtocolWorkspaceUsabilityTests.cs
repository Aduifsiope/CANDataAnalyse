using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed partial class ProtocolWorkspaceUsabilityTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void WorkspaceNameDoesNotLimitItToOfflineTesting(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var window = new ProtocolTestWindow();
        try { Assert.That(window.Title, Is.EqualTo(english ? "Protocol Testing" : "协议测试")); }
        finally { await window.DisposeForTestsAsync(); window.Close(); }
    });

    [Test]
    public void NewCasesUseTheApplicationCaseDirectoryAndExistingCasesKeepTheirPath() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = Directory.CreateTempSubdirectory("case-root-").FullName;
        var library = new ProtocolCaseLibrary(root);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolTestWindow(new(document: new(revisions: new(Path.Combine(root, "drafts")))), library);
        try
        {
            window.SetDefinition(new() { Name = "../../CON:case", UserVersion = "1.0",
                FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new() });
            Assert.That(library.Root, Is.EqualTo(Path.Combine(root, "ProtocolTests", "Cases")));
            Assert.That(Path.GetDirectoryName(library.DefaultPath(window.Workspace.Document.Definition)), Is.EqualTo(library.Root));
            var collision = library.DefaultPath(window.Workspace.Document.Definition);
            await new TestCaseFileStore().SaveAsync(collision, new() { Name = "Previous case" });
            var save = (Button)window.FindName("SaveCaseButton");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (window.Workspace.Document.FilePath is null || !save.IsEnabled) await Task.Delay(10, timeout.Token);
            var saved = window.Workspace.Document.FilePath!;
            Assert.That(Path.GetDirectoryName(saved), Is.EqualTo(library.Root));
            Assert.That(saved, Is.Not.EqualTo(collision));
            Assert.That((await new TestCaseFileStore().LoadAsync(saved)).Name, Is.EqualTo("../../CON:case"));
            Assert.That((await new TestCaseFileStore().LoadAsync(collision)).Name, Is.EqualTo("Previous case"));
            var external = Path.Combine(root, "external.cantest.json");
            await window.SaveDocumentAsync(external); await window.SaveDocumentAsync();
            Assert.That(window.Workspace.Document.FilePath, Is.EqualTo(external));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });

    [Test]
    public async Task LibraryListsNestedCasesAndKeepsBrokenFilesVisibleWithoutMixingHistory()
    {
        var root = Path.Combine(Path.GetTempPath(), "case-scan-" + Guid.NewGuid().ToString("N"));
        var library = new ProtocolCaseLibrary(root); await library.EnsureDirectoryAsync();
        try
        {
            var files = new TestCaseFileStore();
            await files.SaveAsync(Path.Combine(library.Root, "one.cantest.json"), new() { Name = "One", UserVersion = "1.1" });
            await files.SaveAsync(Path.Combine(library.Root, "group", "two.cantest.json"), new() { Name = "Two", Rules = [new()] });
            await File.WriteAllTextAsync(Path.Combine(library.Root, "bad.cantest.json"), "not json");
            await File.WriteAllTextAsync(Path.Combine(library.Root, "ignored.revision.json"), "not a case");
            var rows = await library.ScanAsync();
            Assert.That(rows.Count, Is.EqualTo(3));
            Assert.That(rows.Single(r => r.Name == "One").Version, Is.EqualTo("1.1"));
            Assert.That(rows.Single(r => r.Name == "Two").RuleCount, Is.EqualTo(1));
            Assert.That(rows.Single(r => r.Name == "Two").RelativePath, Is.EqualTo(Path.Combine("group", "two.cantest.json")));
            Assert.That(rows.Single(r => r.Problem is not null).RelativePath, Is.EqualTo("bad.cantest.json"));
        }
        finally { Directory.Delete(root, true); }
    }
}
