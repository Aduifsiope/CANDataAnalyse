using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class CsvIncrementalLogLineParser : IIncrementalLogLineParser
{
    private readonly CsvTemplate _template;
    private readonly LogParseAccumulator _accumulator = new();
    private int _remainingHeaderRows;

    public long TotalLines => _accumulator.TotalLines;

    public CsvIncrementalLogLineParser(CsvTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        template.Validate();
        _template = template;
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

            var relativeTimestamp = _accumulator.AddDataFrame(parsed.TimestampSeconds);
            return IncrementalLogLineParseResult.DataFrame(
                CanFrame.CreateDataFrame(
                    relativeTimestamp,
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
