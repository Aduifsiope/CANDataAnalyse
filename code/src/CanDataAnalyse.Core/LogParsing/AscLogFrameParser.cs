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
        var trimmed = line.Trim();
        if (trimmed.Length == 0 ||
            trimmed.StartsWith("date ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("base ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.StartsWith("Begin Triggerblock", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("End TriggerBlock", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains(" CANFD ", StringComparison.OrdinalIgnoreCase))
        {
            accumulator.CountIgnoredLine();
            return;
        }

        var tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Any(token => token.Equals("ErrorFrame", StringComparison.OrdinalIgnoreCase)))
        {
            accumulator.CountErrorFrame();
            return;
        }

        if (tokens.Length < 5)
        {
            if (LooksLikeTruncatedFrame(tokens))
            {
                accumulator.CountErrorLine();
            }
            else
            {
                accumulator.CountIgnoredLine();
            }

            return;
        }

        if (!double.TryParse(tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var timestamp) ||
            !double.IsFinite(timestamp))
        {
            if (LooksLikeFrame(tokens))
            {
                accumulator.CountErrorLine();
            }
            else
            {
                accumulator.CountIgnoredLine();
            }

            return;
        }

        CanFrame? frame = null;
        try
        {
            if (!int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var channel) ||
                channel < 1 ||
                !IsDirection(tokens[3]))
            {
                accumulator.CountErrorLine();
                return;
            }

            var id = ParseId(tokens[2], out var format, out var inferred);
            var frameKind = tokens[4];
            if (tokens.Length < 6 ||
                !int.TryParse(tokens[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var dlc) ||
                dlc is < 0 or > 8)
            {
                accumulator.CountErrorLine();
                return;
            }

            if (frameKind.Equals("r", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length != 6)
                {
                    accumulator.CountErrorLine();
                    return;
                }

                if (inferred)
                {
                    accumulator.CountInferredFrameFormat();
                }

                accumulator.CountRemoteFrame();
                return;
            }

            if (!frameKind.Equals("d", StringComparison.OrdinalIgnoreCase))
            {
                accumulator.CountErrorLine();
                return;
            }

            if (tokens.Length != 6 + dlc)
            {
                accumulator.CountErrorLine();
                return;
            }

            var data = new byte[dlc];
            for (var index = 0; index < dlc; index++)
            {
                if (tokens[index + 6].Length != 2 ||
                    !byte.TryParse(
                        tokens[index + 6],
                        NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture,
                        out data[index]))
                {
                    accumulator.CountErrorLine();
                    return;
                }
            }

            if (inferred)
            {
                accumulator.CountInferredFrameFormat();
            }

            var relativeTimestamp = accumulator.AddDataFrame(timestamp);
            frame = CanFrame.CreateDataFrame(relativeTimestamp, id, format, data);
        }
        catch (FormatException)
        {
            accumulator.CountErrorLine();
            return;
        }

        if (frame is not null)
        {
            await frameConsumer(frame, cancellationToken);
        }
    }

    private static bool LooksLikeFrame(IReadOnlyList<string> tokens) =>
        tokens.Count >= 5 &&
        int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var channel) &&
        channel >= 1 &&
        IsDirection(tokens[3]) &&
        (tokens[4].Equals("d", StringComparison.OrdinalIgnoreCase) ||
         tokens[4].Equals("r", StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeTruncatedFrame(IReadOnlyList<string> tokens) =>
        tokens.Count >= 4 &&
        double.TryParse(tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _) &&
        int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var channel) &&
        channel >= 1 &&
        IsPotentialCanId(tokens[2]) &&
        IsDirection(tokens[3]);

    private static bool IsDirection(string value) =>
        value.Equals("Rx", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("Tx", StringComparison.OrdinalIgnoreCase);

    private static bool IsPotentialCanId(string value)
    {
        var normalized = value.EndsWith('x') || value.EndsWith('X')
            ? value[..^1]
            : value;
        return uint.TryParse(
            normalized,
            NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture,
            out var id) &&
            id <= 0x1FFFFFFF;
    }

    private static uint ParseId(string value, out CanFrameFormat format, out bool inferred)
    {
        var normalized = value;
        var explicitlyExtended = normalized.EndsWith('x') || normalized.EndsWith('X');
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

    private static void ValidateArguments(
        LogParseRequest request,
        Func<CanFrame, CancellationToken, ValueTask> frameConsumer)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FilePath);
        ArgumentNullException.ThrowIfNull(frameConsumer);
    }
}
