using System.IO;

namespace CanDataAnalyse.App.Workspace;

public static class WorkspaceImportPreflight
{
    public static WorkspaceImportPreflightResult Analyze(IEnumerable<string> filePaths)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var paths = filePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .ToArray();
        if (paths.Length == 0)
        {
            return WorkspaceImportPreflightResult.Rejected(
                Array.Empty<WorkspaceImportCandidate>(),
                new[] { "请选择要导入的 DBC、ASC 或 CSV 文件。" });
        }

        var candidates = new List<WorkspaceImportCandidate>();
        var errors = new List<string>();

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                candidates.Add(WorkspaceImportCandidate.FromPath(path, WorkspaceImportFileType.Unsupported));
                errors.Add($"不支持导入文件夹：{Path.GetFileName(path)}。");
                continue;
            }

            var fileType = Classify(path);
            candidates.Add(WorkspaceImportCandidate.FromPath(path, fileType));
            if (fileType == WorkspaceImportFileType.Unsupported)
            {
                errors.Add($"不支持的文件类型：{Path.GetFileName(path)}。");
                continue;
            }

            if (!File.Exists(path))
            {
                errors.Add($"文件不存在：{Path.GetFileName(path)}。");
                continue;
            }

            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add($"无法读取文件 {Path.GetFileName(path)}：{exception.Message}");
            }
        }

        var databaseFiles = candidates
            .Where(candidate => candidate.FileType == WorkspaceImportFileType.Database)
            .ToArray();
        var logFiles = candidates
            .Where(candidate => candidate.FileType == WorkspaceImportFileType.Log)
            .ToArray();

        if (databaseFiles.Length > 1)
        {
            errors.Add("一次只能导入一个 DBC 文件。");
        }

        if (logFiles.Length > 1)
        {
            errors.Add("一次只能导入一个日志文件。");
        }

        if (errors.Count > 0)
        {
            return WorkspaceImportPreflightResult.Rejected(candidates, errors);
        }

        return WorkspaceImportPreflightResult.Accepted(
            databaseFiles.SingleOrDefault()?.FilePath,
            logFiles.SingleOrDefault()?.FilePath,
            candidates);
    }

    private static WorkspaceImportFileType Classify(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".dbc" => WorkspaceImportFileType.Database,
            ".asc" or ".csv" => WorkspaceImportFileType.Log,
            _ => WorkspaceImportFileType.Unsupported
        };
    }
}
