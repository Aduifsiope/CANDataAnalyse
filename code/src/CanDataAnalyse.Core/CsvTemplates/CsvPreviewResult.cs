namespace CanDataAnalyse.Core.CsvTemplates;

public sealed class CsvPreviewResult
{
    public CsvPreviewResult(
        int attemptedRowCount,
        int successCount,
        int failureCount,
        IEnumerable<CsvPreviewRow> rows,
        IEnumerable<CsvPreviewFailure> failures)
    {
        AttemptedRowCount = attemptedRowCount;
        SuccessCount = successCount;
        FailureCount = failureCount;
        Rows = rows.ToArray();
        Failures = failures.ToArray();
    }

    public int AttemptedRowCount { get; }

    public int SuccessCount { get; }

    public int FailureCount { get; }

    public IReadOnlyList<CsvPreviewRow> Rows { get; }

    public IReadOnlyList<CsvPreviewFailure> Failures { get; }
}
