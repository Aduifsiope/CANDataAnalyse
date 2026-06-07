namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvPreviewFailure(
    int SourceLineNumber,
    string FieldName,
    string RawValue,
    string Reason,
    string OriginalText);
