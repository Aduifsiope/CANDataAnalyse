using System.IO;
using System.Security.Cryptography;
using System.Text;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record ProtocolSourceExcerpt(string Text, bool? HashMatches, bool Truncated)
{
    public static Task<ProtocolSourceExcerpt> LoadAsync(ProtocolEvidenceSource source, string? expectedHash,
        CancellationToken token = default, long? byteLength = null) => Task.Run(async () =>
    {
        if (source.FirstLine < 1 || source.LastLine < source.FirstLine) throw new InvalidDataException("SOURCE_LOCATION_INVALID");
        if (byteLength is not null)
        {
            if (expectedHash is null) throw new InvalidDataException("REVIEW_MANIFEST_HASH_MISMATCH");
            await using var file = await ProtocolEvidenceFile.OpenAsync(new(source.FilePath, expectedHash) { ByteLength = byteLength }, source.FilePath, token);
            using var prefixReader = file.Reader();
            var excerpt = await ReadAsync(prefixReader, source, true, token);
            await file.VerifyAsync(token); return excerpt;
        }
        await using var stream = new FileStream(source.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).ToLowerInvariant();
        bool? matches = expectedHash is null ? null : hash == expectedHash;
        stream.Position = 0;
        var encoding = Path.GetExtension(source.FilePath).Equals(".csv", StringComparison.OrdinalIgnoreCase)
            ? new CsvEncodingDetector().Detect(source.FilePath).Encoding : new UTF8Encoding(false, true);
        using var reader = new StreamReader(stream, encoding, true, 65536, true);
        return await ReadAsync(reader, source, matches, token);
    }, token);

    private static async Task<ProtocolSourceExcerpt> ReadAsync(StreamReader reader, ProtocolEvidenceSource source, bool? matches, CancellationToken token)
    {
        var start = Math.Max(1, source.FirstLine - 3);
        var end = Math.Min(source.LastLine > long.MaxValue - 3 ? long.MaxValue : source.LastLine + 3,
            start > long.MaxValue - 199 ? long.MaxValue : start + 199);
        var truncated = end < source.LastLine;
        var found = false;
        var text = new StringBuilder();
        for (long number = 1; number <= end; number++)
        {
            var line = await reader.ReadLineAsync(token);
            if (line is null) break;
            if (number == source.FirstLine) found = true;
            if (number < start) continue;
            var prefix = number >= source.FirstLine && number <= source.LastLine ? "> " : "  ";
            var label = prefix + number + ": ";
            var remaining = 128 * 1024 - text.Length;
            if (label.Length + line.Length + Environment.NewLine.Length > remaining)
            {
                text.Append(label.AsSpan(0, Math.Min(label.Length, remaining)));
                remaining = 128 * 1024 - text.Length;
                text.Append(line.AsSpan(0, Math.Min(line.Length, remaining))); truncated = true; break;
            }
            text.Append(label).AppendLine(line);
        }
        if (!found) throw new InvalidDataException("SOURCE_LOCATION_MISSING");
        return new ProtocolSourceExcerpt(text.ToString(), matches, truncated);
    }
}
