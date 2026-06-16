namespace CanDataAnalyse.App.Workspace;

public sealed record WorkspaceImportPreflightResult(
    bool IsAccepted,
    string? DatabasePath,
    string? LogPath,
    IReadOnlyList<WorkspaceImportCandidate> Candidates,
    IReadOnlyList<string> Errors)
{
    public static WorkspaceImportPreflightResult Accepted(
        string? databasePath,
        string? logPath,
        IReadOnlyList<WorkspaceImportCandidate> candidates) =>
        new(true, databasePath, logPath, candidates, Array.Empty<string>());

    public static WorkspaceImportPreflightResult Rejected(
        IReadOnlyList<WorkspaceImportCandidate> candidates,
        IReadOnlyList<string> errors) =>
        new(false, null, null, candidates, errors);
}
