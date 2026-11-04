using System.IO;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal enum OnlineProtocolRunState { Preparing, Running, Stopping, Finished, Failed }

internal sealed record OnlineProtocolTestRequest(TestCaseDefinition Definition, string DbcPath,
    string ResultDirectory, Guid SessionId, int ChannelIndex)
{
    public TimeSpan NoFramesTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan? MaximumDuration { get; init; }
    public IReadOnlyDictionary<string, TestOperand>? ParameterOverrides { get; init; }
    public IReadOnlyCollection<Guid>? SelectedRuleIds { get; init; }
    public ProtocolCaseSource? SourceCase { get; init; }
    public OnlineAscRecordingOptions? RecordingOptions { get; init; }
    public int SubscriptionCapacity { get; init; } = 65_536;
    public decimal EvidenceBeforeMilliseconds { get; init; } = 5000;
    public decimal EvidenceAfterMilliseconds { get; init; } = 5000;
}

internal sealed record OnlineProtocolRunSnapshot(Guid RunId, OnlineProtocolRunState State,
    long StartExclusiveSequence, long StopInclusiveSequence, long LastEvaluatedSequence,
    long LastReceivedSequence, int PendingFrames, long RejectedFrames, TimeSpan Elapsed,
    string? EndCode, ProtocolExecutionSnapshot? Execution, long AssertionCount = 0, long AuditCount = 0);

internal sealed class OnlineProtocolTestCoordinator(
    OnlineCanWorkspaceService workspace, TimeProvider? timeProvider = null,
    IProtocolResultFileFactory? resultFiles = null) : IAsyncDisposable
{
    private readonly object gate = new();
    private OnlineProtocolTestRun? active;
    private bool disposed;

    public async Task<OnlineProtocolTestRun> StartAsync(OnlineProtocolTestRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OnlineProtocolTestRun run;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (active is { Completion.IsCompleted: false }) throw new InvalidOperationException("ONLINE_TEST_ALREADY_ACTIVE");
            active = run = new(workspace, Freeze(request), timeProvider ?? TimeProvider.System, resultFiles);
        }
        using var registration = cancellationToken.Register(run.CancelPreparation);
        try { await run.Ready.ConfigureAwait(false); return run; }
        catch
        {
            try { await run.Completion.ConfigureAwait(false); }
            catch (Exception) { }
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        OnlineProtocolTestRun? run;
        lock (gate) { disposed = true; run = active; }
        if (run is not null)
        {
            run.RequestStop();
            try { await run.Completion.ConfigureAwait(false); }
            catch (Exception) when (run.GetSnapshot().State == OnlineProtocolRunState.Failed) { }
        }
    }

    private static OnlineProtocolTestRequest Freeze(OnlineProtocolTestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SessionId == Guid.Empty || request.ChannelIndex < 0 || request.SubscriptionCapacity < 1 ||
            request.NoFramesTimeout <= TimeSpan.Zero || request.MaximumDuration is { } duration && duration <= TimeSpan.Zero ||
            request.EvidenceBeforeMilliseconds < 0 || request.EvidenceAfterMilliseconds < 0)
            throw new ArgumentException("ONLINE_TEST_OPTIONS_INVALID", nameof(request));
        return request with
        {
            Definition = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(request.Definition)),
            DbcPath = Path.GetFullPath(request.DbcPath), ResultDirectory = Path.GetFullPath(request.ResultDirectory),
            ParameterOverrides = request.ParameterOverrides?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            SelectedRuleIds = request.SelectedRuleIds?.ToArray()
        };
    }
}

internal sealed class OnlineProtocolTestRun
{
    private sealed record StopCause(string Code, ProtocolRunEndReason Reason, bool Fault = false,
        ProtocolEvidenceSource? Source = null);

    private readonly object gate = new();
    private readonly OnlineCanWorkspaceService workspace;
    private readonly OnlineProtocolTestRequest request;
    private readonly TimeProvider time;
    private readonly IProtocolResultFileFactory? resultFiles;
    private readonly CancellationTokenSource preparing = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private OnlineProtocolRunState state = OnlineProtocolRunState.Preparing;
    private OnlineCanFrameSubscription? subscription;
    private ProtocolTestExecution? execution;
    private StopCause? stop;
    private long startExclusive;
    private long stopInclusive;
    private long lastEvaluated;
    private long startedTicks;
    private TimeSpan elapsed;
    private DateTimeOffset startedAt;
    private DateTimeOffset stoppedAt;
    private readonly SemaphoreSlim resultReadGate = new(1, 1);
    private readonly CancellationTokenSource resultReadCancellation = new();
    private ProtocolRunResultWriter? liveWriter;

    public Guid RunId { get; } = Guid.NewGuid();
    public int ChannelIndex => request.ChannelIndex;
    public string DeviceName { get; private set; } = string.Empty;
    public Task Ready => ready.Task;
    public Task<StoredProtocolRun> Completion { get; }
    public TestCaseDefinition Definition => execution?.Definition ?? request.Definition;

    internal OnlineProtocolTestRun(OnlineCanWorkspaceService workspace, OnlineProtocolTestRequest request,
        TimeProvider time, IProtocolResultFileFactory? resultFiles)
    {
        this.workspace = workspace; this.request = request; this.time = time; this.resultFiles = resultFiles;
        Completion = Task.Run(ExecuteAsync);
    }

    public OnlineProtocolRunSnapshot GetSnapshot()
    {
        lock (gate)
            return new(RunId, state, startExclusive, stopInclusive, Interlocked.Read(ref lastEvaluated),
                subscription?.LastEnqueuedSequence ?? 0, subscription?.Reader.Count ?? 0,
                subscription?.RejectedCount ?? 0, state == OnlineProtocolRunState.Running
                    ? time.GetElapsedTime(startedTicks) : elapsed, stop?.Code, execution?.GetSnapshot(),
                liveWriter?.AssertionCount ?? 0, liveWriter?.AuditCount ?? 0);
    }

    public async Task<ProtocolResultPage<ProtocolAssertionResult>> ReadAssertionsPageAsync(long offset, int size,
        Guid? ruleId = null, CancellationToken cancellationToken = default, ProtocolAssertionVerdict? verdict = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, resultReadCancellation.Token);
        cancellationToken = linked.Token;
        await resultReadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await (liveWriter ?? throw new InvalidOperationException("ONLINE_RESULTS_CLOSED"))
                .ReadAssertionsPageAsync(offset, size, ruleId, cancellationToken, verdict).ConfigureAwait(false); }
        finally { resultReadGate.Release(); }
    }

    public async Task<ProtocolResultPage<ProtocolTriggerAudit>> ReadAuditsPageAsync(long offset, int size,
        Guid? ruleId = null, CancellationToken cancellationToken = default, ProtocolTriggerAuditKind? kind = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, resultReadCancellation.Token);
        cancellationToken = linked.Token;
        await resultReadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await (liveWriter ?? throw new InvalidOperationException("ONLINE_RESULTS_CLOSED"))
                .ReadAuditsPageAsync(offset, size, ruleId, cancellationToken, kind).ConfigureAwait(false); }
        finally { resultReadGate.Release(); }
    }

    internal void CancelPreparation()
    {
        lock (gate) if (state == OnlineProtocolRunState.Preparing) preparing.Cancel();
    }

    public void RequestStop() => RequestStop(new("USER_STOPPED", ProtocolRunEndReason.Canceled));

    public async Task<StoredProtocolRun> StopAsync()
    {
        RequestStop();
        return await Completion.ConfigureAwait(false);
    }

    private void RequestStop(StopCause cause)
    {
        lock (gate)
        {
            if (state == OnlineProtocolRunState.Preparing) { preparing.Cancel(); return; }
            if (state is OnlineProtocolRunState.Finished or OnlineProtocolRunState.Failed) return;
            if (stop is null)
            {
                elapsed = time.GetElapsedTime(startedTicks); stoppedAt = time.GetLocalNow();
                stop = cause;
            }
            else if (cause.Fault && (!stop.Fault || cause.Reason == ProtocolRunEndReason.OutputFailed)) stop = cause;
            state = OnlineProtocolRunState.Stopping;
            subscription!.Dispose();
            stopInclusive = Math.Max(startExclusive, subscription.LastEnqueuedSequence);
        }
    }

    private OnlineCanSession RequireSource()
    {
        var session = workspace.ActiveSession;
        var snapshot = session?.GetSnapshot();
        if (snapshot is null || snapshot.SessionId != request.SessionId || snapshot.DeviceState != CanDeviceSessionState.Open ||
            snapshot.Channels.All(c => c.ChannelIndex != request.ChannelIndex || c.State != CanChannelState.Running))
            throw new ProtocolInputException("ONLINE_SOURCE_UNAVAILABLE");
        if (snapshot.Integrity != CanSessionIntegrity.Complete)
            throw new ProtocolInputException("ONLINE_SOURCE_INCOMPLETE");
        return session!;
    }

    private async Task<StoredProtocolRun> ExecuteAsync()
    {
        ProtocolRunResultWriter? writer = null;
        OnlineRecordingLease? lease = null;
        Task? monitor = null;
        using var monitorCancellation = new CancellationTokenSource();
        Exception? startError = null;
        StoredProtocolRun? result = null;
        try
        {
            var token = preparing.Token;
            token.ThrowIfCancellationRequested();
            var session = RequireSource();
            DeviceName = session.Device.DisplayName;
            await using var sourceGuard = await OfflineProtocolTestService.OpenSourceCaseAsync(request.SourceCase, token).ConfigureAwait(false);
            await using var dbcGuard = new FileStream(request.DbcPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var dbcHash = Convert.ToHexString(await SHA256.HashDataAsync(dbcGuard, token).ConfigureAwait(false)).ToLowerInvariant();
            var dbc = new CustomDbcParser().ParseFile(request.DbcPath);
            if (dbc.Diagnostics.Any(d => d.Severity == DbcDiagnosticSeverity.Error))
                throw new InvalidDataException("ONLINE_DBC_INVALID");
            execution = new(request.Definition, dbc.Database, dbcHash,
                (item, ct) => writer!.AppendAssertionAsync(item, ct), (item, ct) => writer!.AppendAuditAsync(item, ct),
                request.ParameterOverrides, request.SelectedRuleIds, RunId);
            writer = await ProtocolRunResultWriter.CreateAsync(request.ResultDirectory, RunId, execution.Definition,
                token, resultFiles, request.SourceCase).ConfigureAwait(false);
            Volatile.Write(ref liveWriter, writer);
            const string dbcSnapshot = "dbc.snapshot.dbc";
            await using (var copy = new FileStream(Path.Combine(writer.DirectoryPath, dbcSnapshot), FileMode.CreateNew,
                FileAccess.Write, FileShare.Read, 64 * 1024, FileOptions.Asynchronous))
            {
                dbcGuard.Position = 0;
                await dbcGuard.CopyToAsync(copy, token).ConfigureAwait(false);
                await copy.FlushAsync(token).ConfigureAwait(false);
                copy.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            var options = request.RecordingOptions ?? new(Path.Combine(writer.DirectoryPath, "evidence.asc"));
            var acquisition = await workspace.AcquireTestRecordingAsync(RunId, options, token).ConfigureAwait(false);
            if (!acquisition.Succeeded || acquisition.Lease is null) throw new IOException("ONLINE_RECORDING_START_FAILED");
            lease = acquisition.Lease;
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(RequireSource(), session)) throw new ProtocolInputException("ONLINE_SOURCE_CHANGED");
            var configuration = session.GetSnapshot().Channels.Single(channel => channel.ChannelIndex == request.ChannelIndex).Configuration;
            var version = session.Device.VersionInfo;
            var environment = OfflineProtocolTestService.CaptureEnvironment() with
            {
                DeviceName = session.Device.DisplayName, AdapterType = session.Device.AdapterType, DeviceInstanceId = session.Device.DeviceInstanceId,
                SerialNumber = version?.SerialNumber, HardwareVersion = version?.HardwareVersion, FirmwareVersion = version?.FirmwareVersion,
                DriverVersion = version?.DriverVersion, InterfaceLibraryVersion = version?.InterfaceLibraryVersion,
                ArbitrationBitrate = configuration?.ArbitrationBitrate, DataBitrate = configuration?.DataBitrate, ChannelMode = configuration?.Mode.ToString()
            };
            var recording = workspace.RecordingSnapshot!;
            var adapter = new OnlineProtocolFrameAdapter(new(request.SessionId, lease.RecordingId, request.ChannelIndex,
                recording.CurrentPath, session.Device.AdapterType, session.Device.DeviceInstanceId),
                OnlineAscV1TimestampCapability.From(session.GetSnapshot().DeviceTimestampCapability));
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                subscription = session.Frames.Subscribe($"protocol-test-{RunId:N}", request.SubscriptionCapacity,
                    OnlineFrameDeliveryClass.Complete, new(request.ChannelIndex, CanFrameDirection.Receive));
                startExclusive = session.LastAssignedSequence;
                startedAt = time.GetLocalNow(); startedTicks = time.GetTimestamp();
                state = OnlineProtocolRunState.Running;
            }
            monitor = MonitorAsync(session, lease, monitorCancellation.Token);
            ready.TrySetResult();
            try
            {
                await foreach (var frame in subscription.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    if (frame.SessionSequence <= startExclusive) continue;
                    var item = adapter.Adapt(frame);
                    if (item is null) continue;
                    // Stop seals the queue; it must not cancel delivery of terminal results already in range.
                    try { await execution.AcceptAsync(item).ConfigureAwait(false); }
                    catch (IOException error) when (error is not ProtocolInputException)
                    { RequestStop(new("RESULT_STORAGE_FAILED", ProtocolRunEndReason.OutputFailed, true)); break; }
                    Interlocked.Exchange(ref lastEvaluated, frame.SessionSequence);
                }
                if (stop is null) RequestStop(new("ONLINE_STREAM_ENDED", ProtocolRunEndReason.InputRejected, true));
            }
            catch (ProtocolInputException error)
            { RequestStop(new(error.Code, ProtocolRunEndReason.InputRejected, true, error.EvidenceSource)); }
            catch (Exception)
            { RequestStop(new("ONLINE_STREAM_FAILED", ProtocolRunEndReason.InputRejected, true)); }
            var finalFault = SourceFault(session, lease);
            if (finalFault is not null) RequestStop(finalFault);
            monitorCancellation.Cancel();
            await monitor.ConfigureAwait(false);

            IReadOnlyList<ProtocolInputFileEvidence> files = [];
            var evidenceComplete = false;
            try
            {
                if (lease.OwnsRecording)
                {
                    var released = await workspace.ReleaseTestRecordingAsync(lease).ConfigureAwait(false);
                    if (!released.Succeeded) throw new IOException("ONLINE_RECORDING_RELEASE_FAILED");
                }
                var requiredSequence = subscription.LastEnqueuedSequence > startExclusive ? subscription.LastEnqueuedSequence : 0;
                var checkpoint = await workspace.CreateTestRecordingCheckpointAsync(lease, requiredSequence).ConfigureAwait(false);
                files = await HashEvidenceAsync(checkpoint).ConfigureAwait(false);
                evidenceComplete = checkpoint.IsComplete && checkpoint.LastWrittenSequence >= requiredSequence;
                if (!evidenceComplete) RequestStop(new("ONLINE_RECORDING_INCOMPLETE", ProtocolRunEndReason.InputRejected, true));
            }
            catch (Exception)
            { RequestStop(new("ONLINE_RECORDING_CHECKPOINT_FAILED", ProtocolRunEndReason.InputRejected, true)); }
            var cause = stop!;
            var summary = await execution.FinishAsync(cause.Reason, interruption: cause.Fault ? new(cause.Code, cause.Source) : null)
                .ConfigureAwait(false);
            summary = summary with
            {
                SourceCase = request.SourceCase, InputFiles = files,
                Timing = new(startedAt, stoppedAt, DateTimeOffset.Now),
                Environment = environment,
                LogContentHash = TestCaseSerializer.ContentHash(JsonSerializer.SerializeToUtf8Bytes(files.Select(file =>
                    new { Name = Path.GetFileName(file.FilePath), file.ByteLength, file.ContentHash }))),
                Online = new(request.SessionId, request.ChannelIndex, lease.RecordingId, recording.CurrentPath,
                    lease.OwnsRecording, startExclusive, stopInclusive, lastEvaluated, startedAt, stoppedAt,
                    (decimal)elapsed.Ticks / TimeSpan.TicksPerMillisecond, cause.Code, evidenceComplete, dbcSnapshot,
                    request.EvidenceBeforeMilliseconds, request.EvidenceAfterMilliseconds)
            };
            var finalized = false;
            string? storageError = null;
            try { await writer.CompleteAsync(summary).ConfigureAwait(false); finalized = true; }
            catch (Exception)
            {
                storageError = "RESULT_STORAGE_FAILED";
                summary = summary with { EndReason = ProtocolRunEndReason.OutputFailed,
                    Verdict = summary.Rules.Any(r => r.Violations > 0) ? ProtocolRunVerdict.Fail : ProtocolRunVerdict.Indeterminate };
            }
            result = new(writer.DirectoryPath, summary, finalized, writer.AssertionCount, writer.AuditCount, storageError);
        }
        catch (Exception error)
        {
            if (!ready.Task.IsCompleted) startError = error;
            else throw;
        }
        finally
        {
            // Cleanup failures must not strand the caller waiting for startup or skip later resources.
            try
            {
                monitorCancellation.Cancel();
                if (monitor is not null) await monitor.ConfigureAwait(false);
                subscription?.Dispose();
                try
                {
                    if (lease is { OwnsRecording: true }) await workspace.ReleaseTestRecordingAsync(lease).ConfigureAwait(false);
                }
                finally
                {
                    resultReadCancellation.Cancel();
                    await resultReadGate.WaitAsync().ConfigureAwait(false);
                    try { Volatile.Write(ref liveWriter, null); if (writer is not null) await writer.DisposeAsync().ConfigureAwait(false); }
                    finally { resultReadGate.Release(); }
                }
            }
            catch (Exception error)
            {
                startError ??= result is null ? error : null;
                if (result is not null) result = result with
                {
                    IsFinalized = false, StorageErrorCode = "ONLINE_CLEANUP_FAILED",
                    Summary = result.Summary with { EndReason = ProtocolRunEndReason.OutputFailed,
                        Verdict = result.Summary.Rules.Any(r => r.Violations > 0) ? ProtocolRunVerdict.Fail : ProtocolRunVerdict.Indeterminate }
                };
            }
            finally
            {
                lock (gate) state = result is null ? OnlineProtocolRunState.Failed : OnlineProtocolRunState.Finished;
                preparing.Dispose();
                if (startError is OperationCanceledException) ready.TrySetCanceled();
                else if (startError is not null) ready.TrySetException(startError);
            }
        }
        if (startError is not null) ExceptionDispatchInfo.Capture(startError).Throw();
        return result!;
    }

    private async Task MonitorAsync(OnlineCanSession session, OnlineRecordingLease lease, CancellationToken token)
    {
        var heartbeat = startExclusive;
        var lastReceived = startedTicks;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                var fault = SourceFault(session, lease);
                if (fault is not null) { RequestStop(fault); return; }
                var sequence = subscription!.LastEnqueuedSequence;
                if (sequence > heartbeat) { heartbeat = sequence; lastReceived = time.GetTimestamp(); }
                if (request.MaximumDuration is { } limit && time.GetElapsedTime(startedTicks) >= limit)
                { RequestStop(new("DURATION_ELAPSED", ProtocolRunEndReason.Completed)); return; }
                if (time.GetElapsedTime(lastReceived) >= request.NoFramesTimeout)
                { RequestStop(new("ONLINE_NO_FRAMES_TIMEOUT", ProtocolRunEndReason.InputRejected, true)); return; }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { RequestStop(new("ONLINE_HEALTH_CHECK_FAILED", ProtocolRunEndReason.InputRejected, true)); }
    }

    private StopCause? SourceFault(OnlineCanSession session, OnlineRecordingLease lease)
    {
        var snapshot = session.GetSnapshot();
        var recording = workspace.RecordingSnapshot;
        return !ReferenceEquals(workspace.ActiveSession, session) || snapshot.DeviceState != CanDeviceSessionState.Open
            ? new("ONLINE_DEVICE_UNAVAILABLE", ProtocolRunEndReason.InputRejected, true)
            : snapshot.Channels.All(c => c.ChannelIndex != request.ChannelIndex || c.State != CanChannelState.Running)
            ? new("ONLINE_CHANNEL_UNAVAILABLE", ProtocolRunEndReason.InputRejected, true)
            : snapshot.Integrity != CanSessionIntegrity.Complete || subscription!.RejectedCount > 0
            ? new("ONLINE_SOURCE_INCOMPLETE", ProtocolRunEndReason.InputRejected, true)
            : recording is null || recording.RecordingId != lease.RecordingId || !recording.IsRecording || !recording.IsComplete
            ? new("ONLINE_RECORDING_UNAVAILABLE", ProtocolRunEndReason.InputRejected, true) : null;
    }

    private static async Task<IReadOnlyList<ProtocolInputFileEvidence>> HashEvidenceAsync(OnlineAscRecordingCheckpoint checkpoint)
    {
        var files = new List<ProtocolInputFileEvidence>();
        var buffer = new byte[64 * 1024];
        foreach (var file in checkpoint.Files)
        {
            await using var stream = new FileStream(file.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var remaining = file.ByteLength;
            while (remaining > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining))).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException("ONLINE_EVIDENCE_TRUNCATED");
                hash.AppendData(buffer, 0, read); remaining -= read;
            }
            files.Add(new(file.FilePath, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()) { ByteLength = file.ByteLength });
        }
        return Array.AsReadOnly(files.ToArray());
    }
}
