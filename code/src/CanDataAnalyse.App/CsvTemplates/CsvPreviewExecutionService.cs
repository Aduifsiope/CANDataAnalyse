using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.CsvTemplates;

public sealed class CsvPreviewExecutionService
{
    private readonly Func<
        string,
        CsvTemplate,
        int,
        CancellationToken,
        CsvPreviewResult> _parse;

    public CsvPreviewExecutionService()
        : this((path, template, limit, token) =>
            new CsvPreviewParser().ParseFile(path, template, limit, token))
    {
    }

    public CsvPreviewExecutionService(
        Func<
            string,
            CsvTemplate,
            int,
            CancellationToken,
            CsvPreviewResult> parse) =>
        _parse = parse ?? throw new ArgumentNullException(nameof(parse));

    public Task<CsvPreviewResult> ParseAsync(
        string filePath,
        CsvTemplate template,
        int rowLimit,
        CancellationToken cancellationToken = default) =>
        Task.Run(
            () => _parse(filePath, template, rowLimit, cancellationToken),
            cancellationToken);
}
