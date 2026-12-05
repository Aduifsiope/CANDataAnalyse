using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed class CsvPreviewParser
{
    private const int MaxFailureDetails = 20;

    public CsvPreviewResult ParseFile(
        string filePath,
        CsvTemplate template,
        int rowLimit,
        CancellationToken cancellationToken = default)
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
        var successful = 0;
        var failed = 0;
        var elapsedIntervalSeconds = 0d;
        var encoding = new CsvEncodingDetector().Detect(filePath).Encoding;
        CsvTimestampHeaderUnitInspector.EnsureFileCompatible(
            filePath,
            template,
            encoding,
            cancellationToken);
        var timestampResolver = LogTimestampResolver.ForCsv(filePath, template, encoding);

        using var reader = CsvTemplateFileReader.Open(filePath, encoding);
        var sourceLineNumber = SkipHeaders(reader, template.HeaderRowCount);

        string? line;
        while (attempted < rowLimit && (line = reader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sourceLineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            attempted++;

            try
            {
                var parsed = CsvFrameRowParser.Parse(line, template);
                var parsedTimestamp = parsed.TimestampSeconds;
                if (template.TimestampValueMode == CsvTimestampValueMode.Interval)
                {
                    elapsedIntervalSeconds += parsedTimestamp;
                    parsedTimestamp = elapsedIntervalSeconds;
                }

                var resolvedTimestamp = timestampResolver.ResolveCsv(parsedTimestamp);

                if (parsed.Kind != CanFrameKind.Data)
                {
                    // Remote and error frames validate the template too, but
                    // the preview table intentionally contains data frames only.
                    successful++;
                    continue;
                }

                var frame = CanFrame.CreateDataFrame(
                    resolvedTimestamp,
                    parsed.Id,
                    parsed.Format,
                    parsed.Data);
                rows.Add(new CsvPreviewRow(
                    sourceLineNumber,
                    frame,
                    parsed.Channel,
                    parsed.Direction));
                successful++;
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

        return new CsvPreviewResult(attempted, successful, failed, rows, failures);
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
