namespace CanDataAnalyse.Core.ProtocolTesting.Storage;

public sealed class ProtocolRunResultWriter : IAsyncDisposable
{
    private readonly FileStream owner;
    private readonly ProtocolResultHeader header;
    private readonly HashSet<Guid> enabledRules;
    private readonly IndexedProtocolResultLog<ProtocolAssertionResult> assertions;
    private readonly IndexedProtocolResultLog<ProtocolTriggerAudit> audits;
    private int finishing;
    private int disposed;
    public string DirectoryPath { get; }
    public Guid RunId => header.RunId;
    public long AssertionCount => assertions.Count;
    public long AuditCount => audits.Count;

    private ProtocolRunResultWriter(string path, FileStream owner, ProtocolResultHeader header, TestCaseDefinition definition,
        IndexedProtocolResultLog<ProtocolAssertionResult> assertions, IndexedProtocolResultLog<ProtocolTriggerAudit> audits)
    {
        DirectoryPath = path; this.owner = owner; this.header = header;
        this.assertions = assertions; this.audits = audits;
        enabledRules = definition.Rules.Where(r => r.Enabled).Select(r => r.Id).ToHashSet();
    }

    public static Task<ProtocolRunResultWriter> CreateAsync(string directory, Guid runId, TestCaseDefinition definition,
        CancellationToken cancellationToken = default, IProtocolResultFileFactory? fileFactory = null, ProtocolCaseSource? sourceCase = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (runId == Guid.Empty) throw new ArgumentException("A result run requires an identity.", nameof(runId));
        var bytes = TestCaseSerializer.Serialize(definition);
        if (bytes.Length > ProtocolResultJson.MaximumBytes) throw new InvalidDataException("RESULT_CASE_RESOURCE_LIMIT");
        var snapshot = TestCaseSerializer.Deserialize(bytes);
        if (snapshot.Rules.Count(r => r.Enabled) > 512) throw new InvalidDataException("RESULT_RULE_RESOURCE_LIMIT");
        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(directory);
            Directory.CreateDirectory(path);
            if (Directory.EnumerateFileSystemEntries(path).Any()) throw new IOException("RESULT_DIRECTORY_NOT_EMPTY");
            FileStream? owner = null;
            IndexedProtocolResultLog<ProtocolAssertionResult>? assertions = null;
            IndexedProtocolResultLog<ProtocolTriggerAudit>? audits = null;
            try
            {
                owner = new(Path.Combine(path, ProtocolResultPaths.WriterLock), FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.DeleteOnClose);
                var header = new ProtocolResultHeader(1, runId, TestCaseSerializer.ContentHash(bytes)) { SourceCase = sourceCase };
                await WriteNewAsync(Path.Combine(path, ProtocolResultPaths.Header), ProtocolResultJson.Serialize(header), cancellationToken).ConfigureAwait(false);
                await WriteNewAsync(Path.Combine(path, ProtocolResultPaths.Definition), bytes, cancellationToken).ConfigureAwait(false);
                var factory = fileFactory ?? new ResultFiles();
                assertions = await IndexedProtocolResultLog<ProtocolAssertionResult>.CreateAsync(path, ProtocolResultPaths.Assertions,
                    factory, r => r.RuleId, r => (int)r.Verdict, cancellationToken).ConfigureAwait(false);
                audits = await IndexedProtocolResultLog<ProtocolTriggerAudit>.CreateAsync(path, ProtocolResultPaths.Audits,
                    factory, r => r.RuleId, r => (int)r.Kind, cancellationToken).ConfigureAwait(false);
                return new ProtocolRunResultWriter(path, owner, header, snapshot, assertions, audits);
            }
            catch
            {
                if (audits is not null) await audits.DisposeAsync().ConfigureAwait(false);
                if (assertions is not null) await assertions.DisposeAsync().ConfigureAwait(false);
                if (owner is not null) await owner.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        });
    }

    public ValueTask AppendAssertionAsync(ProtocolAssertionResult result, CancellationToken token = default)
    {
        CheckIdentity(result.RunId, result.RuleId);
        if (result.InstanceNumber <= 0 || !Enum.IsDefined(result.Verdict) || string.IsNullOrWhiteSpace(result.ReasonCode))
            throw new InvalidDataException("RESULT_ASSERTION_INVALID");
        return assertions.AppendAsync(result with { Preconditions = Array.AsReadOnly(result.Preconditions.ToArray()) }, token);
    }

    public ValueTask AppendAuditAsync(ProtocolTriggerAudit audit, CancellationToken token = default)
    {
        CheckIdentity(audit.RunId, audit.RuleId);
        if (audit.CandidateNumber <= 0 || !Enum.IsDefined(audit.Kind) || string.IsNullOrWhiteSpace(audit.ReasonCode))
            throw new InvalidDataException("RESULT_AUDIT_INVALID");
        return audits.AppendAsync(audit, token);
    }

    public Task<ProtocolResultPage<ProtocolAssertionResult>> ReadAssertionsPageAsync(long offset, int size,
        Guid? ruleId = null, CancellationToken cancellationToken = default, ProtocolAssertionVerdict? verdict = null)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        return assertions.ReadPageAsync(offset, size, ruleId, cancellationToken, verdict is null ? null : (int)verdict);
    }
    public Task<ProtocolResultPage<ProtocolTriggerAudit>> ReadAuditsPageAsync(long offset, int size,
        Guid? ruleId = null, CancellationToken cancellationToken = default, ProtocolTriggerAuditKind? kind = null)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        return audits.ReadPageAsync(offset, size, ruleId, cancellationToken, kind is null ? null : (int)kind);
    }

    public async Task CompleteAsync(ProtocolRunSummary summary, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        if (Interlocked.CompareExchange(ref finishing, 1, 0) != 0) throw new InvalidOperationException("RESULT_ALREADY_FINISHING");
        summary = ProtocolResultJson.Deserialize<ProtocolRunSummary>(ProtocolResultJson.Serialize(summary));
        var assertionHashes = await assertions.SealAsync(cancellationToken).ConfigureAwait(false);
        var auditHashes = await audits.SealAsync(cancellationToken).ConfigureAwait(false);
        ProtocolResultValidation.CheckSummary(summary, header, enabledRules, assertions.Counts, audits.Counts);
        var completion = new ProtocolResultCompletion(1, RunId, summary, AssertionCount, AuditCount,
            assertionHashes.DataHash, assertionHashes.IndexHash, auditHashes.DataHash, auditHashes.IndexHash);
        var prepared = Path.Combine(DirectoryPath, ".completion." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await WriteNewAsync(prepared, ProtocolResultJson.Serialize(completion), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(prepared, Path.Combine(DirectoryPath, ProtocolResultPaths.Completion));
        }
        finally { if (File.Exists(prepared)) File.Delete(prepared); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Interlocked.Exchange(ref finishing, 1);
        try { await audits.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            try { await assertions.DisposeAsync().ConfigureAwait(false); }
            finally { await owner.DisposeAsync().ConfigureAwait(false); }
        }
    }

    private void CheckIdentity(Guid runId, Guid ruleId)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        if (finishing != 0) throw new InvalidOperationException("RESULT_ALREADY_FINISHING");
        if (runId != RunId || !enabledRules.Contains(ruleId)) throw new InvalidDataException("RESULT_IDENTITY_MISMATCH");
    }
    private static async Task WriteNewAsync(string path, byte[] bytes, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
        stream.Flush(true);
    }
    private sealed class ResultFiles : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path) => new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous);
    }
}
