namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvTimestampPatternValidationResult(
    bool IsValid,
    string? ErrorMessage)
{
    public static CsvTimestampPatternValidationResult Valid { get; } =
        new(true, null);

    public static CsvTimestampPatternValidationResult Invalid(string message) =>
        new(false, message);
}

public static class CsvTimestampPatternValidator
{
    public static CsvTimestampPatternValidationResult Validate(
        CsvTimestampFormat format,
        string? pattern,
        string? sampleValue)
    {
        if (format is not
            (CsvTimestampFormat.DateTimeText or CsvTimestampFormat.TimeOfDayText))
        {
            return CsvTimestampPatternValidationResult.Invalid(
                "只有日期时间或时分秒类型可以配置自定义格式。");
        }

        if (string.IsNullOrWhiteSpace(pattern))
        {
            return CsvTimestampPatternValidationResult.Invalid(
                "自定义时间格式不能为空。");
        }

        if (string.IsNullOrWhiteSpace(sampleValue))
        {
            return CsvTimestampPatternValidationResult.Invalid(
                "时间样例不能为空。");
        }

        try
        {
            _ = CsvFrameRowParser.ParseTimestamp(
                sampleValue,
                format,
                CsvTimeUnit.Seconds,
                pattern);
            return CsvTimestampPatternValidationResult.Valid;
        }
        catch (Exception exception) when (
            exception is CsvRowParseException or FormatException)
        {
            return CsvTimestampPatternValidationResult.Invalid(
                $"时间样例无法按该格式解析：{exception.Message}");
        }
    }
}
