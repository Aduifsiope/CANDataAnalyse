using System.IO;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;

namespace CanDataAnalyse.App.Workspace;

public sealed class WorkspaceImportCoordinator
{
    private readonly MainWorkspaceController _controller;
    private readonly IDbcParser _dbcParser;
    private readonly IWorkspaceTemplateSelector _templateSelector;
    private readonly IWorkspaceReplacementPrompt _replacementPrompt;

    public WorkspaceImportCoordinator(
        MainWorkspaceController controller,
        IDbcParser dbcParser,
        IWorkspaceTemplateSelector templateSelector,
        IWorkspaceReplacementPrompt replacementPrompt)
    {
        _controller = controller;
        _dbcParser = dbcParser;
        _templateSelector = templateSelector;
        _replacementPrompt = replacementPrompt;
    }

    public Task<WorkspaceOperationResult> ImportAsync(
        IEnumerable<string> filePaths,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var preflight = WorkspaceImportPreflight.Analyze(filePaths);
        if (!preflight.IsAccepted)
        {
            return Task.FromResult(WorkspaceOperationResult.Failure(
                string.Join(Environment.NewLine, preflight.Errors)));
        }

        var replacements = BuildReplacementItems(preflight);
        if (replacements.Count > 0 &&
            !_replacementPrompt.ConfirmReplacement(replacements))
        {
            return Task.FromResult(WorkspaceOperationResult.Canceled(
                T("Import.ReplacementCanceled", "已取消替换。")));
        }

        CsvTemplate? csvTemplate = null;
        string? csvTemplatePath = null;
        if (preflight.LogPath is not null &&
            Path.GetExtension(preflight.LogPath).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            csvTemplate = _controller.CsvTemplate;
            csvTemplatePath = _controller.CsvTemplatePath;
            if (csvTemplate is null || csvTemplatePath is null)
            {
                if (!_templateSelector.TrySelectTemplate(out csvTemplate, out csvTemplatePath))
                {
                    return Task.FromResult(WorkspaceOperationResult.Canceled(
                        T(
                            "Import.TemplateSelectionCanceled",
                            "已取消选择 CSV 模板。")));
                }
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
                return Task.FromResult(loadCheck);
            }
        }

        WorkspaceOperationResult result = WorkspaceOperationResult.Success();
        if (preflight.DatabasePath is not null && parseResult is not null)
        {
            result = _controller.LoadDatabase(preflight.DatabasePath, parseResult);
            if (!result.IsSuccess)
            {
                return Task.FromResult(result);
            }
        }

        if (preflight.LogPath is not null)
        {
            _controller.SetLog(preflight.LogPath, csvTemplate, csvTemplatePath);
        }

        return Task.FromResult(result);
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
