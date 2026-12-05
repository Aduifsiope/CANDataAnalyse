using System.Globalization;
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
    private readonly bool _captureEvidence;
    private decimal? _elapsedExactSeconds = 0;
    private decimal _timeOfDayOffset;
    private decimal? _previousExactTimeOfDay;

    public long TotalLines => _accumulator.TotalLines;

    public CsvIncrementalLogLineParser(
        CsvTemplate template,
        LogTimestampResolver? timestampResolver = null,
        bool captureEvidence = false)
    {
        ArgumentNullException.ThrowIfNull(template);
        template.Validate();
        _template = template;
        _timestampResolver = timestampResolver;
        _remainingHeaderRows = template.HeaderRowCount;
        _captureEvidence = captureEvidence;
    }

    public IncrementalLogLineParseResult ParseLine(string line) => ParseRecord(line, 1);

    internal IncrementalLogLineParseResult ParseRecord(string line, int physicalLines)
    {
        ArgumentNullException.ThrowIfNull(line);
        for (var i = 0; i < physicalLines; i++) _accumulator.CountLine();

        if (_remainingHeaderRows > 0)
        {
            _remainingHeaderRows--;
            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        try
        {
            var parsed = CsvFrameRowParser.Parse(line, _template, _captureEvidence);
            var parsedTimestamp = parsed.TimestampSeconds;
            var exactTimestamp = parsed.ExactTimestampSeconds;
            string? evidenceIssue = null;
            if (_template.TimestampValueMode == CsvTimestampValueMode.Interval)
            {
                _elapsedIntervalSeconds += parsedTimestamp;
                parsedTimestamp = _elapsedIntervalSeconds;
                if (parsed.TimestampSeconds < 0) evidenceIssue = "NEGATIVE_TIME_INTERVAL";
                if (_captureEvidence)
                {
                    _elapsedExactSeconds = exactTimestamp is { } interval && _elapsedExactSeconds is { } previous &&
                        ExactLogTime.TryAdd(previous, interval, out var accumulated) ? accumulated : null;
                    exactTimestamp = _elapsedExactSeconds;
                }
            }

            if (_captureEvidence && exactTimestamp is { } timeOfDay &&
                _template.TimestampFormat is CsvTimestampFormat.TimeOfDayText or CsvTimestampFormat.TimeOfDayIgnoreTrailingSegment)
            {
                if (_previousExactTimeOfDay is { } previous && previous - timeOfDay > 43200) _timeOfDayOffset += 86400;
                _previousExactTimeOfDay = timeOfDay;
                exactTimestamp += _timeOfDayOffset;
            }

            IncrementalLogLineParseResult Evidence(IncrementalLogLineParseResult result) => !_captureEvidence ? result : result with
            {
                SourceTimestampSeconds = exactTimestamp,
                SourceTimestampText = parsed.TimestampText,
                EvidenceIssueCode = evidenceIssue ?? (exactTimestamp is null ? "TIME_PRECISION_UNSUPPORTED" : null)
            };

            if (parsed.InferredFrameFormat)
            {
                _accumulator.CountInferredFrameFormat();
            }

            // Every valid timestamp advances the date, including non-data frames.
            var timestamp = _timestampResolver?.ResolveCsv(parsedTimestamp)
                ?? parsedTimestamp;
            if (parsed.Kind == CanFrameKind.Remote)
            {
                _accumulator.CountRemoteFrame();
                return Evidence(IncrementalLogLineParseResult.RemoteFrame);
            }

            if (parsed.Kind == CanFrameKind.Error)
            {
                _accumulator.CountErrorFrame();
                return Evidence(IncrementalLogLineParseResult.ErrorFrame);
            }

            var outputTimestamp = _accumulator.AddDataFrame(
                timestamp,
                preserveAbsolute: _timestampResolver is not null || _captureEvidence);
            return Evidence(IncrementalLogLineParseResult.DataFrame(
                CanFrame.CreateClassicDataFrame(
                    outputTimestamp,
                    parsed.Id,
                    parsed.Format,
                    parsed.Data,
                    channel: ParseChannel(parsed.Channel),
                    direction: ParseDirection(parsed.Direction))));
        }
        catch (CsvRowParseException)
        {
            _accumulator.CountErrorLine();
            return IncrementalLogLineParseResult.ErrorLine;
        }
    }

    private static int? ParseChannel(string? value)
    {
        var text = value.AsSpan().Trim();
        if (text.StartsWith("CAN", StringComparison.OrdinalIgnoreCase)) text = text[3..].Trim();
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var channel) && channel >= 0 ? channel : null;
    }

    private static CanFrameDirection ParseDirection(string? value)
    {
        var text = value.AsSpan().Trim();
        if (text.Equals("Rx", StringComparison.OrdinalIgnoreCase) || text.Equals("Receive", StringComparison.OrdinalIgnoreCase) || text.SequenceEqual("\u63A5\u6536"))
            return CanFrameDirection.Receive;
        if (text.Equals("Tx", StringComparison.OrdinalIgnoreCase) || text.Equals("Transmit", StringComparison.OrdinalIgnoreCase) || text.SequenceEqual("\u53D1\u9001"))
            return CanFrameDirection.Transmit;
        return CanFrameDirection.Unknown;
    }

    public LogParseSummary BuildSummary(LogParseStatus status) =>
        _accumulator.Build(status);
}
