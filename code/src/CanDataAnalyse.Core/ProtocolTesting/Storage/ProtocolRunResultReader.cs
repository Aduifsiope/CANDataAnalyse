using System.Security.Cryptography;

namespace CanDataAnalyse.Core.ProtocolTesting.Storage;

public sealed class ProtocolRunResultReader : IAsyncDisposable
{
    private readonly List<FileStream> guards = [];
    private readonly string directory;
    private long assertions, audits;
    private int disposed;
    public TestCaseDefinition Definition { get; private set; } = null!;
    public ProtocolRunSummary? Summary { get; private set; }
    public Guid RunId { get; private set; }
    public string CaseContentHash { get; private set; } = string.Empty;
    public ProtocolCaseSource? SourceCase { get; private set; }
    public string DirectoryPath => directory;
    public bool IsFinalized => Summary is not null;
    public bool HasIncompleteTail { get; private set; }
    public long AssertionCount => assertions;
    public long AuditCount => audits;

    private ProtocolRunResultReader(string path) => directory = path;

    public static Task<ProtocolRunResultReader> OpenAsync(string directory, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var reader = new ProtocolRunResultReader(Path.GetFullPath(directory));
            try
            {
                // Shared readers must not mark the lease file for deletion when just one reader closes.
                reader.guards.Add(new(Path.Combine(reader.directory, ProtocolResultPaths.WriterLock), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.ReadWrite, 1, FileOptions.None));
                foreach (var name in new[] { ProtocolResultPaths.Header, ProtocolResultPaths.Definition,
                             "assertions.jsonl", "assertions.index", "trigger-audits.jsonl", "trigger-audits.index" })
                    reader.guards.Add(new(Path.Combine(reader.directory, name), FileMode.Open, FileAccess.Read, FileShare.Read));
                var header = ProtocolResultJson.Deserialize<ProtocolResultHeader>(await ReadSmallAsync(
                    Path.Combine(reader.directory, ProtocolResultPaths.Header), cancellationToken).ConfigureAwait(false));
                if (header.FormatVersion != 1 || header.RunId == Guid.Empty) throw new InvalidDataException("RESULT_FORMAT_VERSION_UNSUPPORTED");
                reader.RunId = header.RunId;
                reader.CaseContentHash = header.CaseContentHash;
                reader.SourceCase = header.SourceCase;
                var caseBytes = await ReadSmallAsync(Path.Combine(reader.directory, ProtocolResultPaths.Definition), cancellationToken).ConfigureAwait(false);
                if (TestCaseSerializer.ContentHash(caseBytes) != header.CaseContentHash) throw new InvalidDataException("RESULT_CASE_HASH_MISMATCH");
                reader.Definition = TestCaseSerializer.Deserialize(caseBytes);
                var enabled = reader.Definition.Rules.Where(r => r.Enabled).Select(r => r.Id).ToHashSet();
                if (enabled.Count > 512) throw new InvalidDataException("RESULT_RULE_RESOURCE_LIMIT");
                ProtocolResultCompletion? completion = null;
                var completionPath = Path.Combine(reader.directory, ProtocolResultPaths.Completion);
                if (File.Exists(completionPath))
                {
                    reader.guards.Add(new(completionPath, FileMode.Open, FileAccess.Read, FileShare.Read));
                    completion = ProtocolResultJson.Deserialize<ProtocolResultCompletion>(await ReadSmallAsync(completionPath, cancellationToken).ConfigureAwait(false));
                    if (completion.FormatVersion != 1 || completion.RunId != header.RunId)
                        throw new InvalidDataException("RESULT_FORMAT_VERSION_UNSUPPORTED");
                    foreach (var (name, hash) in new[] { ("assertions.jsonl", completion.AssertionsHash), ("assertions.index", completion.AssertionIndexHash),
                                 ("trigger-audits.jsonl", completion.AuditsHash), ("trigger-audits.index", completion.AuditIndexHash) })
                    {
                        await using var stream = IndexedProtocolResultLog<ProtocolAssertionResult>.OpenRead(Path.Combine(reader.directory, name));
                        if (Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant() != hash)
                            throw new InvalidDataException("RESULT_FILE_HASH_MISMATCH");
                    }
                }
                var assertions = await reader.ScanAsync<ProtocolAssertionResult>(ProtocolResultPaths.Assertions, enabled,
                    r => r.RunId, r => r.RuleId, r => (int)r.Verdict, completion is not null, cancellationToken).ConfigureAwait(false);
                var audits = await reader.ScanAsync<ProtocolTriggerAudit>(ProtocolResultPaths.Audits, enabled,
                    r => r.RunId, r => r.RuleId, r => (int)r.Kind, completion is not null, cancellationToken).ConfigureAwait(false);
                reader.assertions = assertions.Count; reader.audits = audits.Count;
                if (completion is not null)
                {
                    if (completion.AssertionCount != assertions.Count || completion.AuditCount != audits.Count)
                        throw new InvalidDataException("RESULT_RECORD_COUNTS_MISMATCH");
                    ProtocolResultValidation.CheckSummary(completion.Summary, header, enabled, assertions.Outcomes, audits.Outcomes);
                    reader.Summary = completion.Summary;
                }
                return reader;
            }
            catch { await reader.DisposeAsync().ConfigureAwait(false); throw; }
        }, cancellationToken);

    public Task<ProtocolResultPage<ProtocolAssertionResult>> ReadAssertionsPageAsync(long offset, int size,
        Guid? ruleId = null, CancellationToken cancellationToken = default, ProtocolAssertionVerdict? verdict = null)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        if (verdict is { } value && !Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(verdict));
        return IndexedProtocolResultLog<ProtocolAssertionResult>.ReadPageAsync(Path.Combine(directory, "assertions.jsonl"),
            Path.Combine(directory, "assertions.index"), assertions, offset, size, ruleId, cancellationToken, verdict is null ? null : (int)verdict);
    }
    public Task<ProtocolResultPage<ProtocolTriggerAudit>> ReadAuditsPageAsync(long offset, int size,
        Guid? ruleId = null, CancellationToken cancellationToken = default, ProtocolTriggerAuditKind? kind = null)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        if (kind is { } value && !Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(kind));
        return IndexedProtocolResultLog<ProtocolTriggerAudit>.ReadPageAsync(Path.Combine(directory, "trigger-audits.jsonl"),
            Path.Combine(directory, "trigger-audits.index"), audits, offset, size, ruleId, cancellationToken, kind is null ? null : (int)kind);
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        foreach (var guard in guards.AsEnumerable().Reverse()) await guard.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<(long Count, IReadOnlyList<ProtocolStoredOutcomeCount> Outcomes)> ScanAsync<T>(string name,
        IReadOnlySet<Guid> enabled, Func<T, Guid> runId, Func<T, Guid> ruleId, Func<T, int> code, bool finalized, CancellationToken token)
    {
        await using var data = IndexedProtocolResultLog<T>.OpenRead(Path.Combine(directory, name + ".jsonl"));
        await using var index = IndexedProtocolResultLog<T>.OpenRead(Path.Combine(directory, name + ".index"));
        await IndexedProtocolResultLog<T>.CheckHeaderAsync(index, token).ConfigureAwait(false);
        var available = (index.Length - IndexedProtocolResultLog<T>.IndexHeaderBytes) / IndexedProtocolResultLog<T>.IndexEntryBytes;
        long count = 0, end = 0;
        var outcomes = new Dictionary<(Guid Rule, int Code), long>();
        for (long position = 0; position < available; position++)
        {
            try
            {
                var entry = await IndexedProtocolResultLog<T>.ReadEntryAsync(index, position, token).ConfigureAwait(false);
                if (entry.Offset != end) throw new InvalidDataException("RESULT_INDEX_ORDER_INVALID");
                var value = await IndexedProtocolResultLog<T>.ReadValueAsync(data, entry, token).ConfigureAwait(false);
                if (runId(value) != RunId || !enabled.Contains(ruleId(value)) || entry.RuleId != ruleId(value) || entry.Code != code(value))
                    throw new InvalidDataException("RESULT_RECORD_IDENTITY_MISMATCH");
                var key = (entry.RuleId, entry.Code);
                outcomes[key] = outcomes.GetValueOrDefault(key) + 1;
                count++; end = checked(entry.Offset + entry.Length);
            }
            catch (Exception exception) when (!finalized && exception is InvalidDataException or EndOfStreamException)
            { HasIncompleteTail = true; break; }
        }
        if (end != data.Length || index.Length != IndexedProtocolResultLog<T>.IndexHeaderBytes + count * IndexedProtocolResultLog<T>.IndexEntryBytes)
        {
            if (finalized) throw new InvalidDataException("RESULT_UNEXPECTED_TAIL");
            HasIncompleteTail = true;
        }
        return (count, Array.AsReadOnly(outcomes.Select(p => new ProtocolStoredOutcomeCount(p.Key.Rule, p.Key.Code, p.Value)).ToArray()));
    }
    private static async Task<byte[]> ReadSmallAsync(string path, CancellationToken token)
    {
        await using var stream = IndexedProtocolResultLog<ProtocolAssertionResult>.OpenRead(path);
        if (stream.Length > ProtocolResultJson.MaximumBytes) throw new InvalidDataException("RESULT_METADATA_RESOURCE_LIMIT");
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return bytes;
    }
}
