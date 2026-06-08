using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.LogParsing;

public sealed record LogParseRequest(string FilePath, CsvTemplate? CsvTemplate = null);
