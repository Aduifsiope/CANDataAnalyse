namespace CanDataAnalyse.Core.CsvTemplates;

internal static class CsvTemplateFileReader
{
    public static StreamReader Open(string filePath, CsvFileEncoding encoding)
    {
        var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        try
        {
            ValidateBom(stream, encoding);
            stream.Position = 0;
            return new StreamReader(
                stream,
                CsvFrameRowParser.ResolveEncoding(encoding),
                detectEncodingFromByteOrderMarks: true);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void ValidateBom(
        Stream stream,
        CsvFileEncoding declaredEncoding)
    {
        Span<byte> prefix = stackalloc byte[3];
        var count = stream.Read(prefix);
        var hasUtf8Bom =
            count >= 3 &&
            prefix[0] == 0xEF &&
            prefix[1] == 0xBB &&
            prefix[2] == 0xBF;
        var hasUnsupportedUnicodeBom =
            count >= 2 &&
            ((prefix[0] == 0xFF && prefix[1] == 0xFE) ||
             (prefix[0] == 0xFE && prefix[1] == 0xFF));

        if ((hasUtf8Bom && declaredEncoding != CsvFileEncoding.Utf8) ||
            hasUnsupportedUnicodeBom)
        {
            throw new CsvTemplateEncodingMismatchException(
                "文件 BOM 与模板声明的编码不一致。");
        }
    }
}

internal sealed class CsvTemplateEncodingMismatchException(string message)
    : Exception(message);
