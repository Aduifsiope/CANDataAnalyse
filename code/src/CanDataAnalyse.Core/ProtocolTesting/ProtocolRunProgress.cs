using System.Diagnostics;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.ProtocolTesting;

public enum ProtocolRunStage { PreparingInput, VerifyingInput, Replaying, Finalizing, Finished }

public sealed record ProtocolRunProgress(Guid RunId, ProtocolRunStage Stage, double? Percent,
    long ProcessedBytes, long TotalBytes, long ProcessedRecords, long AssertionCount, long TriggerAuditCount,
    ProtocolRunEndReason? EndReason = null, string? FailureCode = null, bool ObserverFailed = false);

// A UI timer reads the latest snapshot; no frame-by-frame Dispatcher notifications are required.
public sealed class ProtocolRunProgressState : IProgress<ProtocolRunProgress>
{
    private ProtocolRunProgress? latest;
    public ProtocolRunProgress? Latest => Volatile.Read(ref latest);
    public void Report(ProtocolRunProgress value) => Volatile.Write(ref latest, value);
}

internal sealed class ProtocolRunProgressReporter(Guid runId, IProgress<ProtocolRunProgress>? observer)
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private ProtocolRunProgress current = new(runId, ProtocolRunStage.PreparingInput, null, 0, 0, 0, 0, 0);
    private long lastMilliseconds = long.MinValue;
    private bool observerFailed;
    private long eventRecords;
    private long parserRecords;

    public void Stage(ProtocolRunStage stage)
    {
        if (stage is ProtocolRunStage.VerifyingInput or ProtocolRunStage.Replaying)
            eventRecords = parserRecords = 0;
        current = stage is ProtocolRunStage.VerifyingInput or ProtocolRunStage.Replaying
            ? current with { Stage = stage, Percent = null, ProcessedBytes = 0, TotalBytes = 0, ProcessedRecords = 0 }
            : current with { Stage = stage, Percent = null };
        Publish(true);
    }
    public IProgress<LogParseProgress> LogProgress => new ForwardProgress(value =>
    {
        parserRecords = Math.Max(parserRecords, value.ProcessedLines);
        current = current with { Percent = double.IsFinite(value.Percent) ? Math.Clamp(value.Percent, 0, 100) : null,
            ProcessedBytes = value.ProcessedBytes, TotalBytes = value.TotalBytes,
            ProcessedRecords = Math.Max(eventRecords, parserRecords) };
        Publish(false);
    });
    public void Record()
    {
        current = current with { ProcessedRecords = Math.Max(++eventRecords, parserRecords) };
        Publish(false);
    }
    public void Assertion()
    {
        current = current with { AssertionCount = current.AssertionCount + 1 };
        Publish(false);
    }
    public void Audit()
    {
        current = current with { TriggerAuditCount = current.TriggerAuditCount + 1 };
        Publish(false);
    }
    public void Finish(ProtocolRunSummary? summary, string? failureCode = null)
    {
        current = current with { Stage = ProtocolRunStage.Finished, EndReason = summary?.EndReason, FailureCode = failureCode,
            Percent = summary?.EndReason == ProtocolRunEndReason.Completed ? 100 : null };
        Publish(true);
    }
    private void Publish(bool force)
    {
        if (observer is null) return;
        var now = clock.ElapsedMilliseconds;
        if (!force && lastMilliseconds != long.MinValue && now - lastMilliseconds < 100) return;
        lastMilliseconds = now;
        try { observer.Report(current with { ObserverFailed = observerFailed }); }
        catch (Exception) { observerFailed = true; }
    }
    private sealed class ForwardProgress(Action<LogParseProgress> action) : IProgress<LogParseProgress>
    { public void Report(LogParseProgress value) => action(value); }
}
