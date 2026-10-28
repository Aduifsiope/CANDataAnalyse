using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class CsvLogFrameParser : ILogFrameParser, ILogEventParser
{
    public async Task<LogParseSummary> ParseAsync(
        LogParseRequest request,
        Func<CanFrame, CancellationToken, ValueTask> frameConsumer,
        IProgress<LogParseProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frameConsumer);
        return await ParseCoreAsync(request, (result, _, _, _, _, token) => result.Frame is { } frame
            ? frameConsumer(frame, token) : ValueTask.CompletedTask, false, progress, cancellationToken).ConfigureAwait(false);
    }

    public async Task<LogParseSummary> ParseEventsAsync(LogParseRequest request,
        Func<LogRecordEvent, CancellationToken, ValueTask> eventConsumer,
        IProgress<LogParseProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(eventConsumer);
        var fullPath = Path.GetFullPath(request.FilePath);
        return await ParseCoreAsync(request, (result, line, record, first, last, token) => eventConsumer(new(
            new(fullPath, record, first, last, line), result.Kind, result.Frame,
            result.SourceTimestampSeconds, result.SourceTimestampText, result.EvidenceIssueCode), token),
            true, progress, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<LogParseSummary> ParseCoreAsync(LogParseRequest request,
        Func<IncrementalLogLineParseResult, string, long, long, long, CancellationToken, ValueTask> consumer,
        bool captureEvidence, IProgress<LogParseProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FilePath);
        if (request.CsvTemplate is null)
        {
            throw new ArgumentException("解析 CSV 日志必须提供 CSV 模板。", nameof(request));
        }

        var template = request.CsvTemplate;
        var encoding = new CsvEncodingDetector().Detect(request.FilePath).Encoding;
        CsvTimestampHeaderUnitInspector.EnsureFileCompatible(
            request.FilePath,
            template,
            encoding,
            cancellationToken);
        var timestampResolver = captureEvidence ? null : LogTimestampResolver.ForCsv(
            request.FilePath,
            template,
            encoding);
        var lineParser = new CsvIncrementalLogLineParser(template, timestampResolver, captureEvidence);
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
            long recordNumber = 0;
            long physicalLine = 0;
            while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var first = ++physicalLine;
                if (captureEvidence && line.Length > 1024 * 1024)
                    throw new InvalidDataException("CSV_RECORD_RESOURCE_LIMIT");
                if (captureEvidence && !CsvRecordReader.TryParse(line, template.Delimiter[0], out _, out _))
                {
                    var record = new System.Text.StringBuilder(line);
                    while (!CsvRecordReader.TryParse(record.ToString(), template.Delimiter[0], out _, out _))
                    {
                        if (record.Length > 1024 * 1024)
                            throw new InvalidDataException("CSV_RECORD_RESOURCE_LIMIT");
                        var continuation = await reader.ReadLineAsync(cancellationToken);
                        if (continuation is null) break;
                        physicalLine++;
                        record.Append('\n').Append(continuation);
                    }
                    line = record.ToString();
                    if (line.Length > 1024 * 1024)
                        throw new InvalidDataException("CSV_RECORD_RESOURCE_LIMIT");
                }
                var result = lineParser.ParseRecord(line, checked((int)(physicalLine - first + 1)));
                await consumer(result, line, ++recordNumber, first, physicalLine, cancellationToken).ConfigureAwait(false);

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
}
