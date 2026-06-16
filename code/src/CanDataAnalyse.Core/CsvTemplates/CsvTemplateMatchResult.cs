namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvTemplateMatchResult(
    CsvTemplateMatchStatus Status,
    int CandidateRows,
    int SuccessfulRows,
    int FailedRows,
    double SuccessRate,
    IReadOnlyList<CsvTemplateMatchIssue> Issues)
{
    public static CsvTemplateMatchResult NotValidated { get; } =
        new(CsvTemplateMatchStatus.NotValidated, 0, 0, 0, 0, Array.Empty<CsvTemplateMatchIssue>());

    public static CsvTemplateMatchResult Validating { get; } =
        new(CsvTemplateMatchStatus.Validating, 0, 0, 0, 0, Array.Empty<CsvTemplateMatchIssue>());

    public static CsvTemplateMatchResult Canceled { get; } =
        new(CsvTemplateMatchStatus.Canceled, 0, 0, 0, 0, Array.Empty<CsvTemplateMatchIssue>());

    public static CsvTemplateMatchResult Passed(
        int candidateRows,
        int successfulRows,
        IReadOnlyList<CsvTemplateMatchIssue> issues)
    {
        var failedRows = Math.Max(0, candidateRows - successfulRows);
        return new(
            CsvTemplateMatchStatus.Passed,
            candidateRows,
            successfulRows,
            failedRows,
            CalculateSuccessRate(candidateRows, successfulRows),
            issues);
    }

    public static CsvTemplateMatchResult Failed(
        int candidateRows,
        int successfulRows,
        int failedRows,
        IReadOnlyList<CsvTemplateMatchIssue> issues) =>
        new(
            CsvTemplateMatchStatus.Failed,
            candidateRows,
            successfulRows,
            failedRows,
            CalculateSuccessRate(candidateRows, successfulRows),
            issues);

    private static double CalculateSuccessRate(int candidateRows, int successfulRows) =>
        candidateRows <= 0 ? 0 : successfulRows / (double)candidateRows;
}
