using System.IO;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.App.Workspace;

public sealed class LogFollowController
{
    private readonly Func<CancellationToken, Task<LogTailReadResult>> _readOnce;
    private readonly CancellationTokenSource _cancellation = new();
    private int _isPolling;

    public LogFollowController(Func<CancellationToken, Task<LogTailReadResult>> readOnce)
    {
        _readOnce = readOnce ?? throw new ArgumentNullException(nameof(readOnce));
    }

    public LogFollowStatus Status { get; private set; } = LogFollowStatus.Following;

    public bool HasReadData { get; private set; }

    public async Task<LogFollowPollResult> PollOnceAsync()
    {
        if (Status == LogFollowStatus.Paused)
        {
            return new LogFollowPollResult(null, SkippedBecausePaused: true);
        }

        if (Status == LogFollowStatus.Stopped || Status == LogFollowStatus.Canceled)
        {
            return new LogFollowPollResult(null, SkippedBecausePaused: true);
        }

        if (Interlocked.Exchange(ref _isPolling, 1) == 1)
        {
            return new LogFollowPollResult(null, SkippedBecauseBusy: true);
        }

        try
        {
            Status = LogFollowStatus.Following;
            var result = await _readOnce(_cancellation.Token);
            HasReadData |= result.Lines.Count > 0;
            Status = result.IsTruncated
                ? LogFollowStatus.Faulted
                : result.Lines.Count == 0
                    ? LogFollowStatus.WaitingForData
                    : LogFollowStatus.Following;
            return new LogFollowPollResult(result);
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
        {
            if (Status != LogFollowStatus.Stopped)
            {
                Status = LogFollowStatus.Canceled;
            }

            return new LogFollowPollResult(null);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            Status = LogFollowStatus.WaitingForData;
            return new LogFollowPollResult(new LogTailReadResult(
                Array.Empty<string>(),
                Position: 0,
                Message: LocalizationRuntime.GetStringOrFallback(
                    "Follow.FileTemporarilyUnavailable",
                    "日志文件暂时不可读，等待下一轮重试。")));
        }
        finally
        {
            Interlocked.Exchange(ref _isPolling, 0);
        }
    }

    public void Pause()
    {
        if (Status is not LogFollowStatus.Stopped and not LogFollowStatus.Canceled)
        {
            Status = LogFollowStatus.Paused;
        }
    }

    public void Resume()
    {
        if (Status == LogFollowStatus.Paused)
        {
            Status = LogFollowStatus.Following;
        }
    }

    public void Stop()
    {
        _cancellation.Cancel();
        Status = LogFollowStatus.Stopped;
    }
}
