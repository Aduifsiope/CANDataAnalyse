using System.Text;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvEncodingDetectionResult(
    Encoding Encoding,
    string DisplayName,
    string Reason,
    IReadOnlyList<string> AmbiguousCandidates,
    long FileLength,
    DateTime LastWriteTimeUtc);
