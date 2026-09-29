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
    public static bool TryInferFormat(
        string? pattern,
        out CsvTimestampFormat format,
        out string? errorMessage)
    {
        format = default;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            errorMessage = "精确时间格式不能为空。";
            return false;
        }

        var hasTotalSeconds = CsvTimestampPatternParser.ContainsUnquotedToken(pattern, "S");
        var hasYear = CsvTimestampPatternParser.ContainsUnquotedToken(pattern, "yyyy");
        var hasMonth = CsvTimestampPatternParser.ContainsUnquotedToken(pattern, "M");
        var hasDay = CsvTimestampPatternParser.ContainsUnquotedToken(pattern, "d");
        var hasHour = CsvTimestampPatternParser.ContainsUnquotedToken(pattern, "HH") ||
            CsvTimestampPatternParser.ContainsUnquotedToken(pattern, "hh");
        var hasMinute = CsvTimestampPatternParser.ContainsUnquotedToken(pattern, "mm");
        var hasSecond = CsvTimestampPatternParser.ContainsUnquotedToken(pattern, "ss");
        var hasCalendarToken = hasYear || hasMonth || hasDay;
        var hasClockToken = hasHour || hasMinute || hasSecond;

        if (hasTotalSeconds)
        {
            if (hasCalendarToken || hasClockToken)
            {
                errorMessage = "累计秒标记 S 不能与年月日或时分秒标记混用。";
                return false;
            }

            format = CsvTimestampFormat.RelativeNumber;
            errorMessage = null;
            return true;
        }

        if (hasCalendarToken)
        {
            if (!hasYear || !hasMonth || !hasDay)
            {
                errorMessage = "日期格式必须同时包含 yyyy、M/MM 和 d/dd。";
                return false;
            }

            format = CsvTimestampFormat.DateTimeText;
            errorMessage = null;
            return true;
        }

        if (hasClockToken)
        {
            format = CsvTimestampFormat.TimeOfDayText;
            errorMessage = null;
            return true;
        }

        errorMessage = "格式必须包含年月日、时分秒或累计秒 S。";
        return false;
    }

    public static CsvTimestampPatternValidationResult Validate(
        CsvTimestampFormat format,
        string? pattern,
        string? sampleValue)
    {
        if (format is not
            (CsvTimestampFormat.RelativeNumber or
                CsvTimestampFormat.DateTimeText or
                CsvTimestampFormat.TimeOfDayText))
        {
            return CsvTimestampPatternValidationResult.Invalid(
                "只有相对时间、日期时间或时分秒类型可以配置自定义格式。");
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
