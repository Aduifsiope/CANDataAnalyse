namespace CanDataAnalyse.Core.CsvTemplates;

internal static class CsvTemplateFileReader
{
    private static readonly CsvEncodingDetector Detector = new();

    public static StreamReader Open(string filePath, CsvTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var detected = Detector.Detect(filePath);
        return Open(filePath, detected.Encoding);
    }

    public static StreamReader Open(string filePath, System.Text.Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        return new StreamReader(
            stream,
            encoding,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 64 * 1024,
            leaveOpen: false);
    }
}
