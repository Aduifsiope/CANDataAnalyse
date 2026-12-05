using CanDataAnalyse.Devices.Errors;
using System.Text;

namespace CanDataAnalyse.Devices.Transmission;

internal sealed record PeriodicTransmitAuditStorePage(
    long TotalEntryCount,
    IReadOnlyList<PeriodicTransmitAuditEntry> Entries);

internal interface IPeriodicTransmitAuditStore : IDisposable
{
    long Count { get; }

    void Append(PeriodicTransmitAuditEntry entry);

    PeriodicTransmitAuditStorePage ReadPage(long startAttemptNumber, int maximumEntries);
}

internal sealed class PeriodicTransmitAuditStore : IPeriodicTransmitAuditStore
{
    private const int BufferSize = 64 * 1024;
    private const int IndexStride = 256;

    private readonly object _gate = new();
    private readonly FileStream _stream;
    private readonly FileStream _indexStream;
    private readonly BinaryWriter _writer;
    private readonly BinaryWriter _indexWriter;
    private long _count;
    private bool _disposed;
    private bool _closing;
    private bool _writerDisposed, _indexWriterDisposed, _streamDisposed, _indexStreamDisposed;

    public PeriodicTransmitAuditStore(Guid definitionId)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "CanDataAnalyse",
            "TransmitAudit");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(
            directory,
            $"{definitionId:N}-{Guid.NewGuid():N}.audit");
        var indexPath = $"{path}.index";
        FileStream? stream = null;
        FileStream? indexStream = null;
        try
        {
            stream = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.Read | FileShare.Delete,
                BufferSize,
                FileOptions.RandomAccess | FileOptions.DeleteOnClose);
            indexStream = new FileStream(
                indexPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.Read | FileShare.Delete,
                BufferSize,
                FileOptions.RandomAccess | FileOptions.DeleteOnClose);
            _stream = stream;
            _indexStream = indexStream;
            _writer = new BinaryWriter(_stream, Encoding.UTF8, leaveOpen: true);
            _indexWriter = new BinaryWriter(_indexStream, Encoding.UTF8, leaveOpen: true);
        }
        catch
        {
            indexStream?.Dispose();
            stream?.Dispose();
            throw;
        }
    }

    public long Count => Interlocked.Read(ref _count);

    public void Append(PeriodicTransmitAuditEntry entry)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed || _closing, this);
            var entryIndex = _count;
            if (entryIndex % IndexStride == 0)
            {
                _indexWriter.Write(_stream.Position);
            }

            WriteEntry(entry);
            Interlocked.Increment(ref _count);
        }
    }

    public PeriodicTransmitAuditStorePage ReadPage(
        long startAttemptNumber,
        int maximumEntries)
    {
        if (startAttemptNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startAttemptNumber));
        }

        if (maximumEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed || _closing, this);
            _writer.Flush();
            _indexWriter.Flush();
            var totalEntryCount = _count;
            var targetIndex = startAttemptNumber - 1;
            if (targetIndex >= totalEntryCount)
            {
                return new PeriodicTransmitAuditStorePage(
                    totalEntryCount,
                    Array.Empty<PeriodicTransmitAuditEntry>());
            }

            var indexBlock = targetIndex / IndexStride;
            var indexedEntry = indexBlock * IndexStride;
            var writePosition = _stream.Position;
            var indexWritePosition = _indexStream.Position;
            _indexStream.Position = checked(indexBlock * sizeof(long));
            using (var indexReader = new BinaryReader(
                _indexStream,
                Encoding.UTF8,
                leaveOpen: true))
            {
                _stream.Position = indexReader.ReadInt64();
            }

            _indexStream.Position = indexWritePosition;
            try
            {
                using var reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);
                for (var index = indexedEntry; index < targetIndex; index++)
                {
                    SkipEntry(reader);
                }

                var available = totalEntryCount - targetIndex;
                var count = checked((int)Math.Min(available, maximumEntries));
                var entries = new List<PeriodicTransmitAuditEntry>(count);
                for (var index = 0; index < count; index++)
                {
                    entries.Add(ReadEntry(reader));
                }

                return new PeriodicTransmitAuditStorePage(totalEntryCount, entries);
            }
            finally
            {
                _stream.Position = writePosition;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _closing = true;
            if (!_writerDisposed) { _writer.Dispose(); _writerDisposed = true; }
            if (!_indexWriterDisposed) { _indexWriter.Dispose(); _indexWriterDisposed = true; }
            if (!_streamDisposed) { _stream.Dispose(); _streamDisposed = true; }
            if (!_indexStreamDisposed) { _indexStream.Dispose(); _indexStreamDisposed = true; }
            _disposed = true;
        }
    }

    private void WriteEntry(PeriodicTransmitAuditEntry entry)
    {
        _writer.Write(entry.AttemptNumber);
        WriteTimestamp(entry.PlannedAt);
        _writer.Write(entry.SubmittedAt is not null);
        if (entry.SubmittedAt is { } submittedAt)
        {
            WriteTimestamp(submittedAt);
        }

        _writer.Write((byte)entry.Outcome);
        _writer.Write(entry.Error is not null);
        if (entry.Error is { } error)
        {
            _writer.Write((int)error.Code);
            _writer.Write(error.AdapterErrorCode);
            _writer.Write(error.DiagnosticMessage);
            _writer.Write(error.IsRecoverable);
        }
    }

    private void WriteTimestamp(DateTimeOffset timestamp)
    {
        _writer.Write(timestamp.Ticks);
        _writer.Write(timestamp.Offset.Ticks);
    }

    private static PeriodicTransmitAuditEntry ReadEntry(BinaryReader reader)
    {
        var attemptNumber = reader.ReadInt64();
        var plannedAt = ReadTimestamp(reader);
        DateTimeOffset? submittedAt = reader.ReadBoolean()
            ? ReadTimestamp(reader)
            : null;
        var outcome = (PeriodicTransmitAuditOutcome)reader.ReadByte();
        var error = reader.ReadBoolean()
            ? new CanDeviceError(
                (CanDeviceErrorCode)reader.ReadInt32(),
                reader.ReadString(),
                reader.ReadString(),
                reader.ReadBoolean())
            : null;
        return new PeriodicTransmitAuditEntry(
            attemptNumber,
            plannedAt,
            submittedAt,
            outcome,
            error);
    }

    private static void SkipEntry(BinaryReader reader)
    {
        _ = reader.ReadInt64();
        SkipTimestamp(reader);
        if (reader.ReadBoolean())
        {
            SkipTimestamp(reader);
        }

        _ = reader.ReadByte();
        if (reader.ReadBoolean())
        {
            _ = reader.ReadInt32();
            _ = reader.ReadString();
            _ = reader.ReadString();
            _ = reader.ReadBoolean();
        }
    }

    private static DateTimeOffset ReadTimestamp(BinaryReader reader) =>
        new(reader.ReadInt64(), TimeSpan.FromTicks(reader.ReadInt64()));

    private static void SkipTimestamp(BinaryReader reader)
    {
        _ = reader.ReadInt64();
        _ = reader.ReadInt64();
    }
}
