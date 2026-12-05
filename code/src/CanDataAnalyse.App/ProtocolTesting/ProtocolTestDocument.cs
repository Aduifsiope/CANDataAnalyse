using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolTestDocument(TestCaseFileStore? files = null, TestCaseRevisionStore? revisions = null)
{
    private readonly TestCaseFileStore files = files ?? new();
    internal TestCaseRevisionStore Revisions { get; } = revisions ?? CreateDefaultRevisionStore(files);
    private readonly SemaphoreSlim saveGate = new(1, 1);
    private string? savedHash;
    private string? currentHash;
    private string CurrentHash => currentHash ??= TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(Definition));
    private long generation;
    private Guid recoveryId = Guid.NewGuid();
    private long lastRecoveryRevision = -1;
    private string? lastRecoveryHash;
    public long Revision { get; private set; }
    public DateTimeOffset? LastRecoveryUtc { get; private set; }
    public string? StorageWarning { get; private set; }
    internal bool OwnsRecovery(Guid id) => recoveryId == id;
    public TestCaseDefinition Definition { get; private set; } = new();
    public string? FilePath { get; private set; }
    public ProtocolCaseSource? SourceCase { get; private set; }
    public bool IsDirty => savedHash != CurrentHash;
    public event EventHandler? Changed;

    public void Edit(TestCaseDefinition definition)
    {
        var bytes = TestCaseSerializer.Serialize(definition); var hash = TestCaseSerializer.ContentHash(bytes);
        if (hash == CurrentHash) return;
        Definition = TestCaseSerializer.Deserialize(bytes); currentHash = hash; Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public void New(TestCaseDefinition? definition = null)
    {
        generation++;
        FilePath = savedHash = null;
        SourceCase = null;
        recoveryId = Guid.NewGuid(); Revision = 0; lastRecoveryRevision = -1; lastRecoveryHash = null; LastRecoveryUtc = null; StorageWarning = null;
        Edit(definition ?? new());
    }
    public async Task LoadAsync(string path, CancellationToken token = default)
    {
        var capturedGeneration = generation;
        var loaded = await files.LoadWithIdentityAsync(path, token);
        if (capturedGeneration != generation) return;
        generation++;
        Definition = loaded.Definition; SourceCase = loaded.Source;
        FilePath = loaded.Source.FilePath;
        savedHash = currentHash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(Definition));
        recoveryId = Guid.NewGuid(); Revision = 0; lastRecoveryRevision = -1; lastRecoveryHash = null; LastRecoveryUtc = null; StorageWarning = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public async Task SaveAsync(string? path = null, CancellationToken token = default, TestDbcBinding? preparedDbc = null, bool createOnly = false)
    {
        var destination = path ?? FilePath ?? throw new InvalidOperationException("TEST_PATH_REQUIRED");
        var snapshot = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(Definition));
        var originalDbc = Definition.Dbc;
        if (preparedDbc is not null) snapshot = snapshot with { Dbc = preparedDbc };
        var capturedGeneration = generation;
        var capturedRevision = Revision; var capturedId = recoveryId;
        await saveGate.WaitAsync(token);
        try
        {
            var saved = await Revisions.SaveAsync(destination, snapshot, token, createOnly);
            if (capturedGeneration != generation) return;
            if (preparedDbc is not null && Definition.Dbc == originalDbc) Edit(Definition with { Dbc = preparedDbc });
            FilePath = saved.File.FullPath;
            SourceCase = new(saved.File.FullPath, saved.File.ContentHash);
            savedHash = saved.File.ContentHash; StorageWarning = saved.MaintenanceWarning;
            if (lastRecoveryRevision <= capturedRevision)
            {
                try { await Revisions.DeleteRecoveryAsync(capturedId); }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { StorageWarning = e.Message; }
                if (capturedGeneration == generation) { LastRecoveryUtc = null; lastRecoveryRevision = -1; lastRecoveryHash = null; }
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
        finally { saveGate.Release(); }
    }

    public async Task SaveNewVersionAsync(string path, string version, CancellationToken token = default, TestDbcBinding? preparedDbc = null, bool createOnly = false)
    {
        if (FilePath is not null && string.Equals(System.IO.Path.GetFullPath(path), FilePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("TEST_NEW_VERSION_REQUIRES_NEW_PATH");
        var snapshot = TestCaseIdentity.NewVersion(Definition, version);
        var originalDbc = Definition.Dbc;
        if (preparedDbc is not null) snapshot = snapshot with { Dbc = preparedDbc };
        var sourceVersion = Definition.UserVersion;
        var capturedGeneration = generation; var capturedRevision = Revision; var id = recoveryId;
        await saveGate.WaitAsync(token);
        try
        {
            var saved = await Revisions.SaveAsync(path, snapshot, token, createOnly);
            if (capturedGeneration != generation) return;
            if (Definition.UserVersion == sourceVersion) Edit(Definition with { UserVersion = snapshot.UserVersion });
            if (preparedDbc is not null && Definition.Dbc == originalDbc) Edit(Definition with { Dbc = preparedDbc });
            FilePath = saved.File.FullPath; savedHash = saved.File.ContentHash; StorageWarning = saved.MaintenanceWarning;
            SourceCase = new(saved.File.FullPath, saved.File.ContentHash);
            if (lastRecoveryRevision <= capturedRevision)
            {
                try { await Revisions.DeleteRecoveryAsync(id); }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { StorageWarning = e.Message; }
                if (capturedGeneration == generation) { lastRecoveryRevision = -1; lastRecoveryHash = null; LastRecoveryUtc = null; }
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
        finally { saveGate.Release(); }
    }

    public async Task WriteRecoveryAsync(CancellationToken token = default, TestCaseDefinition? editorSnapshot = null,
        IReadOnlyDictionary<string, string>? recoveryFields = null)
    {
        var snapshot = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(editorSnapshot ?? Definition));
        var fields = recoveryFields?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var hash = TestCaseRevisionStore.SnapshotHash(snapshot, fields);
        if (hash == savedHash) return;
        var capturedGeneration = generation; var revision = Revision; var id = recoveryId;
        await saveGate.WaitAsync(token);
        try
        {
            if (capturedGeneration != generation || revision < Revision || hash == savedHash || hash == lastRecoveryHash) return;
            await Revisions.WriteRecoveryAsync(id, FilePath, revision, snapshot, token, fields);
            if (capturedGeneration != generation) return;
            lastRecoveryRevision = revision; lastRecoveryHash = hash; LastRecoveryUtc = DateTimeOffset.UtcNow;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        finally { saveGate.Release(); }
    }

    public async Task DiscardRecoveryAsync(CancellationToken token = default)
    {
        var id = recoveryId; var capturedGeneration = generation;
        await saveGate.WaitAsync(token);
        try
        {
            await Revisions.DeleteRecoveryAsync(id, token);
            if (capturedGeneration == generation) { lastRecoveryRevision = -1; lastRecoveryHash = null; LastRecoveryUtc = null; }
        }
        finally { saveGate.Release(); }
    }

    public void Restore(TestCaseRevision revision, bool isRecovery)
    {
        var snapshot = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(revision.Definition));
        generation++; Definition = snapshot;
        currentHash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(Definition)); savedHash = null;
        FilePath = revision.OriginalPath; Revision = revision.Revision + 1;
        SourceCase = null;
        recoveryId = isRecovery ? revision.Id : Guid.NewGuid();
        lastRecoveryRevision = isRecovery ? revision.Revision : -1;
        lastRecoveryHash = null;
        LastRecoveryUtc = isRecovery ? revision.CapturedUtc : null; StorageWarning = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal static TestCaseRevisionStore CreateDefaultRevisionStore(TestCaseFileStore? files = null) => new(
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanDataAnalyse", "ProtocolTests", "Recovery"), files);
}
