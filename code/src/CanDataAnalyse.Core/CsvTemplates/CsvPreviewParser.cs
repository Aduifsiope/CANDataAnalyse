using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed class CsvPreviewParser
{
    private const int MaxFailureDetails = 20;

    public CsvPreviewResult ParseFile(string filePath, CsvTemplate template, int rowLimit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(template);
        template.Validate();

        if (rowLimit is not (100 or 1000 or 5000))
        {
            throw new ArgumentOutOfRangeException(nameof(rowLimit), "预览行数只能是 100、1000 或 5000。");
        }

        var rows = new List<CsvPreviewRow>();
        var failures = new List<CsvPreviewFailure>();
        var attempted = 0;
        var failed = 0;
        double? firstTimestampSeconds = null;

        using var reader = new StreamReader(
            filePath,
            CsvFrameRowParser.ResolveEncoding(template.Encoding),
            detectEncodingFromByteOrderMarks: true);
        var sourceLineNumber = SkipHeaders(reader, template.HeaderRowCount);

        string? line;
        while (attempted < rowLimit && (line = reader.ReadLine()) is not null)
        {
            sourceLineNumber++;
            attempted++;

            try
            {
                var parsed = CsvFrameRowParser.Parse(line, template);
                if (parsed.Kind != CanFrameKind.Data)
                {
                    throw new CsvRowParseException(
                        "帧类型",
                        parsed.Kind.ToString(),
                        "当前预览只显示数据帧。");
                }

                firstTimestampSeconds ??= parsed.TimestampSeconds;
                var frame = CanFrame.CreateDataFrame(
                    parsed.TimestampSeconds - firstTimestampSeconds.Value,
                    parsed.Id,
                    parsed.Format,
                    parsed.Data);
                rows.Add(new CsvPreviewRow(
                    sourceLineNumber,
                    frame,
                    parsed.Channel,
                    parsed.Direction));
            }
            catch (CsvRowParseException exception)
            {
                AddFailure(
                    failures,
                    sourceLineNumber,
                    exception.FieldName,
                    exception.RawValue,
                    exception.Message,
                    line);
                failed++;
            }
            catch (FormatException exception)
            {
                AddFailure(
                    failures,
                    sourceLineNumber,
                    "CSV 行",
                    line,
                    exception.Message,
                    line);
                failed++;
            }
        }

        return new CsvPreviewResult(attempted, rows.Count, failed, rows, failures);
    }

    private static int SkipHeaders(StreamReader reader, int headerRowCount)
    {
        var lineNumber = 0;
        for (var index = 0; index < headerRowCount && reader.ReadLine() is not null; index++)
        {
            lineNumber++;
        }

        return lineNumber;
    }

    private static void AddFailure(
        ICollection<CsvPreviewFailure> failures,
        int lineNumber,
        string fieldName,
        string rawValue,
        string message,
        string originalText)
    {
        if (failures.Count >= MaxFailureDetails)
        {
            return;
        }

        failures.Add(new CsvPreviewFailure(
            lineNumber,
            fieldName,
            rawValue,
            message,
            originalText));
    }
}
