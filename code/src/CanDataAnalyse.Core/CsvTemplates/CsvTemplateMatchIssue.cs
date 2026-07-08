namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvTemplateMatchIssue(
    string FieldName,
    string Message,
    int Count,
    string? RawValue = null);
