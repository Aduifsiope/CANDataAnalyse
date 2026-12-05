using System.IO;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record ProtocolCaseEntry(string FilePath, string RelativePath, string Name, string Version, int RuleCount,
    DateTime ModifiedUtc, string? Problem)
{
    public int InjectionTestCount { get; init; }
    public string Modified => ModifiedUtc == DateTime.MinValue ? "--" : ModifiedUtc.ToLocalTime().ToString("g");
    public string Status => ProtocolTestUi.Text(Problem is null ? "Test.Library.Readable" : "Test.Library.Unreadable");
}

internal sealed class ProtocolCaseLibrary(string? applicationDirectory = null)
{
    public string Root { get; } = Path.Combine(Path.GetFullPath(applicationDirectory ?? AppContext.BaseDirectory), "ProtocolTests", "Cases");
    public Task EnsureDirectoryAsync(CancellationToken token = default) => Task.Run(() => { token.ThrowIfCancellationRequested(); Directory.CreateDirectory(Root); }, token);

    public string DefaultPath(TestCaseDefinition definition)
    {
        var name = SafePart(definition.Name, "case"); var version = SafePart(definition.UserVersion, "1.0");
        return Path.Combine(Root, $"{name}-{version}-{definition.Id.ToString("N")[..8]}.cantest.json");
    }

    public string NewSavePath(TestCaseDefinition definition, string? originalPath = null)
    {
        const string extension = ".cantest.json";
        var suggested = DefaultPath(definition);
        var stem = suggested[..^extension.Length];
        var original = originalPath is null ? null : Path.GetFullPath(originalPath);
        var candidate = suggested;
        for (var suffix = 2; Path.Exists(candidate) || Directory.Exists(candidate + ".history") ||
            string.Equals(candidate, original, StringComparison.OrdinalIgnoreCase); suffix++)
            candidate = $"{stem}-{suffix}{extension}";
        return candidate;
    }

    public Task<IReadOnlyList<ProtocolCaseEntry>> ScanAsync(CancellationToken token = default, bool injectionOnly = false) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Root);
        var entries = new List<ProtocolCaseEntry>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var path in Directory.EnumerateFiles(Root, "*.cantest.json", options))
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(Root, path); var modified = DateTime.MinValue;
            try
            {
                using var guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                modified = File.GetLastWriteTimeUtc(path);
                if (guard.Length > 8 * 1024 * 1024) throw new InvalidDataException("TEST_CASE_FILE_TOO_LARGE");
                var definition = await new TestCaseFileStore().LoadAsync(path, token).ConfigureAwait(false);
                if (injectionOnly && !InjectionTestWorkspaceControl.IsInjectionDocument(definition)) continue;
                entries.Add(new(path, relative, definition.Name, definition.UserVersion, definition.Rules.Count, modified, null)
                { InjectionTestCount = definition.InjectionSuite?.Tests.Count ?? 0 });
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            { if (!injectionOnly) entries.Add(new(path, relative, Path.GetFileName(path), "", 0, modified, exception.Message)); }
        }
        return (IReadOnlyList<ProtocolCaseEntry>)entries.OrderByDescending(e => e.ModifiedUtc).ThenBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }, token);

    private static string SafePart(string value, string fallback)
    {
        var safe = new string(value.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).Take(70).ToArray()).Trim(' ', '.');
        return string.IsNullOrWhiteSpace(safe) ? fallback : safe;
    }
}
