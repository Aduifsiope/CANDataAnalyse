using System.IO;
using System.Security.Cryptography;
using System.Text;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolEvidenceFile : IAsyncDisposable
{
    private readonly FileStream stream;
    private readonly ProtocolInputFileEvidence identity;
    public string Path { get; }
    public long Length { get; }

    private ProtocolEvidenceFile(string path, FileStream stream, ProtocolInputFileEvidence identity)
    { Path = path; this.stream = stream; this.identity = identity; Length = identity.ByteLength ?? stream.Length; }

    public static async Task<ProtocolEvidenceFile> OpenAsync(ProtocolInputFileEvidence identity, string path, CancellationToken token)
    {
        if (identity.ByteLength < 0) throw new InvalidDataException("REVIEW_PREFIX_INVALID");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            identity.ByteLength is null ? FileShare.Read : FileShare.ReadWrite, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var file = new ProtocolEvidenceFile(path, stream, identity);
        try
        {
            await file.VerifyAsync(token).ConfigureAwait(false);
            if (identity.ByteLength is not null && file.Length > 0)
            {
                stream.Position = file.Length - 1;
                if (stream.ReadByte() != '\n') throw new InvalidDataException("REVIEW_PREFIX_BOUNDARY_INVALID");
            }
            return file;
        }
        catch { await file.DisposeAsync().ConfigureAwait(false); throw; }
    }

    public async Task VerifyAsync(CancellationToken token)
    {
        if (stream.Length < Length || identity.ByteLength is null && stream.Length != Length)
            throw new InvalidDataException("REVIEW_FILE_TRUNCATED");
        stream.Position = 0;
        using var bounded = new PrefixStream(stream, Length);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(bounded, token).ConfigureAwait(false)).ToLowerInvariant();
        if (hash != identity.ContentHash) throw new InvalidDataException("REVIEW_FILE_HASH_MISMATCH");
    }

    public StreamReader Reader(Encoding? encoding = null)
    {
        stream.Position = 0;
        return new(new PrefixStream(stream, Length), encoding ?? new UTF8Encoding(false, true), true, 65536);
    }

    public ValueTask DisposeAsync() => stream.DisposeAsync();

    private sealed class PrefixStream(Stream inner, long length) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) =>
            inner.Read(buffer, offset, (int)Math.Min(count, Math.Max(0, length - inner.Position)));
        public override int Read(Span<byte> buffer) => inner.Read(buffer[..(int)Math.Min(buffer.Length, Math.Max(0, length - inner.Position))]);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, Math.Max(0, length - inner.Position))], token);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
