using System.Globalization;
using System.Text;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.CsvTemplates;

internal readonly record struct CsvRowParseFailure(
    string FieldName,
    string RawValue,
    string Message);

internal static class CsvFrameRowParser
{
    public static CsvParsedRow Parse(string line, CsvTemplate template, bool captureExactTime = false)
    {
        if (TryParse(line, template, out var parsed, out var failure, captureExactTime))
        {
            return parsed!;
        }

        throw new CsvRowParseException(
            failure.FieldName,
            failure.RawValue,
            failure.Message);
    }

    public static bool TryParse(
        string line,
        CsvTemplate template,
        out CsvParsedRow? parsed,
        out CsvRowParseFailure failure,
        bool captureExactTime = false)
    {
        parsed = null;
        if (!CsvRecordReader.TryParse(
                line,
                template.Delimiter[0],
                out var fields,
                out var recordError))
        {
            failure = new CsvRowParseFailure(
                "CSV 行",
                line,
                recordError ?? "CSV 行格式无效。");
            return false;
        }

        if (!TryGetField(fields, template.Columns.Timestamp, "时间戳", out var timestampText, out failure) ||
            !TryParseTimestamp(timestampText, template.TimestampFormat, template.TimeUnit, template.TimestampPattern, out var timestamp, out failure, captureExactTime) ||
            !TryGetField(fields, template.Columns.CanId, "CAN ID", out var idText, out failure) ||
            !TryParseCanId(idText, template.CanIdFormat, out var id, out failure) ||
            !TryGetOptionalField(fields, template.Columns.FrameFormat, "可选字段", out var formatText, out failure) ||
            !TryParseFrameFormat(formatText, id, template.EffectiveFrameTextMappings, out var format, out failure) ||
            !TryGetOptionalField(fields, template.Columns.FrameKind, "可选字段", out var kindText, out failure) ||
            !TryParseFrameKind(kindText, template.EffectiveFrameTextMappings, out var kind, out failure) ||
            !TryGetField(fields, template.Columns.Dlc, "DLC", out var dlcText, out failure) ||
            !TryParseDlc(dlcText, out var dlc, out failure))
        {
            return false;
        }

        IReadOnlyList<byte> data = Array.Empty<byte>();
        if (kind == CanFrameKind.Data &&
            !TryParseData(fields, template, dlc, out data, out failure))
        {
            return false;
        }

        if (!TryGetOptionalField(fields, template.Columns.Channel, "通道", out var channel, out failure) ||
            !TryGetOptionalField(fields, template.Columns.Direction, "可选字段", out var direction, out failure))
        {
            return false;
        }

        parsed = new CsvParsedRow(
            timestamp.Seconds,
            id,
            format,
            string.IsNullOrWhiteSpace(formatText),
            kind,
            data,
            channel,
            direction,
            timestamp.ExactSeconds,
            timestampText);
        failure = default;
        return true;
    }

    public static Encoding ResolveEncoding(CsvFileEncoding encoding)
    {
        if (encoding == CsvFileEncoding.Utf8)
        {
            return new UTF8Encoding(false, true);
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(
            936,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);
    }

    internal static double ParseTimestamp(
        string value,
        CsvTimestampFormat format,
        CsvTimeUnit timeUnit,
        string? pattern)
    {
        if (TryParseTimestamp(
                value,
                format,
                timeUnit,
                pattern,
                out var timestamp,
                out var failure))
        {
            return timestamp.Seconds;
        }

        throw new CsvRowParseException(
            failure.FieldName,
            failure.RawValue,
            failure.Message);
    }

    private static bool TryGetField(
        IReadOnlyList<string> fields,
        int oneBasedIndex,
        string fieldName,
        out string value,
        out CsvRowParseFailure failure)
    {
        if (oneBasedIndex > fields.Count)
        {
            value = string.Empty;
            failure = new CsvRowParseFailure(
                fieldName,
                string.Empty,
                $"CSV 行不存在第 {oneBasedIndex} 列。");
            return false;
        }

        value = fields[oneBasedIndex - 1].Trim();
        failure = default;
        return true;
    }

    private static bool TryGetOptionalField(
        IReadOnlyList<string> fields,
        int? oneBasedIndex,
        string fieldName,
        out string? value,
        out CsvRowParseFailure failure)
    {
        if (oneBasedIndex is null)
        {
            value = null;
            failure = default;
            return true;
        }

        var success = TryGetField(
            fields,
            oneBasedIndex.Value,
            fieldName,
            out var requiredValue,
            out failure);
        value = requiredValue;
        return success;
    }

    private static bool TryParseTimestamp(
        string value,
        CsvTimestampFormat format,
        CsvTimeUnit timeUnit,
        string? pattern,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure,
        bool captureExactTime = false)
    {
        switch (format)
        {
            case CsvTimestampFormat.RelativeNumber:
                return TryParseRelativeTimestamp(value, timeUnit, pattern, out timestamp, out failure, captureExactTime);
            case CsvTimestampFormat.UnixTimestamp:
                return TryParseNumericTimestamp(value, timeUnit, out timestamp, out failure, captureExactTime);
            case CsvTimestampFormat.DateTimeText:
                return TryParseDateTimeTimestamp(value, pattern, out timestamp, out failure);
            case CsvTimestampFormat.TimeOfDayText:
                return TryParseTimeOfDayTimestamp(value, pattern, out timestamp, out failure);
            case CsvTimestampFormat.TimeOfDayIgnoreTrailingSegment:
                return TryParseTimeOfDayWithTrailingSegment(value, out timestamp, out failure);
            default:
                timestamp = default;
                failure = new CsvRowParseFailure(
                    "时间戳",
                    value,
                    "模板包含不支持的时间格式。");
                return false;
        }
    }

    private static bool TryParseRelativeTimestamp(
        string value,
        CsvTimeUnit timeUnit,
        string? pattern,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure,
        bool captureExactTime = false)
    {
        return string.IsNullOrWhiteSpace(pattern)
            ? TryParseNumericTimestamp(value, timeUnit, out timestamp, out failure, captureExactTime)
            : TryParseRelativeTimestampPattern(value, pattern, out timestamp, out failure);
    }

    private static bool TryParseNumericTimestamp(
        string value,
        CsvTimeUnit unit,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure,
        bool captureExactTime = false)
    {
        if (!double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ||
            !double.IsFinite(parsed))
        {
            timestamp = default;
            failure = new CsvRowParseFailure(
                "时间戳",
                value,
                "不是有效的数值时间戳。");
            return false;
        }

        var exact = captureExactTime && ExactLogTime.TryNumber(value, out var source) ? source : (decimal?)null;
        decimal divisor;
        switch (unit)
        {
            case CsvTimeUnit.Seconds:
                timestamp = parsed;
                divisor = 1;
                break;
            case CsvTimeUnit.Milliseconds:
                timestamp = parsed / 1_000d;
                divisor = 1000;
                break;
            case CsvTimeUnit.Microseconds:
                timestamp = parsed / 1_000_000d;
                divisor = 1000000;
                break;
            default:
                timestamp = default;
                failure = new CsvRowParseFailure(
                    "时间戳",
                    value,
                    "模板包含不支持的时间单位。");
                return false;
        }

        var normalized = exact / divisor;
        timestamp = new(timestamp.Seconds, normalized * divisor == exact ? normalized : null);

        failure = default;
        return true;
    }

    private static bool TryParseDateTimeTimestamp(
        string value,
        string? pattern,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure)
    {
        var normalized = value.Trim();
        if (!string.IsNullOrWhiteSpace(pattern) &&
            CsvTimestampPatternParser.UsesExtendedTokens(pattern))
        {
            return TryParseExtendedDateTimeTimestamp(
                normalized,
                pattern,
                out timestamp,
                out failure);
        }

        if (TryParseExplicitOffset(normalized, pattern, out var offsetTimestamp))
        {
            timestamp = CsvParsedTimestamp.FromDate(offsetTimestamp.ToLocalTime());
            failure = default;
            return true;
        }

        DateTime localTimestamp;
        var parsedLocal = string.IsNullOrWhiteSpace(pattern)
            ? DateTime.TryParse(
                normalized,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out localTimestamp)
            : DateTime.TryParseExact(
                normalized,
                pattern,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out localTimestamp);
        if (!parsedLocal)
        {
            timestamp = default;
            failure = new CsvRowParseFailure(
                "时间戳",
                value,
                "无法按配置的日期时间格式解析。");
            return false;
        }

        timestamp = CsvParsedTimestamp.FromDate(LogTimestampResolver.ToLocalOffset(localTimestamp));
        failure = default;
        return true;
    }

    private static bool TryParseExplicitOffset(
        string value,
        string? pattern,
        out DateTimeOffset timestamp)
    {
        var hasExplicitOffset = value.EndsWith('Z') ||
            value.LastIndexOf('+') > 7 ||
            value.LastIndexOf('-') > 7;
        if (!hasExplicitOffset)
        {
            timestamp = default;
            return false;
        }

        return string.IsNullOrWhiteSpace(pattern)
            ? DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out timestamp)
            : DateTimeOffset.TryParseExact(
                value,
                pattern,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out timestamp);
    }

    private static bool TryParseTimeOfDayTimestamp(
        string value,
        string? pattern,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure)
    {
        if (!string.IsNullOrWhiteSpace(pattern) &&
            (CsvTimestampPatternParser.UsesExtendedTokens(pattern) ||
             pattern.Contains("HH", StringComparison.Ordinal) ||
             pattern.Contains("hh", StringComparison.Ordinal)))
        {
            return TryParseExtendedTimeOfDayTimestamp(
                value.Trim(),
                pattern,
                out timestamp,
                out failure);
        }

        TimeSpan parsed;
        var success = string.IsNullOrWhiteSpace(pattern)
            ? TimeSpan.TryParse(value.Trim(), CultureInfo.InvariantCulture, out parsed)
            : TimeSpan.TryParseExact(value.Trim(), pattern, CultureInfo.InvariantCulture, out parsed);
        if (!success || parsed < TimeSpan.Zero || parsed >= TimeSpan.FromDays(1))
        {
            timestamp = default;
            failure = new CsvRowParseFailure(
                "时间戳",
                value,
                "无法按配置的时间格式解析。");
            return false;
        }

        timestamp = CsvParsedTimestamp.FromSpan(parsed);
        failure = default;
        return true;
    }

    private static bool TryParseExtendedDateTimeTimestamp(
        string value,
        string pattern,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure)
    {
        if (!CsvTimestampPatternParser.TryParse(value, pattern, out var parts) ||
            parts.Year is null ||
            parts.Month is null ||
            parts.Day is null ||
            parts.TotalSeconds is not null)
        {
            return TimestampPatternFailure(
                value,
                "日期时间",
                pattern,
                out timestamp,
                out failure);
        }

        try
        {
            var parsed = new DateTime(
                parts.Year.Value,
                parts.Month.Value,
                parts.Day.Value,
                parts.Hour ?? 0,
                parts.Minute ?? 0,
                parts.Second ?? 0,
                DateTimeKind.Unspecified).AddTicks(
                    checked((long)Math.Round(
                        parts.FractionalSeconds * TimeSpan.TicksPerSecond)));
            timestamp = CsvParsedTimestamp.FromDate(LogTimestampResolver.ToLocalOffset(parsed));
            if (parts.ExactFractionalSeconds is not { } fraction || fraction * TimeSpan.TicksPerSecond != decimal.Truncate(fraction * TimeSpan.TicksPerSecond))
                timestamp = timestamp with { ExactSeconds = null };
            failure = default;
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentOutOfRangeException or OverflowException)
        {
            return TimestampPatternFailure(
                value,
                "日期时间",
                pattern,
                out timestamp,
                out failure);
        }
    }

    private static bool TryParseExtendedTimeOfDayTimestamp(
        string value,
        string pattern,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure)
    {
        if (!CsvTimestampPatternParser.TryParse(value, pattern, out var parts) ||
            parts.Year is not null ||
            parts.Month is not null ||
            parts.Day is not null ||
            parts.TotalSeconds is not null ||
            parts.Hour is < 0 or > 23 ||
            parts.Minute is < 0 or > 59 ||
            parts.Second is < 0 or > 59 ||
            parts.FractionalSeconds is < 0 or >= 1)
        {
            return TimestampPatternFailure(
                value,
                "时分秒",
                pattern,
                out timestamp,
                out failure);
        }

        try
        {
            var parsed = new TimeSpan(
                parts.Hour ?? 0,
                parts.Minute ?? 0,
                parts.Second ?? 0).Add(
                    TimeSpan.FromTicks(checked((long)Math.Round(
                        parts.FractionalSeconds * TimeSpan.TicksPerSecond))));
            if (parsed < TimeSpan.Zero || parsed >= TimeSpan.FromDays(1))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            timestamp = CsvParsedTimestamp.FromSpan(parsed);
            if (parts.ExactFractionalSeconds is not { } fraction || fraction * TimeSpan.TicksPerSecond != decimal.Truncate(fraction * TimeSpan.TicksPerSecond))
                timestamp = timestamp with { ExactSeconds = null };
            failure = default;
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentOutOfRangeException or OverflowException)
        {
            return TimestampPatternFailure(
                value,
                "时分秒",
                pattern,
                out timestamp,
                out failure);
        }
    }

    private static bool TimestampPatternFailure(
        string value,
        string kind,
        string pattern,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure)
    {
        timestamp = default;
        failure = new CsvRowParseFailure(
            "时间戳",
            value,
            $"无法按配置的{kind}格式“{pattern}”解析。");
        return false;
    }

    private static bool TryParseTimeOfDayWithTrailingSegment(
        string value,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure)
    {
        var normalized = value.Trim();
        if (normalized.Count(character => character == '.') > 1)
        {
            normalized = normalized[..normalized.LastIndexOf('.')];
        }

        var formats = new[] { @"h\:mm\:ss\.fff", @"hh\:mm\:ss\.fff" };
        if (!TimeSpan.TryParseExact(normalized, formats, CultureInfo.InvariantCulture, out var parsed))
        {
            timestamp = default;
            failure = new CsvRowParseFailure(
                "时间戳",
                value,
                "无法按时分秒毫秒格式解析，末尾附加段会被忽略。");
            return false;
        }

        timestamp = CsvParsedTimestamp.FromSpan(parsed);
        failure = default;
        return true;
    }

    private static bool TryParseRelativeTimestampPattern(
        string value,
        string pattern,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure)
    {
        if (!CsvTimestampPatternParser.TryParse(value, pattern, out var parts) ||
            parts.Year is not null ||
            parts.Month is not null ||
            parts.Day is not null ||
            parts.Hour is not null ||
            parts.Minute is not null ||
            parts.Second is not null ||
            parts.TotalSeconds is null)
        {
            return RelativePatternFailure(value, pattern, out timestamp, out failure);
        }

        timestamp = parts.TotalSeconds.Value + parts.FractionalSeconds;
        timestamp = new(timestamp.Seconds, parts.ExactTotalSeconds is { } total && parts.ExactFractionalSeconds is { } fraction &&
            ExactLogTime.TryAdd(total, fraction, out var sum) ? sum : null);
        if (!double.IsFinite(timestamp))
        {
            return RelativePatternFailure(value, pattern, out timestamp, out failure);
        }

        failure = default;
        return true;
    }

    private static bool RelativePatternFailure(
        string value,
        string pattern,
        out CsvParsedTimestamp timestamp,
        out CsvRowParseFailure failure)
    {
        timestamp = default;
        failure = new CsvRowParseFailure(
            "时间戳",
            value,
            $"无法按相对时间格式“{pattern}”解析。S 表示总秒，f 表示秒的小数位，u 表示微秒，X 表示忽略字符。");
        return false;
    }

    private static bool TryParseCanId(
        string value,
        CsvCanIdFormat format,
        out uint id,
        out CsvRowParseFailure failure)
    {
        var normalized = value.Trim();
        if (TryParseDec2HexFormula(normalized, out var formulaValue))
        {
            id = formulaValue;
            if (id <= 0x1FFFFFFF)
            {
                failure = default;
                return true;
            }

            failure = new CsvRowParseFailure(
                "CAN ID",
                value,
                "DEC2HEX 公式结果超出 Classic CAN ID 范围。");
            return false;
        }

        if (format == CsvCanIdFormat.Decimal)
        {
            if (!uint.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) ||
                id > 0x1FFFFFFF)
            {
                failure = new CsvRowParseFailure(
                    "CAN ID",
                    value,
                    "不是有效的十进制 Classic CAN ID。");
                return false;
            }

            failure = default;
            return true;
        }

        if (normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..];
        }
        else if (normalized.EndsWith('h') || normalized.EndsWith('H'))
        {
            normalized = normalized[..^1].TrimEnd();
        }

        if (!uint.TryParse(normalized, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out id) ||
            id > 0x1FFFFFFF)
        {
            failure = new CsvRowParseFailure(
                "CAN ID",
                value,
                "不是有效的 Classic CAN 十六进制 ID。");
            return false;
        }

        failure = default;
        return true;
    }

    private static bool TryParseFrameFormat(
        string? value,
        uint id,
        CsvFrameTextMappings mappings,
        out CanFrameFormat format,
        out CsvRowParseFailure failure)
    {
        format = id <= 0x7FF
            ? CanFrameFormat.Standard
            : CanFrameFormat.Extended;
        if (string.IsNullOrWhiteSpace(value))
        {
            failure = default;
            return true;
        }

        if (!mappings.TryParseFormat(value, out format))
        {
            failure = new CsvRowParseFailure("帧格式", value, "无法识别帧格式。");
            return false;
        }

        if (format == CanFrameFormat.Standard && id > 0x7FF)
        {
            failure = new CsvRowParseFailure(
                "帧格式",
                value,
                "标准帧 CAN ID 不能大于 0x7FF。");
            return false;
        }

        failure = default;
        return true;
    }

    private static bool TryParseFrameKind(
        string? value,
        CsvFrameTextMappings mappings,
        out CanFrameKind kind,
        out CsvRowParseFailure failure)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            kind = CanFrameKind.Data;
            failure = default;
            return true;
        }

        if (mappings.TryParseKind(value, out kind))
        {
            failure = default;
            return true;
        }

        failure = new CsvRowParseFailure("帧类型", value, "无法识别帧类型。");
        return false;
    }

    private static bool TryParseDlc(
        string value,
        out int dlc,
        out CsvRowParseFailure failure)
    {
        var normalized = value.Trim();
        var isHex = normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (isHex)
        {
            normalized = normalized[2..];
        }

        var style = isHex
            ? NumberStyles.AllowHexSpecifier
            : NumberStyles.Integer;
        if (!int.TryParse(normalized, style, CultureInfo.InvariantCulture, out dlc) ||
            dlc is < 0 or > 8)
        {
            failure = new CsvRowParseFailure(
                "DLC",
                value,
                "DLC 必须是 0 到 8 的十进制或十六进制数。");
            return false;
        }

        failure = default;
        return true;
    }

    private static bool TryParseData(
        IReadOnlyList<string> fields,
        CsvTemplate template,
        int dlc,
        out IReadOnlyList<byte> data,
        out CsvRowParseFailure failure)
    {
        if (template.DataFormat == CsvDataFormat.MultipleColumnsHexBytes)
        {
            var columns = template.Columns.DataColumns?.ToArray() ?? [];
            if (columns.Length < dlc)
            {
                data = Array.Empty<byte>();
                failure = new CsvRowParseFailure(
                    "Data",
                    string.Empty,
                    $"已配置的 Data 列数量少于 DLC {dlc}。");
                return false;
            }

            var bytes = new byte[dlc];
            for (var index = 0; index < dlc; index++)
            {
                if (!TryGetField(fields, columns[index], $"Data{index}", out var byteText, out failure) ||
                    !TryParseHexByte(byteText, index, out bytes[index], out failure))
                {
                    data = Array.Empty<byte>();
                    return false;
                }
            }

            data = bytes;
            failure = default;
            return true;
        }

        if (template.Columns.Data is not { } dataColumn)
        {
            data = Array.Empty<byte>();
            failure = new CsvRowParseFailure(
                "Data",
                string.Empty,
                "单列 Data 模式未配置 Data 列。");
            return false;
        }

        if (!TryGetField(fields, dataColumn, "Data", out var value, out failure))
        {
            data = Array.Empty<byte>();
            return false;
        }

        var payload = value;
        if (template.UseDataPrefix)
        {
            var prefix = template.DataPrefix!.Trim();
            payload = payload.TrimStart();
            if (!payload.StartsWith(prefix, StringComparison.Ordinal))
            {
                data = Array.Empty<byte>();
                failure = new CsvRowParseFailure("Data", value, $"Data 未匹配固定前缀“{prefix}”。");
                return false;
            }
            payload = payload[prefix.Length..];
        }

        var compact = new string(
            payload.Where(character => !char.IsWhiteSpace(character)).ToArray());
        if (compact.Length % 2 != 0)
        {
            data = Array.Empty<byte>();
            failure = new CsvRowParseFailure(
                "Data",
                value,
                "Data 十六进制字符数必须为偶数。");
            return false;
        }

        var parsedBytes = new byte[compact.Length / 2];
        for (var index = 0; index < parsedBytes.Length; index++)
        {
            if (!TryParseHexByte(
                    compact.Substring(index * 2, 2),
                    index,
                    out parsedBytes[index],
                    out failure))
            {
                data = Array.Empty<byte>();
                return false;
            }
        }

        if (parsedBytes.Length != dlc)
        {
            data = Array.Empty<byte>();
            failure = new CsvRowParseFailure(
                "Data",
                value,
                $"Data 字节数 {parsedBytes.Length} 与 DLC {dlc} 不一致。");
            return false;
        }

        if (template.DataByteOrder == CsvDataByteOrder.ReverseWholeFrame)
        {
            Array.Reverse(parsedBytes);
        }

        data = parsedBytes;
        failure = default;
        return true;
    }

    private static bool TryParseHexByte(
        string value,
        int index,
        out byte parsed,
        out CsvRowParseFailure failure)
    {
        parsed = default;
        var normalized = value.Trim();
        if (TryParseDec2HexFormula(normalized, out var formulaValue))
        {
            if (formulaValue <= byte.MaxValue)
            {
                parsed = (byte)formulaValue;
                failure = default;
                return true;
            }

            failure = new CsvRowParseFailure(
                "Data",
                value,
                $"第 {index + 1} 个 DEC2HEX 数据字节超出 0 到 255。");
            return false;
        }

        if (normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..];
        }

        if (normalized.Length != 2 ||
            !byte.TryParse(normalized, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out parsed))
        {
            failure = new CsvRowParseFailure(
                "Data",
                value,
                $"第 {index + 1} 个数据字节不是两位十六进制数。");
            return false;
        }

        failure = default;
        return true;
    }

    private static bool TryParseDec2HexFormula(string value, out uint parsed)
    {
        const string prefix = "=DEC2HEX(";
        parsed = default;
        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !value.EndsWith(')'))
        {
            return false;
        }

        var arguments = value[prefix.Length..^1];
        var separator = arguments.IndexOf(',');
        var number = separator >= 0 ? arguments[..separator] : arguments;
        return uint.TryParse(
            number.Trim(),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out parsed);
    }
}
