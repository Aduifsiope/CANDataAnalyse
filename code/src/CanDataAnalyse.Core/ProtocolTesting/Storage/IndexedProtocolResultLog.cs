using System.Buffers.Binary;
using System.Security.Cryptography;

namespace CanDataAnalyse.Core.ProtocolTesting.Storage;

internal sealed class IndexedProtocolResultLog<T> : IAsyncDisposable
{
    internal const int IndexEntryBytes = 64;
    internal const int IndexHeaderBytes = 8;
    internal const int MaximumPageSize = 500;
    private static ReadOnlySpan<byte> Magic => "CPRI0001"u8;
    private readonly Stream data;
    private readonly Stream index;
    private readonly string dataPath;
    private readonly string indexPath;
    private readonly Func<T, Guid> ruleId;
    private readonly Func<T, int> code;
    private readonly SemaphoreSlim appendGate = new(1, 1);
    private readonly IncrementalHash dataHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly IncrementalHash indexHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly object countGate = new();
    private readonly Dictionary<(Guid Rule, int Code), long> counts = [];
    private long count;
    private bool sealedLog;
    private bool faulted;

    private IndexedProtocolResultLog(string directory, string name, Stream data, Stream index,
        Func<T, Guid> ruleId, Func<T, int> code)
    {
        dataPath = Path.Combine(directory, name + ".jsonl");
        indexPath = Path.Combine(directory, name + ".index");
        this.data = data;
        this.index = index;
        this.ruleId = ruleId;
        this.code = code;
    }

    public static async Task<IndexedProtocolResultLog<T>> CreateAsync(string directory, string name,
        IProtocolResultFileFactory factory, Func<T, Guid> ruleId, Func<T, int> code, CancellationToken token)
    {
        Stream? data = null, index = null;
        try
        {
            data = factory.CreateNew(Path.Combine(directory, name + ".jsonl"));
            index = factory.CreateNew(Path.Combine(directory, name + ".index"));
            if (!data.CanSeek || !data.CanWrite || !index.CanSeek || !index.CanWrite)
                throw new ArgumentException("Result files must be seekable and writable.", nameof(factory));
            var log = new IndexedProtocolResultLog<T>(directory, name, data, index, ruleId, code);
            var header = Magic.ToArray();
            await index.WriteAsync(header, token).ConfigureAwait(false);
            await index.FlushAsync(token).ConfigureAwait(false);
            log.indexHash.AppendData(header);
            return log;
        }
        catch
        {
            if (index is not null) await index.DisposeAsync().ConfigureAwait(false);
            if (data is not null) await data.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public long Count => Interlocked.Read(ref count);
    public IReadOnlyList<ProtocolStoredOutcomeCount> Counts
    {
        get { lock (countGate) return Array.AsReadOnly(counts.Select(p => new ProtocolStoredOutcomeCount(p.Key.Rule, p.Key.Code, p.Value)).ToArray()); }
    }

    public async ValueTask AppendAsync(T value, CancellationToken token)
    {
        await appendGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (sealedLog || faulted) throw new IOException("RESULT_WRITER_CLOSED_OR_FAULTED");
            var json = ProtocolResultJson.Serialize(value);
            var payload = new byte[json.Length + 1];
            json.CopyTo(payload, 0);
            payload[^1] = (byte)'\n';
            token.ThrowIfCancellationRequested();
            var dataStart = data.Position;
            var indexStart = index.Position;
            var entry = MakeEntry(dataStart, payload.Length, ruleId(value), code(value), SHA256.HashData(payload));
            try
            {
                await data.WriteAsync(payload, token).ConfigureAwait(false);
                await data.FlushAsync(token).ConfigureAwait(false);
                // Once the data body is prepared, finish the index commit without a late cancellation.
                await index.WriteAsync(entry, CancellationToken.None).ConfigureAwait(false);
                await index.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                try { data.SetLength(dataStart); data.Position = dataStart; index.SetLength(indexStart); index.Position = indexStart; }
                catch { faulted = true; throw; }
                if (exception is not OperationCanceledException) faulted = true;
                throw;
            }
            dataHash.AppendData(payload);
            indexHash.AppendData(entry);
            lock (countGate)
            {
                var key = (ruleId(value), code(value));
                counts[key] = counts.GetValueOrDefault(key) + 1;
                Interlocked.Increment(ref count);
            }
        }
        finally { appendGate.Release(); }
    }

    public Task<ProtocolResultPage<T>> ReadPageAsync(long offset, int size, Guid? rule, CancellationToken token, int? outcome = null)
    {
        var available = Count;
        return ReadPageAsync(dataPath, indexPath, available, offset, size, rule, token, outcome);
    }

    internal static Task<ProtocolResultPage<T>> ReadPageAsync(string dataPath, string indexPath, long count,
        long offset, int size, Guid? rule, CancellationToken token, int? outcome = null)
    {
        ValidatePage(offset, size);
        return Task.Run(() => ReadPageCoreAsync(dataPath, indexPath, count, offset, size, rule, token, outcome), token);
    }

    private static async Task<ProtocolResultPage<T>> ReadPageCoreAsync(string dataPath, string indexPath, long count,
        long offset, int size, Guid? rule, CancellationToken token, int? outcome)
    {
        await using var data = OpenRead(dataPath);
        await using var index = OpenRead(indexPath);
        await CheckHeaderAsync(index, token).ConfigureAwait(false);
        var entries = new List<T>(size);
        long pageBytes = 0;
        var total = count;
        if (rule is null && outcome is null)
        {
            for (var position = offset; position < count && entries.Count < size; position++)
            {
                var entry = await ReadEntryAsync(index, position, token).ConfigureAwait(false);
                if (entries.Count > 0 && pageBytes + entry.Length > ProtocolResultJson.MaximumBytes + 1) break;
                entries.Add(await ReadValueAsync(data, entry, token).ConfigureAwait(false));
                pageBytes += entry.Length;
            }
        }
        else
        {
            total = 0;
            for (long position = 0; position < count; position++)
            {
                var entry = await ReadEntryAsync(index, position, token).ConfigureAwait(false);
                if (rule is not null && entry.RuleId != rule || outcome is not null && entry.Code != outcome) continue;
                if (total >= offset && entries.Count < size)
                {
                    if (entries.Count == 0 || pageBytes + entry.Length <= ProtocolResultJson.MaximumBytes + 1)
                    { entries.Add(await ReadValueAsync(data, entry, token).ConfigureAwait(false)); pageBytes += entry.Length; }
                    else size = entries.Count;
                }
                total++;
            }
        }
        return new(total, offset, entries.AsReadOnly());
    }

    public async Task<(string DataHash, string IndexHash)> SealAsync(CancellationToken token)
    {
        await appendGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (sealedLog || faulted) throw new IOException("RESULT_WRITER_CLOSED_OR_FAULTED");
            await data.FlushAsync(token).ConfigureAwait(false);
            await index.FlushAsync(token).ConfigureAwait(false);
            if (data is FileStream dataFile) dataFile.Flush(true);
            if (index is FileStream indexFile) indexFile.Flush(true);
            sealedLog = true;
            return (Convert.ToHexString(dataHash.GetHashAndReset()).ToLowerInvariant(),
                Convert.ToHexString(indexHash.GetHashAndReset()).ToLowerInvariant());
        }
        finally { appendGate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await appendGate.WaitAsync().ConfigureAwait(false);
        try
        {
            sealedLog = true;
            try { await index.DisposeAsync().ConfigureAwait(false); }
            finally
            {
                try { await data.DisposeAsync().ConfigureAwait(false); }
                finally { dataHash.Dispose(); indexHash.Dispose(); }
            }
        }
        finally { appendGate.Release(); }
    }

    internal static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
        64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);
    internal static void ValidatePage(long offset, int size)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (size is < 1 or > MaximumPageSize) throw new ArgumentOutOfRangeException(nameof(size));
    }
    internal static async Task CheckHeaderAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[IndexHeaderBytes];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        if (!header.AsSpan().SequenceEqual(Magic)) throw new InvalidDataException("RESULT_INDEX_VERSION_UNSUPPORTED");
    }
    internal sealed record Entry(long Offset, int Length, Guid RuleId, int Code, byte[] Hash);
    internal static async Task<Entry> ReadEntryAsync(Stream stream, long position, CancellationToken token)
    {
        stream.Position = checked(IndexHeaderBytes + position * IndexEntryBytes);
        var bytes = new byte[IndexEntryBytes];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        var offset = BinaryPrimitives.ReadInt64LittleEndian(bytes);
        var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
        if (offset < 0 || length is < 2 or > ProtocolResultJson.MaximumBytes + 1)
            throw new InvalidDataException("RESULT_INDEX_INVALID");
        return new(offset, length, new Guid(bytes.AsSpan(12, 16)), BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(28)), bytes[32..]);
    }
    internal static async Task<T> ReadValueAsync(Stream stream, Entry entry, CancellationToken token)
    {
        if (entry.Offset > stream.Length - entry.Length) throw new InvalidDataException("RESULT_RECORD_MISSING");
        stream.Position = entry.Offset;
        var bytes = new byte[entry.Length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (bytes[^1] != '\n' || !SHA256.HashData(bytes).AsSpan().SequenceEqual(entry.Hash))
            throw new InvalidDataException("RESULT_RECORD_HASH_MISMATCH");
        return ProtocolResultJson.Deserialize<T>(bytes.AsMemory(0, bytes.Length - 1));
    }
    private static byte[] MakeEntry(long offset, int length, Guid rule, int code, byte[] hash)
    {
        var bytes = new byte[IndexEntryBytes];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, offset);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), length);
        rule.TryWriteBytes(bytes.AsSpan(12, 16));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), code);
        hash.CopyTo(bytes, 32);
        return bytes;
    }
}
