using System.Globalization;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class AscIncrementalLogLineParser : IIncrementalLogLineParser
{
    private readonly LogParseAccumulator _accumulator = new();
    private readonly LogTimestampResolver? _timestampResolver;
    private readonly bool _emitFrames;
    private AscNumberBase _numberBase = AscNumberBase.Hexadecimal;
    private AscTimestampMode _timestampMode = AscTimestampMode.Absolute;
    private double _accumulatedRelativeSeconds;
    private readonly bool _captureEvidence;
    private decimal? _accumulatedEvidenceSeconds = 0;
    private decimal? _evidenceTime;
    private string? _evidenceText;
    private string? _evidenceIssue;
    private bool _knownTimedEvent;
    private bool _hasEvidenceTime;

    public AscIncrementalLogLineParser(LogTimestampResolver? timestampResolver = null, bool captureEvidence = false)
        : this(timestampResolver, emitFrames: true, captureEvidence)
    {
    }

    internal AscIncrementalLogLineParser(bool emitFrames)
        : this(timestampResolver: null, emitFrames, captureEvidence: false)
    {
    }

    private AscIncrementalLogLineParser(
        LogTimestampResolver? timestampResolver,
        bool emitFrames,
        bool captureEvidence)
    {
        _timestampResolver = timestampResolver;
        _emitFrames = emitFrames;
        _captureEvidence = captureEvidence;
    }

    public long TotalLines => _accumulator.TotalLines;

    internal double? LastParsedDataTimestampSeconds { get; private set; }

    public IncrementalLogLineParseResult ParseLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        LastParsedDataTimestampSeconds = null;
        _accumulator.CountLine();
        _evidenceTime = null;
        _evidenceText = null;
        _evidenceIssue = null;
        _knownTimedEvent = false;
        var before = _timestampResolver?.CorrectedAscTimestamps ?? 0;
        var result = ParseLine(line.AsSpan());
        if (!_captureEvidence) return result;
        if ((_timestampResolver?.CorrectedAscTimestamps ?? 0) > before) _evidenceIssue = "SOURCE_TIME_CORRECTED";
        var timed = result.Kind != IncrementalLogLineParseKind.IgnoredLine || _knownTimedEvent;
        if (!timed && _evidenceText is not null) _evidenceIssue ??= "UNRECOGNIZED_TIMED_EVENT";
        if (timed && _evidenceTime is not null) _hasEvidenceTime = true;
        return result with
        {
            SourceTimestampSeconds = timed ? _evidenceTime : null,
            SourceTimestampText = timed ? _evidenceText : null,
            EvidenceIssueCode = _evidenceIssue
        };
    }

    public LogParseSummary BuildSummary(LogParseStatus status) =>
        _accumulator.Build(status) with
        {
            CorrectedTimestampAnomalies = _timestampResolver?.CorrectedAscTimestamps ?? 0
        };

    internal bool TimestampsAreRelative => _timestampMode == AscTimestampMode.Relative;

    private IncrementalLogLineParseResult ParseLine(ReadOnlySpan<char> line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith("date ", StringComparison.OrdinalIgnoreCase))
        {
            if (_captureEvidence && _hasEvidenceTime) _evidenceIssue = "TIME_CONTEXT_CHANGED";
            _timestampResolver?.TrySetAscHeader(trimmed.ToString());
            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        if (trimmed.StartsWith("base ", StringComparison.OrdinalIgnoreCase))
        {
            if (_captureEvidence && _hasEvidenceTime) _evidenceIssue = "TIME_CONTEXT_CHANGED";
            _accumulatedEvidenceSeconds = 0;
            UpdateHeaderOptions(trimmed);
            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        if (trimmed.Length == 0 ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.StartsWith("Begin Triggerblock", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("End TriggerBlock", StringComparison.OrdinalIgnoreCase))
        {
            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        Span<Range> tokenRanges = stackalloc Range[128];
        var tokenCount = SplitWhitespace(
            trimmed,
            tokenRanges,
            out var containsErrorFrame);
        var timestamp = 0d;
        var hasTimestamp = tokenCount > 0 &&
            double.TryParse(
                GetToken(trimmed, tokenRanges, 0),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out timestamp) &&
            double.IsFinite(timestamp) &&
            (_timestampMode != AscTimestampMode.Relative || timestamp >= 0);
        var resolvedEventTimestamp = hasTimestamp
            ? ResolveEventTimestamp(timestamp)
            : 0;
        if (_captureEvidence && hasTimestamp)
        {
            _evidenceText = GetToken(trimmed, tokenRanges, 0).ToString();
            if (ExactLogTime.TryNumber(_evidenceText, out var exact))
            {
                if (_timestampMode == AscTimestampMode.Relative)
                {
                    _accumulatedEvidenceSeconds = _accumulatedEvidenceSeconds is { } previous &&
                        ExactLogTime.TryAdd(previous, exact, out var accumulated) ? accumulated : null;
                    _evidenceTime = _accumulatedEvidenceSeconds;
                    if (_evidenceTime is null) _evidenceIssue = "TIME_PRECISION_UNSUPPORTED";
                }
                else _evidenceTime = exact;
            }
            else
            {
                _evidenceIssue = "TIME_PRECISION_UNSUPPORTED";
                if (_timestampMode == AscTimestampMode.Relative) _accumulatedEvidenceSeconds = null;
            }
        }
        var isCanFdLine = tokenCount > 1 &&
            GetToken(trimmed, tokenRanges, 1).Equals(
                "CANFD",
                StringComparison.OrdinalIgnoreCase);

        if (containsErrorFrame)
        {
            _accumulator.CountErrorFrame();
            return IncrementalLogLineParseResult.ErrorFrame;
        }

        if (hasTimestamp && IsKnownInternalEvent(trimmed, tokenRanges, tokenCount))
        {
            _knownTimedEvent = true;
            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        if (isCanFdLine &&
            (!hasTimestamp || tokenCount < 9 || tokenCount > tokenRanges.Length))
        {
            _accumulator.CountErrorLine();
            return IncrementalLogLineParseResult.ErrorLine;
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

        if (!hasTimestamp)
        {
            if (LooksLikeFrame(trimmed, tokenRanges, tokenCount))
            {
                _accumulator.CountErrorLine();
                return IncrementalLogLineParseResult.ErrorLine;
            }

            _accumulator.CountIgnoredLine();
            return IncrementalLogLineParseResult.IgnoredLine;
        }

        if (tokenCount > tokenRanges.Length)
        {
            _accumulator.CountErrorLine();
            return IncrementalLogLineParseResult.ErrorLine;
        }

        if (isCanFdLine)
        {
            return ParseCanFdDataLine(
                trimmed,
                tokenRanges,
                tokenCount,
                resolvedEventTimestamp);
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
            if (frameKind.Equals("r", StringComparison.OrdinalIgnoreCase))
            {
                var metadataStart = 5;
                if (metadataStart < tokenCount &&
                    !IsMetadataName(GetToken(trimmed, tokenRanges, metadataStart)))
                {
                    if (!TryParseInt(
                            GetToken(trimmed, tokenRanges, metadataStart),
                            out var remoteDlc) ||
                        remoteDlc is < 0 or > 8)
                    {
                        _accumulator.CountErrorLine();
                        return IncrementalLogLineParseResult.ErrorLine;
                    }

                    metadataStart++;
                }

                if (!IsValidMetadataTail(
                        trimmed,
                        tokenRanges,
                        metadataStart,
                        tokenCount))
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

            if (tokenCount < 6 ||
                !TryParseInt(GetToken(trimmed, tokenRanges, 5), out var dlc) ||
                dlc is < 0 or > 8)
            {
                _accumulator.CountErrorLine();
                return IncrementalLogLineParseResult.ErrorLine;
            }

            var dataEnd = 6 + dlc;
            if (tokenCount < dataEnd ||
                !IsValidMetadataTail(trimmed, tokenRanges, dataEnd, tokenCount))
            {
                _accumulator.CountErrorLine();
                return IncrementalLogLineParseResult.ErrorLine;
            }

            var data = _emitFrames ? new byte[dlc] : null;
            for (var index = 0; index < dlc; index++)
            {
                var dataToken = GetToken(trimmed, tokenRanges, index + 6);
                if ((_numberBase == AscNumberBase.Hexadecimal && dataToken.Length != 2) ||
                    !TryParseByte(dataToken, out var dataByte))
                {
                    _accumulator.CountErrorLine();
                    return IncrementalLogLineParseResult.ErrorLine;
                }

                if (data is not null)
                {
                    data[index] = dataByte;
                }
            }

            if (inferred)
            {
                _accumulator.CountInferredFrameFormat();
            }

            LastParsedDataTimestampSeconds = resolvedEventTimestamp;
            var outputTimestamp = _accumulator.AddDataFrame(
                resolvedEventTimestamp,
                preserveAbsolute: _timestampResolver is not null || _captureEvidence);
            if (data is null)
            {
                return IncrementalLogLineParseResult.DataFrameWithoutPayload;
            }

            return IncrementalLogLineParseResult.DataFrame(
                CanFrame.CreateClassicDataFrame(
                    outputTimestamp,
                    id,
                    format,
                    data,
                    channel,
                    ParseDirection(GetToken(trimmed, tokenRanges, 3))));
        }
        catch (FormatException)
        {
            _accumulator.CountErrorLine();
            return IncrementalLogLineParseResult.ErrorLine;
        }
    }

    private IncrementalLogLineParseResult ParseCanFdDataLine(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> tokenRanges,
        int tokenCount,
        double resolvedEventTimestamp)
    {
        try
        {
            if (tokenCount < 9 ||
                !int.TryParse(
                    GetToken(line, tokenRanges, 2),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var channel) ||
                channel < 1)
            {
                return CountErrorLine();
            }

            int idIndex;
            int directionIndex;
            int attributeIndex;
            if (IsDirection(GetToken(line, tokenRanges, 3)))
            {
                directionIndex = 3;
                idIndex = 4;
                attributeIndex = 5;
                if (!IsBinaryFlag(GetToken(line, tokenRanges, attributeIndex)))
                {
                    attributeIndex++;
                }
            }
            else if (tokenCount > 4 && IsDirection(GetToken(line, tokenRanges, 4)))
            {
                idIndex = 3;
                directionIndex = 4;
                attributeIndex = 5;
            }
            else
            {
                return CountErrorLine();
            }

            if (attributeIndex + 3 >= tokenCount ||
                !TryParseBinaryFlag(
                    GetToken(line, tokenRanges, attributeIndex),
                    out var bitRateSwitch) ||
                !TryParseBinaryFlag(
                    GetToken(line, tokenRanges, attributeIndex + 1),
                    out var errorStateIndicator))
            {
                return CountErrorLine();
            }

            var dlcIndex = attributeIndex + 2;
            if (GetToken(line, tokenRanges, dlcIndex).Equals(
                    "d",
                    StringComparison.OrdinalIgnoreCase) &&
                !(int.TryParse(GetToken(line, tokenRanges, dlcIndex + 1), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var declaredLength) && declaredLength == 32))
            {
                dlcIndex++;
            }

            if (dlcIndex + 1 >= tokenCount ||
                !TryParseCanFdDlcCode(
                    GetToken(line, tokenRanges, dlcIndex),
                    out var dlcCode) ||
                !int.TryParse(
                    GetToken(line, tokenRanges, dlcIndex + 1),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var dataLength) ||
                !CanDataLengthCode.TryGetDataLength(dlcCode, out var expectedLength) ||
                dataLength != expectedLength)
            {
                return CountErrorLine();
            }

            var dataStart = dlcIndex + 2;
            var dataEnd = dataStart + dataLength;
            if (dataEnd > tokenCount ||
                !IsValidCanFdTimingTail(
                    line,
                    tokenRanges,
                    dataEnd,
                    tokenCount))
            {
                return CountErrorLine();
            }

            var data = _emitFrames ? new byte[dataLength] : null;
            for (var index = 0; index < dataLength; index++)
            {
                var token = GetToken(line, tokenRanges, dataStart + index);
                if ((_numberBase == AscNumberBase.Hexadecimal && token.Length != 2) ||
                    !TryParseByte(token, out var value))
                {
                    return CountErrorLine();
                }

                if (data is not null)
                {
                    data[index] = value;
                }
            }

            var id = ParseId(
                GetToken(line, tokenRanges, idIndex),
                out var format,
                out var inferred);
            if (inferred)
            {
                _accumulator.CountInferredFrameFormat();
            }

            LastParsedDataTimestampSeconds = resolvedEventTimestamp;
            var outputTimestamp = _accumulator.AddDataFrame(
                resolvedEventTimestamp,
                preserveAbsolute: _timestampResolver is not null || _captureEvidence,
                protocol: CanProtocolType.CanFd,
                bitRateSwitch,
                errorStateIndicator);
            if (data is null)
            {
                return IncrementalLogLineParseResult.DataFrameWithoutPayload;
            }

            return IncrementalLogLineParseResult.DataFrame(
                CanFrame.CreateCanFdDataFrame(
                    outputTimestamp,
                    id,
                    format,
                    dlcCode,
                    data,
                    channel,
                    ParseDirection(GetToken(line, tokenRanges, directionIndex)),
                    bitRateSwitch,
                    errorStateIndicator));
        }
        catch (FormatException)
        {
            return CountErrorLine();
        }
    }

    private IncrementalLogLineParseResult CountErrorLine()
    {
        _accumulator.CountErrorLine();
        return IncrementalLogLineParseResult.ErrorLine;
    }

    private static bool TryParseCanFdDlcCode(
        ReadOnlySpan<char> value,
        out int dlcCode)
    {
        var style = value.IndexOfAny("ABCDEFabcdef") >= 0
            ? NumberStyles.AllowHexSpecifier
            : NumberStyles.Integer;
        return int.TryParse(
                value,
                style,
                CultureInfo.InvariantCulture,
                out dlcCode) &&
            dlcCode is >= 0 and <= 15;
    }

    private static bool IsValidCanFdTimingTail(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> tokenRanges,
        int startIndex,
        int tokenCount)
    {
        var tailLength = tokenCount - startIndex;
        if (tailLength == 0)
        {
            return true;
        }

        if (tailLength is not 7 and not 8 ||
            !IsUnsignedDecimalToken(GetToken(line, tokenRanges, startIndex)) ||
            !IsUnsignedDecimalToken(GetToken(line, tokenRanges, startIndex + 1)))
        {
            return false;
        }

        for (var index = startIndex + 2; index < tokenCount; index++)
        {
            if (!IsUnsignedHexToken(GetToken(line, tokenRanges, index)))
            {
                return false;
            }
        }

        for (var index = tokenCount - 4; index < tokenCount; index++)
        {
            var timingToken = GetToken(line, tokenRanges, index);
            if (timingToken.Length != 8 && !timingToken.Equals("0", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsUnsignedDecimalToken(ReadOnlySpan<char> value) =>
        ulong.TryParse(
            value,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out _);

    private static bool IsUnsignedHexToken(ReadOnlySpan<char> value) =>
        value.Length is > 0 and <= 16 &&
        ulong.TryParse(
            value,
            NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture,
            out _);

    private static bool IsBinaryFlag(ReadOnlySpan<char> value) =>
        value.Length == 1 && (value[0] == '0' || value[0] == '1');

    private static bool TryParseBinaryFlag(
        ReadOnlySpan<char> value,
        out bool result)
    {
        if (!IsBinaryFlag(value))
        {
            result = false;
            return false;
        }

        result = value[0] == '1';
        return true;
    }

    private static CanFrameDirection ParseDirection(ReadOnlySpan<char> value) =>
        value.Equals("Rx", StringComparison.OrdinalIgnoreCase)
            ? CanFrameDirection.Receive
            : CanFrameDirection.Transmit;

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

    private bool LooksLikeTruncatedFrame(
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

    private static bool IsValidMetadataTail(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> tokenRanges,
        int startIndex,
        int tokenCount)
    {
        if (startIndex == tokenCount)
        {
            return true;
        }

        if (tokenCount > tokenRanges.Length ||
            (tokenCount - startIndex) % 3 != 0)
        {
            return false;
        }

        for (var index = startIndex; index < tokenCount; index += 3)
        {
            var name = GetToken(line, tokenRanges, index);
            if ((!name.Equals("Length", StringComparison.OrdinalIgnoreCase) &&
                 !name.Equals("BitCount", StringComparison.OrdinalIgnoreCase) &&
                 !name.Equals("ID", StringComparison.OrdinalIgnoreCase)) ||
                !GetToken(line, tokenRanges, index + 1).Equals("=", StringComparison.Ordinal) ||
                GetToken(line, tokenRanges, index + 2).IsEmpty)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsMetadataName(ReadOnlySpan<char> value) =>
        value.Equals("Length", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("BitCount", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("ID", StringComparison.OrdinalIgnoreCase);

    private bool IsPotentialCanId(ReadOnlySpan<char> value)
    {
        var normalized = value.EndsWith("x", StringComparison.OrdinalIgnoreCase)
            ? value[..^1]
            : value;
        return TryParseUInt(normalized, out var id) &&
            id <= 0x1FFFFFFF;
    }

    private uint ParseId(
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

        if (!TryParseUInt(normalized, out var id) ||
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

    private void UpdateHeaderOptions(ReadOnlySpan<char> line)
    {
        Span<Range> ranges = stackalloc Range[8];
        var tokenCount = SplitWhitespace(line, ranges, out _);
        if (tokenCount >= 2)
        {
            var baseToken = GetToken(line, ranges, 1);
            if (baseToken.Equals("dec", StringComparison.OrdinalIgnoreCase))
            {
                _numberBase = AscNumberBase.Decimal;
            }
            else if (baseToken.Equals("hex", StringComparison.OrdinalIgnoreCase))
            {
                _numberBase = AscNumberBase.Hexadecimal;
            }
        }

        for (var index = 2; index + 1 < tokenCount; index++)
        {
            if (!GetToken(line, ranges, index).Equals(
                    "timestamps",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var mode = GetToken(line, ranges, index + 1);
            if (mode.Equals("relative", StringComparison.OrdinalIgnoreCase))
            {
                _timestampMode = AscTimestampMode.Relative;
                _accumulatedRelativeSeconds = 0;
            }
            else if (mode.Equals("absolute", StringComparison.OrdinalIgnoreCase))
            {
                _timestampMode = AscTimestampMode.Absolute;
                _accumulatedRelativeSeconds = 0;
            }

            break;
        }
    }

    private double ResolveEventTimestamp(double timestamp)
    {
        if (_timestampMode == AscTimestampMode.Relative)
        {
            _accumulatedRelativeSeconds += timestamp;
            timestamp = _accumulatedRelativeSeconds;
        }

        return _timestampResolver?.ResolveAsc(
            timestamp,
            _timestampMode == AscTimestampMode.Relative) ?? timestamp;
    }

    private static bool IsKnownInternalEvent(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> tokenRanges,
        int tokenCount)
    {
        if (tokenCount < 2)
        {
            return false;
        }

        var second = GetToken(line, tokenRanges, 1);
        if (second.Equals("Start", StringComparison.OrdinalIgnoreCase) ||
            second.Equals("TriggerEvent:", StringComparison.OrdinalIgnoreCase) ||
            second.Equals("CAN", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (tokenCount < 3)
        {
            return false;
        }

        var third = GetToken(line, tokenRanges, 2);
        return third.Equals("Statistic:", StringComparison.OrdinalIgnoreCase) ||
               third.Equals("J1939TP", StringComparison.OrdinalIgnoreCase);
    }

    private bool TryParseInt(ReadOnlySpan<char> value, out int result) =>
        int.TryParse(
            value,
            _numberBase == AscNumberBase.Hexadecimal
                ? NumberStyles.AllowHexSpecifier
                : NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out result);

    private bool TryParseUInt(ReadOnlySpan<char> value, out uint result) =>
        uint.TryParse(
            value,
            _numberBase == AscNumberBase.Hexadecimal
                ? NumberStyles.AllowHexSpecifier
                : NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out result);

    private bool TryParseByte(ReadOnlySpan<char> value, out byte result) =>
        byte.TryParse(
            value,
            _numberBase == AscNumberBase.Hexadecimal
                ? NumberStyles.AllowHexSpecifier
                : NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out result);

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

    private enum AscNumberBase
    {
        Hexadecimal,
        Decimal
    }

    private enum AscTimestampMode
    {
        Absolute,
        Relative
    }
}
