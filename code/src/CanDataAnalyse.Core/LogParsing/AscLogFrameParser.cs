using System.Text;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class AscLogFrameParser : ILogFrameParser, ILogEventParser
{
    public async Task<LogParseSummary> ParseAsync(
        LogParseRequest request,
        Func<CanFrame, CancellationToken, ValueTask> frameConsumer,
        IProgress<LogParseProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ValidateArguments(request, frameConsumer);
        return await ParseCoreAsync(request, (result, _, _, token) => result.Frame is { } frame
            ? frameConsumer(frame, token) : ValueTask.CompletedTask, false, progress, cancellationToken).ConfigureAwait(false);
    }

    public async Task<LogParseSummary> ParseEventsAsync(LogParseRequest request,
        Func<LogRecordEvent, CancellationToken, ValueTask> eventConsumer,
        IProgress<LogParseProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FilePath);
        ArgumentNullException.ThrowIfNull(eventConsumer);
        var fullPath = Path.GetFullPath(request.FilePath);
        return await ParseCoreAsync(request, (result, line, number, token) => eventConsumer(new(
            new(fullPath, number, number, number, line), result.Kind, result.Frame,
            result.SourceTimestampSeconds, result.SourceTimestampText, result.EvidenceIssueCode), token),
            true, progress, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<LogParseSummary> ParseCoreAsync(LogParseRequest request,
        Func<IncrementalLogLineParseResult, string, long, CancellationToken, ValueTask> consumer,
        bool captureEvidence, IProgress<LogParseProgress>? progress, CancellationToken cancellationToken)
    {

        var encoding = new UTF8Encoding(false, true);
        AscIncrementalLogLineParser lineParser;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            lineParser = new AscIncrementalLogLineParser(
                captureEvidence ? null : LogTimestampResolver.ForAsc(request.FilePath, encoding, cancellationToken), captureEvidence);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new AscIncrementalLogLineParser().BuildSummary(LogParseStatus.Canceled);
        }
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
                await consumer(result, line, lineParser.TotalLines, cancellationToken).ConfigureAwait(false);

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
