using System.Globalization;
using System.Text;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed class CsvPreviewParser
{
    private const int MaxFailureDetails = 20;

    public CsvPreviewResult ParseFile(string filePath, CsvTemplate template, int rowLimit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(template);
        template.Validate();

        if (rowLimit is not (100 or 1000 or 5000))
        {
            throw new ArgumentOutOfRangeException(nameof(rowLimit), "预览行数只能是 100、1000 或 5000。");
        }

        var rows = new List<CsvPreviewRow>();
        var failures = new List<CsvPreviewFailure>();
        var attempted = 0;
        var failed = 0;
        double? firstTimestampSeconds = null;

        using var reader = new StreamReader(filePath, ResolveEncoding(template.Encoding), detectEncodingFromByteOrderMarks: true);
        var sourceLineNumber = 0;
        for (var headerIndex = 0; headerIndex < template.HeaderRowCount; headerIndex++)
        {
            if (reader.ReadLine() is null)
            {
                break;
            }

            sourceLineNumber++;
        }

        string? line;
        while (attempted < rowLimit && (line = reader.ReadLine()) is not null)
        {
            sourceLineNumber++;
            attempted++;

            try
            {
                var previewRow = ParseRow(line, sourceLineNumber, template, ref firstTimestampSeconds);
                rows.Add(previewRow);
            }
            catch (CsvFieldParseException exception)
            {
                failed++;
                if (failures.Count < MaxFailureDetails)
                {
                    failures.Add(new CsvPreviewFailure(
                        sourceLineNumber,
                        exception.FieldName,
                        exception.RawValue,
                        exception.Message,
                        line));
                }
            }
            catch (FormatException exception)
            {
                failed++;
                if (failures.Count < MaxFailureDetails)
                {
                    failures.Add(new CsvPreviewFailure(
                        sourceLineNumber,
                        "CSV 行",
                        line,
                        exception.Message,
                        line));
                }
            }
        }

        return new CsvPreviewResult(attempted, rows.Count, failed, rows, failures);
    }

    private static CsvPreviewRow ParseRow(
        string line,
        int sourceLineNumber,
        CsvTemplate template,
        ref double? firstTimestampSeconds)
    {
        var fields = CsvRecordReader.Parse(line, template.Delimiter[0]);
        var timestampText = GetField(fields, template.Columns.Timestamp, "时间戳");
        var timestampSeconds = ParseTimestamp(timestampText, template);

        var idText = GetField(fields, template.Columns.CanId, "CAN ID");
        var id = ParseCanId(idText, template.CanIdFormat);

        var formatText = GetOptionalField(fields, template.Columns.FrameFormat);
        var format = ParseFrameFormat(formatText, id);

        var frameKindText = GetOptionalField(fields, template.Columns.FrameKind);
        EnsureDataFrame(frameKindText);

        var dlcText = GetField(fields, template.Columns.Dlc, "DLC");
        var dlc = ParseDlc(dlcText);

        var data = ParseData(fields, template, dlc);

        firstTimestampSeconds ??= timestampSeconds;
        var elapsed = timestampSeconds - firstTimestampSeconds.Value;
        var frame = CanFrame.CreateDataFrame(elapsed, id, format, data);
        var channel = GetOptionalField(fields, template.Columns.Channel, "通道");
        var direction = GetOptionalField(fields, template.Columns.Direction);
        return new CsvPreviewRow(sourceLineNumber, frame, channel, direction);
    }

    private static string GetField(IReadOnlyList<string> fields, int oneBasedIndex, string fieldName)
    {
        if (oneBasedIndex > fields.Count)
        {
            throw new CsvFieldParseException(fieldName, string.Empty, $"CSV 行不存在第 {oneBasedIndex} 列。");
        }

        return fields[oneBasedIndex - 1].Trim();
    }

    private static string? GetOptionalField(
        IReadOnlyList<string> fields,
        int? oneBasedIndex,
        string fieldName = "可选字段")
    {
        if (oneBasedIndex is null)
        {
            return null;
        }

        return GetField(fields, oneBasedIndex.Value, fieldName);
    }

    private static double ParseTimestamp(string value, CsvTemplate template)
    {
        return template.TimestampFormat switch
        {
            CsvTimestampFormat.RelativeNumber => ParseNumericTimestamp(value, template.TimeUnit),
            CsvTimestampFormat.UnixTimestamp => ParseNumericTimestamp(value, template.TimeUnit),
            CsvTimestampFormat.DateTimeText => ParseDateTimeTimestamp(value, template.TimestampPattern),
            CsvTimestampFormat.TimeOfDayText => ParseTimeOfDayTimestamp(value, template.TimestampPattern),
            CsvTimestampFormat.TimeOfDayIgnoreTrailingSegment => ParseTimeOfDayWithTrailingSegment(value),
            _ => throw new CsvFieldParseException("时间戳", value, "模板包含不支持的时间格式。")
        };
    }

    private static double ParseNumericTimestamp(string value, CsvTimeUnit unit)
    {
        if (!double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var timestamp))
        {
            throw new CsvFieldParseException("时间戳", value, "不是有效的数值时间戳。");
        }

        return unit switch
        {
            CsvTimeUnit.Seconds => timestamp,
            CsvTimeUnit.Milliseconds => timestamp / 1_000d,
            CsvTimeUnit.Microseconds => timestamp / 1_000_000d,
            _ => throw new CsvFieldParseException("时间戳", value, "模板包含不支持的时间单位。")
        };
    }

    private static double ParseDateTimeTimestamp(string value, string? pattern)
    {
        DateTime timestamp;
        var success = string.IsNullOrWhiteSpace(pattern)
            ? DateTime.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out timestamp)
            : DateTime.TryParseExact(value.Trim(), pattern, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out timestamp);
        if (!success)
        {
            throw new CsvFieldParseException("时间戳", value, "无法按配置的日期时间格式解析。");
        }

        return timestamp.Ticks / (double)TimeSpan.TicksPerSecond;
    }

    private static double ParseTimeOfDayTimestamp(string value, string? pattern)
    {
        TimeSpan timestamp;
        var success = string.IsNullOrWhiteSpace(pattern)
            ? TimeSpan.TryParse(value.Trim(), CultureInfo.InvariantCulture, out timestamp)
            : TimeSpan.TryParseExact(value.Trim(), pattern, CultureInfo.InvariantCulture, out timestamp);
        if (!success)
        {
            throw new CsvFieldParseException("时间戳", value, "无法按配置的时间格式解析。");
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
            throw new CsvFieldParseException("时间戳", value, "无法按时分秒毫秒格式解析，末尾附加段会被忽略。");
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
                throw new CsvFieldParseException("CAN ID", value, "不是有效的十进制 Classic CAN ID。");
            }

            return decimalId;
        }

        if (normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..];
        }
        else if (normalized.EndsWith('h') || normalized.EndsWith('H'))
        {
            normalized = normalized[..^1];
        }

        if (!uint.TryParse(normalized, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ||
            id > 0x1FFFFFFF)
        {
            throw new CsvFieldParseException("CAN ID", value, "不是有效的 Classic CAN 十六进制 ID。");
        }

        return id;
    }

    private static CanFrameFormat ParseFrameFormat(string? value, uint id)
    {
        var inferred = id <= 0x7FF ? CanFrameFormat.Standard : CanFrameFormat.Extended;
        if (string.IsNullOrWhiteSpace(value))
        {
            return inferred;
        }

        var declared = value.Trim() switch
        {
            "标准帧" or "Standard" => CanFrameFormat.Standard,
            "扩展帧" or "Extended" => CanFrameFormat.Extended,
            _ => throw new CsvFieldParseException("帧格式", value, "无法识别帧格式。")
        };

        if (declared == CanFrameFormat.Standard && id > 0x7FF)
        {
            throw new CsvFieldParseException("帧格式", value, "标准帧 CAN ID 不能大于 0x7FF。");
        }

        return declared;
    }

    private static void EnsureDataFrame(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim() is "数据帧" or "Data")
        {
            return;
        }

        throw new CsvFieldParseException("帧类型", value, "当前预览只支持数据帧。");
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
            throw new CsvFieldParseException("DLC", value, "DLC 必须是 0 到 8 的十进制或十六进制数。");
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
                throw new CsvFieldParseException("Data", string.Empty, $"已配置的 Data 列数量少于 DLC {dlc}。");
            }

            return dataColumns
                .Take(dlc)
                .Select((column, index) => ParseHexByte(GetField(fields, column, $"Data{index}"), index))
                .ToArray();
        }

        var dataColumn = template.Columns.Data
            ?? throw new CsvFieldParseException("Data", string.Empty, "单列 Data 模式未配置 Data 列。");
        var value = GetField(fields, dataColumn, "Data");
        var compact = new string(value.Where(character => !char.IsWhiteSpace(character)).ToArray());
        if (compact.Length % 2 != 0)
        {
            throw new CsvFieldParseException("Data", value, "Data 十六进制字符数必须为偶数。");
        }

        var data = Enumerable.Range(0, compact.Length / 2)
            .Select(index => ParseHexByte(compact.Substring(index * 2, 2), index))
            .ToArray();
        if (data.Length != dlc)
        {
            throw new CsvFieldParseException("Data", value, $"Data 字节数 {data.Length} 与 DLC {dlc} 不一致。");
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
            throw new CsvFieldParseException("Data", value, $"第 {index + 1} 个数据字节不是两位十六进制数。");
        }

        return result;
    }

    private static Encoding ResolveEncoding(CsvFileEncoding encoding)
    {
        if (encoding == CsvFileEncoding.Utf8)
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private sealed class CsvFieldParseException : FormatException
    {
        public CsvFieldParseException(string fieldName, string? rawValue, string message)
            : base(message)
        {
            FieldName = fieldName;
            RawValue = rawValue ?? string.Empty;
        }

        public string FieldName { get; }

        public string RawValue { get; }
    }
}
