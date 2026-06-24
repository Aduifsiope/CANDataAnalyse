namespace CanDataAnalyse.Core.LogParsing;

public enum LogFollowStatus
{
    Stopped,
    InitialLoading,
    Following,
    Paused,
    WaitingForData,
    Canceled,
    Faulted
}
