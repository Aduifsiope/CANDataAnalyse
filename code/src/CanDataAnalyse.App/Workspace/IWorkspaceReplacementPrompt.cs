namespace CanDataAnalyse.App.Workspace;

public interface IWorkspaceReplacementPrompt
{
    bool ConfirmReplacement(IReadOnlyList<string> replacementItems);
}
