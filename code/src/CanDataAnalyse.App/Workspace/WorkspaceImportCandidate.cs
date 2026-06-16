using System.IO;

namespace CanDataAnalyse.App.Workspace;

public sealed record WorkspaceImportCandidate(
    string FilePath,
    WorkspaceImportFileType FileType,
    string DisplayName)
{
    public static WorkspaceImportCandidate FromPath(
        string filePath,
        WorkspaceImportFileType fileType) =>
        new(filePath, fileType, Path.GetFileName(filePath));
}
