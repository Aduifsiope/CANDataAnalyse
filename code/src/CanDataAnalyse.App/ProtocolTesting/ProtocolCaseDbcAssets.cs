using System.IO;
using System.Security.Cryptography;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolCaseDbcAssets
{
    internal static async Task<(string? Path, string? Error)> LocateAsync(string casePath, TestDbcBinding binding)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(casePath))!;
        var candidates = new List<string>();
        try
        {
            if (!string.IsNullOrWhiteSpace(binding.RelativePath)) candidates.Add(Path.GetFullPath(Path.Combine(parent, binding.RelativePath)));
            else candidates.Add(Path.Combine(parent, Path.GetFileName(binding.FileName)));
            var mismatch = false;
            foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Path.GetExtension(candidate).Equals(".dbc", StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate)) continue;
                if (await MatchesAsync(candidate, binding.Sha256).ConfigureAwait(false)) return (candidate, null);
                mismatch = true;
            }
            return (null, mismatch ? "Case.Dbc.ContentChanged" : "Case.Dbc.LocateRequired");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return (null, "Case.Dbc.Unreadable"); }
    }

    internal static Task<TestDbcBinding> PrepareAsync(string casePath, TestDbcBinding binding, string dbcPath) => Task.Run(async () =>
    {
        var name = Path.GetFileName(dbcPath);
        var caseName = Path.GetFileName(casePath);
        var stem = caseName.EndsWith(".cantest.json", StringComparison.OrdinalIgnoreCase) ? caseName[..^13] : Path.GetFileNameWithoutExtension(caseName);
        if (string.IsNullOrWhiteSpace(stem)) stem = "case";
        var hash = binding.Sha256.ToLowerInvariant();
        if (hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("DBC_HASH_INVALID");
        var relative = Path.Combine(stem + ".assets", "Dbc", hash, name);
        var destination = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(casePath))!, relative));
        await using var source = new FileStream(dbcPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        if (!string.Equals(await HashAsync(source).ConfigureAwait(false), hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("DBC_CONTENT_CHANGED");
        if (!File.Exists(destination))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                source.Position = 0;
                await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
                    FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await source.CopyToAsync(output).ConfigureAwait(false);
                    await output.FlushAsync().ConfigureAwait(false); output.Flush(true);
                }
                try { File.Move(temporary, destination); }
                catch (IOException) when (File.Exists(destination)) { }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        if (!await MatchesAsync(destination, hash).ConfigureAwait(false)) throw new InvalidDataException("DBC_CONTENT_CHANGED");
        return new TestDbcBinding(name, hash, relative);
    });

    private static async Task<bool> MatchesAsync(string path, string hash)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        return string.Equals(await HashAsync(input).ConfigureAwait(false), hash, StringComparison.OrdinalIgnoreCase);
    }
    private static async Task<string> HashAsync(Stream input) => Convert.ToHexString(await SHA256.HashDataAsync(input).ConfigureAwait(false)).ToLowerInvariant();
}
