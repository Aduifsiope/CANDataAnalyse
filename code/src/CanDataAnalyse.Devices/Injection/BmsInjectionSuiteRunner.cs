using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Injection;

// Application boundary; runtime construction and the whole-suite send lease remain private.
public static class BmsInjectionSuiteRunner
{
    public static async Task<BmsInjectionSuiteExecution> RunAsync(BmsInjectionSuitePlan plan,
        OnlineCanSession session, BmsInjectionClient client, Func<string?> resourceError,
        Func<BmsInjectionItemExecution, ValueTask> saveResult, CancellationToken token = default,
        BmsInjectionSuiteProgressState? progress = null, BmsInjectionManualStart? manualStart = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(resourceError);
        ArgumentNullException.ThrowIfNull(saveResult);
        if (manualStart is not null && plan.Tests.Count != 1)
            throw new ArgumentException("INJECTION_MANUAL_START_REQUIRES_SINGLE_TEST", nameof(plan));
        progress?.Begin(plan.Tests.Count);
        try
        {
            if (token.IsCancellationRequested) return new(BmsInjectionSuiteEnd.Canceled, []);
            if (client.SessionId != session.SessionId) throw new ArgumentException("INJECTION_SOURCE_CHANGED");
            if (resourceError() is { } error) return new(BmsInjectionSuiteEnd.ObservationFailed, [], error);
            using var lease = client.TryAcquireRun();
            if (lease is null) return new(BmsInjectionSuiteEnd.CommunicationFailed, [], "INJECTION_CHANNEL_BUSY");
            using var transmission = client.ObserveTransmissionLifetime();
            var stopGate = new object();
            HostTimeSample? stoppedAt = null;
            HostTimeSample? ReadStopBoundary() { lock (stopGate) return stoppedAt; }
            using var callerStop = new CancellationTokenSource();
            using var captureStop = token.Register(() =>
            {
                // Publish one boundary before cancellation can start SDK cleanup or race the consumers.
                lock (stopGate) stoppedAt ??= session.HostClock.Capture();
                callerStop.Cancel();
            });
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(callerStop.Token, transmission.Token);
            string? Guard() => transmission.IsCancellationRequested ? "INJECTION_TRANSMISSION_STOPPED" : resourceError();
            var result = await BmsInjectionSuiteSequencer.RunAsync(plan.Tests, (test, _) =>
                ValueTask.FromResult<IBmsInjectionItemRuntime>(new BmsInjectionItemRuntime(plan, test.Definition.Id,
                    session, client, lease, Guard, progress: progress, stoppedAt: ReadStopBoundary)), saveResult, operation.Token, progress, manualStart).ConfigureAwait(false);
            return result.End == BmsInjectionSuiteEnd.Canceled && !token.IsCancellationRequested && transmission.IsCancellationRequested
                ? result with { End = BmsInjectionSuiteEnd.ObservationFailed, ErrorCode = "INJECTION_TRANSMISSION_STOPPED" } : result;
        }
        finally { progress?.SetStage(BmsInjectionRunStage.Finalizing); }
    }
}
