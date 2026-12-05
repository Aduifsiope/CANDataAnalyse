namespace CanDataAnalyse.Core.ProtocolTesting.Storage;

public sealed record SavedTestCaseFile(string FullPath, string ContentHash);
public sealed record LoadedTestCaseFile(TestCaseDefinition Definition, ProtocolCaseSource Source);

public interface ITestCaseFileCommitter
{
    // A failure must leave the existing destination intact.
    void Commit(string preparedPath, string destinationPath);
}

public sealed class TestCaseFileStore
{
    private readonly ITestCaseFileCommitter committer;

    public TestCaseFileStore(ITestCaseFileCommitter? committer = null) =>
        this.committer = committer ?? new AtomicFileCommitter();

    public async Task<TestCaseDefinition> LoadAsync(string path, CancellationToken cancellationToken = default)
        => (await LoadWithIdentityAsync(path, cancellationToken).ConfigureAwait(false)).Definition;

    public Task<LoadedTestCaseFile> LoadWithIdentityAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        return Task.Run(async () =>
        {
            var bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new LoadedTestCaseFile(TestCaseSerializer.Deserialize(bytes), new(fullPath, TestCaseSerializer.ContentHash(bytes)));
        }, cancellationToken);
    }

    public Task<SavedTestCaseFile> SaveAsync(string path, TestCaseDefinition definition,
        CancellationToken cancellationToken = default, bool createOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(definition);
        // Detach collections before background I/O; later editor changes must not affect this save.
        if (TestCaseStructure.GetError(definition) is { } error)
            return Task.FromException<SavedTestCaseFile>(new InvalidDataException($"TEST_STRUCTURE_INVALID: {error}"));
        var snapshot = TestCaseSnapshot.Detach(definition);
        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = TestCaseSerializer.Serialize(snapshot);
            var fullPath = Path.GetFullPath(path);
            var parent = Path.GetDirectoryName(fullPath)!;
            Directory.CreateDirectory(parent);
            var prepared = Path.Combine(parent, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var stream = new FileStream(prepared, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (createOnly) File.Move(prepared, fullPath);
                else committer.Commit(prepared, fullPath);
                // Do not report cancellation after a successful atomic commit.
                return new SavedTestCaseFile(fullPath, TestCaseSerializer.ContentHash(bytes));
            }
            finally
            {
                if (File.Exists(prepared)) File.Delete(prepared);
            }
        }, cancellationToken);
    }

    private sealed class AtomicFileCommitter : ITestCaseFileCommitter
    {
        public void Commit(string preparedPath, string destinationPath)
        {
            if (File.Exists(destinationPath)) File.Replace(preparedPath, destinationPath, destinationBackupFileName: null);
            else File.Move(preparedPath, destinationPath);
        }
    }
}
