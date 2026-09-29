using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class CsvIncrementalLogLineParser : IIncrementalLogLineParser
{
    private readonly CsvTemplate _template;
    private readonly LogTimestampResolver? _timestampResolver;
    private readonly LogParseAccumulator _accumulator = new();
    private int _remainingHeaderRows;
    private double _elapsedIntervalSeconds;

    public long TotalLines => _accumulator.TotalLines;

    public CsvIncrementalLogLineParser(
        CsvTemplate template,
        LogTimestampResolver? timestampResolver = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        template.Validate();
        _template = template;
        _timestampResolver = timestampResolver;
        _remainingHeaderRows = template.HeaderRowCount;
    }

    public IncrementalLogLineParseResult ParseLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        _accumulator.CountLine();

        if (_remainingHeaderRows > 0)
        {
            _remainingHeaderRows--;
            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        try
        {
            var parsed = CsvFrameRowParser.Parse(line, _template);
            var parsedTimestamp = parsed.TimestampSeconds;
            if (_template.TimestampValueMode == CsvTimestampValueMode.Interval)
            {
                _elapsedIntervalSeconds += parsedTimestamp;
                parsedTimestamp = _elapsedIntervalSeconds;
            }

            if (parsed.InferredFrameFormat)
            {
                _accumulator.CountInferredFrameFormat();
            }

            if (parsed.Kind == CanFrameKind.Remote)
            {
                _accumulator.CountRemoteFrame();
                return IncrementalLogLineParseResult.RemoteFrame;
            }

            if (parsed.Kind == CanFrameKind.Error)
            {
                _accumulator.CountErrorFrame();
                return IncrementalLogLineParseResult.ErrorFrame;
            }

            var timestamp = _timestampResolver?.ResolveCsv(parsedTimestamp)
                ?? parsedTimestamp;
            var outputTimestamp = _accumulator.AddDataFrame(
                timestamp,
                preserveAbsolute: _timestampResolver is not null);
            return IncrementalLogLineParseResult.DataFrame(
                CanFrame.CreateDataFrame(
                    outputTimestamp,
                    parsed.Id,
                    parsed.Format,
                    parsed.Data));
        }
        catch (CsvRowParseException)
        {
            _accumulator.CountErrorLine();
            return IncrementalLogLineParseResult.ErrorLine;
        }
    }

    public LogParseSummary BuildSummary(LogParseStatus status) =>
        _accumulator.Build(status);
}
