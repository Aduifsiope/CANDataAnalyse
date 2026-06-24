using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.App.Workspace;

public sealed record LogFollowPollResult(
    LogTailReadResult? ReadResult,
    bool SkippedBecauseBusy = false,
    bool SkippedBecausePaused = false);
