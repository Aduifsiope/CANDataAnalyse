namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvColumnMappings(
    int Timestamp,
    int CanId,
    int Dlc,
    int? Data = null,
    IReadOnlyList<int>? DataColumns = null,
    int? Channel = null,
    int? Direction = null,
    int? FrameFormat = null,
    int? FrameKind = null);
