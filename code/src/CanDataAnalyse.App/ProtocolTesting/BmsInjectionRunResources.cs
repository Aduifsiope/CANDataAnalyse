using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record BmsInjectionRunRequest(TestCaseDefinition Definition, string DbcPath,
    string ResultDirectory, Guid SessionId, int ChannelIndex)
{
    public ProtocolCaseSource? SourceCase { get; init; }
    public OnlineAscRecordingOptions? RecordingOptions { get; init; }
    public IReadOnlyDictionary<string, decimal>? InjectionOverrides { get; init; }
    public IReadOnlyDictionary<string, TestOperand>? ParameterOverrides { get; init; }
    public IReadOnlyCollection<Guid>? SelectedTestIds { get; init; }
    public BmsInjectionManualStart? ManualStart { get; init; }
}

internal sealed class BmsInjectionRunResources : IAsyncDisposable
{
    private readonly OnlineCanWorkspaceService workspace;
    private readonly CanChannelConfiguration configuration;
    private readonly List<IAsyncDisposable> held;
    private readonly object gate = new();
    private Task? disposal;
    private string? fault;
    private readonly string journalPath;
    private readonly IProtocolResultFileFactory files;
    private readonly SemaphoreSlim outputGate = new(1, 1);
    private int savedItems;
    private bool sealedResults;
    private readonly Guid[] itemRunIds;
    public Guid RunId { get; }
    public string DirectoryPath { get; }
    public BmsInjectionSuitePlan Plan { get; }
    public OnlineCanSession Session { get; }
    public OnlineRecordingLease RecordingLease { get; }

    private BmsInjectionRunResources(OnlineCanWorkspaceService workspace, Guid runId, string directory,
        BmsInjectionSuitePlan plan, OnlineCanSession session, CanChannelConfiguration configuration,
        OnlineRecordingLease recordingLease, List<IAsyncDisposable> held, string journalPath, IProtocolResultFileFactory files)
    {
        this.workspace = workspace; RunId = runId; DirectoryPath = directory; Plan = plan;
        Session = session; this.configuration = configuration; RecordingLease = recordingLease; this.held = held;
        this.journalPath = journalPath; this.files = files;
        itemRunIds = plan.Tests.Select(_ => Guid.NewGuid()).ToArray();
    }

    // No file I/O here: this guard is called by the independent receive/health runtime.
    public string? HealthError()
    {
        lock (gate)
        {
            if (fault is not null) return fault;
            if (disposal is not null) return "INJECTION_RESOURCES_CLOSED";
            var snapshot = Session.GetSnapshot();
            var channel = snapshot.Channels.SingleOrDefault(c => c.ChannelIndex == configuration.ChannelIndex);
            if (!ReferenceEquals(workspace.ActiveSession, Session) || snapshot.DeviceState != CanDeviceSessionState.Open ||
                channel?.State != CanChannelState.Running || channel.Configuration != configuration)
                return fault = "INJECTION_SOURCE_CHANGED";
            if (snapshot.Integrity != CanSessionIntegrity.Complete) return fault = "INJECTION_SOURCE_INCOMPLETE";
            var recording = workspace.RecordingSnapshot;
            if (recording is null || recording.RecordingId != RecordingLease.RecordingId || !recording.IsRecording ||
                !recording.IsComplete || (RecordingLease.OwnsRecording
                    ? recording.OwnerKind != OnlineRecordingOwnerKind.ProtocolTest || recording.OwnerTestRunId != RunId
                    : recording.OwnerKind != OnlineRecordingOwnerKind.Manual))
                return fault = "INJECTION_RECORDING_UNAVAILABLE";
            return null;
        }
    }

    public static async Task<BmsInjectionRunResources> PrepareAsync(OnlineCanWorkspaceService workspace,
        BmsInjectionRunRequest request, CancellationToken token = default,
        IProtocolResultFileFactory? files = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(request);
        token.ThrowIfCancellationRequested();
        // Detach all caller-owned collections before the first await.
        request = request with
        {
            Definition = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(request.Definition)),
            DbcPath = Path.GetFullPath(request.DbcPath), ResultDirectory = Path.GetFullPath(request.ResultDirectory),
            SourceCase = request.SourceCase is { } source ? source with { FilePath = Path.GetFullPath(source.FilePath) } : null,
            InjectionOverrides = request.InjectionOverrides?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            ParameterOverrides = request.ParameterOverrides?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            SelectedTestIds = request.SelectedTestIds?.ToArray()
        };
        var session = workspace.ActiveSession;
        var channel = session?.GetSnapshot().Channels.SingleOrDefault(c => c.ChannelIndex == request.ChannelIndex);
        if (request.SessionId == Guid.Empty || session?.SessionId != request.SessionId ||
            session.GetSnapshot().DeviceState != CanDeviceSessionState.Open ||
            channel is not { State: CanChannelState.Running, Configuration.Mode: CanChannelMode.Normal,
                Configuration.Protocol: CanProtocolType.ClassicCan })
            throw new InvalidDataException("INJECTION_SOURCE_UNAVAILABLE");
        if (session.GetSnapshot().Integrity != CanSessionIntegrity.Complete)
            throw new InvalidDataException("INJECTION_SOURCE_INCOMPLETE");
        var capability = session.Device.Capabilities.DeviceTimestamp;
        if (!capability.ReceiveTimestampAvailable || capability.Scope == CanDeviceTimestampScope.None)
            throw new InvalidDataException("INJECTION_TIME_SOURCE_UNAVAILABLE");

        var held = new List<IAsyncDisposable>();
        OnlineRecordingLease? recordingLease = null;
        var runId = Guid.NewGuid();
        try
        {
            var sourceGuard = await OfflineProtocolTestService.OpenSourceCaseAsync(request.SourceCase, token).ConfigureAwait(false);
            byte[]? sourceBytes = null;
            if (sourceGuard is not null)
            {
                held.Add(sourceGuard);
                if (sourceGuard.Length > 16 * 1024 * 1024) throw new InvalidDataException("INJECTION_SOURCE_RESOURCE_LIMIT");
                sourceGuard.Position = 0;
                using var buffer = new MemoryStream();
                await sourceGuard.CopyToAsync(buffer, token).ConfigureAwait(false);
                sourceBytes = buffer.ToArray();
                // Unsaved document edits are a distinct frozen snapshot, not an external file change.
                if (TestCaseSerializer.Deserialize(sourceBytes).Id != request.Definition.Id)
                    throw new InvalidDataException("INJECTION_SOURCE_IDENTITY_MISMATCH");
            }
            var dbcGuard = new FileStream(request.DbcPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            held.Add(dbcGuard);
            var dbcHash = Convert.ToHexString(await SHA256.HashDataAsync(dbcGuard, token).ConfigureAwait(false)).ToLowerInvariant();
            var dbc = new CustomDbcParser().ParseFile(request.DbcPath);
            if (dbc.Diagnostics.Any(d => d.Severity == DbcDiagnosticSeverity.Error))
                throw new InvalidDataException("INJECTION_DBC_INVALID");
            var preflight = BmsInjectionSuitePreflight.Prepare(request.Definition, dbc.Database, dbcHash,
                request.InjectionOverrides, request.ParameterOverrides, request.SelectedTestIds);
            if (!preflight.Succeeded) throw new InvalidDataException("INJECTION_PREFLIGHT_FAILED: " +
                string.Join(",", preflight.Issues.Select(i => i.Code)));
            var plan = preflight.Plan!;
            if (request.ManualStart is not null && plan.Tests.Count != 1)
                throw new InvalidDataException("INJECTION_MANUAL_START_REQUIRES_SINGLE_TEST");
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(request.ResultDirectory);
            if (Directory.EnumerateFileSystemEntries(request.ResultDirectory).Any())
                throw new IOException("RESULT_DIRECTORY_NOT_EMPTY");
            held.Add(new FileStream(Path.Combine(request.ResultDirectory, BmsInjectionResultLibrary.WriterLockFile), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose));
            files ??= new ResultFiles();
            await WriteAsync("case.original.json", TestCaseSerializer.Serialize(plan.OriginalDefinition)).ConfigureAwait(false);
            await WriteAsync("case.snapshot.json", TestCaseSerializer.Serialize(plan.Definition)).ConfigureAwait(false);
            if (sourceBytes is not null) await WriteAsync("case.source.json", sourceBytes).ConfigureAwait(false);
            await using (var copy = files.CreateNew(Path.Combine(request.ResultDirectory, "dbc.snapshot.dbc")))
            {
                dbcGuard.Position = 0;
                await dbcGuard.CopyToAsync(copy, token).ConfigureAwait(false);
                await FlushAsync(copy, token).ConfigureAwait(false);
            }
            var journalPath = Path.Combine(request.ResultDirectory, "injection-items.jsonl");
            await using (var journal = files.CreateNew(journalPath))
                await FlushAsync(journal, token).ConfigureAwait(false);
            var options = request.RecordingOptions ?? new(Path.Combine(request.ResultDirectory, "evidence.asc"));
            var acquired = await workspace.AcquireTestRecordingAsync(runId, options, token).ConfigureAwait(false);
            if (!acquired.Succeeded || acquired.Lease is null) throw new IOException("INJECTION_RECORDING_START_FAILED");
            recordingLease = acquired.Lease;
            token.ThrowIfCancellationRequested();
            var resources = new BmsInjectionRunResources(workspace, runId, request.ResultDirectory, plan, session,
                channel.Configuration!, recordingLease, held, journalPath, files);
            if (resources.HealthError() is { } error) throw new InvalidDataException(error);
            await WriteAsync(BmsInjectionResultLibrary.ManifestFile, JsonSerializer.SerializeToUtf8Bytes(new
            {
                FormatVersion = 1, RunId = runId, request.SourceCase, plan.OriginalSnapshotHash, plan.ExecutionSnapshotHash,
                plan.DbcHash, SessionId = session.SessionId, session.Device.AdapterType, session.Device.DeviceInstanceId,
                session.Device.VersionInfo, ChannelIndex = request.ChannelIndex, Configuration = channel.Configuration,
                TimestampCapability = capability, Recording = recordingLease, StartedAt = DateTimeOffset.Now,
                TestIds = plan.Tests.Select(t => t.Definition.Id).ToArray(), ItemRunIds = resources.itemRunIds
            })).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (resources.HealthError() is { } finalError) throw new InvalidDataException(finalError);
            return resources;

            async Task WriteAsync(string name, byte[] bytes)
            {
                await using var output = files.CreateNew(Path.Combine(request.ResultDirectory, name));
                await output.WriteAsync(bytes, token).ConfigureAwait(false);
                await FlushAsync(output, token).ConfigureAwait(false);
            }
        }
        catch
        {
            // Cleanup is unconditional; the first preparation failure remains the reported cause.
            if (recordingLease is not null)
                try { await workspace.ReleaseTestRecordingAsync(recordingLease).ConfigureAwait(false); }
                catch (Exception) { }
            await ReleaseFilesAsync(held, suppressErrors: true).ConfigureAwait(false);
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate) return new(disposal ??= Task.Run(ReleaseAsync));
    }

    private async Task ReleaseAsync()
    {
        await outputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var result = await workspace.ReleaseTestRecordingAsync(RecordingLease).ConfigureAwait(false);
            if (!result.Succeeded) throw new IOException("INJECTION_RECORDING_RELEASE_FAILED");
            if (result.Snapshot is not { IsComplete: true } ||
                RecordingLease.OwnsRecording && result.Snapshot.IsRecording)
                throw new IOException("INJECTION_RECORDING_INCOMPLETE");
        }
        finally
        {
            try { await ReleaseFilesAsync(held, suppressErrors: false).ConfigureAwait(false); }
            finally { outputGate.Release(); }
        }
    }

    public async ValueTask SaveItemAsync(BmsInjectionItemExecution execution)
    {
        await outputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposal is not null || sealedResults || fault == "INJECTION_RESULT_STORAGE_FAILED")
                throw new IOException("INJECTION_RESULTS_NOT_WRITABLE");
            if (savedItems >= Plan.Tests.Count || execution.TestId != Plan.Tests[savedItems].Definition.Id)
                throw new InvalidDataException("INJECTION_RESULT_ORDER_MISMATCH");
            var item = new StoredBmsInjectionItem(RunId, itemRunIds[savedItems], savedItems + 1, execution);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(item, BmsInjectionResultJson.Options);
            if (bytes.Length > 8 * 1024 * 1024 || new FileInfo(journalPath).Length + bytes.Length + 1 > 64 * 1024 * 1024)
                throw new IOException("INJECTION_RESULT_RESOURCE_LIMIT");
            await using (var journal = files.OpenAppend(journalPath))
            {
                await journal.WriteAsync(bytes).ConfigureAwait(false);
                await journal.WriteAsync(new byte[] { (byte)'\n' }).ConfigureAwait(false);
                await FlushAsync(journal, CancellationToken.None).ConfigureAwait(false);
            }
            savedItems++;
        }
        catch
        {
            lock (gate) fault ??= "INJECTION_RESULT_STORAGE_FAILED";
            throw;
        }
        finally { outputGate.Release(); }
    }

    public async Task<(bool Complete, IReadOnlyList<ProtocolInputFileEvidence> Files)> CaptureEvidenceAsync(long throughSequence)
    {
        if (RecordingLease.OwnsRecording)
        {
            var release = await workspace.ReleaseTestRecordingAsync(RecordingLease).ConfigureAwait(false);
            if (!release.Succeeded) throw new IOException("INJECTION_RECORDING_RELEASE_FAILED");
        }
        var checkpoint = await workspace.CreateTestRecordingCheckpointAsync(RecordingLease, throughSequence).ConfigureAwait(false);
        var evidence = await ProtocolRecordingEvidence.HashAsync(checkpoint).ConfigureAwait(false);
        return (checkpoint.IsComplete && checkpoint.LastWrittenSequence >= throughSequence, evidence);
    }

    public async Task<string> PrepareCompletionAsync(BmsInjectionSuiteExecution execution, bool evidenceComplete,
        IReadOnlyList<ProtocolInputFileEvidence> evidence, string? errorCode)
    {
        await outputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposal is not null || sealedResults || fault == "INJECTION_RESULT_STORAGE_FAILED" ||
                savedItems != execution.Tests.Count || execution.End == BmsInjectionSuiteEnd.Completed && savedItems != Plan.Tests.Count)
                throw new IOException("INJECTION_RESULT_COUNTS_MISMATCH");
            sealedResults = true;
            await using var journal = new FileStream(journalPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(journal).ConfigureAwait(false)).ToLowerInvariant();
            var completion = new BmsInjectionCompletion(RunId, execution.End, errorCode ?? execution.ErrorCode,
                savedItems, hash, Plan.ExecutionSnapshotHash, evidenceComplete, evidence);
            var path = Path.Combine(DirectoryPath, BmsInjectionResultLibrary.PendingCompletionFile);
            await using var output = files.CreateNew(path);
            await output.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(completion, BmsInjectionResultJson.Options)).ConfigureAwait(false);
            await FlushAsync(output, CancellationToken.None).ConfigureAwait(false);
            return path;
        }
        finally { outputGate.Release(); }
    }

    private static async Task ReleaseFilesAsync(List<IAsyncDisposable> held, bool suppressErrors)
    {
        Exception? first = null;
        for (var i = held.Count - 1; i >= 0; i--)
            try { await held[i].DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) { first ??= error; }
        if (!suppressErrors && first is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
    }

    private static async Task FlushAsync(Stream stream, CancellationToken token)
    {
        await stream.FlushAsync(token).ConfigureAwait(false);
        if (stream is FileStream file) file.Flush(true);
    }

    private sealed class ResultFiles : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path) => new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough);
        public Stream OpenAppend(string path) => new FileStream(path, FileMode.Append, FileAccess.Write,
            FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough);
    }
}
