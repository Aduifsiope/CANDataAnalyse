namespace CanDataAnalyse.Core.LogParsing;

public interface IIncrementalLogLineParser
{
    long TotalLines { get; }

    IncrementalLogLineParseResult ParseLine(string line);

    LogParseSummary BuildSummary(LogParseStatus status);
}
