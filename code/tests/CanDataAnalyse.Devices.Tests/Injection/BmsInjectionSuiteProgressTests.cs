using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Transmission;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.Devices.Tests.Virtual;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionSuiteProgressTests
{
    [Test]
    public void SelectionAndIntervalProgressRemainFrozenAndScopedToTheCurrentItem()
    {
        var id = Guid.NewGuid(); var selected = new[] { id };
        var state = new BmsInjectionSuiteProgressState(); state.Begin(selected);
        selected[0] = Guid.NewGuid();
        Assert.That(state.Latest!.SelectedTestIds, Is.EqualTo(new[] { id }));
        state.Report(BmsInjectionRunStage.Interval, id, Guid.NewGuid(), [], null);
        state.UpdateInterval(Guid.NewGuid(), 999); Assert.That(state.Latest.IntervalRemainingMilliseconds, Is.Null);
        state.UpdateInterval(id, 125); Assert.That(state.Latest.IntervalRemainingMilliseconds, Is.EqualTo(125));
        state.Report(BmsInjectionRunStage.Injection, id, Guid.NewGuid(), [], null);
        Assert.That(state.Latest.IntervalRemainingMilliseconds, Is.Null);
        Assert.That(state.Latest.SelectedTestIds, Is.EqualTo(new[] { id }));
    }

    [Test]
    public void PollingStateIsAvailableWithoutUiCallbacks()
    {
        var type = typeof(BmsInjectionSuiteRunner).Assembly.GetType(
            "CanDataAnalyse.Devices.Injection.BmsInjectionSuiteProgressState");
        Assert.That(type, Is.Not.Null, "The background run needs a polling progress state.");
        var state = Activator.CreateInstance(type!);
        Assert.That(type!.GetProperty("Latest")!.GetValue(state), Is.Null);
        Assert.That(type.GetProperty("Latest")!.SetMethod, Is.Null);
    }

    [Test]
    public async Task EachBoundaryIsVisibleAndSavedCountsAdvanceOnlyAfterPersistence()
    {
        var first = Item(); var second = Item();
        var progress = new BmsInjectionSuiteProgressState();
        var observed = new List<BmsInjectionSuiteProgressSnapshot>();
        var runtimes = new[] { new Runtime(first), new Runtime(second) };
        var created = 0;
        foreach (var runtime in runtimes)
            runtime.Observe = () => observed.Add(progress.Latest!);
        var run = await BmsInjectionSuiteSequencer.RunAsync([first, second], (item, _) =>
        {
            observed.Add(progress.Latest!);
            return ValueTask.FromResult<IBmsInjectionItemRuntime>(runtimes[created++]);
        }, item =>
        {
            var current = progress.Latest!;
            observed.Add(current);
            Assert.That(current.Stage, Is.EqualTo(BmsInjectionRunStage.SavingItem));
            Assert.That(current.TestId, Is.EqualTo(item.TestId));
            Assert.That(current.CompletedTests, Is.EqualTo(item.TestId == first.Definition.Id ? 0 : 1));
            Assert.That(current.Steps.Count, Is.EqualTo(3));
            return ValueTask.CompletedTask;
        }, progress: progress);
        Assert.That(run.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(observed.Select(x => x.Stage), Does.Contain(BmsInjectionRunStage.Preparing));
        foreach (var stage in new[] { BmsInjectionRunStage.Preparation, BmsInjectionRunStage.CheckingPreparation,
            BmsInjectionRunStage.Injection, BmsInjectionRunStage.Interval, BmsInjectionRunStage.CheckingResponse })
            Assert.That(observed.Select(x => x.Stage), Does.Contain(stage));
        Assert.That(progress.Latest!.Stage, Is.EqualTo(BmsInjectionRunStage.Finalizing));
        Assert.That(progress.Latest.CompletedTests, Is.EqualTo(2));
        Assert.That(progress.Latest.TotalTests, Is.EqualTo(2));
        Assert.That(observed[0].CompletedItems, Is.Empty);
        Assert.That(observed.First(x => x.Stage == BmsInjectionRunStage.Injection).Steps.Count, Is.EqualTo(1));
        AssertFrozen(progress.Latest.CompletedItems);
        AssertFrozen(progress.Latest.CompletedItems[0].Steps);
        AssertFrozen(progress.Latest.Steps);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SuspendedSaveKeepsActualEvidenceWithoutClaimingItIsSaved(bool fail)
    {
        var item = Item(); var next = Item(); var runtime = new Runtime(item);
        var progress = new BmsInjectionSuiteProgressState();
        var entered = Signal(); var release = Signal();
        var run = BmsInjectionSuiteSequencer.RunAsync([item, next], (selected, _) =>
            ValueTask.FromResult<IBmsInjectionItemRuntime>(selected == item ? runtime : new Runtime(next)), async _ =>
        {
            entered.TrySetResult(); await release.Task;
            if (fail) throw new IOException("save");
        }, progress: progress);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(progress.Latest!.Stage, Is.EqualTo(BmsInjectionRunStage.SavingItem));
            Assert.That(progress.Latest.CompletedTests, Is.Zero);
            Assert.That(progress.Latest.CompletedItems, Is.Empty);
            Assert.That(progress.Latest.Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
            Assert.That(progress.Latest.Steps.Count, Is.EqualTo(3));
        }
        finally { release.TrySetResult(); }
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(progress.Latest!.CompletedTests, Is.EqualTo(fail ? 0 : 2));
        Assert.That(result.End, Is.EqualTo(fail ? BmsInjectionSuiteEnd.PersistenceFailed : BmsInjectionSuiteEnd.Completed));
        if (fail) Assert.That(progress.Latest.Steps.Count, Is.EqualTo(3));
    }

    [Test]
    public async Task OptionalProgressReadsCannotTurnAValidRunIntoASnapshotFailure()
    {
        var item = Item(); var runtime = new Runtime(item) { ThrowLiveSnapshot = true };
        var progress = new BmsInjectionSuiteProgressState();
        var result = await BmsInjectionSuiteSequencer.RunAsync([item], (_, _) =>
            ValueTask.FromResult<IBmsInjectionItemRuntime>(runtime), _ => ValueTask.CompletedTask, progress: progress);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(progress.Latest!.CompletedTests, Is.EqualTo(1));
    }

    [Test]
    public async Task CanceledBeforeStartNeverClaimsAnItemWasSaved()
    {
        var progress = new BmsInjectionSuiteProgressState();
        using var stop = new CancellationTokenSource(); stop.Cancel();
        var result = await BmsInjectionSuiteSequencer.RunAsync([Item()], (_, _) =>
            throw new AssertionException("runtime must not start"), _ =>
            throw new AssertionException("save must not start"), stop.Token, progress);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Canceled));
        Assert.That(progress.Latest!.CompletedTests, Is.Zero);
        Assert.That(progress.Latest.CompletedItems, Is.Empty);
        Assert.That(progress.Latest.TotalTests, Is.EqualTo(1));
    }

    [Test]
    public async Task RealSessionPublishesResponseBeforeTheReplyIntervalHasEnded()
    {
        await using var rig = await Rig.Open();
        var progress = new BmsInjectionSuiteProgressState();
        using var stop = new CancellationTokenSource();
        var saved = new List<BmsInjectionItemExecution>();
        var run = BmsInjectionSuiteRunner.RunAsync(rig.Plan, rig.Session, rig.Client, () => null,
            item => { saved.Add(item); return ValueTask.CompletedTask; }, stop.Token, progress);
        try
        {
            await Until(() => progress.Latest?.Stage == BmsInjectionRunStage.Interval);
            var interval = progress.Latest!;
            rig.Emit(10, 1);
            await Until(() => progress.Latest?.Response?.State == BmsInjectionResponseState.Passed);
            var conclusion = progress.Latest!;
            Assert.That(run.IsCompleted, Is.False);
            Assert.That(conclusion.Stage, Is.EqualTo(BmsInjectionRunStage.Interval));
            Assert.That(conclusion.StepId, Is.EqualTo(rig.Plan.Tests[0].Steps[1].Definition.Id));
            Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
            Assert.That(conclusion.CompletedTests, Is.Zero);
            Assert.That(interval.Response!.State, Is.EqualTo(BmsInjectionResponseState.Pending));
            Assert.That(conclusion.Steps, Is.SameAs(interval.Steps), "25ms response refresh must reuse frozen collections.");
            Assert.That(conclusion.CompletedItems, Is.SameAs(interval.CompletedItems));
            stop.Cancel();
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.That(saved.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(progress.Latest!.CompletedTests, Is.EqualTo(1));
        Assert.That(progress.Latest.Stage, Is.EqualTo(BmsInjectionRunStage.Finalizing));
        var frozen = progress.Latest;
        rig.Emit(11, 0);
        await Task.Delay(75);
        Assert.That(progress.Latest, Is.SameAs(frozen), "Disposed observers cannot overwrite final item evidence.");
    }

    [Test]
    public async Task StopWhileTheSdkHasNotExitedDoesNotPublishSavedOrFinished()
    {
        await using var rig = await Rig.Open();
        var progress = new BmsInjectionSuiteProgressState();
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        rig.Scenario.SendSubmitted = (_, _) =>
        { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException(); };
        using var stop = new CancellationTokenSource();
        var saved = 0;
        var run = BmsInjectionSuiteRunner.RunAsync(rig.Plan, rig.Session, rig.Client, () => null,
            _ => { saved++; return ValueTask.CompletedTask; }, stop.Token, progress);
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            stop.Cancel();
            await Task.Delay(75);
            Assert.That(run.IsCompleted, Is.False);
            Assert.That(progress.Latest!.Stage, Is.EqualTo(BmsInjectionRunStage.Injection));
            Assert.That(progress.Latest.CompletedTests, Is.Zero);
            Assert.That(saved, Is.Zero);
            Assert.That(rig.Client.TryAcquireRun(), Is.Null);
        }
        finally { release.Set(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.That(saved, Is.EqualTo(1));
        Assert.That(progress.Latest!.Steps.Single().Execution.Outcome, Is.EqualTo(BmsInjectionOutcome.Canceled));
        Assert.That(progress.Latest.CompletedTests, Is.EqualTo(1));
    }

    [Test]
    public async Task ResponseCanBecomeVisibleWhileALaterSdkSendIsStillBlocked()
    {
        await using var rig = await Rig.Open(intervalMilliseconds: 0);
        var progress = new BmsInjectionSuiteProgressState();
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var firstReply = rig.Scenario.SendSubmitted;
        var submissions = 0;
        rig.Scenario.SendSubmitted = (request, submitted) =>
        {
            if (Interlocked.Increment(ref submissions) == 1) firstReply!(request, submitted);
            else { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException(); }
        };
        using var stop = new CancellationTokenSource();
        var run = BmsInjectionSuiteRunner.RunAsync(rig.Plan, rig.Session, rig.Client, () => null,
            _ => ValueTask.CompletedTask, stop.Token, progress);
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            var sending = progress.Latest!;
            Assert.That(sending.Stage, Is.EqualTo(BmsInjectionRunStage.Injection));
            rig.Emit(10, 1);
            await Until(() => progress.Latest?.Response?.State == BmsInjectionResponseState.Passed);
            Assert.That(run.IsCompleted, Is.False);
            Assert.That(progress.Latest!.Steps, Is.SameAs(sending.Steps));
            Assert.That(progress.Latest.Steps.Count, Is.EqualTo(1));
            stop.Cancel();
            await Task.Delay(50);
            Assert.That(progress.Latest.Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
            Assert.That(progress.Latest.CompletedTests, Is.Zero);
        }
        finally { stop.Cancel(); release.Set(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.That(progress.Latest!.CompletedItems.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
    }

    [Test]
    public void FrozenCollectionsDoNotFollowCallerMutationOrLaterTestResponses()
    {
        var progress = new BmsInjectionSuiteProgressState();
        var first = Item(); var next = Item();
        var steps = new List<BmsInjectionStepExecution> { new(first.Steps[0].Definition.Id, false,
            new(BmsInjectionOutcome.Canceled)) };
        var response = new BmsInjectionResponseSnapshot(first.Definition.Id, first.Steps[0].Definition.Id,
            BmsInjectionResponseState.Passed, "fixed");
        progress.Begin(2);
        progress.Report(BmsInjectionRunStage.Injection, first.Definition.Id, first.Steps[0].Definition.Id, steps, response);
        var running = progress.Latest!;
        progress.Saved(new(first.Definition.Id, BmsInjectionSuiteEnd.Canceled, "stopped", steps, response));
        var saved = progress.Latest!;
        steps.Clear();
        progress.Report(BmsInjectionRunStage.Preparing, next.Definition.Id, null, [], null);
        progress.UpdateResponse(first.Definition.Id, response with { ContextError = "late" });
        Assert.That(running.Steps.Count, Is.EqualTo(1));
        Assert.That(running.CompletedTests, Is.Zero);
        Assert.That(saved.CompletedItems[0].Steps.Count, Is.EqualTo(1));
        Assert.That(progress.Latest!.Response, Is.Null);
        Assert.That(progress.Latest.CompletedItems[0].Response, Is.SameAs(response));
        Assert.That(progress.Latest.CompletedItems[0].Response!.ContextError, Is.Null);
    }

    [Test]
    public void FixedBusinessEvidenceSurvivesLateVerdictsButCanAcquireContextFaults()
    {
        var progress = new BmsInjectionSuiteProgressState(); var item = Item();
        var response = new BmsInjectionResponseSnapshot(item.Definition.Id, item.Steps[0].Definition.Id,
            BmsInjectionResponseState.Passed, "fixed", ResponseMilliseconds: 10m);
        progress.Begin(1);
        progress.Report(BmsInjectionRunStage.Interval, item.Definition.Id, item.Steps[1].Definition.Id, [], response);
        progress.UpdateResponse(item.Definition.Id, response with { State = BmsInjectionResponseState.Violation,
            ResponseMilliseconds = 50m, ContextError = "context" });
        Assert.That(progress.Latest!.Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(progress.Latest.Response.ResponseMilliseconds, Is.EqualTo(10m));
        Assert.That(progress.Latest.Response.ContextError, Is.EqualTo("context"));
    }

    [Test]
    public void AForeignLiveResponseIsNotDisplayedForTheCurrentItem()
    {
        var progress = new BmsInjectionSuiteProgressState(); var item = Item();
        progress.Begin(1);
        progress.Report(BmsInjectionRunStage.Injection, item.Definition.Id, item.Steps[0].Definition.Id, [],
            new(Guid.NewGuid(), item.Steps[0].Definition.Id, BmsInjectionResponseState.Passed, "foreign"));
        Assert.That(progress.Latest!.Response, Is.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SavingDisplaysTheActualFinalAuditRatherThanAnEarlierOptionalRead(bool missingFinalResponse)
    {
        var progress = new BmsInjectionSuiteProgressState(); var item = Item();
        var live = new BmsInjectionResponseSnapshot(item.Definition.Id, item.Steps[0].Definition.Id,
            BmsInjectionResponseState.Passed, "optional read");
        var final = missingFinalResponse ? null : live with { Code = "actual final audit", ResponseMilliseconds = 20m };
        progress.Begin(1);
        progress.Report(BmsInjectionRunStage.Injection, item.Definition.Id, item.Steps[0].Definition.Id, [], live);
        progress.Report(BmsInjectionRunStage.SavingItem, item.Definition.Id, null, [], final);
        Assert.That(progress.Latest!.Response, Is.SameAs(final));
        Assert.That(progress.Latest.CompletedTests, Is.Zero);
    }

    [Test]
    public void LifecycleRetainsEvidenceAndRejectsLateRuntimeUpdates()
    {
        var progress = new BmsInjectionSuiteProgressState();
        progress.Begin(2);
        Assert.That(progress.Latest!.Stage, Is.EqualTo(BmsInjectionRunStage.Preparing));
        progress.SetStage(BmsInjectionRunStage.Finalizing);
        Assert.That(progress.Latest.Stage, Is.EqualTo(BmsInjectionRunStage.Finalizing));
        progress.SetStage(BmsInjectionRunStage.Finished);
        var finished = progress.Latest;
        progress.UpdateResponse(Guid.NewGuid(), new(Guid.NewGuid(), Guid.NewGuid(), BmsInjectionResponseState.Passed, "late"));
        Assert.That(progress.Latest, Is.SameAs(finished));
        Assert.That(finished.CompletedTests, Is.Zero);
    }

    private static void AssertFrozen<T>(IReadOnlyList<T> values)
    {
        Assert.That(values, Is.Not.InstanceOf<T[]>());
        Assert.That(values, Is.InstanceOf<IList<T>>());
        Assert.That(((IList<T>)values).IsReadOnly, Is.True);
        Assert.Throws<NotSupportedException>(() => ((IList<T>)values).Clear());
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }

    private static PreparedBmsInjectionTest Item()
    {
        PreparedBmsInjectionStep Step(int delay = 0) => new(new() { ParameterId = 0x0101,
            Value = new() { PhysicalValue = 2m } }, BmsInjectionRequest.Set(0x0101, 2m, 0), TimeSpan.FromMilliseconds(delay));
        var prep = Step(); var first = Step(); var second = Step(200);
        var definition = new TestInjectionDefinition { Name = "progress", Preparation = [prep.Definition],
            Steps = [first.Definition, second.Definition], Response = new() { TriggerStepId = first.Definition.Id } };
        return new(definition, [prep], [first, second], TimeSpan.FromMilliseconds(100));
    }

    private sealed class Runtime(PreparedBmsInjectionTest item) : IBmsInjectionItemRuntime
    {
        internal Action? Observe;
        internal bool ThrowLiveSnapshot;
        private bool confirmed, draining;
        public BmsInjectionResponseSnapshot? CurrentResponse => ThrowLiveSnapshot && !draining
            ? throw new IOException("optional progress read")
            : confirmed ? new(item.Definition.Id, item.Definition.Response!.TriggerStepId, BmsInjectionResponseState.Passed, "fixed") : null;
        public void EnsureHealthy() { }
        public ValueTask<bool> CheckPreparationAsync(CancellationToken token) { Observe?.Invoke(); return ValueTask.FromResult(true); }
        public void ArmResponse() { }
        public void ConfirmResponse(BmsInjectionExecutionResult execution) => confirmed = true;
        public ValueTask WaitAfterReplyAsync(BmsInjectionReply previous, TimeSpan interval, CancellationToken token)
        { Observe?.Invoke(); return ValueTask.CompletedTask; }
        public ValueTask<BmsInjectionExecutionResult> ExecuteAsync(PreparedBmsInjectionStep step, CancellationToken token)
        {
            Observe?.Invoke();
            var frame = new OnlineCanFrame(Guid.NewGuid(), "virtual", "progress", 0, CanFrameDirection.Receive,
                DateTimeOffset.UnixEpoch, 100, 0, "domain", 0, 0, .001, 1, 0, 1,
                CanFrame.CreateClassicDataFrame(0, BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended,
                    step.RequestTemplate.Frame.Data, 0, CanFrameDirection.Receive), 0);
            return ValueTask.FromResult(new BmsInjectionExecutionResult(BmsInjectionOutcome.Confirmed,
                step.RequestTemplate, new HostTimeSample(DateTimeOffset.UnixEpoch, 90, 1), new(step.RequestTemplate, 0, frame)));
        }
        public ValueTask<BmsInjectionResponseSnapshot?> WaitResponseAsync(CancellationToken token)
        { Observe?.Invoke(); draining = true; return ValueTask.FromResult(CurrentResponse); }
        public ValueTask DisposeAsync() { draining = true; return ValueTask.CompletedTask; }
    }

    private sealed class Rig : IAsyncDisposable
    {
        internal required VirtualDeviceScenario Scenario;
        internal required CanDeviceSessionManager Manager;
        internal required OnlineCanSession Session;
        internal required OnlineCanTransmitCoordinator Transmitter;
        internal required BmsInjectionSuitePlan Plan;
        internal BmsInjectionClient Client => Transmitter.GetBmsInjectionClient(0);

        internal static async Task<Rig> Open(int intervalMilliseconds = 2000)
        {
            var scenario = VirtualCanDeviceProviderTests.CreateScenario();
            var manager = new CanDeviceSessionManager([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
            var session = (await manager.OpenAsync((await manager.EnumerateAsync()).Single())).Session!;
            await session.ConfigureChannelAsync(VirtualCanDeviceProviderTests.ClassicConfiguration(0));
            await session.StartChannelAsync(0);
            var signal = new CanSignalDefinition("Fault", 0, 8, SignalByteOrder.Intel, false, 1, 0, 0, 255, "", [], []);
            var database = new CanDatabase([new(0x100, CanFrameFormat.Standard, "Faults", 8, "BMS", [signal],
                CycleTime: new(50, CanMessageCycleSource.MessageAssignment))]);
            var first = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
            var second = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 3m },
                DelayAfterPreviousMilliseconds = TestOperand.Numeric(intervalMilliseconds) };
            var item = new TestInjectionDefinition { Name = "progress", Steps = [first, second], Response = new()
            { TriggerStepId = first.Id, Target = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Faults", "Fault", ""),
                Value = TestOperand.Numeric(1) }, ResponseMilliseconds = TestOperand.Numeric(100) } };
            var hash = new string('a', 64);
            var plan = BmsInjectionSuitePreflight.Prepare(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "progress", Dbc = new("test.dbc", hash),
                InjectionSuite = new() { Tests = [item] } }, database, hash);
            Assert.That(plan.Issues, Is.Empty);
            scenario.SendSubmitted = (request, _) =>
            {
                var bytes = request.Frame.Data.ToArray(); bytes[6] = 0;
                scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId,
                    CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
            };
            return new() { Scenario = scenario, Manager = manager, Session = session,
                Transmitter = new(session, null), Plan = plan.Plan! };
        }

        internal void Emit(ulong raw, byte value) => Scenario.EnqueueReceiveBatch(0,
            [CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, [value, 0, 0, 0, 0, 0, 0, 0]).WithDeviceTimestamp(raw)]);
        public async ValueTask DisposeAsync() { await Transmitter.DisposeAsync(); await Manager.DisposeAsync(); }
    }
}
