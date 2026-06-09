using System.Globalization;
using System.Text;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class AscLogFrameParser : ILogFrameParser
{
    public async Task<LogParseSummary> ParseAsync(
        LogParseRequest request,
        Func<CanFrame, CancellationToken, ValueTask> frameConsumer,
        IProgress<LogParseProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ValidateArguments(request, frameConsumer);

        var accumulator = new LogParseAccumulator();
        await using var stream = new FileStream(
            request.FilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(
            stream,
            new UTF8Encoding(false, true),
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 64 * 1024,
            leaveOpen: true);
        var reporter = new LogProgressReporter(progress, stream.Length);
        reporter.Report(0, 0, force: true);

        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                accumulator.CountLine();
                await ParseLineAsync(line, accumulator, frameConsumer, cancellationToken);
                reporter.Report(stream.Position, accumulator.TotalLines);
            }

            reporter.Report(stream.Length, accumulator.TotalLines, force: true);
            return accumulator.Build(LogParseStatus.Completed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            reporter.Report(stream.Position, accumulator.TotalLines, force: true);
            return accumulator.Build(LogParseStatus.Canceled);
        }
    }

    private static async ValueTask ParseLineAsync(
        string line,
        LogParseAccumulator accumulator,
        Func<CanFrame, CancellationToken, ValueTask> frameConsumer,
        CancellationToken cancellationToken)
    {
        var frame = ParseLine(line, accumulator);
        if (frame is not null)
        {
            await frameConsumer(frame, cancellationToken);
        }
    }

    private static CanFrame? ParseLine(
        string line,
        LogParseAccumulator accumulator)
    {
        var trimmed = line.AsSpan().Trim();
        if (trimmed.Length == 0 ||
            trimmed.StartsWith("date ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("base ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.StartsWith("Begin Triggerblock", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("End TriggerBlock", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains(" CANFD ", StringComparison.OrdinalIgnoreCase))
        {
            accumulator.CountIgnoredLine();
            return null;
        }

        Span<Range> tokenRanges = stackalloc Range[20];
        var tokenCount = SplitWhitespace(
            trimmed,
            tokenRanges,
            out var containsErrorFrame);
        if (containsErrorFrame)
        {
            accumulator.CountErrorFrame();
            return null;
        }

        if (tokenCount < 5)
        {
            if (LooksLikeTruncatedFrame(trimmed, tokenRanges, tokenCount))
            {
                accumulator.CountErrorLine();
            }
            else
            {
                accumulator.CountIgnoredLine();
            }

            return null;
        }

        if (!double.TryParse(
                GetToken(trimmed, tokenRanges, 0),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var timestamp) ||
            !double.IsFinite(timestamp))
        {
            if (LooksLikeFrame(trimmed, tokenRanges, tokenCount))
            {
                accumulator.CountErrorLine();
            }
            else
            {
                accumulator.CountIgnoredLine();
            }

            return null;
        }

        try
        {
            if (!int.TryParse(
                    GetToken(trimmed, tokenRanges, 1),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var channel) ||
                channel < 1 ||
                !IsDirection(GetToken(trimmed, tokenRanges, 3)))
            {
                accumulator.CountErrorLine();
                return null;
            }

            var id = ParseId(
                GetToken(trimmed, tokenRanges, 2),
                out var format,
                out var inferred);
            var frameKind = GetToken(trimmed, tokenRanges, 4);
            if (tokenCount < 6 ||
                !int.TryParse(
                    GetToken(trimmed, tokenRanges, 5),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var dlc) ||
                dlc is < 0 or > 8)
            {
                accumulator.CountErrorLine();
                return null;
            }

            if (frameKind.Equals("r", StringComparison.OrdinalIgnoreCase))
            {
                if (tokenCount != 6)
                {
                    accumulator.CountErrorLine();
                    return null;
                }

                if (inferred)
                {
                    accumulator.CountInferredFrameFormat();
                }

                accumulator.CountRemoteFrame();
                return null;
            }

            if (!frameKind.Equals("d", StringComparison.OrdinalIgnoreCase))
            {
                accumulator.CountErrorLine();
                return null;
            }

            if (tokenCount != 6 + dlc)
            {
                accumulator.CountErrorLine();
                return null;
            }

            var data = new byte[dlc];
            for (var index = 0; index < dlc; index++)
            {
                var dataToken = GetToken(trimmed, tokenRanges, index + 6);
                if (dataToken.Length != 2 ||
                    !byte.TryParse(
                        dataToken,
                        NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture,
                        out data[index]))
                {
                    accumulator.CountErrorLine();
                    return null;
                }
            }

            if (inferred)
            {
                accumulator.CountInferredFrameFormat();
            }

            var relativeTimestamp = accumulator.AddDataFrame(timestamp);
            return CanFrame.CreateDataFrame(relativeTimestamp, id, format, data);
        }
        catch (FormatException)
        {
            accumulator.CountErrorLine();
            return null;
        }
    }

    private static bool LooksLikeFrame(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> tokenRanges,
        int tokenCount) =>
        tokenCount >= 5 &&
        int.TryParse(
            GetToken(line, tokenRanges, 1),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var channel) &&
        channel >= 1 &&
        IsDirection(GetToken(line, tokenRanges, 3)) &&
        (GetToken(line, tokenRanges, 4).Equals("d", StringComparison.OrdinalIgnoreCase) ||
         GetToken(line, tokenRanges, 4).Equals("r", StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeTruncatedFrame(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> tokenRanges,
        int tokenCount) =>
        tokenCount >= 4 &&
        double.TryParse(
            GetToken(line, tokenRanges, 0),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out _) &&
        int.TryParse(
            GetToken(line, tokenRanges, 1),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var channel) &&
        channel >= 1 &&
        IsPotentialCanId(GetToken(line, tokenRanges, 2)) &&
        IsDirection(GetToken(line, tokenRanges, 3));

    private static bool IsDirection(ReadOnlySpan<char> value) =>
        value.Equals("Rx", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("Tx", StringComparison.OrdinalIgnoreCase);

    private static bool IsPotentialCanId(ReadOnlySpan<char> value)
    {
        var normalized = value.EndsWith("x", StringComparison.OrdinalIgnoreCase)
            ? value[..^1]
            : value;
        return uint.TryParse(
            normalized,
            NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture,
            out var id) &&
            id <= 0x1FFFFFFF;
    }

    private static uint ParseId(
        ReadOnlySpan<char> value,
        out CanFrameFormat format,
        out bool inferred)
    {
        var normalized = value;
        var explicitlyExtended = normalized.EndsWith(
            "x",
            StringComparison.OrdinalIgnoreCase);
        if (explicitlyExtended)
        {
            normalized = normalized[..^1];
        }

        if (!uint.TryParse(normalized, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ||
            id > 0x1FFFFFFF)
        {
            throw new FormatException("ASC CAN ID 无效。");
        }

        format = explicitlyExtended || id > 0x7FF
            ? CanFrameFormat.Extended
            : CanFrameFormat.Standard;
        inferred = !explicitlyExtended && id > 0x7FF;
        return id;
    }

    private static int SplitWhitespace(
        ReadOnlySpan<char> line,
        Span<Range> tokenRanges,
        out bool containsErrorFrame)
    {
        var count = 0;
        var index = 0;
        containsErrorFrame = false;
        while (index < line.Length)
        {
            while (index < line.Length && char.IsWhiteSpace(line[index]))
            {
                index++;
            }

            if (index >= line.Length)
            {
                break;
            }

            var start = index;
            while (index < line.Length && !char.IsWhiteSpace(line[index]))
            {
                index++;
            }

            if (line[start..index].Equals(
                    "ErrorFrame",
                    StringComparison.OrdinalIgnoreCase))
            {
                containsErrorFrame = true;
            }

            if (count < tokenRanges.Length)
            {
                tokenRanges[count] = start..index;
            }

            count++;
        }

        return count;
    }

    private static ReadOnlySpan<char> GetToken(
        ReadOnlySpan<char> line,
        ReadOnlySpan<Range> tokenRanges,
        int index) =>
        line[tokenRanges[index]];

    private static void ValidateArguments(
        LogParseRequest request,
        Func<CanFrame, CancellationToken, ValueTask> frameConsumer)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FilePath);
        ArgumentNullException.ThrowIfNull(frameConsumer);
    }
}
