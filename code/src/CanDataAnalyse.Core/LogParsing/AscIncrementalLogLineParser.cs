using System.Globalization;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class AscIncrementalLogLineParser : IIncrementalLogLineParser
{
    private readonly LogParseAccumulator _accumulator = new();
    private readonly LogTimestampResolver? _timestampResolver;

    public AscIncrementalLogLineParser(LogTimestampResolver? timestampResolver = null) =>
        _timestampResolver = timestampResolver;

    public long TotalLines => _accumulator.TotalLines;

    public IncrementalLogLineParseResult ParseLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        _accumulator.CountLine();
        return ParseLine(line.AsSpan());
    }

    public LogParseSummary BuildSummary(LogParseStatus status) =>
        _accumulator.Build(status);

    private IncrementalLogLineParseResult ParseLine(ReadOnlySpan<char> line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith("date ", StringComparison.OrdinalIgnoreCase))
        {
            _timestampResolver?.TrySetAscHeader(trimmed.ToString());
            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        if (trimmed.Length == 0 ||
            trimmed.StartsWith("base ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.StartsWith("Begin Triggerblock", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("End TriggerBlock", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains(" CANFD ", StringComparison.OrdinalIgnoreCase))
        {
            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        Span<Range> tokenRanges = stackalloc Range[20];
        var tokenCount = SplitWhitespace(
            trimmed,
            tokenRanges,
            out var containsErrorFrame);
        if (containsErrorFrame)
        {
            _accumulator.CountErrorFrame();
            return IncrementalLogLineParseResult.ErrorFrame;
        }

        if (tokenCount < 5)
        {
            if (LooksLikeTruncatedFrame(trimmed, tokenRanges, tokenCount))
            {
                _accumulator.CountErrorLine();
                return IncrementalLogLineParseResult.ErrorLine;
            }

            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        if (!double.TryParse(
                GetToken(trimmed, tokenRanges, 0),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var timestamp) ||
            !double.IsFinite(timestamp))
        {
            if (LooksLikeFrame(trimmed, tokenRanges, tokenCount))
            {
                _accumulator.CountErrorLine();
                return IncrementalLogLineParseResult.ErrorLine;
            }

            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        try
        {
            if (!int.TryParse(
                    GetToken(trimmed, tokenRanges, 1),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var channel) ||
                channel < 1 ||
                !IsDirection(GetToken(trimmed, tokenRanges, 3)))
            {
                _accumulator.CountErrorLine();
                return IncrementalLogLineParseResult.ErrorLine;
            }

            var id = ParseId(
                GetToken(trimmed, tokenRanges, 2),
                out var format,
                out var inferred);
            var frameKind = GetToken(trimmed, tokenRanges, 4);
            if (tokenCount < 6 ||
                !int.TryParse(
                    GetToken(trimmed, tokenRanges, 5),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var dlc) ||
                dlc is < 0 or > 8)
            {
                _accumulator.CountErrorLine();
                return IncrementalLogLineParseResult.ErrorLine;
            }

            if (frameKind.Equals("r", StringComparison.OrdinalIgnoreCase))
            {
                if (tokenCount != 6)
                {
                    _accumulator.CountErrorLine();
                    return IncrementalLogLineParseResult.ErrorLine;
                }

                if (inferred)
                {
                    _accumulator.CountInferredFrameFormat();
                }

                _accumulator.CountRemoteFrame();
                return IncrementalLogLineParseResult.RemoteFrame;
            }

            if (!frameKind.Equals("d", StringComparison.OrdinalIgnoreCase))
            {
                _accumulator.CountErrorLine();
                return IncrementalLogLineParseResult.ErrorLine;
            }

            if (tokenCount != 6 + dlc)
            {
                _accumulator.CountErrorLine();
                return IncrementalLogLineParseResult.ErrorLine;
            }

            var data = new byte[dlc];
            for (var index = 0; index < dlc; index++)
            {
                var dataToken = GetToken(trimmed, tokenRanges, index + 6);
                if (dataToken.Length != 2 ||
                    !byte.TryParse(
                        dataToken,
                        NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture,
                        out data[index]))
                {
                    _accumulator.CountErrorLine();
                    return IncrementalLogLineParseResult.ErrorLine;
                }
            }

            if (inferred)
            {
                _accumulator.CountInferredFrameFormat();
            }

            var resolvedTimestamp = _timestampResolver?.ResolveAsc(timestamp) ?? timestamp;
            var outputTimestamp = _accumulator.AddDataFrame(
                resolvedTimestamp,
                preserveAbsolute: _timestampResolver is not null);
            return IncrementalLogLineParseResult.DataFrame(
                CanFrame.CreateDataFrame(outputTimestamp, id, format, data));
        }
        catch (FormatException)
        {
            _accumulator.CountErrorLine();
            return IncrementalLogLineParseResult.ErrorLine;
        }
    }

    private static bool LooksLikeFrame(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> tokenRanges,
        int tokenCount) =>
        tokenCount >= 5 &&
        int.TryParse(
            GetToken(line, tokenRanges, 1),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var channel) &&
        channel >= 1 &&
        IsDirection(GetToken(line, tokenRanges, 3)) &&
        (GetToken(line, tokenRanges, 4).Equals("d", StringComparison.OrdinalIgnoreCase) ||
         GetToken(line, tokenRanges, 4).Equals("r", StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeTruncatedFrame(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> tokenRanges,
        int tokenCount) =>
        tokenCount >= 4 &&
        double.TryParse(
            GetToken(line, tokenRanges, 0),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out _) &&
        int.TryParse(
            GetToken(line, tokenRanges, 1),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var channel) &&
        channel >= 1 &&
        IsPotentialCanId(GetToken(line, tokenRanges, 2)) &&
        IsDirection(GetToken(line, tokenRanges, 3));

    private static bool IsDirection(ReadOnlySpan<char> value) =>
        value.Equals("Rx", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("Tx", StringComparison.OrdinalIgnoreCase);

    private static bool IsPotentialCanId(ReadOnlySpan<char> value)
    {
        var normalized = value.EndsWith("x", StringComparison.OrdinalIgnoreCase)
            ? value[..^1]
            : value;
        return uint.TryParse(
            normalized,
            NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture,
            out var id) &&
            id <= 0x1FFFFFFF;
    }

    private static uint ParseId(
        ReadOnlySpan<char> value,
        out CanFrameFormat format,
        out bool inferred)
    {
        var normalized = value;
        var explicitlyExtended = normalized.EndsWith(
            "x",
            StringComparison.OrdinalIgnoreCase);
        if (explicitlyExtended)
        {
            normalized = normalized[..^1];
        }

        if (!uint.TryParse(normalized, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ||
            id > 0x1FFFFFFF)
        {
            throw new FormatException("ASC CAN ID 无效。");
        }

        format = explicitlyExtended || id > 0x7FF
            ? CanFrameFormat.Extended
            : CanFrameFormat.Standard;
        inferred = !explicitlyExtended && id > 0x7FF;
        return id;
    }

    private static int SplitWhitespace(
        ReadOnlySpan<char> line,
        Span<Range> tokenRanges,
        out bool containsErrorFrame)
    {
        var count = 0;
        var index = 0;
        containsErrorFrame = false;
        while (index < line.Length)
        {
            while (index < line.Length && char.IsWhiteSpace(line[index]))
            {
                index++;
            }

            if (index >= line.Length)
            {
                break;
            }

            var start = index;
            while (index < line.Length && !char.IsWhiteSpace(line[index]))
            {
                index++;
            }

            if (line[start..index].Equals(
                    "ErrorFrame",
                    StringComparison.OrdinalIgnoreCase))
            {
                containsErrorFrame = true;
            }

            if (count < tokenRanges.Length)
            {
                tokenRanges[count] = start..index;
            }

            count++;
        }

        return count;
    }

    private static ReadOnlySpan<char> GetToken(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> tokenRanges,
        int index) =>
        line[tokenRanges[index]];
}
