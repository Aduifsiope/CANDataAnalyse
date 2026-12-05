namespace CanDataAnalyse.Core.ProtocolTesting.Storage;

public sealed record ProtocolResultPage<T>(long TotalCount, long Offset, IReadOnlyList<T> Entries)
{
    public bool HasMore => Offset < TotalCount - Entries.Count;
}

public sealed record StoredProtocolRun(string DirectoryPath, ProtocolRunSummary Summary, bool IsFinalized,
    long RetainedAssertionCount, long RetainedAuditCount, string? StorageErrorCode = null);

public interface IProtocolResultFileFactory
{
    Stream CreateNew(string path);
    Stream OpenAppend(string path) => new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read,
        65536, FileOptions.Asynchronous | FileOptions.WriteThrough);
}

internal sealed record ProtocolResultHeader(int FormatVersion, Guid RunId, string CaseContentHash)
{
    public ProtocolCaseSource? SourceCase { get; init; }
}
internal sealed record ProtocolResultCompletion(int FormatVersion, Guid RunId, ProtocolRunSummary Summary,
    long AssertionCount, long AuditCount, string AssertionsHash, string AssertionIndexHash,
    string AuditsHash, string AuditIndexHash);
internal sealed record ProtocolStoredOutcomeCount(Guid RuleId, int Code, long Count);

internal static class ProtocolResultPaths
{
    public const string Header = "run.json";
    public const string Definition = "case.snapshot.json";
    public const string Completion = "completion.json";
    public const string WriterLock = "writer.lock";
    public const string Assertions = "assertions";
    public const string Audits = "trigger-audits";
}
