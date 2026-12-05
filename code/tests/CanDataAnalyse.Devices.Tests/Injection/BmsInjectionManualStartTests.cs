using System.Collections.Concurrent;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionManualStartTests
{
    [Test]
    public void ManualStartHasThePublicSingleUseControlContract()
    {
        var type = typeof(BmsInjectionSuiteRunner).Assembly.GetType("CanDataAnalyse.Devices.Injection.BmsInjectionManualStart");
        Assert.That(type, Is.Not.Null, "The manual start control must be publicly available to WPF.");
        Assert.That(type!.IsPublic, Is.True);
        Assert.That(type.GetProperty("IsReady")?.PropertyType, Is.EqualTo(typeof(bool)));
        Assert.That(type.GetProperty("IsReady")?.SetMethod, Is.Null);
        Assert.That(type.GetMethod("RequestStart", Type.EmptyTypes)?.ReturnType, Is.EqualTo(typeof(bool)));
    }

    [Test]
    public async Task WaitingRetainsTheRuntimeAndPreparationWithoutSavingOrArmingResponse()
    {
        var item = Item(); var runtime = new Runtime(item); var control = new BmsInjectionManualStart();
        var progress = new BmsInjectionSuiteProgressState();
        var saved = new List<BmsInjectionItemExecution>();
        using var stop = new CancellationTokenSource();
        Assert.That(control.IsReady, Is.False);
        Assert.That(control.RequestStart(), Is.False, "An early click must not be queued.");
        var created = 0;
        var run = BmsInjectionSuiteSequencer.RunAsync([item], (_, _) =>
        {
            created++;
            return ValueTask.FromResult<IBmsInjectionItemRuntime>(runtime);
        }, value => { saved.Add(value); return ValueTask.CompletedTask; }, stop.Token, progress, control);
        try
        {
            await Until(() => control.IsReady);
            var waiting = progress.Latest!;
            var checks = runtime.HealthChecks;
            await Until(() => runtime.HealthChecks >= checks + 3);
            Assert.That(waiting.Stage, Is.EqualTo(BmsInjectionRunStage.WaitingForStart));
            Assert.That(waiting.TestId, Is.EqualTo(item.Definition.Id));
            Assert.That(waiting.StepId, Is.Null);
            Assert.That(waiting.CompletedTests, Is.Zero);
            Assert.That(waiting.CompletedItems, Is.Empty);
            Assert.That(waiting.Response, Is.Null);
            Assert.That(waiting.Steps.Count, Is.EqualTo(2));
            Assert.That(waiting.Steps.All(s => s.IsPreparation), Is.True);
            Assert.That(runtime.Calls, Is.EqualTo(new[] { "prep1", "prep2", "conditions" }));
            Assert.That(saved, Is.Empty);
            Assert.That(run.IsCompleted, Is.False);
            Assert.That(control.RequestStart(), Is.True);
            Assert.That(control.IsReady, Is.False);
            Assert.That(control.RequestStart(), Is.False);
            var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
            Assert.That(created, Is.EqualTo(1));
            Assert.That(runtime.Calls, Is.EqualTo(new[] { "prep1", "prep2", "conditions", "arm", "step1",
                "confirm", "interval", "step2", "response", "dispose" }));
            Assert.That(saved.Single(), Is.SameAs(result.Tests.Single()));
            Assert.That(saved.Single().Steps.Count, Is.EqualTo(4));
            Assert.That(saved.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
            Assert.That(waiting.Steps.Count, Is.EqualTo(2), "The waiting snapshot stays frozen.");
            Assert.That(control.RequestStart(), Is.False);
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StopOrContextFaultWhileWaitingClosesWithoutFormalOrImplicitRecovery(bool contextFault)
    {
        var item = Item(); var runtime = new Runtime(item); var control = new BmsInjectionManualStart();
        var saved = new List<BmsInjectionItemExecution>();
        using var stop = new CancellationTokenSource();
        var run = Run([item], runtime, control, stop.Token, saved);
        try
        {
            await Until(() => control.IsReady);
            if (contextFault) runtime.Healthy = false; else stop.Cancel();
            var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(result.End, Is.EqualTo(contextFault ? BmsInjectionSuiteEnd.ObservationFailed : BmsInjectionSuiteEnd.Canceled));
            Assert.That(result.Tests.Single().Code, Is.EqualTo(contextFault ? "TEST_CONTEXT_FAULT" : "INJECTION_SUITE_STOPPED"));
            Assert.That(runtime.Calls, Is.EqualTo(new[] { "prep1", "prep2", "conditions", "dispose" }));
            Assert.That(saved.Single().Steps.Count, Is.EqualTo(2));
            Assert.That(saved.Single().Response, Is.Null);
            Assert.That(control.IsReady, Is.False);
            Assert.That(control.RequestStart(), Is.False);
            Assert.ThrowsAsync<InvalidOperationException>(async () => await Run([item], new(item), control));
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestCase("preparation")]
    [TestCase("conditions")]
    [TestCase("canceled")]
    public async Task FailureBeforeReadyNeverEnablesStartAndStillConsumesTheControl(string failure)
    {
        var item = Item(); var runtime = new Runtime(item)
        { PreparationSucceeds = failure != "preparation", ConditionsSatisfied = failure != "conditions" };
        var control = new BmsInjectionManualStart();
        using var stop = new CancellationTokenSource();
        if (failure == "canceled") stop.Cancel();
        var result = await Run([item], runtime, control, stop.Token);
        Assert.That(result.End, Is.EqualTo(failure switch
        {
            "canceled" => BmsInjectionSuiteEnd.Canceled,
            "conditions" => BmsInjectionSuiteEnd.PreparationFailed,
            _ => BmsInjectionSuiteEnd.CommunicationFailed
        }));
        Assert.That(control.IsReady, Is.False);
        Assert.That(control.RequestStart(), Is.False);
        Assert.That(runtime.Calls, Does.Not.Contain("step1"));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await Run([item], new(item), control));
    }

    [TestCase(0)]
    [TestCase(2)]
    public void ManualModeRejectsOtherSelectionCountsBeforeRuntimeCreationOrSaving(int count)
    {
        var selected = Enumerable.Range(0, count).Select(_ => Item()).ToArray();
        var control = new BmsInjectionManualStart();
        var error = Assert.ThrowsAsync<ArgumentException>(async () => await BmsInjectionSuiteSequencer.RunAsync(selected,
            (_, _) => throw new AssertionException("No runtime may be created."),
            _ => throw new AssertionException("No item may be saved."), manualStart: control));
        Assert.That(error!.Message, Does.Contain("INJECTION_MANUAL_START_REQUIRES_SINGLE_TEST"));
        Assert.That(control.IsReady, Is.False);
    }

    [Test]
    public async Task ConcurrentStartRequestsHaveExactlyOneWinnerAndCompletedControlCannotRunAgain()
    {
        var item = Item(); var runtime = new Runtime(item); var control = new BmsInjectionManualStart();
        using var stop = new CancellationTokenSource();
        var run = Run([item], runtime, control, stop.Token);
        try
        {
            await Until(() => control.IsReady);
            Assert.ThrowsAsync<InvalidOperationException>(async () => await Run([item], new(item), control));
            var accepted = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(control.RequestStart)));
            Assert.That(accepted.Count(value => value), Is.EqualTo(1));
            Assert.That((await run.WaitAsync(TimeSpan.FromSeconds(5))).End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
            Assert.That(control.RequestStart(), Is.False);
            Assert.ThrowsAsync<InvalidOperationException>(async () => await Run([item], new(item), control));
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AStartClickCannotBypassCancellationOrContextFault(bool contextFault)
    {
        var item = Item(); var runtime = new Runtime(item); var control = new BmsInjectionManualStart();
        using var stop = new CancellationTokenSource();
        var run = Run([item], runtime, control, stop.Token);
        try
        {
            await Until(() => control.IsReady);
            if (contextFault) runtime.Healthy = false; else stop.Cancel();
            control.RequestStart();
            var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(result.End, Is.EqualTo(contextFault ? BmsInjectionSuiteEnd.ObservationFailed : BmsInjectionSuiteEnd.Canceled));
            Assert.That(runtime.Calls, Does.Not.Contain("step1"));
            Assert.That(control.RequestStart(), Is.False);
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    private static Task<BmsInjectionSuiteExecution> Run(PreparedBmsInjectionTest[] items, Runtime runtime,
        BmsInjectionManualStart control, CancellationToken token = default, List<BmsInjectionItemExecution>? saved = null)
        => BmsInjectionSuiteSequencer.RunAsync(items, (_, _) => ValueTask.FromResult<IBmsInjectionItemRuntime>(runtime),
            value => { saved?.Add(value); return ValueTask.CompletedTask; }, token, manualStart: control);

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }

    private static PreparedBmsInjectionTest Item()
    {
        PreparedBmsInjectionStep Step(decimal value, int delay = 0) => new(new()
        { ParameterId = 0x0101, Value = new() { PhysicalValue = value } },
            BmsInjectionRequest.Set(0x0101, value, 0), TimeSpan.FromMilliseconds(delay));
        var preparation = new[] { Step(3.6m), Step(3.7m) };
        var steps = new[] { Step(2m), Step(3.6m, 200) };
        return new(new() { Name = "manual", Preparation = preparation.Select(s => s.Definition).ToArray(),
            Steps = steps.Select(s => s.Definition).ToArray(), Response = new() { TriggerStepId = steps[0].Definition.Id } },
            preparation, steps, TimeSpan.FromMilliseconds(100));
    }

    private sealed class Runtime(PreparedBmsInjectionTest item) : IBmsInjectionItemRuntime
    {
        internal readonly ConcurrentQueue<string> Calls = new();
        internal volatile bool Healthy = true;
        internal bool PreparationSucceeds = true, ConditionsSatisfied = true;
        internal int HealthChecks;
        private bool confirmed;
        public BmsInjectionResponseSnapshot? CurrentResponse => confirmed
            ? new(item.Definition.Id, item.Definition.Response!.TriggerStepId, BmsInjectionResponseState.Passed, "TEST_PASSED") : null;
        public void EnsureHealthy()
        {
            Interlocked.Increment(ref HealthChecks);
            if (!Healthy) throw new BmsInjectionObservationException("TEST_CONTEXT_FAULT");
        }
        public ValueTask<bool> CheckPreparationAsync(CancellationToken token)
        { Calls.Enqueue("conditions"); return ValueTask.FromResult(ConditionsSatisfied); }
        public void ArmResponse() => Calls.Enqueue("arm");
        public void ConfirmResponse(BmsInjectionExecutionResult confirmation) { confirmed = true; Calls.Enqueue("confirm"); }
        public ValueTask WaitAfterReplyAsync(BmsInjectionReply previous, TimeSpan interval, CancellationToken token)
        { Calls.Enqueue("interval"); return ValueTask.CompletedTask; }
        public ValueTask<BmsInjectionExecutionResult> ExecuteAsync(PreparedBmsInjectionStep step, CancellationToken token)
        {
            var preparationIndex = item.Preparation.ToList().IndexOf(step);
            Calls.Enqueue(preparationIndex >= 0 ? "prep" + (preparationIndex + 1) : "step" + (item.Steps.ToList().IndexOf(step) + 1));
            var request = step.RequestTemplate;
            var frame = new OnlineCanFrame(Guid.NewGuid(), "virtual", "manual", 0, CanFrameDirection.Receive,
                DateTimeOffset.UnixEpoch, 100, 1000, "domain", 0, 1, 0.001, 1, 0, 1,
                CanFrame.CreateClassicDataFrame(0, BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended,
                    request.Frame.Data, 0, CanFrameDirection.Receive), 0);
            return ValueTask.FromResult(new BmsInjectionExecutionResult(
                preparationIndex >= 0 && !PreparationSucceeds ? BmsInjectionOutcome.Rejected : BmsInjectionOutcome.Confirmed,
                request, new HostTimeSample(DateTimeOffset.UnixEpoch, 90, 1), new(request, 0, frame)));
        }
        public ValueTask<BmsInjectionResponseSnapshot?> WaitResponseAsync(CancellationToken token)
        { Calls.Enqueue("response"); return ValueTask.FromResult(CurrentResponse); }
        public ValueTask DisposeAsync() { Calls.Enqueue("dispose"); return ValueTask.CompletedTask; }
    }
}
