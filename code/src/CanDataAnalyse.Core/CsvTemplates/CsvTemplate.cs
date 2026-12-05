using System.Text.Json.Serialization;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvTemplate(
    string Name,
    CsvFileEncoding Encoding,
    string Delimiter,
    int HeaderRowCount,
    CsvColumnMappings Columns,
    CsvTimestampFormat TimestampFormat,
    CsvCanIdFormat CanIdFormat,
    CsvDlcFormat DlcFormat,
    CsvDataFormat DataFormat,
    CsvTimeUnit TimeUnit = CsvTimeUnit.Seconds,
    string? TimestampPattern = null,
    CsvFrameTextMappings? FrameTextMappings = null,
    CsvDataByteOrder DataByteOrder = CsvDataByteOrder.AsWritten,
    CsvTimestampValueMode TimestampValueMode = CsvTimestampValueMode.Timestamp,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool UseDataPrefix = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DataPrefix = null)
{
    public CsvFrameTextMappings EffectiveFrameTextMappings =>
        FrameTextMappings ?? CsvFrameTextMappings.Default;

    public static CsvTemplate CreateCurrentSampleTemplate() =>
        new(
            "当前单列 Data",
            CsvFileEncoding.Utf8,
            ",",
            1,
            new CsvColumnMappings(
                Timestamp: 3,
                CanId: 4,
                Dlc: 7,
                Data: 8,
                Direction: 2,
                FrameFormat: 5,
                FrameKind: 6),
            CsvTimestampFormat.TimeOfDayIgnoreTrailingSegment,
            CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal,
            CsvDataFormat.SingleColumnHexBytes);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new CsvTemplateValidationException("模板名称不能为空。");
        }

        if (string.IsNullOrEmpty(Delimiter))
        {
            throw new CsvTemplateValidationException("分隔符不能为空。");
        }

        if (Delimiter.Length != 1)
        {
            throw new CsvTemplateValidationException("当前版本的分隔符必须是单个字符。");
        }

        if (HeaderRowCount < 0)
        {
            throw new CsvTemplateValidationException("表头行数不能小于 0。");
        }

        // Encoding is retained only for templates saved before M19.
        ValidateEnum(TimestampFormat, "时间格式");
        ValidateEnum(TimestampValueMode, "时间值含义");
        ValidateEnum(TimeUnit, "时间单位");
        ValidateEnum(CanIdFormat, "CAN ID 格式");
        ValidateEnum(DlcFormat, "DLC 格式");
        ValidateEnum(DataFormat, "Data 格式");
        ValidateEnum(DataByteOrder, "Data 字节顺序");
        EffectiveFrameTextMappings.Validate();

        if (UseDataPrefix)
        {
            if (DataFormat != CsvDataFormat.SingleColumnHexBytes)
                throw new CsvTemplateValidationException("固定前缀只适用于单列 Data 模式。");
            if (string.IsNullOrWhiteSpace(DataPrefix))
                throw new CsvTemplateValidationException("启用固定前缀时，前缀不能为空。");
            if (DataPrefix.Contains('\r') || DataPrefix.Contains('\n'))
                throw new CsvTemplateValidationException("固定前缀不能包含换行。");
        }

        if (TimestampValueMode == CsvTimestampValueMode.Interval &&
            TimestampFormat != CsvTimestampFormat.RelativeNumber)
        {
            throw new CsvTemplateValidationException(
                "逐帧时间间隔模式只能用于相对时间。");
        }

        if (DataFormat != CsvDataFormat.SingleColumnHexBytes &&
            DataByteOrder != CsvDataByteOrder.AsWritten)
        {
            throw new CsvTemplateValidationException(
                "整帧字节反转只适用于单列 Data 模式。");
        }

        if (Columns is null)
            throw new CsvTemplateValidationException("模板缺少列映射配置。");

        var requiredColumns = new List<(string Name, int Index)>
        {
            ("时间戳", Columns.Timestamp),
            ("CAN ID", Columns.CanId),
            ("DLC", Columns.Dlc)
        };

        if (DataFormat == CsvDataFormat.SingleColumnHexBytes)
        {
            if (Columns.Data is null)
            {
                throw new CsvTemplateValidationException("单列 Data 模式必须配置 Data 列。");
            }

            requiredColumns.Add(("Data", Columns.Data.Value));
        }
        else
        {
            var dataColumns = Columns.DataColumns?.ToArray() ?? Array.Empty<int>();
            if (dataColumns.Length is < 1 or > 8)
            {
                throw new CsvTemplateValidationException("多列 Data 模式必须配置 1 到 8 个 Data 列。");
            }

            requiredColumns.AddRange(dataColumns.Select((index, position) => ($"Data{position}", index)));
        }

        var invalid = requiredColumns.FirstOrDefault(column => column.Index < 1);
        if (invalid != default)
        {
            throw new CsvTemplateValidationException($"{invalid.Name} 列序号必须大于或等于 1。");
        }

        var configuredColumns = requiredColumns
            .Select(column => (column.Name, column.Index))
            .Concat(Optional("通道", Columns.Channel))
            .Concat(Optional("传输方向", Columns.Direction))
            .Concat(Optional("帧格式", Columns.FrameFormat))
            .Concat(Optional("帧类型", Columns.FrameKind))
            .ToArray();

        var duplicate = configuredColumns
            .GroupBy(column => column.Index)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new CsvTemplateValidationException(
                $"列序号 {duplicate.Key} 被重复映射到：{string.Join("、", duplicate.Select(column => column.Name))}。");
        }
    }

    private static IEnumerable<(string Name, int Index)> Optional(string name, int? index)
    {
        if (index is null)
        {
            return Array.Empty<(string, int)>();
        }

        if (index < 1)
        {
            throw new CsvTemplateValidationException($"{name} 列序号必须大于或等于 1。");
        }

        return new[] { (name, index.Value) };
    }

    private static void ValidateEnum<TEnum>(TEnum value, string fieldName)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new CsvTemplateValidationException($"{fieldName}包含不支持的值。");
        }
    }
}
