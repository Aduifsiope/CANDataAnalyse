using System.IO;

namespace CanDataAnalyse.App.Exporting;

public sealed record ExcelExportFileDefaults(
    string FileName,
    string? InitialDirectory)
{
    public static ExcelExportFileDefaults Create(
        string? logPath,
        DateTimeOffset timestamp)
    {
        var stem = string.IsNullOrWhiteSpace(logPath)
            ? null
            : Path.GetFileNameWithoutExtension(logPath);
        stem = SanitizeStem(stem);

        var directory = string.IsNullOrWhiteSpace(logPath)
            ? null
            : Path.GetDirectoryName(logPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = null;
        }

        return new ExcelExportFileDefaults(
            $"{stem}_解析数据_{timestamp:yyyyMMdd_HHmmss}.xlsx",
            directory);
    }

    private static string SanitizeStem(string? stem)
    {
        if (string.IsNullOrWhiteSpace(stem))
        {
            return "CAN日志";
        }

        var invalidCharacters = Path.GetInvalidFileNameChars();
        var sanitized = new string(
            stem.Where(character => !invalidCharacters.Contains(character))
                .ToArray());
        return string.IsNullOrWhiteSpace(sanitized)
            ? "CAN日志"
            : sanitized;
    }
}
