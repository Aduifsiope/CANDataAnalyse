using System.Text.Json;
using System.Text.Json.Serialization;

namespace CanDataAnalyse.Core.ProtocolTesting.Storage;

public sealed record TestCaseRevision(Guid Id, string StoragePath, string? OriginalPath, long Revision,
    DateTimeOffset CapturedUtc, DateTimeOffset? OriginalModifiedUtc, string ContentHash, TestCaseDefinition Definition)
{
    public IReadOnlyDictionary<string, string> RecoveryFields { get; init; } = new Dictionary<string, string>();
    public DateTimeOffset? CurrentOriginalModifiedUtc { get; init; }
}
public sealed record TestCaseRevisionFailure(string Path, string Reason);
public sealed record TestCaseRecoveryScan(IReadOnlyList<TestCaseRevision> Drafts, IReadOnlyList<TestCaseRevisionFailure> Failures);
public sealed record SavedTestCaseRevision(SavedTestCaseFile File, string? MaintenanceWarning);

public sealed class TestCaseRevisionStore(string recoveryDirectory, TestCaseFileStore? files = null)
{
    private readonly string recoveryDirectory = Path.GetFullPath(recoveryDirectory);
    private readonly TestCaseFileStore files = files ?? new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private const long MaximumFileBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    { WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public Task<SavedTestCaseRevision> SaveAsync(string path, TestCaseDefinition definition,
        CancellationToken token = default, bool createOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path); ArgumentNullException.ThrowIfNull(definition);
        if (TestCaseStructure.GetError(definition) is { } error)
            return Task.FromException<SavedTestCaseRevision>(new InvalidDataException($"TEST_STRUCTURE_INVALID: {error}"));
        var snapshot = TestCaseSnapshot.Detach(definition);
        return Task.Run(() => SaveCoreAsync(path, snapshot, token, createOnly), token);
    }

    private async Task<SavedTestCaseRevision> SaveCoreAsync(string path, TestCaseDefinition snapshot, CancellationToken token, bool createOnly)
    {
        path = Path.GetFullPath(path);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var historyDirectory = path + ".history";
            if (!createOnly && File.Exists(path))
            {
                var previous = await files.LoadAsync(path, token).ConfigureAwait(false);
                var history = await ReadDirectoryAsync(historyDirectory, token).ConfigureAwait(false);
                var hash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(previous));
                if (history.FirstOrDefault()?.ContentHash != hash)
                {
                    var id = Guid.NewGuid();
                    await WriteAsync(Path.Combine(historyDirectory, $"{DateTime.UtcNow.Ticks:D19}-{id:N}.revision.json"),
                        Create(id, path, 0, previous), token).ConfigureAwait(false);
                }
            }
            var saved = await files.SaveAsync(path, snapshot, token, createOnly).ConfigureAwait(false);
            // Once committed, cleanup must not turn a successful formal save into a cancellation.
            string? warning = null;
            try
            {
                foreach (var old in (await ReadDirectoryAsync(historyDirectory, CancellationToken.None).ConfigureAwait(false)).Skip(5))
                    File.Delete(old.StoragePath);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            { warning = e.Message; }
            return new(saved, warning);
        }
        finally { gate.Release(); }
    }

    public Task<IReadOnlyList<TestCaseRevision>> GetHistoryAsync(string path, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            var fullPath = Path.GetFullPath(path);
            var revisions = await ReadDirectoryAsync(fullPath + ".history", token).ConfigureAwait(false);
            // History belongs to the file the user opened, even after moving its parent folder.
            return (IReadOnlyList<TestCaseRevision>)revisions.Select(r => r with { OriginalPath = fullPath }).ToArray();
        }, token);

    public Task WriteRecoveryAsync(Guid id, string? originalPath, long revision, TestCaseDefinition definition, CancellationToken token = default,
        IReadOnlyDictionary<string, string>? recoveryFields = null)
    {
        if (id == Guid.Empty || revision < 0) throw new ArgumentOutOfRangeException(nameof(revision));
        ArgumentNullException.ThrowIfNull(definition);
        if (TestCaseStructure.GetError(definition) is { } error)
            return Task.FromException(new InvalidDataException($"TEST_STRUCTURE_INVALID: {error}"));
        if (recoveryFields?.Any(p => p.Value is null) == true) throw new InvalidDataException("TEST_RECOVERY_FIELDS_INVALID");
        var snapshot = TestCaseSnapshot.Detach(definition);
        var fields = recoveryFields?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        return Task.Run(async () =>
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try { await WriteAsync(RecoveryPath(id), Create(id, originalPath is null ? null : Path.GetFullPath(originalPath), revision, snapshot, fields), token).ConfigureAwait(false); }
            finally { gate.Release(); }
        }, token);
    }

    public Task DeleteRecoveryAsync(Guid id, CancellationToken token = default) => Task.Run(async () =>
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            try { File.Delete(RecoveryPath(id)); }
            catch (DirectoryNotFoundException) when (!File.Exists(recoveryDirectory) && !Directory.Exists(recoveryDirectory))
            { /* No recovery directory means there is no draft to remove. */ }
        }
        finally { gate.Release(); }
    }, token);

    public Task<TestCaseRecoveryScan> GetRecoveryAsync(CancellationToken token = default) => Task.Run(async () =>
    {
        var drafts = new List<TestCaseRevision>(); var failures = new List<TestCaseRevisionFailure>();
        if (Directory.Exists(recoveryDirectory))
            foreach (var path in Directory.EnumerateFiles(recoveryDirectory, "*.revision.json"))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var draft = await ReadAsync(path, token).ConfigureAwait(false);
                    if (!string.Equals(Path.GetFileName(path), draft.Id.ToString("N") + ".revision.json", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("TEST_RECOVERY_ID_MISMATCH");
                    drafts.Add(draft with { CurrentOriginalModifiedUtc = draft.OriginalPath is { } original && File.Exists(original)
                        ? File.GetLastWriteTimeUtc(original) : null });
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
                { failures.Add(new(path, e.Message)); }
            }
        return new TestCaseRecoveryScan(drafts.OrderByDescending(d => d.CapturedUtc).ToArray(), failures);
    }, token);

    private string RecoveryPath(Guid id) => Path.Combine(recoveryDirectory, id.ToString("N") + ".revision.json");

    public static string SnapshotHash(TestCaseDefinition definition, IReadOnlyDictionary<string, string>? recoveryFields = null)
    {
        var bytes = TestCaseSerializer.Serialize(definition);
        if (recoveryFields is null || recoveryFields.Count == 0) return TestCaseSerializer.ContentHash(bytes);
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        hash.AppendData(bytes);
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(recoveryFields.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray()));
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static StoredRevision Create(Guid id, string? originalPath, long revision, TestCaseDefinition definition,
        Dictionary<string, string>? recoveryFields = null)
    {
        var bytes = TestCaseSerializer.Serialize(definition);
        using var json = JsonDocument.Parse(bytes);
        return new(1, id, originalPath, revision, DateTimeOffset.UtcNow,
            originalPath is not null && File.Exists(originalPath) ? File.GetLastWriteTimeUtc(originalPath) : null,
            SnapshotHash(definition, recoveryFields), json.RootElement.Clone(), recoveryFields);
    }

    private static async Task<IReadOnlyList<TestCaseRevision>> ReadDirectoryAsync(string directory, CancellationToken token)
    {
        if (!Directory.Exists(directory)) return [];
        var revisions = new List<TestCaseRevision>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.revision.json"))
        {
            token.ThrowIfCancellationRequested();
            revisions.Add(await ReadAsync(path, token).ConfigureAwait(false));
        }
        return revisions.OrderByDescending(r => r.CapturedUtc).ThenByDescending(r => r.StoragePath, StringComparer.Ordinal).ToArray();
    }

    private static async Task<TestCaseRevision> ReadAsync(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        if (stream.Length > MaximumFileBytes) throw new InvalidDataException("TEST_REVISION_TOO_LARGE");
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        TestCaseSerializer.CheckDuplicateProperties(json.RootElement);
        var stored = json.RootElement.Deserialize<StoredRevision>(Options)
            ?? throw new InvalidDataException("TEST_REVISION_INVALID");
        if (stored.FormatVersion != 1 || stored.Id == Guid.Empty || stored.Revision < 0 || stored.Revision == long.MaxValue)
            throw new InvalidDataException("TEST_REVISION_INVALID");
        if (stored.RecoveryFields?.Any(p => p.Value is null) == true) throw new InvalidDataException("TEST_RECOVERY_FIELDS_INVALID");
        var definition = TestCaseSerializer.Deserialize(System.Text.Encoding.UTF8.GetBytes(stored.Definition.GetRawText()));
        if (SnapshotHash(definition, stored.RecoveryFields) != stored.ContentHash)
            throw new InvalidDataException("TEST_REVISION_HASH_MISMATCH");
        return new(stored.Id, Path.GetFullPath(path), stored.OriginalPath, stored.Revision, stored.CapturedUtc,
            stored.OriginalModifiedUtc, stored.ContentHash, definition)
        { RecoveryFields = stored.RecoveryFields is null ? new Dictionary<string, string>() :
            new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(stored.RecoveryFields) };
    }

    private static async Task WriteAsync(string path, StoredRevision revision, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(revision, Options);
        if (bytes.LongLength > MaximumFileBytes) throw new InvalidDataException("TEST_REVISION_TOO_LARGE");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false); stream.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private sealed record StoredRevision(int FormatVersion, Guid Id, string? OriginalPath, long Revision,
        DateTimeOffset CapturedUtc, DateTimeOffset? OriginalModifiedUtc, string ContentHash, JsonElement Definition,
        Dictionary<string, string>? RecoveryFields = null);
}
