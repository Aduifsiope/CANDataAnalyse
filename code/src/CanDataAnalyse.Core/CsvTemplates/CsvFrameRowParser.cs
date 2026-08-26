using System.Globalization;
using System.Text;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.CsvTemplates;

internal static class CsvFrameRowParser
{
    public static CsvParsedRow Parse(string line, CsvTemplate template)
    {
        IReadOnlyList<string> fields;
        try
        {
            fields = CsvRecordReader.Parse(line, template.Delimiter[0]);
        }
        catch (FormatException exception)
        {
            throw new CsvRowParseException("CSV 行", line, exception.Message);
        }
        var timestamp = ParseTimestamp(GetField(fields, template.Columns.Timestamp, "时间戳"), template);
        var id = ParseCanId(GetField(fields, template.Columns.CanId, "CAN ID"), template.CanIdFormat);
        var formatText = GetOptionalField(fields, template.Columns.FrameFormat);
        var mappings = template.EffectiveFrameTextMappings;
        var format = ParseFrameFormat(formatText, id, mappings);
        var kind = ParseFrameKind(
            GetOptionalField(fields, template.Columns.FrameKind),
            mappings);
        var dlc = ParseDlc(GetField(fields, template.Columns.Dlc, "DLC"));
        var data = kind == CanFrameKind.Data
            ? ParseData(fields, template, dlc)
            : Array.Empty<byte>();

        return new CsvParsedRow(
            timestamp,
            id,
            format,
            string.IsNullOrWhiteSpace(formatText),
            kind,
            data,
            GetOptionalField(fields, template.Columns.Channel, "通道"),
            GetOptionalField(fields, template.Columns.Direction));
    }

    public static Encoding ResolveEncoding(CsvFileEncoding encoding)
    {
        if (encoding == CsvFileEncoding.Utf8)
        {
            return new UTF8Encoding(false, true);
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private static string GetField(IReadOnlyList<string> fields, int oneBasedIndex, string fieldName)
    {
        if (oneBasedIndex > fields.Count)
        {
            throw new CsvRowParseException(fieldName, string.Empty, $"CSV 行不存在第 {oneBasedIndex} 列。");
        }

        return fields[oneBasedIndex - 1].Trim();
    }

    private static string? GetOptionalField(
        IReadOnlyList<string> fields,
        int? oneBasedIndex,
        string fieldName = "可选字段") =>
        oneBasedIndex is null ? null : GetField(fields, oneBasedIndex.Value, fieldName);

    private static double ParseTimestamp(string value, CsvTemplate template) =>
        ParseTimestamp(
            value,
            template.TimestampFormat,
            template.TimeUnit,
            template.TimestampPattern);

    internal static double ParseTimestamp(
        string value,
        CsvTimestampFormat format,
        CsvTimeUnit timeUnit,
        string? pattern) =>
        format switch
        {
            CsvTimestampFormat.RelativeNumber => ParseNumericTimestamp(value, timeUnit),
            CsvTimestampFormat.UnixTimestamp => ParseNumericTimestamp(value, timeUnit),
            CsvTimestampFormat.DateTimeText => ParseDateTimeTimestamp(value, pattern),
            CsvTimestampFormat.TimeOfDayText => ParseTimeOfDayTimestamp(value, pattern),
            CsvTimestampFormat.TimeOfDayIgnoreTrailingSegment => ParseTimeOfDayWithTrailingSegment(value),
            _ => throw new CsvRowParseException("时间戳", value, "模板包含不支持的时间格式。")
        };

    private static double ParseNumericTimestamp(string value, CsvTimeUnit unit)
    {
        if (!double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var timestamp) ||
            !double.IsFinite(timestamp))
        {
            throw new CsvRowParseException("时间戳", value, "不是有效的数值时间戳。");
        }

        return unit switch
        {
            CsvTimeUnit.Seconds => timestamp,
            CsvTimeUnit.Milliseconds => timestamp / 1_000d,
            CsvTimeUnit.Microseconds => timestamp / 1_000_000d,
            _ => throw new CsvRowParseException("时间戳", value, "模板包含不支持的时间单位。")
        };
    }

    private static double ParseDateTimeTimestamp(string value, string? pattern)
    {
        var normalized = value.Trim();
        if (TryParseExplicitOffset(normalized, pattern, out var offsetTimestamp))
        {
            return LogTimestampResolver.ToUnixSeconds(offsetTimestamp.ToLocalTime());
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
            throw new CsvRowParseException("时间戳", value, "无法按配置的日期时间格式解析。");
        }

        return LogTimestampResolver.ToUnixSeconds(
            LogTimestampResolver.ToLocalOffset(localTimestamp));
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

    private static double ParseTimeOfDayTimestamp(string value, string? pattern)
    {
        TimeSpan timestamp;
        var success = string.IsNullOrWhiteSpace(pattern)
            ? TimeSpan.TryParse(value.Trim(), CultureInfo.InvariantCulture, out timestamp)
            : TimeSpan.TryParseExact(value.Trim(), pattern, CultureInfo.InvariantCulture, out timestamp);
        if (!success)
        {
            throw new CsvRowParseException("时间戳", value, "无法按配置的时间格式解析。");
        }

        return timestamp.TotalSeconds;
    }

    private static double ParseTimeOfDayWithTrailingSegment(string value)
    {
        var normalized = value.Trim();
        if (normalized.Count(character => character == '.') > 1)
        {
            normalized = normalized[..normalized.LastIndexOf('.')];
        }

        var formats = new[] { @"h\:mm\:ss\.fff", @"hh\:mm\:ss\.fff" };
        if (!TimeSpan.TryParseExact(normalized, formats, CultureInfo.InvariantCulture, out var timestamp))
        {
            throw new CsvRowParseException(
                "时间戳",
                value,
                "无法按时分秒毫秒格式解析，末尾附加段会被忽略。");
        }

        return timestamp.TotalSeconds;
    }

    private static uint ParseCanId(string value, CsvCanIdFormat format)
    {
        var normalized = value.Trim();
        if (format == CsvCanIdFormat.Decimal)
        {
            if (!uint.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decimalId) ||
                decimalId > 0x1FFFFFFF)
            {
                throw new CsvRowParseException("CAN ID", value, "不是有效的十进制 Classic CAN ID。");
            }

            return decimalId;
        }

        if (normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..];
        }
        else if (normalized.EndsWith('h') || normalized.EndsWith('H'))
        {
            normalized = normalized[..^1].TrimEnd();
        }

        if (!uint.TryParse(normalized, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ||
            id > 0x1FFFFFFF)
        {
            throw new CsvRowParseException("CAN ID", value, "不是有效的 Classic CAN 十六进制 ID。");
        }

        return id;
    }

    private static CanFrameFormat ParseFrameFormat(
        string? value,
        uint id,
        CsvFrameTextMappings mappings)
    {
        var inferred = id <= 0x7FF ? CanFrameFormat.Standard : CanFrameFormat.Extended;
        if (string.IsNullOrWhiteSpace(value))
        {
            return inferred;
        }

        if (!mappings.TryParseFormat(value, out var declared))
        {
            throw new CsvRowParseException("帧格式", value, "无法识别帧格式。");
        }

        if (declared == CanFrameFormat.Standard && id > 0x7FF)
        {
            throw new CsvRowParseException("帧格式", value, "标准帧 CAN ID 不能大于 0x7FF。");
        }

        return declared;
    }

    private static CanFrameKind ParseFrameKind(
        string? value,
        CsvFrameTextMappings mappings)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return CanFrameKind.Data;
        }

        if (mappings.TryParseKind(value, out var kind))
        {
            return kind;
        }

        throw new CsvRowParseException("帧类型", value, "无法识别帧类型。");
    }

    private static int ParseDlc(string value)
    {
        var normalized = value.Trim();
        var isHex = normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (isHex)
        {
            normalized = normalized[2..];
        }

        var style = isHex ? NumberStyles.AllowHexSpecifier : NumberStyles.Integer;
        if (!int.TryParse(normalized, style, CultureInfo.InvariantCulture, out var dlc) || dlc is < 0 or > 8)
        {
            throw new CsvRowParseException("DLC", value, "DLC 必须是 0 到 8 的十进制或十六进制数。");
        }

        return dlc;
    }

    private static byte[] ParseData(IReadOnlyList<string> fields, CsvTemplate template, int dlc)
    {
        if (template.DataFormat == CsvDataFormat.MultipleColumnsHexBytes)
        {
            var dataColumns = template.Columns.DataColumns?.ToArray() ?? Array.Empty<int>();
            if (dataColumns.Length < dlc)
            {
                throw new CsvRowParseException("Data", string.Empty, $"已配置的 Data 列数量少于 DLC {dlc}。");
            }

            return dataColumns
                .Take(dlc)
                .Select((column, index) => ParseHexByte(GetField(fields, column, $"Data{index}"), index))
                .ToArray();
        }

        var dataColumn = template.Columns.Data
            ?? throw new CsvRowParseException("Data", string.Empty, "单列 Data 模式未配置 Data 列。");
        var value = GetField(fields, dataColumn, "Data");
        var compact = new string(value.Where(character => !char.IsWhiteSpace(character)).ToArray());
        if (compact.Length % 2 != 0)
        {
            throw new CsvRowParseException("Data", value, "Data 十六进制字符数必须为偶数。");
        }

        var data = Enumerable.Range(0, compact.Length / 2)
            .Select(index => ParseHexByte(compact.Substring(index * 2, 2), index))
            .ToArray();
        if (data.Length != dlc)
        {
            throw new CsvRowParseException("Data", value, $"Data 字节数 {data.Length} 与 DLC {dlc} 不一致。");
        }

        if (template.DataByteOrder == CsvDataByteOrder.ReverseWholeFrame)
        {
            Array.Reverse(data);
        }

        return data;
    }

    private static byte ParseHexByte(string value, int index)
    {
        var normalized = value.Trim();
        if (normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..];
        }

        if (normalized.Length != 2 ||
            !byte.TryParse(normalized, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var result))
        {
            throw new CsvRowParseException("Data", value, $"第 {index + 1} 个数据字节不是两位十六进制数。");
        }

        return result;
    }
}
