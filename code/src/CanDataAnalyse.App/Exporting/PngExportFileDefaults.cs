using System.IO;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Exporting;

public sealed record PngExportFileDefaults(
    string FileName,
    string? InitialDirectory)
{
    public static PngExportFileDefaults Create(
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

        return new PngExportFileDefaults(
            F(
                "Export.PngFileNameFormat",
                "{0}_曲线_{1}.png",
                stem,
                timestamp.ToString("yyyyMMdd_HHmmss")),
            directory);
    }

    private static string SanitizeStem(string? stem)
    {
        if (string.IsNullOrWhiteSpace(stem))
        {
            return T("Export.DefaultLogName", "CAN日志");
        }

        var invalidCharacters = Path.GetInvalidFileNameChars();
        var sanitized = new string(
            stem.Where(character => !invalidCharacters.Contains(character))
                .ToArray());
        return string.IsNullOrWhiteSpace(sanitized)
            ? T("Export.DefaultLogName", "CAN日志")
            : sanitized;
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);

    private static string F(string key, string fallback, params object?[] arguments) =>
        LocalizationRuntime.FormatOrFallback(key, fallback, arguments);
}
