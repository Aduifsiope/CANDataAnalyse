using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.CsvTemplates;

internal sealed record CsvParsedRow(
    double TimestampSeconds,
    uint Id,
    CanFrameFormat Format,
    bool InferredFrameFormat,
    CanFrameKind Kind,
    IReadOnlyList<byte> Data,
    string? Channel,
    string? Direction);
