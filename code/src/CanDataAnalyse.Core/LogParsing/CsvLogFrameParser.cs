using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class CsvLogFrameParser : ILogFrameParser
{
    public async Task<LogParseSummary> ParseAsync(
        LogParseRequest request,
        Func<CanFrame, CancellationToken, ValueTask> frameConsumer,
        IProgress<LogParseProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FilePath);
        ArgumentNullException.ThrowIfNull(frameConsumer);
        if (request.CsvTemplate is null)
        {
            throw new ArgumentException("解析 CSV 日志必须提供 CSV 模板。", nameof(request));
        }

        var template = request.CsvTemplate;
        template.Validate();
        var accumulator = new LogParseAccumulator();
        await using var stream = new FileStream(
            request.FilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var encoding = CsvFrameRowParser.ResolveEncoding(template.Encoding);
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
            for (var headerIndex = 0; headerIndex < template.HeaderRowCount; headerIndex++)
            {
                var headerLine = await reader.ReadLineAsync(cancellationToken);
                if (headerLine is null)
                {
                    break;
                }

                accumulator.CountLine();
                accumulator.CountIgnoredLine();
            }

            string? line;
            while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                accumulator.CountLine();
                CanFrame? frame = null;
                try
                {
                    var parsed = CsvFrameRowParser.Parse(line, template);
                    if (parsed.InferredFrameFormat)
                    {
                        accumulator.CountInferredFrameFormat();
                    }

                    if (parsed.Kind == CanFrameKind.Remote)
                    {
                        accumulator.CountRemoteFrame();
                    }
                    else if (parsed.Kind == CanFrameKind.Error)
                    {
                        accumulator.CountErrorFrame();
                    }
                    else
                    {
                        var relativeTimestamp = accumulator.AddDataFrame(parsed.TimestampSeconds);
                        frame = CanFrame.CreateDataFrame(
                            relativeTimestamp,
                            parsed.Id,
                            parsed.Format,
                            parsed.Data);
                    }
                }
                catch (CsvRowParseException)
                {
                    accumulator.CountErrorLine();
                }

                if (frame is not null)
                {
                    await frameConsumer(frame, cancellationToken);
                }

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
}
