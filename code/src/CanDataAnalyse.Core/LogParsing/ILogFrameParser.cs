using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

public interface ILogFrameParser
{
    Task<LogParseSummary> ParseAsync(
        LogParseRequest request,
        Func<CanFrame, CancellationToken, ValueTask> frameConsumer,
        IProgress<LogParseProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
