using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvPreviewRow(
    int SourceLineNumber,
    CanFrame Frame,
    string? Channel,
    string? Direction);
