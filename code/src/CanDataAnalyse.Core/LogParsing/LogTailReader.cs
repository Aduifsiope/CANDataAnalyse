using System.Text;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class LogTailReader
{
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
            await using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, cancellationToken);
            var appended = memory.ToArray();
            Position = stream.Position;

            if (appended.Length == 0)
            {
                return new LogTailReadResult(Array.Empty<string>(), Position);
            }

            return DecodeCompleteLines(appended);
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
            _trimPreambleOnNextRead = false;
            var preamble = _encoding.GetPreamble();
            if (preamble.Length > 0 && StartsWith(bytes, preamble))
            {
                lineStart = preamble.Length;
            }
        }

        var lines = new List<string>();
        for (var index = lineStart; index < bytes.Length; index++)
        {
            if (bytes[index] is not ((byte)'\n') and not ((byte)'\r'))
            {
                continue;
            }

            lines.Add(Decode(bytes.AsSpan(lineStart, index - lineStart)));
            if (bytes[index] == (byte)'\r' &&
                index + 1 < bytes.Length &&
                bytes[index + 1] == (byte)'\n')
            {
                index++;
            }

            lineStart = index + 1;
        }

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
