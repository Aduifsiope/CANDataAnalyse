using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Tests.Virtual;
using CanDataAnalyse.Devices.Transmission;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionManualStartRunnerTests
{
    [Test]
    public async Task WaitingKeepsTheChannelLeaseAndStartsWithTheOriginalFrozenDefinition()
    {
        await using var rig = await Rig.Open();
        var control = new BmsInjectionManualStart(); var progress = new BmsInjectionSuiteProgressState();
        var saved = new List<BmsInjectionItemExecution>();
        using var stop = new CancellationTokenSource();
        var run = rig.Run(control, progress, saved, stop.Token);
        try
        {
            await Until(() => control.IsReady || run.IsCompleted);
            Assert.That(control.IsReady, Is.True);
            Assert.That(progress.Latest!.Stage, Is.EqualTo(BmsInjectionRunStage.WaitingForStart));
            Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
            using var competingLease = rig.Client.TryAcquireRun();
            Assert.That(competingLease, Is.Null);
            var competingSend = await rig.Client.SetAsync(0x0101, 4m);
            Assert.That(competingSend.Outcome, Is.EqualTo(BmsInjectionOutcome.Busy));
            Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
            Assert.That(saved, Is.Empty);
            Assert.That(progress.Latest.CompletedTests, Is.Zero);
            rig.SourceSteps[0] = rig.SourceSteps[0] with { Value = new() { PhysicalValue = 4m } };
            rig.Emit(1);
            await rig.Session.FlushIngressAsync(default);
            await Task.Delay(75);
            Assert.That(run.IsCompleted, Is.False);
            Assert.That(progress.Latest.Response!.State, Is.EqualTo(BmsInjectionResponseState.Observing));
            Assert.That(control.RequestStart(), Is.True);
            var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed), result.ErrorCode + ": " +
                string.Join(", ", result.Tests.Select(t => t.Code + "/" + t.Response?.ContextError)));
            Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(3));
            var item = saved.Single();
            Assert.That(item.Steps.Count, Is.EqualTo(3));
            Assert.That(item.Steps.Select(s => s.IsPreparation), Is.EqualTo(new[] { true, false, false }));
            Assert.That(item.Steps[1].Execution.Request!.Frame.Data,
                Is.EqualTo(BmsInjectionRequest.Set(0x0101, 2m, item.Steps[1].Execution.Request!.Sequence).Frame.Data));
            Assert.That(item.Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
            Assert.That(control.RequestStart(), Is.False);
            using var releasedLease = rig.Client.TryAcquireRun();
            Assert.That(releasedLease, Is.Not.Null);
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestCase("stop")]
    [TestCase("recording")]
    [TestCase("channel")]
    [TestCase("timeline")]
    [TestCase("transmission")]
    public async Task WaitingClosesOnStopOrLostContextWithoutSendingRestoreOrCancel(string failure)
    {
        await using var rig = await Rig.Open();
        var control = new BmsInjectionManualStart(); var progress = new BmsInjectionSuiteProgressState();
        var saved = new List<BmsInjectionItemExecution>();
        using var stop = new CancellationTokenSource();
        var run = rig.Run(control, progress, saved, stop.Token);
        try
        {
            await Until(() => control.IsReady || run.IsCompleted);
            Assert.That(control.IsReady, Is.True);
            switch (failure)
            {
                case "stop": stop.Cancel(); break;
                case "recording": rig.ResourceError = "INJECTION_RECORDING_UNAVAILABLE"; break;
                case "channel": await rig.Session.StopChannelAsync(0); break;
                case "timeline": rig.Emit(0, raw: 100); rig.Emit(0, raw: uint.MaxValue - 100UL); break;
                case "transmission":
                    await rig.Transmitter.StopAllAsync();
                    rig.Transmitter.UnlockChannel(0);
                    break;
            }
            var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(result.End, Is.EqualTo(failure == "stop" ? BmsInjectionSuiteEnd.Canceled : BmsInjectionSuiteEnd.ObservationFailed));
            Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
            Assert.That(saved.Single().Steps.Single().IsPreparation, Is.True);
            Assert.That(saved.Single().Response!.State, Is.Not.EqualTo(BmsInjectionResponseState.Passed));
            Assert.That(control.IsReady, Is.False);
            Assert.That(control.RequestStart(), Is.False);
            Assert.That(progress.Latest!.CompletedItems.Single().End, Is.Not.EqualTo(BmsInjectionSuiteEnd.Completed));
            if (failure == "recording") Assert.That(saved.Single().Code, Is.EqualTo("INJECTION_RECORDING_UNAVAILABLE"));
            if (failure == "timeline") Assert.That(saved.Single().Response!.ContextError, Is.Not.Null);
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [Test]
    public async Task RunnerRejectsMultipleTestsBeforeResourceGuardLeaseOrSubmission()
    {
        await using var rig = await Rig.Open(testCount: 2);
        var error = Assert.ThrowsAsync<ArgumentException>(async () => await BmsInjectionSuiteRunner.RunAsync(
            rig.Plan, rig.Session, rig.Client,
            () => throw new AssertionException("Must validate selection before acquiring resources."),
            _ => throw new AssertionException("Must not save."), manualStart: new()));
        Assert.That(error!.Message, Does.Contain("INJECTION_MANUAL_START_REQUIRES_SINGLE_TEST"));
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
        using var lease = rig.Client.TryAcquireRun();
        Assert.That(lease, Is.Not.Null);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }

    private sealed class Rig : IAsyncDisposable
    {
        internal required VirtualDeviceScenario Scenario;
        internal required CanDeviceSessionManager Manager;
        internal required OnlineCanSession Session;
        internal required OnlineCanTransmitCoordinator Transmitter;
        internal required BmsInjectionSuitePlan Plan;
        internal required TestInjectionStep[] SourceSteps;
        internal string? ResourceError;
        internal BmsInjectionClient Client => Transmitter.GetBmsInjectionClient(0);

        internal Task<BmsInjectionSuiteExecution> Run(BmsInjectionManualStart control, BmsInjectionSuiteProgressState progress,
            List<BmsInjectionItemExecution> saved, CancellationToken token) => BmsInjectionSuiteRunner.RunAsync(Plan, Session,
            Client, () => Volatile.Read(ref ResourceError), item => { saved.Add(item); return ValueTask.CompletedTask; },
            token, progress, control);

        internal static async Task<Rig> Open(int testCount = 1)
        {
            var scenario = VirtualCanDeviceProviderTests.CreateScenario();
            var manager = new CanDeviceSessionManager([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
            var session = (await manager.OpenAsync((await manager.EnumerateAsync()).Single())).Session!;
            await session.ConfigureChannelAsync(VirtualCanDeviceProviderTests.ClassicConfiguration(0));
            await session.StartChannelAsync(0);
            var signal = new CanSignalDefinition("Fault", 0, 8, SignalByteOrder.Intel, false, 1, 0, 0, 255, "", [], []);
            var database = new CanDatabase([new(0x100, CanFrameFormat.Standard, "Faults", 8, "BMS", [signal],
                CycleTime: new(50, CanMessageCycleSource.MessageAssignment))]);
            TestSignalCondition Condition(int value) => new()
            { Signal = new(0x100, CanFrameFormat.Standard, null, "Faults", "Fault", ""), Value = TestOperand.Numeric(value) };
            TestInjectionStep Step(decimal value, int delay = 0) => new() { ParameterId = 0x0101,
                Value = new() { PhysicalValue = value }, DelayAfterPreviousMilliseconds = TestOperand.Numeric(delay) };
            var sourceSteps = new[] { Step(2m), Step(3.6m) };
            var item = new TestInjectionDefinition { Name = "manual runtime", Preparation = [Step(3.6m)], Steps = sourceSteps,
                PreparationConditions = [Condition(0)], Response = new() { TriggerStepId = sourceSteps[0].Id,
                    Target = Condition(1), ResponseMilliseconds = TestOperand.Numeric(100) } };
            TestInjectionDefinition Next()
            {
                var step = Step(2m);
                return new() { Name = "next", Steps = [step], Response = new() { TriggerStepId = step.Id,
                    Target = Condition(1), ResponseMilliseconds = TestOperand.Numeric(100) } };
            }
            var hash = new string('a', 64);
            var preflight = BmsInjectionSuitePreflight.Prepare(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "manual runtime",
                Dbc = new("test.dbc", hash), InjectionSuite = new() { Tests = Enumerable.Range(0, testCount)
                    .Select(i => i == 0 ? item : Next()).ToArray() } }, database, hash);
            Assert.That(preflight.Issues, Is.Empty);
            var rig = new Rig { Scenario = scenario, Manager = manager, Session = session,
                Transmitter = new(session, null), Plan = preflight.Plan!, SourceSteps = sourceSteps };
            var sends = 0;
            scenario.SendSubmitted = (request, _) =>
            {
                var bytes = request.Frame.Data.ToArray(); bytes[6] = 0;
                var count = Interlocked.Increment(ref sends);
                scenario.EnqueueReceiveBatch(0,
                [CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard,
                    [(byte)(count == 1 ? 0 : 1), 0, 0, 0, 0, 0, 0, 0]).WithDeviceTimestamp(0),
                    CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
            };
            return rig;
        }

        internal void Emit(byte value, ulong? raw = null) => Scenario.EnqueueReceiveBatch(0,
            [CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, [value, 0, 0, 0, 0, 0, 0, 0])
                .WithDeviceTimestamp(raw ?? 0)]);
        public async ValueTask DisposeAsync() { await Transmitter.DisposeAsync(); await Manager.DisposeAsync(); }
    }
}
