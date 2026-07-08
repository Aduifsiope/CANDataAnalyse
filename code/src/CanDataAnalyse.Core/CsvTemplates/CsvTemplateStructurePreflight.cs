using System.Text;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvTemplateStructurePreflightResult(
    bool IsCompatible,
    int DetectedColumnCount,
    string? FailureReason,
    CsvTemplateStructureFailureCode FailureCode =
        CsvTemplateStructureFailureCode.None,
    int RequiredColumnCount = 0)
{
    public static CsvTemplateStructurePreflightResult Compatible(int columnCount) =>
        new(true, columnCount, null);

    public static CsvTemplateStructurePreflightResult Incompatible(
        string reason,
        int columnCount = 0,
        CsvTemplateStructureFailureCode failureCode =
            CsvTemplateStructureFailureCode.ReadFailure,
        int requiredColumnCount = 0) =>
        new(
            false,
            columnCount,
            reason,
            failureCode,
            requiredColumnCount);
}

public enum CsvTemplateStructureFailureCode
{
    None = 0,
    EncodingMismatch = 1,
    ColumnCountMismatch = 2,
    NoCandidateRows = 3,
    InvalidTemplate = 4,
    ReadFailure = 5
}

public sealed class CsvTemplateStructurePreflight
{
    public CsvTemplateStructurePreflightResult Check(
        string filePath,
        CsvTemplate template,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(template);

        try
        {
            template.Validate();
            using var reader = CsvTemplateFileReader.Open(
                filePath,
                template.Encoding);
            for (var index = 0;
                 index < template.HeaderRowCount && !reader.EndOfStream;
                 index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                reader.ReadLine();
            }

            while (!reader.EndOfStream)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = reader.ReadLine();
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var fields = CsvRecordReader.Parse(line, template.Delimiter[0]);
                var detectedColumns = fields.Count;
                var requiredColumn = MaximumConfiguredColumn(template);
                return detectedColumns >= requiredColumn
                    ? CsvTemplateStructurePreflightResult.Compatible(detectedColumns)
                    : CsvTemplateStructurePreflightResult.Incompatible(
                        $"CSV 数据行只有 {detectedColumns} 列，模板需要第 {requiredColumn} 列。",
                        detectedColumns,
                        CsvTemplateStructureFailureCode.ColumnCountMismatch,
                        requiredColumn);
            }

            return CsvTemplateStructurePreflightResult.Incompatible(
                "没有可用于结构预检的数据行。",
                failureCode: CsvTemplateStructureFailureCode.NoCandidateRows);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CsvTemplateEncodingMismatchException exception)
        {
            return CsvTemplateStructurePreflightResult.Incompatible(
                exception.Message,
                failureCode: CsvTemplateStructureFailureCode.EncodingMismatch);
        }
        catch (CsvTemplateValidationException exception)
        {
            return CsvTemplateStructurePreflightResult.Incompatible(
                exception.Message,
                failureCode: CsvTemplateStructureFailureCode.InvalidTemplate);
        }
        catch (Exception exception) when (
            exception is DecoderFallbackException or
            FormatException or
            IOException or
            UnauthorizedAccessException)
        {
            return CsvTemplateStructurePreflightResult.Incompatible(
                exception.Message);
        }
    }

    private static int MaximumConfiguredColumn(CsvTemplate template)
    {
        var columns = new List<int>
        {
            template.Columns.Timestamp,
            template.Columns.CanId,
            template.Columns.Dlc
        };
        if (template.DataFormat == CsvDataFormat.SingleColumnHexBytes)
        {
            Add(columns, template.Columns.Data);
        }
        Add(columns, template.Columns.Channel);
        Add(columns, template.Columns.Direction);
        Add(columns, template.Columns.FrameFormat);
        Add(columns, template.Columns.FrameKind);
        if (template.DataFormat == CsvDataFormat.MultipleColumnsHexBytes &&
            template.Columns.DataColumns is not null)
        {
            columns.AddRange(template.Columns.DataColumns);
        }

        return columns.Max();
    }

    private static void Add(ICollection<int> columns, int? column)
    {
        if (column.HasValue)
        {
            columns.Add(column.Value);
        }
    }
}
