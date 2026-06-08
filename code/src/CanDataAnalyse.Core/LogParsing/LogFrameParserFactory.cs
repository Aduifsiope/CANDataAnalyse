namespace CanDataAnalyse.Core.LogParsing;

public static class LogFrameParserFactory
{
    public static ILogFrameParser Create(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".asc" => new AscLogFrameParser(),
            ".csv" => new CsvLogFrameParser(),
            _ => throw new NotSupportedException("仅支持 ASC 和 CSV 日志文件。")
        };
    }
}
