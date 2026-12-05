using System.Text;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class LogTailReader
{
    public const int MaximumBatchBytes = 64 * 1024;
    public const int MaximumPendingLineBytes = 1024 * 1024;
    private readonly string _filePath;
    private readonly Encoding _encoding;
    private byte[] _pendingBytes = Array.Empty<byte>();
    private bool _trimPreambleOnNextRead;

    public LogTailReader(
        string filePath,
        Encoding encoding,
        long startPosition = 0,
        string pendingText = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(encoding);
        ArgumentNullException.ThrowIfNull(pendingText);
        if (startPosition < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startPosition));
        }

        _filePath = filePath;
        _encoding = encoding;
        Position = startPosition;
        _pendingBytes = pendingText.Length == 0
            ? Array.Empty<byte>()
            : encoding.GetBytes(pendingText);
        _trimPreambleOnNextRead = startPosition == 0 && _pendingBytes.Length == 0;
    }

    public LogTailReader(
        string filePath,
        Encoding encoding,
        long startPosition,
        IReadOnlyList<byte> pendingBytes)
        : this(filePath, encoding, startPosition)
    {
        ArgumentNullException.ThrowIfNull(pendingBytes);
        _pendingBytes = pendingBytes.ToArray();
        _trimPreambleOnNextRead = startPosition == 0 && _pendingBytes.Length == 0;
    }

    public long Position { get; private set; }

    public string PendingText
    {
        get
        {
            try
            {
                return Decode(_pendingBytes);
            }
            catch (DecoderFallbackException)
            {
                return string.Empty;
            }
        }
    }

    public IReadOnlyList<byte> PendingBytes => Array.AsReadOnly(_pendingBytes);

    public async Task<LogTailReadResult> ReadNewLinesAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var stream = new FileStream(
                _filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            if (stream.Length < Position)
            {
                _pendingBytes = Array.Empty<byte>();
                return new LogTailReadResult(
                    Array.Empty<string>(),
                    Position,
                    IsTruncated: true,
                    Message: "日志文件可能已被替换或覆盖，需要重新开始跟随。");
            }

            if (stream.Length == Position)
            {
                return new LogTailReadResult(Array.Empty<string>(), Position);
            }

            stream.Seek(Position, SeekOrigin.Begin);
            var appended = new byte[(int)Math.Min(MaximumBatchBytes, stream.Length - Position)];
            var count = await stream.ReadAsync(appended, cancellationToken);
            if (count != appended.Length) Array.Resize(ref appended, count);

            if (appended.Length == 0)
            {
                return new LogTailReadResult(Array.Empty<string>(), Position);
            }

            var result = DecodeCompleteLines(appended);
            Position = stream.Position;
            return result with { Position = Position };
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return new LogTailReadResult(
                Array.Empty<string>(),
                Position,
                Message: "日志文件暂时不可读，等待下一轮重试。");
        }
    }

    private LogTailReadResult DecodeCompleteLines(byte[] appended)
    {
        var bytes = Combine(_pendingBytes, appended);
        var lineStart = 0;
        if (_trimPreambleOnNextRead)
        {
            var preamble = _encoding.GetPreamble();
            if (bytes.Length < preamble.Length && preamble.AsSpan(0, bytes.Length).SequenceEqual(bytes))
            {
                _pendingBytes = bytes;
                return new LogTailReadResult(Array.Empty<string>(), Position);
            }
            if (preamble.Length > 0 && StartsWith(bytes, preamble))
            {
                lineStart = preamble.Length;
            }
        }

        var lines = new List<string>();
        var newline = _encoding.GetBytes("\n");
        var carriageReturn = _encoding.GetBytes("\r");
        var unit = newline.Length;
        for (var index = lineStart; index + unit <= bytes.Length; index += unit)
        {
            var isCr = bytes.AsSpan(index, unit).SequenceEqual(carriageReturn);
            if (!isCr && !bytes.AsSpan(index, unit).SequenceEqual(newline))
            {
                continue;
            }

            // Keep a trailing CR until the next read can distinguish CR from CRLF.
            if (isCr && index + 2 * unit > bytes.Length) break;
            if (index - lineStart > MaximumPendingLineBytes)
                throw new FormatException("日志单行超过 1 MiB，无法继续跟随。");

            lines.Add(Decode(bytes.AsSpan(lineStart, index - lineStart)));
            if (isCr && bytes.AsSpan(index + unit, unit).SequenceEqual(newline))
            {
                index += unit;
            }

            lineStart = index + unit;
        }

        if (bytes.Length - lineStart > MaximumPendingLineBytes)
            throw new FormatException("日志单行超过 1 MiB，无法继续跟随。");
        _trimPreambleOnNextRead = false;
        _pendingBytes = lineStart >= bytes.Length
            ? Array.Empty<byte>()
            : bytes[lineStart..];

        return new LogTailReadResult(lines, Position);
    }

    private string Decode(ReadOnlySpan<byte> bytes) =>
        bytes.Length == 0 ? string.Empty : _encoding.GetString(bytes);

    private static byte[] Combine(byte[] left, byte[] right)
    {
        if (left.Length == 0)
        {
            return right;
        }

        var result = new byte[left.Length + right.Length];
        Buffer.BlockCopy(left, 0, result, 0, left.Length);
        Buffer.BlockCopy(right, 0, result, left.Length, right.Length);
        return result;
    }

    private static bool StartsWith(byte[] bytes, byte[] prefix)
    {
        if (bytes.Length < prefix.Length)
        {
            return false;
        }

        for (var index = 0; index < prefix.Length; index++)
        {
            if (bytes[index] != prefix[index])
            {
                return false;
            }
        }

        return true;
    }
}
