using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.Workspace;

public enum CsvTemplateDiscoveryStatus
{
    Idle = 0,
    Searching = 1,
    Matched = 2,
    ChoiceRequired = 3,
    NoMatch = 4,
    Canceled = 5
}

public sealed record CsvTemplateCandidateResult(
    string TemplatePath,
    string TemplateName,
    CsvTemplate? Template,
    bool PassedStructurePreflight,
    CsvTemplateMatchResult? Match,
    string? FailureReason,
    CsvTemplateCandidateFailureKind FailureKind =
        CsvTemplateCandidateFailureKind.None,
    int DetectedColumnCount = 0,
    int RequiredColumnCount = 0)
{
    public bool IsMatch => Match?.Status == CsvTemplateMatchStatus.Passed;
}

public enum CsvTemplateCandidateFailureKind
{
    None = 0,
    InvalidTemplate = 1,
    EncodingMismatch = 2,
    StructureMismatch = 3,
    MatchBelowThreshold = 4,
    TemplateDirectoryUnavailable = 5,
    CsvFileUnreadable = 6,
    TimestampUnitMismatch = 7
}

public sealed record CsvTemplateDiscoveryProgress(
    int CompletedCandidates,
    int TotalCandidates,
    string? CurrentTemplateName);

public sealed record CsvTemplateDiscoveryResult(
    CsvTemplateDiscoveryStatus Status,
    CsvTemplateCandidateResult? SelectedCandidate,
    IReadOnlyList<CsvTemplateCandidateResult> TiedCandidates,
    IReadOnlyList<CsvTemplateCandidateResult> Candidates)
{
    public static CsvTemplateDiscoveryResult Idle { get; } = new(
        CsvTemplateDiscoveryStatus.Idle,
        null,
        Array.Empty<CsvTemplateCandidateResult>(),
        Array.Empty<CsvTemplateCandidateResult>());

    public static CsvTemplateDiscoveryResult Canceled(
        IReadOnlyList<CsvTemplateCandidateResult>? candidates = null) =>
        new(
            CsvTemplateDiscoveryStatus.Canceled,
            null,
            Array.Empty<CsvTemplateCandidateResult>(),
            candidates ?? Array.Empty<CsvTemplateCandidateResult>());
}
