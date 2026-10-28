using System.Security.Cryptography;
using System.Text.Json;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.ProtocolTesting;

internal sealed class ProtocolInputFileSet : IAsyncDisposable
{
    private readonly List<FileStream> guards = [];
    public IReadOnlyList<ProtocolInputFileEvidence> Files { get; private set; } = [];
    public string ContentHash { get; private set; } = "";

    public static async Task<ProtocolInputFileSet> OpenAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        var set = new ProtocolInputFileSet();
        try
        {
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    set.guards.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan));
                }
                catch (FileNotFoundException exception)
                {
                    throw new ProtocolInputException("SOURCE_FILE_MISSING", new(path, 0, 0, 0), innerException: exception);
                }
            }
            var files = new List<ProtocolInputFileEvidence>();
            for (var index = 0; index < set.guards.Count; index++)
                files.Add(new(paths[index], await HashAsync(set.guards[index], token).ConfigureAwait(false)));
            set.Files = files.AsReadOnly();
            set.ContentHash = files.Count == 1 ? files[0].ContentHash : TestCaseSerializer.ContentHash(
                JsonSerializer.SerializeToUtf8Bytes(files.Select(file => new
                    { Name = Path.GetFileName(file.FilePath), file.ContentHash }).ToArray()));
            return set;
        }
        catch
        {
            await set.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<bool> IsUnchangedAsync(CancellationToken token)
    {
        for (var index = 0; index < guards.Count; index++)
            if (Files[index].ContentHash != await HashAsync(guards[index], token).ConfigureAwait(false))
                return false;
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var guard in guards) await guard.DisposeAsync().ConfigureAwait(false);
    }

    private static async Task<string> HashAsync(FileStream stream, CancellationToken token)
    {
        stream.Position = 0;
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).ToLowerInvariant();
    }
}
