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

        var issues = new Dictionary<
            (string FieldName, string Message, string? RawValue),
            int>();
        var candidateRows = 0;
        var successfulRows = 0;

        StreamReader reader;
        try
        {
            reader = CsvTemplateFileReader.Open(filePath, template.Encoding);
        }
        catch (CsvTemplateEncodingMismatchException exception)
        {
            return CsvTemplateMatchResult.Failed(
                0,
                0,
                0,
                new[]
                {
                    new CsvTemplateMatchIssue(
                        "文件编码",
                        exception.Message,
                        1)
                });
        }

        using (reader)
        {
            for (var headerRow = 0;
                 headerRow < template.HeaderRowCount && !reader.EndOfStream;
                 headerRow++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                reader.ReadLine();
            }

            while (!reader.EndOfStream && candidateRows < candidateRowLimit)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = reader.ReadLine();
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                candidateRows++;
                try
                {
                    _ = CsvFrameRowParser.Parse(line, template);
                    successfulRows++;
                }
                catch (CsvRowParseException exception)
                {
                    AddIssue(
                        issues,
                        exception.FieldName,
                        exception.Message,
                        exception.RawValue);
                }
                catch (FormatException exception)
                {
                    AddIssue(issues, "CSV 行", exception.Message, null);
                }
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
