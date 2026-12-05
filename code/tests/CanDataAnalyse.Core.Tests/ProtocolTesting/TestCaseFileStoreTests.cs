using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class TestCaseFileStoreTests
{
    private string directory = null!;
    private string PathName => Path.Combine(directory, "example.cantest.json");

    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "cantest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(directory, recursive: true);

    [Test]
    public async Task SavesDraftAndReturnsHashOfActualUtf8File()
    {
        var store = new TestCaseFileStore();
        var draft = new TestCaseDefinition { Rules = [new()] };
        var saved = await store.SaveAsync(PathName, draft);
        var loaded = await store.LoadAsync(PathName);
        Assert.Multiple(() =>
        {
            Assert.That(saved.ContentHash, Is.EqualTo(TestCaseSerializer.ContentHash(File.ReadAllBytes(PathName))));
            Assert.That(loaded.Id, Is.EqualTo(draft.Id));
            Assert.That(loaded.Rules[0].Trigger.Signal, Is.Null);
            Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(1));
        });
    }

    [Test]
    public async Task CommitFailureLeavesOriginalFileIntactAndRemovesPreparedFile()
    {
        var source = new TestCaseDefinition { Name = "original" };
        await new TestCaseFileStore().SaveAsync(PathName, source);
        var before = File.ReadAllBytes(PathName);
        var store = new TestCaseFileStore(new FailingCommitter());
        Assert.ThrowsAsync<IOException>(async () => await store.SaveAsync(PathName, source with { Name = "replacement" }));
        Assert.That(File.ReadAllBytes(PathName), Is.EqualTo(before));
        Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(1));
    }

    [Test]
    public async Task InvalidStructuralWriteAndCanceledWriteCannotDamageOriginal()
    {
        var store = new TestCaseFileStore();
        var source = new TestCaseDefinition { Name = "original" };
        await store.SaveAsync(PathName, source);
        var before = File.ReadAllBytes(PathName);
        Assert.ThrowsAsync<InvalidDataException>(async () => await store.SaveAsync(PathName, source with { FormatVersion = 4 }));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.That(async () => await store.SaveAsync(PathName, source with { Name = "replacement" }, cancellation.Token), Throws.InstanceOf<OperationCanceledException>());
        Assert.That(File.ReadAllBytes(PathName), Is.EqualTo(before));
    }

    [Test]
    public async Task CreateOnlyDoesNotReplaceAnExistingCase()
    {
        var store = new TestCaseFileStore();
        await store.SaveAsync(PathName, new() { Name = "original" });
        var before = File.ReadAllBytes(PathName);
        Assert.ThrowsAsync<IOException>(async () => await store.SaveAsync(PathName, new() { Name = "replacement" }, createOnly: true));
        Assert.That(File.ReadAllBytes(PathName), Is.EqualTo(before));
        Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(1));
    }

    [Test]
    public async Task ExistingFileIsReplacedWithoutLeavingTemporaryFiles()
    {
        var store = new TestCaseFileStore();
        var first = new TestCaseDefinition { Name = "first" };
        await store.SaveAsync(PathName, first);
        await store.SaveAsync(PathName, first with { Name = "second" });
        Assert.That((await store.LoadAsync(PathName)).Name, Is.EqualTo("second"));
        Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(1));
    }

    private sealed class FailingCommitter : ITestCaseFileCommitter
    {
        public void Commit(string preparedPath, string destinationPath)
        {
            Assert.That(File.Exists(preparedPath), Is.True);
            throw new IOException("Simulated commit failure.");
        }
    }
}
