using System.IO;
using System.Text.Json;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record BmsInjectionResultEntry(string DirectoryPath, string SuiteName, DateTimeOffset RunTime,
    long? SizeBytes, string Status, bool CanOpen, bool CanDelete)
{
    public string DisplayTime => RunTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string DisplaySize => SizeBytes switch
    {
        >= 1L << 30 => $"{SizeBytes.Value / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{SizeBytes.Value / (double)(1L << 20):0.##} MB",
        >= 1L << 10 => $"{SizeBytes.Value / 1024d:0.##} KB",
        { } bytes => $"{bytes:N0} B",
        null => "未知"
    };
}

internal sealed record BmsInjectionResultDeleteFailure(string DirectoryPath, string Reason);
internal sealed record BmsInjectionResultDeleteBatch(IReadOnlyList<string> Deleted, IReadOnlyList<BmsInjectionResultDeleteFailure> Failed);

internal sealed class BmsInjectionResultLibrary(string? root = null)
{
    private const string Prefix = "injection-";
    internal const string ManifestFile = "injection-run.json";
    internal const string WriterLockFile = "injection-writer.lock";
    internal const string PendingCompletionFile = ".injection-completion.tmp";
    private const string SnapshotFile = "case.snapshot.json";
    private const string CompletionFile = "injection-completion.json";

    internal static string DefaultRoot { get; } = Path.Combine(AppContext.BaseDirectory, "ProtocolTests", "Results");
    internal string Root { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root ?? DefaultRoot));
    internal static string NewRunDirectory(string root) => Path.Combine(Path.GetFullPath(root), Prefix + Guid.NewGuid().ToString("N"));

    internal IReadOnlyList<BmsInjectionResultEntry> List(CancellationToken token = default)
    {
        if (Attributes(Root) is null) return [];
        var rootDirectory = new DirectoryInfo(Root);
        RequireUnlinkedPath(rootDirectory);
        var entries = new List<BmsInjectionResultEntry>();
        foreach (var directory in rootDirectory.EnumerateDirectories())
        {
            token.ThrowIfCancellationRequested();
            if (!IsRunDirectoryName(directory.Name) || (directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            try
            {
                if (IsRegularFile(Path.Combine(directory.FullName, ManifestFile))) entries.Add(Inspect(directory, token));
            }
            catch (DirectoryNotFoundException) { } // A run may be removed by another process during refresh.
            catch (FileNotFoundException) { }
        }
        return entries.OrderByDescending(entry => entry.RunTime).ThenBy(entry => entry.DirectoryPath, StringComparer.Ordinal).ToArray();
    }

    internal void Delete(string path)
    {
        var directory = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        if (!string.Equals(directory.Parent?.FullName, Root, StringComparison.OrdinalIgnoreCase) || !IsRunDirectoryName(directory.Name))
            throw new IOException("只能删除结果目录中的单次注入运行。");
        RequireUnlinkedPath(directory);
        if (!IsRegularFile(Path.Combine(directory.FullName, ManifestFile)))
            throw new IOException("未找到运行结果清单，未删除目录。");
        RequireNoPendingWrites(directory.FullName);
        Measure(directory, CancellationToken.None);
        RequireUnlinkedPath(directory);
        RequireNoPendingWrites(directory.FullName);
        directory.Delete(recursive: true);
    }

    internal BmsInjectionResultDeleteBatch DeleteMany(IEnumerable<string> paths)
    {
        var deleted = new List<string>();
        var failed = new List<BmsInjectionResultDeleteFailure>();
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { Delete(path); deleted.Add(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { failed.Add(new(path, error.Message)); }
        }
        return new(deleted.AsReadOnly(), failed.AsReadOnly());
    }

    private static BmsInjectionResultEntry Inspect(DirectoryInfo directory, CancellationToken token)
    {
        var path = directory.FullName;
        try
        {
            var busy = HasPendingWrites(path);
            var size = Measure(directory, token);
            var started = ReadMetadata(Path.Combine(path, ManifestFile), "StartedAt", value =>
                value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var time) ? time : (DateTimeOffset?)null);
            var name = ReadMetadata(Path.Combine(path, SnapshotFile), "Name", value =>
                value.ValueKind == JsonValueKind.String ? value.GetString() : null);
            var status = busy ? "写入中或收尾未完成" : started is null || string.IsNullOrWhiteSpace(name) ? "元数据异常" :
                IsRegularFile(Path.Combine(path, CompletionFile)) ? "已归档" : "未归档";
            return new(path, string.IsNullOrWhiteSpace(name) ? directory.Name : name,
                started ?? directory.LastWriteTimeUtc, size, status, !busy && IsRegularFile(Path.Combine(path, SnapshotFile)), !busy);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(path, directory.Name, directory.LastWriteTimeUtc, null, "目录不可访问或包含链接", false, false);
        }
    }

    private static T? ReadMetadata<T>(string path, string key, Func<JsonElement, T?> read)
    {
        if (!IsRegularFile(path)) return default;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 8L * 1024 * 1024) return default;
            using var json = JsonDocument.Parse(stream);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty(key, out var value)
                ? read(value) : default;
        }
        catch (JsonException) { return default; }
    }

    private static long Measure(DirectoryInfo directory, CancellationToken token)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(directory);
        long size = 0;
        while (pending.TryPop(out var folder))
        {
            RejectLink(folder.Attributes);
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                RejectLink(entry.Attributes);
                if (entry is DirectoryInfo child) pending.Push(child);
                else if (entry is FileInfo file) size += file.Length;
            }
        }
        return size;
    }

    private static bool IsRunDirectoryName(string name) => name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
        Guid.TryParseExact(name.AsSpan(Prefix.Length), "N", out _);

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool IsRegularFile(string path) => Attributes(path) is { } attributes &&
        (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    private static bool HasPendingWrites(string path) =>
        Attributes(Path.Combine(path, WriterLockFile)) is not null || Attributes(Path.Combine(path, PendingCompletionFile)) is not null;

    private static void RequireNoPendingWrites(string path)
    {
        if (HasPendingWrites(path)) throw new IOException("结果仍在写入或尚未完成收尾，不能删除。");
    }

    private static void RequireUnlinkedPath(DirectoryInfo directory)
    {
        for (DirectoryInfo? current = directory; current is not null; current = current.Parent)
            RejectLink(File.GetAttributes(current.FullName));
    }

    private static void RejectLink(FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("结果路径包含目录链接，操作已取消。");
    }

    internal static bool IsSameDirectory(string? first, string second) => first is not null && string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
        StringComparison.OrdinalIgnoreCase);
}
