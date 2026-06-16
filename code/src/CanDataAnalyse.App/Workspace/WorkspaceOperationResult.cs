namespace CanDataAnalyse.App.Workspace;

public sealed record WorkspaceOperationResult(
    bool IsSuccess,
    string? ErrorMessage,
    int WarningCount,
    bool IsCanceled = false)
{
    public static WorkspaceOperationResult Success(int warningCount = 0) =>
        new(true, null, warningCount);

    public static WorkspaceOperationResult Failure(string message) =>
        new(false, message, 0);

    public static WorkspaceOperationResult Canceled(string message) =>
        new(false, message, 0, true);
}
