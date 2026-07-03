using System.IO;
using CanDataAnalyse.App.Localization;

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
                new[] { T("Import.SelectFiles", "请选择要导入的 DBC、ASC 或 CSV 文件。") });
        }

        var candidates = new List<WorkspaceImportCandidate>();
        var errors = new List<string>();

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                candidates.Add(WorkspaceImportCandidate.FromPath(path, WorkspaceImportFileType.Unsupported));
                errors.Add(F(
                    "Import.FolderUnsupportedFormat",
                    "不支持导入文件夹：{0}。",
                    Path.GetFileName(path)));
                continue;
            }

            var fileType = Classify(path);
            candidates.Add(WorkspaceImportCandidate.FromPath(path, fileType));
            if (fileType == WorkspaceImportFileType.Unsupported)
            {
                errors.Add(F(
                    "Import.FileTypeUnsupportedFormat",
                    "不支持的文件类型：{0}。",
                    Path.GetFileName(path)));
                continue;
            }

            if (!File.Exists(path))
            {
                errors.Add(F(
                    "Import.FileMissingFormat",
                    "文件不存在：{0}。",
                    Path.GetFileName(path)));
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
                errors.Add(F(
                    "Import.FileUnreadableFormat",
                    "无法读取文件 {0}：{1}",
                    Path.GetFileName(path),
                    exception.Message));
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
            errors.Add(T("Import.OneDbcOnly", "一次只能导入一个 DBC 文件。"));
        }

        if (logFiles.Length > 1)
        {
            errors.Add(T("Import.OneLogOnly", "一次只能导入一个日志文件。"));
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

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);

    private static string F(string key, string fallback, params object?[] arguments) =>
        LocalizationRuntime.FormatOrFallback(key, fallback, arguments);
}
