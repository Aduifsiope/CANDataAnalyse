using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class TestCaseRevisionStoreTests
{
    private string directory = null!;
    private TestCaseRevisionStore store = null!;
    [SetUp] public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "test-revisions-" + Guid.NewGuid().ToString("N"));
        store = new(Path.Combine(directory, "recovery"));
    }
    [TearDown] public void TearDown() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }

    [TestCase(false)]
    [TestCase(true)]
    public async Task DeletingANeverCreatedRecoveryIsAnIdempotentNoOp(bool parentExists)
    {
        if (parentExists) Directory.CreateDirectory(Path.Combine(directory, "recovery"));
        await store.DeleteRecoveryAsync(Guid.NewGuid());
        Assert.That((await store.GetRecoveryAsync()).Drafts, Is.Empty);
    }

    [Test]
    public async Task AFileBlockingTheRecoveryDirectoryStillReportsACleanupFailure()
    {
        Directory.CreateDirectory(directory); await File.WriteAllTextAsync(Path.Combine(directory, "recovery"), "Keep this file");
        Assert.CatchAsync<IOException>(() => store.DeleteRecoveryAsync(Guid.NewGuid()));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(directory, "recovery")), Is.EqualTo("Keep this file"));
    }

    [Test]
    public async Task OverwriteRetainsTheLatestFivePreviousVersionsWithoutChangingTheirIdentity()
    {
        var path = Path.Combine(directory, "case.cantest.json");
        var definition = new TestCaseDefinition { Rules = [new() { Name = "Rule" }] };
        for (var i = 0; i < 8; i++) await store.SaveAsync(path, definition with { Name = "Version " + i });
        var history = await store.GetHistoryAsync(path);
        Assert.That(history.Select(h => h.Definition.Name), Is.EqualTo(new[] { "Version 6", "Version 5", "Version 4", "Version 3", "Version 2" }));
        Assert.That(history.All(h => h.Definition.Id == definition.Id && h.Definition.Rules[0].Id == definition.Rules[0].Id), Is.True);
        Assert.That((await new TestCaseFileStore().LoadAsync(path)).Name, Is.EqualTo("Version 7"));
    }

    [Test]
    public async Task RecoveryPreservesUnsavedContentAndTimesWithoutTouchingTheFormalFile()
    {
        var path = Path.Combine(directory, "case.cantest.json");
        var saved = new TestCaseDefinition { Name = "Saved" };
        await store.SaveAsync(path, saved);
        var bytes = await File.ReadAllBytesAsync(path);
        var id = Guid.NewGuid();
        await store.WriteRecoveryAsync(id, path, 12, saved with { Name = "Unsaved" });
        var recovered = (await store.GetRecoveryAsync()).Drafts.Single();
        Assert.That(recovered.Definition.Name, Is.EqualTo("Unsaved"));
        Assert.That(recovered.Definition.Id, Is.EqualTo(saved.Id));
        Assert.That(recovered.Revision, Is.EqualTo(12));
        Assert.That(recovered.OriginalModifiedUtc, Is.Not.Null);
        Assert.That(recovered.CapturedUtc, Is.GreaterThanOrEqualTo(recovered.OriginalModifiedUtc));
        Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(bytes));
        await store.DeleteRecoveryAsync(id);
        Assert.That((await store.GetRecoveryAsync()).Drafts, Is.Empty);
    }

    [Test]
    public async Task ReturningToOlderContentStillArchivesEachDistinctOverwriteInOrder()
    {
        var path = Path.Combine(directory, "return.cantest.json");
        var definition = new TestCaseDefinition();
        foreach (var name in new[] { "A", "B", "A", "C" }) await store.SaveAsync(path, definition with { Name = name });
        Assert.That((await store.GetHistoryAsync(path)).Select(h => h.Definition.Name), Is.EqualTo(new[] { "A", "B", "A" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ArchiveOrFormalCommitFailureCannotDamageTheExistingFile(bool formalCommitFailure)
    {
        var path = Path.Combine(directory, "protected.cantest.json");
        await store.SaveAsync(path, new() { Name = "Do not overwrite" });
        var original = await File.ReadAllBytesAsync(path);
        if (formalCommitFailure) store = new(Path.Combine(directory, "drafts"), new(new FailingCommitter()));
        else await File.WriteAllTextAsync(path + ".history", "Synthetic directory failure");
        Assert.ThrowsAsync<IOException>(async () => await store.SaveAsync(path, new() { Name = "Failed replacement" }));
        Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(original));
        if (formalCommitFailure) Assert.That((await store.GetHistoryAsync(path)).Single().Definition.Name, Is.EqualTo("Do not overwrite"));
    }

    [Test]
    public async Task CanceledDraftUpdateKeepsTheLastCommittedRecovery()
    {
        var id = Guid.NewGuid(); await store.WriteRecoveryAsync(id, null, 1, new() { Name = "Committed" });
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        try { await store.WriteRecoveryAsync(id, null, 2, new() { Name = "Canceled" }, canceled.Token); Assert.Fail("Expected cancellation"); }
        catch (OperationCanceledException) { }
        Assert.That((await store.GetRecoveryAsync()).Drafts.Single().Definition.Name, Is.EqualTo("Committed"));
    }

    [Test]
    public async Task CorruptRecoveryCannotHideAnIndependentValidDraft()
    {
        var id = Guid.NewGuid(); await store.WriteRecoveryAsync(id, null, 1, new() { Name = "Valid" });
        var broken = Path.Combine(directory, "recovery", Guid.NewGuid().ToString("N") + ".revision.json");
        await File.WriteAllTextAsync(broken, "{broken");
        var scan = await store.GetRecoveryAsync();
        Assert.That(scan.Drafts.Single().Definition.Name, Is.EqualTo("Valid"));
        Assert.That(scan.Failures.Single().Path, Is.EqualTo(broken)); Assert.That(File.Exists(broken), Is.True);
    }

    [Test]
    public async Task RawInvalidEditorTextIsIntegrityCheckedAndNeverConvertedToZero()
    {
        var id = Guid.NewGuid();
        await store.WriteRecoveryAsync(id, null, 1, new(), recoveryFields: new Dictionary<string, string> { ["Rules[0].HoldMilliseconds"] = "not-a-number" });
        var draft = (await store.GetRecoveryAsync()).Drafts.Single();
        Assert.That(draft.RecoveryFields["Rules[0].HoldMilliseconds"], Is.EqualTo("not-a-number"));
        var text = await File.ReadAllTextAsync(draft.StoragePath);
        await File.WriteAllTextAsync(draft.StoragePath, text.Replace("not-a-number", "tampered-number", StringComparison.Ordinal));
        var scan = await store.GetRecoveryAsync();
        Assert.That(scan.Drafts, Is.Empty); Assert.That(scan.Failures.Single().Reason, Does.Contain("HASH_MISMATCH"));
    }

    [Test]
    public async Task RecoveryReportsCurrentFormalTimeAfterAnExternalModification()
    {
        var path = Path.Combine(directory, "changed.cantest.json");
        await store.SaveAsync(path, new()); await store.WriteRecoveryAsync(Guid.NewGuid(), path, 1, new());
        var time = DateTime.UtcNow.AddMinutes(1); File.SetLastWriteTimeUtc(path, time);
        var draft = (await store.GetRecoveryAsync()).Drafts.Single();
        Assert.That(draft.CurrentOriginalModifiedUtc!.Value.UtcDateTime, Is.EqualTo(File.GetLastWriteTimeUtc(path)));
        Assert.That(draft.CurrentOriginalModifiedUtc, Is.GreaterThan(draft.OriginalModifiedUtc));
    }

    [Test]
    public async Task OversizedRecoveryCannotReplaceAnExistingValidDraft()
    {
        var id = Guid.NewGuid(); await store.WriteRecoveryAsync(id, null, 1, new() { Name = "Safe" });
        Assert.ThrowsAsync<InvalidDataException>(async () => await store.WriteRecoveryAsync(id, null, 2, new(),
            recoveryFields: new Dictionary<string, string> { ["RawInput"] = new string('x', 8 * 1024 * 1024) }));
        Assert.That((await store.GetRecoveryAsync()).Drafts.Single().Definition.Name, Is.EqualTo("Safe"));
    }

    [Test]
    public async Task DuplicateMetadataAndMismatchedRecoveryNamesAreReportedWithoutDeletingFiles()
    {
        var id = Guid.NewGuid(); await store.WriteRecoveryAsync(id, null, 1, new());
        var draft = (await store.GetRecoveryAsync()).Drafts.Single(); var text = await File.ReadAllTextAsync(draft.StoragePath);
        await File.WriteAllTextAsync(draft.StoragePath, text.Replace("\"FormatVersion\": 1,", "\"FormatVersion\": 1, \"FormatVersion\": 1,"));
        Assert.That((await store.GetRecoveryAsync()).Failures.Single().Reason, Does.Contain("DUPLICATE_FIELD"));
        await File.WriteAllTextAsync(draft.StoragePath, text);
        var wrong = Path.Combine(directory, "recovery", Guid.NewGuid().ToString("N") + ".revision.json");
        File.Move(draft.StoragePath, wrong);
        Assert.That((await store.GetRecoveryAsync()).Failures.Single().Reason, Does.Contain("ID_MISMATCH"));
        Assert.That(File.Exists(wrong), Is.True);
    }

    [Test]
    public async Task MovingAFormalFileWithItsHistoryRestoresToTheOpenedPathNotTheArchivedPath()
    {
        var path = Path.Combine(directory, "before.cantest.json");
        await store.SaveAsync(path, new() { Name = "Old" }); await store.SaveAsync(path, new() { Name = "Current" });
        var moved = Path.Combine(directory, "after.cantest.json");
        File.Move(path, moved); Directory.Move(path + ".history", moved + ".history");
        var history = (await store.GetHistoryAsync(moved)).Single();
        Assert.That(history.OriginalPath, Is.EqualTo(moved)); Assert.That(history.Definition.Name, Is.EqualTo("Old"));
        Assert.That(File.Exists(path), Is.False); Assert.That((await new TestCaseFileStore().LoadAsync(moved)).Name, Is.EqualTo("Current"));
    }

    private sealed class FailingCommitter : ITestCaseFileCommitter
    { public void Commit(string preparedPath, string destinationPath) => throw new IOException("Synthetic commit failure"); }
}
