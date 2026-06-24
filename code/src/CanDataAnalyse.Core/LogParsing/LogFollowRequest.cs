using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.LogParsing;

public sealed record LogFollowRequest
{
    public LogFollowRequest(
        string filePath,
        CsvTemplate? csvTemplate,
        TimeSpan pollInterval,
        TimeSpan? followWindow)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (pollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval));
        }

        FilePath = filePath;
        CsvTemplate = csvTemplate;
        PollInterval = pollInterval;
        FollowWindow = followWindow;
    }

    public string FilePath { get; }

    public CsvTemplate? CsvTemplate { get; }

    public TimeSpan PollInterval { get; }

    public TimeSpan? FollowWindow { get; }
}
