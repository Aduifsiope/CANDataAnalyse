namespace CanDataAnalyse.App.Workspace;

public sealed record LogFollowOptions(
    TimeSpan PollInterval,
    TimeSpan? FollowWindow)
{
    public static LogFollowOptions Default { get; } =
        new(TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(60));
}
