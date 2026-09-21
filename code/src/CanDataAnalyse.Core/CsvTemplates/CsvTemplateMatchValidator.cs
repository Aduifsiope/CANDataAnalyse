using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed class CsvTemplateMatchValidator
{
    private const double MinimumSuccessRate = 0.95d;

    public CsvTemplateMatchResult Validate(
        string filePath,
        CsvTemplate template,
        int candidateRowLimit = 1000,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(template);
        if (candidateRowLimit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(candidateRowLimit), "候选行数量上限必须大于 0。");
        }

        try
        {
            template.Validate();
        }
        catch (CsvTemplateValidationException exception)
        {
            return CsvTemplateMatchResult.Failed(
                0,
                0,
                0,
                new[] { new CsvTemplateMatchIssue("模板", exception.Message, 1) });
        }

        var detection = new CsvEncodingDetector().Detect(filePath);
        var sample = CsvTemplateSample.Load(
            filePath,
            detection.Encoding,
            template.HeaderRowCount,
            candidateRowLimit,
            cancellationToken);
        return Validate(sample, template, candidateRowLimit, cancellationToken);
    }

    public CsvTemplateMatchResult Validate(
        CsvTemplateSample sample,
        CsvTemplate template,
        int candidateRowLimit = 1000,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(template);
        if (candidateRowLimit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(candidateRowLimit), "候选行数量上限必须大于 0。");
        }

        try
        {
            template.Validate();
        }
        catch (CsvTemplateValidationException exception)
        {
            return CsvTemplateMatchResult.Failed(
                0,
                0,
                0,
                new[] { new CsvTemplateMatchIssue("模板", exception.Message, 1) });
        }

        var unitMismatch = CsvTimestampHeaderUnitInspector.FindMismatch(
            sample.Lines,
            template);
        if (unitMismatch is not null)
        {
            return CsvTemplateMatchResult.Failed(
                0,
                0,
                0,
                new[]
                {
                    new CsvTemplateMatchIssue(
                        "时间单位",
                        unitMismatch.Message,
                        1,
                        unitMismatch.HeaderText)
                });
        }

        var issues = new Dictionary<
            (string FieldName, string Message, string? RawValue),
            int>();
        var candidateRows = 0;
        var successfulRows = 0;

        foreach (var line in sample.Lines
                     .Skip(template.HeaderRowCount)
                     .Where(line => !string.IsNullOrWhiteSpace(line))
                     .Take(candidateRowLimit))
        {
            cancellationToken.ThrowIfCancellationRequested();
            candidateRows++;
            if (CsvFrameRowParser.TryParse(
                    line,
                    template,
                    out _,
                    out var failure))
            {
                successfulRows++;
            }
            else
            {
                AddIssue(
                    issues,
                    failure.FieldName,
                    failure.Message,
                    failure.RawValue);
            }
        }

        var failedRows = candidateRows - successfulRows;
        var orderedIssues = issues
            .Select(issue => new CsvTemplateMatchIssue(
                issue.Key.FieldName,
                issue.Key.Message,
                issue.Value,
                issue.Key.RawValue))
            .OrderByDescending(issue => issue.Count)
            .ThenBy(issue => issue.FieldName, StringComparer.Ordinal)
            .ThenBy(issue => issue.Message, StringComparer.Ordinal)
            .Take(5)
            .ToArray();

        if (candidateRows == 0)
        {
            return CsvTemplateMatchResult.Failed(
                0,
                0,
                0,
                new[] { new CsvTemplateMatchIssue("CSV 数据行", "没有可参与验证的数据行。", 1) });
        }

        return successfulRows / (double)candidateRows >= MinimumSuccessRate
            ? CsvTemplateMatchResult.Passed(candidateRows, successfulRows, orderedIssues)
            : CsvTemplateMatchResult.Failed(candidateRows, successfulRows, failedRows, orderedIssues);
    }

    private static void AddIssue(
        IDictionary<(string FieldName, string Message, string? RawValue), int> issues,
        string fieldName,
        string message,
        string? rawValue)
    {
        var key = (fieldName, message, rawValue);
        issues[key] = issues.TryGetValue(key, out var count) ? count + 1 : 1;
    }
}
