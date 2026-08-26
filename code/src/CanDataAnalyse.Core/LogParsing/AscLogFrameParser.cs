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

        var encoding = new UTF8Encoding(false, true);
        var lineParser = new AscIncrementalLogLineParser(
            LogTimestampResolver.ForAsc(request.FilePath, encoding));
        await using var stream = new FileStream(
            request.FilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(
            stream,
            encoding,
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
                var result = lineParser.ParseLine(line);
                if (result.Frame is not null)
                {
                    await frameConsumer(result.Frame, cancellationToken);
                }

                reporter.Report(stream.Position, lineParser.TotalLines);
            }

            var summary = lineParser.BuildSummary(LogParseStatus.Completed);
            reporter.Report(stream.Length, summary.TotalLines, force: true);
            return summary;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var summary = lineParser.BuildSummary(LogParseStatus.Canceled);
            reporter.Report(stream.Position, summary.TotalLines, force: true);
            return summary;
        }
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
