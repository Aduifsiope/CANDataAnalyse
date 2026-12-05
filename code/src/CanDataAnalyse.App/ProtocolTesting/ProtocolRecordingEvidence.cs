using System.IO;
using System.Security.Cryptography;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Recording;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolRecordingEvidence
{
    internal static Task<IReadOnlyList<ProtocolInputFileEvidence>> HashAsync(OnlineAscRecordingCheckpoint checkpoint) =>
        HashFilesAsync(checkpoint.Files);

    internal static async Task VerifyAsync(IReadOnlyList<ProtocolInputFileEvidence> evidence, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (evidence.Count == 0 || evidence.Any(f => f.ByteLength is null or < 0))
            throw new InvalidDataException("INJECTION_EVIDENCE_INVALID");
        var actual = await HashFilesAsync(evidence.Select(f => new OnlineAscFileCheckpoint(f.FilePath, f.ByteLength!.Value)).ToArray(), token).ConfigureAwait(false);
        if (actual.Where((file, index) => file.ContentHash != evidence[index].ContentHash).Any())
            throw new InvalidDataException("INJECTION_EVIDENCE_HASH_MISMATCH");
    }

    private static async Task<IReadOnlyList<ProtocolInputFileEvidence>> HashFilesAsync(IReadOnlyList<OnlineAscFileCheckpoint> checkpoints,
        CancellationToken token = default)
    {
        var files = new List<ProtocolInputFileEvidence>();
        var buffer = new byte[64 * 1024];
        foreach (var file in checkpoints)
        {
            token.ThrowIfCancellationRequested();
            await using var stream = new FileStream(file.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var remaining = file.ByteLength;
            while (remaining > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException("ONLINE_EVIDENCE_TRUNCATED");
                hash.AppendData(buffer, 0, read); remaining -= read;
            }
            files.Add(new(file.FilePath, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()) { ByteLength = file.ByteLength });
        }
        return Array.AsReadOnly(files.ToArray());
    }
}
