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
    ReadFailure = 5,
    TimestampUnitMismatch = 6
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
            var detection = new CsvEncodingDetector().Detect(filePath);
            var sample = CsvTemplateSample.Load(
                filePath,
                detection.Encoding,
                template.HeaderRowCount,
                candidateRowLimit: 1,
                cancellationToken);
            return Check(sample, template, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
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

    public CsvTemplateStructurePreflightResult Check(
        CsvTemplateSample sample,
        CsvTemplate template,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(template);

        try
        {
            template.Validate();
            var line = sample.Lines
                .Skip(template.HeaderRowCount)
                .FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate));
            cancellationToken.ThrowIfCancellationRequested();
            if (line is null)
            {
                return CsvTemplateStructurePreflightResult.Incompatible(
                    "没有可用于结构预检的数据行。",
                    failureCode: CsvTemplateStructureFailureCode.NoCandidateRows);
            }

            var fields = CsvRecordReader.Parse(line, template.Delimiter[0]);
            var detectedColumns = fields.Count;
            var requiredColumn = MaximumConfiguredColumn(template);
            if (detectedColumns < requiredColumn)
            {
                return CsvTemplateStructurePreflightResult.Incompatible(
                    $"CSV 数据行只有 {detectedColumns} 列，模板需要第 {requiredColumn} 列。",
                    detectedColumns,
                    CsvTemplateStructureFailureCode.ColumnCountMismatch,
                    requiredColumn);
            }

            var unitMismatch = CsvTimestampHeaderUnitInspector.FindMismatch(
                sample.Lines,
                template);
            return unitMismatch is null
                ? CsvTemplateStructurePreflightResult.Compatible(detectedColumns)
                : CsvTemplateStructurePreflightResult.Incompatible(
                    unitMismatch.Message,
                    detectedColumns,
                    CsvTemplateStructureFailureCode.TimestampUnitMismatch,
                    requiredColumn);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CsvTemplateValidationException exception)
        {
            return CsvTemplateStructurePreflightResult.Incompatible(
                exception.Message,
                failureCode: CsvTemplateStructureFailureCode.InvalidTemplate);
        }
        catch (FormatException exception)
        {
            return CsvTemplateStructurePreflightResult.Incompatible(exception.Message);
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
