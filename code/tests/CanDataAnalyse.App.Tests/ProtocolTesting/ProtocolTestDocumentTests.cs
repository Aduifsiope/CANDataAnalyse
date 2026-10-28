using System.IO;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class ProtocolTestDocumentTests
{
    [Test]
    public async Task RecoveryLoadsAsUnsavedAndAFollowingSaveClearsOnlyItsDraft()
    {
        var directory = Path.Combine(Path.GetTempPath(), "document-recovery-" + Guid.NewGuid().ToString("N"));
        var revisions = new TestCaseRevisionStore(Path.Combine(directory, "drafts"));
        var document = new ProtocolTestDocument(revisions: revisions);
        var path = Path.Combine(directory, "case.cantest.json");
        try
        {
            document.Edit(new() { Name = "Saved" }); await document.SaveAsync(path);
            document.Edit(document.Definition with { Name = "Recover me" }); await document.WriteRecoveryAsync();
            var recovered = (await revisions.GetRecoveryAsync()).Drafts.Single();
            var other = Guid.NewGuid(); await revisions.WriteRecoveryAsync(other, null, 1, new() { Name = "Other" });
            var replacement = new ProtocolTestDocument(revisions: revisions); replacement.Restore(recovered, isRecovery: true);
            Assert.That(replacement.IsDirty, Is.True);
            Assert.That(replacement.Definition.Name, Is.EqualTo("Recover me"));
            Assert.That((await new TestCaseFileStore().LoadAsync(path)).Name, Is.EqualTo("Saved"));
            await revisions.DeleteRecoveryAsync(recovered.Id);
            await replacement.WriteRecoveryAsync();
            Assert.That((await revisions.GetRecoveryAsync()).Drafts.Any(d => d.Id == recovered.Id), Is.True,
                "Restoring a draft that was explicitly discarded during replacement must create recovery again.");
            await replacement.SaveAsync();
            Assert.That(replacement.IsDirty, Is.False);
            Assert.That((await revisions.GetRecoveryAsync()).Drafts.Select(d => d.Id), Is.EqualTo(new[] { other }));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Test]
    public async Task RecoveryQueuedDuringAnOlderSaveRetainsTheNewerEditingSnapshot()
    {
        var directory = Path.Combine(Path.GetTempPath(), "document-race-" + Guid.NewGuid().ToString("N"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var files = new TestCaseFileStore(new BlockingCommitter(entered, release));
        var store = new TestCaseRevisionStore(Path.Combine(directory, "drafts"), files);
        var document = new ProtocolTestDocument(files, store);
        var path = Path.Combine(directory, "case.cantest.json");
        document.Edit(new() { Name = "Save snapshot" }); var save = document.SaveAsync(path);
        Task draft = Task.CompletedTask;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            document.Edit(document.Definition with { Name = "New edits" });
            draft = document.WriteRecoveryAsync(); release.Set(); await save; await draft;
            Assert.That(document.IsDirty, Is.True);
            Assert.That((await store.GetRecoveryAsync()).Drafts.Single().Definition.Name, Is.EqualTo("New edits"));
            Assert.That((await store.GetRecoveryAsync()).Drafts.Single().OriginalPath, Is.EqualTo(path));
            Assert.That((await new TestCaseFileStore().LoadAsync(path)).Name, Is.EqualTo("Save snapshot"));
        }
        finally { release.Set(); await save; await draft; if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Test]
    public async Task NewVersionKeepsIdentityUsesANewPathAndLeavesTheSourceUntouched()
    {
        var directory = Path.Combine(Path.GetTempPath(), "document-version-" + Guid.NewGuid().ToString("N"));
        var document = new ProtocolTestDocument(revisions: new(Path.Combine(directory, "drafts")));
        var source = Path.Combine(directory, "v1.cantest.json"); var target = Path.Combine(directory, "v2.cantest.json");
        try
        {
            var definition = new TestCaseDefinition { Name = "Case", Rules = [new() { Name = "Rule" }] };
            document.Edit(definition); await document.SaveAsync(source); var bytes = await File.ReadAllBytesAsync(source);
            Assert.ThrowsAsync<ArgumentException>(async () => await document.SaveNewVersionAsync(target, "1.0"));
            Assert.ThrowsAsync<InvalidOperationException>(async () => await document.SaveNewVersionAsync(source, "2.0"));
            await document.SaveNewVersionAsync(target, "2.0");
            Assert.That(document.Definition.Id, Is.EqualTo(definition.Id)); Assert.That(document.Definition.Rules[0].Id, Is.EqualTo(definition.Rules[0].Id));
            Assert.That(document.Definition.UserVersion, Is.EqualTo("2.0")); Assert.That(document.FilePath, Is.EqualTo(target));
            Assert.That(document.IsDirty, Is.False); Assert.That(await File.ReadAllBytesAsync(source), Is.EqualTo(bytes));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Test]
    public async Task ExplicitDiscardRemovesRecoveryAndARepeatedUnchangedEditDoesNotAdvanceRevision()
    {
        var directory = Path.Combine(Path.GetTempPath(), "document-discard-" + Guid.NewGuid().ToString("N"));
        var store = new TestCaseRevisionStore(Path.Combine(directory, "drafts"));
        var document = new ProtocolTestDocument(revisions: store);
        try
        {
            document.Edit(new() { Name = "Draft" }); var revision = document.Revision;
            document.Edit(document.Definition); Assert.That(document.Revision, Is.EqualTo(revision));
            await document.WriteRecoveryAsync(); await document.DiscardRecoveryAsync();
            Assert.That((await store.GetRecoveryAsync()).Drafts, Is.Empty); Assert.That(document.LastRecoveryUtc, Is.Null);
            Assert.That(document.IsDirty, Is.True);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Test]
    public async Task QueuedRecoveryForAReplacedDocumentCannotCreateAStaleDraft()
    {
        var directory = Path.Combine(Path.GetTempPath(), "document-generation-" + Guid.NewGuid().ToString("N"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var files = new TestCaseFileStore(new BlockingCommitter(entered, release));
        var store = new TestCaseRevisionStore(Path.Combine(directory, "drafts"), files);
        var document = new ProtocolTestDocument(files, store);
        document.Edit(new() { Name = "Old" }); var save = document.SaveAsync(Path.Combine(directory, "old.cantest.json"));
        Task draft = Task.CompletedTask;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            document.Edit(document.Definition with { Name = "Old unsaved edits" }); draft = document.WriteRecoveryAsync();
            document.New(new() { Name = "New document" }); release.Set(); await save; await draft;
            Assert.That(document.FilePath, Is.Null); Assert.That(document.Definition.Name, Is.EqualTo("New document"));
            Assert.That((await store.GetRecoveryAsync()).Drafts, Is.Empty);
        }
        finally { release.Set(); await save; await draft; if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task SavingAnOldSnapshotCannotClearNewEditsOrReplaceANewDocument(bool newDocument)
    {
        var path = Path.Combine(Path.GetTempPath(), "document-" + Guid.NewGuid().ToString("N") + ".cantest.json");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        var document = new ProtocolTestDocument(new(new BlockingCommitter(entered, release)));
        document.Edit(new() { Name = "Original" });
        var save = document.SaveAsync(path);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (newDocument) document.New(new() { Name = "Other document" });
            else document.Edit(document.Definition with { Name = "Edited while saving" });
            release.Set();
            await save;
            Assert.That(document.IsDirty, Is.True);
            Assert.That(document.Definition.Name, Is.EqualTo(newDocument ? "Other document" : "Edited while saving"));
            Assert.That((await new TestCaseFileStore().LoadAsync(path)).Name, Is.EqualTo("Original"));
            Assert.That(document.FilePath, newDocument ? Is.Null : Is.EqualTo(path));
        }
        finally { release.Set(); await save; File.Delete(path); release.Dispose(); }
    }
    private sealed class BlockingCommitter(TaskCompletionSource entered, ManualResetEventSlim release) : ITestCaseFileCommitter
    {
        public void Commit(string preparedPath, string destinationPath)
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Synthetic save timeout");
            File.Move(preparedPath, destinationPath);
        }
    }
}
