namespace CanDataAnalyse.Core.CsvTemplates;

internal static class CsvTemplateFileReader
{
    private static readonly CsvEncodingDetector Detector = new();

    public static StreamReader Open(string filePath, CsvTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var detected = Detector.Detect(filePath, new[] { template });
        var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        return new StreamReader(
            stream,
            detected.Encoding,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 64 * 1024,
            leaveOpen: false);
    }
}
