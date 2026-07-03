using System.IO;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.CsvTemplates;

public sealed class CsvTemplateLibrary
{
    private readonly CsvTemplateSerializer _serializer;

    public CsvTemplateLibrary(
        string? directoryPath = null,
        CsvTemplateSerializer? serializer = null)
    {
        DirectoryPath = Path.GetFullPath(directoryPath ?? DefaultDirectory);
        _serializer = serializer ?? new CsvTemplateSerializer();
    }

    public static string DefaultDirectory =>
        Path.Combine(AppContext.BaseDirectory, "Templates");

    public string DirectoryPath { get; }

    public void EnsureDirectory() =>
        Directory.CreateDirectory(DirectoryPath);

    public IReadOnlyList<CsvTemplateLibraryEntry> Discover()
    {
        EnsureDirectory();
        return Directory
            .EnumerateFiles(
                DirectoryPath,
                "*.cantemplate",
                SearchOption.TopDirectoryOnly)
            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .Select(CreateEntry)
            .ToArray();
    }

    public string BuildSavePath(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var trimmed = fileName.Trim();
        const string extension = ".cantemplate";
        var baseName = trimmed.EndsWith(
            extension,
            StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^extension.Length]
            : trimmed;
        if (trimmed.IndexOfAny(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0 ||
            baseName.Length == 0 ||
            baseName.Contains('.') ||
            trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException(
                T(
                    "CsvTemplate.InvalidFileName",
                    "模板文件名只能包含一个扩展名分隔点，且不能包含路径或无效字符。"),
                nameof(fileName));
        }

        if (!trimmed.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            trimmed += extension;
        }

        return Path.Combine(DirectoryPath, trimmed);
    }

    public string Save(string fileName, CsvTemplate template)
    {
        EnsureDirectory();
        var filePath = BuildSavePath(fileName);
        _serializer.Save(filePath, template);
        return filePath;
    }

    private CsvTemplateLibraryEntry CreateEntry(string filePath)
    {
        try
        {
            var template = _serializer.Load(filePath);
            return new CsvTemplateLibraryEntry(
                template.Name,
                Path.GetFileName(filePath),
                filePath,
                true,
                null,
                template);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new CsvTemplateLibraryEntry(
                Path.GetFileNameWithoutExtension(filePath),
                Path.GetFileName(filePath),
                filePath,
                false,
                exception.Message,
                null);
        }
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);
}

public sealed record CsvTemplateLibraryEntry(
    string Name,
    string FileName,
    string FilePath,
    bool IsValid,
    string? ErrorMessage,
    CsvTemplate? Template)
{
    public string Status
    {
        get
        {
            return IsValid
                ? LocalizationRuntime.GetStringOrFallback(
                    "CsvTemplate.Valid",
                    "有效")
                : LocalizationRuntime.FormatOrFallback(
                    "CsvTemplate.InvalidFormat",
                    "无效：{0}",
                    [ErrorMessage]);
        }
    }
}
