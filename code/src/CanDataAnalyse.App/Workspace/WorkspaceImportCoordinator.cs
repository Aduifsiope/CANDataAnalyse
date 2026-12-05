using System.IO;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Devices.Recording;

namespace CanDataAnalyse.App.Workspace;

public sealed class WorkspaceImportCoordinator
{
    private readonly MainWorkspaceController _controller;
    private readonly IDbcParser _dbcParser;
    private readonly IWorkspaceReplacementPrompt _replacementPrompt;

    public WorkspaceImportCoordinator(
        MainWorkspaceController controller,
        IDbcParser dbcParser,
        IWorkspaceTemplateSelector templateSelector,
        IWorkspaceReplacementPrompt replacementPrompt)
    {
        _controller = controller;
        _dbcParser = dbcParser;
        ArgumentNullException.ThrowIfNull(templateSelector);
        _replacementPrompt = replacementPrompt;
    }

    public async Task<WorkspaceOperationResult> ImportAsync(
        IEnumerable<string> filePaths,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var preflight = WorkspaceImportPreflight.Analyze(filePaths);
        if (!preflight.IsAccepted)
        {
            return WorkspaceOperationResult.Failure(
                string.Join(Environment.NewLine, preflight.Errors));
        }

        var revision = _controller.WorkspaceRevision;
        var replacements = BuildReplacementItems(preflight);
        if (replacements.Count > 0 &&
            !_replacementPrompt.ConfirmReplacement(replacements))
        {
            return WorkspaceOperationResult.Canceled(
                T("Import.ReplacementCanceled", "已取消替换。"));
        }

        IReadOnlyList<string>? recordingPaths = null;
        OnlineAscV1RecordingSetSummary? recordingSummary = null;
        if (preflight.LogPath is { } logPath)
        {
            try
            {
                recordingPaths = OnlineAscRecordingSetLocator.Locate(logPath);
                if (recordingPaths is not null)
                    recordingSummary = await Task.Run(
                        () => OnlineAscV1RecordingSetReader.Verify(recordingPaths,
                            cancellationToken),
                        cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return WorkspaceOperationResult.Canceled(
                    T("Status.Canceled", "已取消。"));
            }
            catch (Exception exception) when (exception is IOException or
                UnauthorizedAccessException or InvalidDataException)
            {
                return WorkspaceOperationResult.Failure(F(
                    "Import.RecordingSetInvalidFormat",
                    "ASC 记录集校验失败：{0}", exception.Message));
            }
        }

        DbcParseResult? parseResult = null;
        if (preflight.DatabasePath is not null)
        {
            parseResult = _dbcParser.ParseFile(preflight.DatabasePath);
            var loadCheck = new MainWorkspaceController().LoadDatabase(
                preflight.DatabasePath,
                parseResult);
            if (!loadCheck.IsSuccess)
            {
                return loadCheck;
            }
        }

        if (cancellationToken.IsCancellationRequested || revision != _controller.WorkspaceRevision)
            return WorkspaceOperationResult.Canceled("导入已取消或工作区已更改，请重新导入。");
        WorkspaceOperationResult result = WorkspaceOperationResult.Success();
        if (preflight.DatabasePath is not null && parseResult is not null)
        {
            result = _controller.LoadDatabase(preflight.DatabasePath, parseResult);
            if (!result.IsSuccess)
            {
                return result;
            }
        }

        if (preflight.LogPath is not null)
        {
            _controller.SetLog(recordingPaths?[0] ?? preflight.LogPath,
                null, null, recordingSummary);
        }

        return result;
    }

    private List<string> BuildReplacementItems(WorkspaceImportPreflightResult preflight)
    {
        var replacements = new List<string>();
        if (preflight.DatabasePath is not null && _controller.DatabasePath is not null)
        {
            replacements.Add(F(
                "Import.ReplacementDbcFormat",
                "DBC：{0}",
                Path.GetFileName(_controller.DatabasePath)));
        }

        if (preflight.LogPath is not null && _controller.LogPath is not null)
        {
            replacements.Add(F(
                "Import.ReplacementLogFormat",
                "日志：{0}",
                Path.GetFileName(_controller.LogPath)));
        }

        return replacements;
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);

    private static string F(string key, string fallback, params object?[] arguments) =>
        LocalizationRuntime.FormatOrFallback(key, fallback, arguments);
}
