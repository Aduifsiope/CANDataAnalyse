using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Transmission;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.Devices.Tests.Virtual;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionItemRuntimeTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task StopCleanupDrainsOnlyFramesCapturedBeforeTheStopBoundary(bool afterStop)
    {
        await using var rig = await Rig.Open();
        CanDataAnalyse.Devices.Time.HostTimeSample? boundary = null;
        var runtime = new BmsInjectionItemRuntime(rig.Plan, rig.Plan.Tests[0].Definition.Id, rig.Session,
            rig.Transmitter.GetBmsInjectionClient(0), rig.Lease, () => null, rig.Time, stoppedAt: () => boundary);
        runtime.ArmResponse();
        var sent = await runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default);
        runtime.ConfirmResponse(sent);
        await rig.Session.FlushIngressAsync(default);
        var received = rig.Session.GetSnapshot().TotalReceivedFrames;
        var hubGate = typeof(OnlineCanFrameHub).GetField("_gate", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.GetValue(rig.Session.Frames)!;
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var blocker = Task.Run(() => { lock (hubGate) { entered.Set(); release.Wait(TimeSpan.FromSeconds(5)); } });
        Task? cleanup = null;
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(3)), Is.True);
            if (afterStop) boundary = rig.Scenario.Clock.Capture();
            rig.Scenario.Clock.Advance(TimeSpan.FromMilliseconds(10));
            rig.Emit(10, 1);
            await WaitUntil(() => rig.Session.GetSnapshot().TotalReceivedFrames > received);
            boundary ??= rig.Scenario.Clock.Capture();
            cleanup = Task.Run(async () => await runtime.DisposeAsync());
            await WaitUntil(() => (int)typeof(BmsInjectionItemRuntime).GetField("disposing", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.GetValue(runtime)! != 0);
        }
        finally { release.Set(); await blocker; await (cleanup ?? runtime.DisposeAsync().AsTask()); }
        Assert.That(runtime.CurrentResponse!.State, Is.EqualTo(afterStop ? BmsInjectionResponseState.Indeterminate : BmsInjectionResponseState.Passed));
    }

    [TestCase(2999, true, false)]
    [TestCase(3000, true, false)]
    [TestCase(3001, false, false)]
    [TestCase(2999, true, true)]
    public async Task PreparationDeadlineDrainsAlreadyReceivedFramesBeforeDeciding(int arrivalMilliseconds, bool expected, bool lateBadSample)
    {
        await using var rig = await Rig.Open(preparation: true, preparationTimeout: 3000);
        await using var runtime = rig.CreateRuntime();
        var waiting = runtime.CheckPreparationAsync(default).AsTask();
        await WaitUntil(() => runtime.CurrentPreparation.Count == 1);
        var hubGate = typeof(OnlineCanFrameHub).GetField("_gate", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.GetValue(rig.Session.Frames)!;
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var blocker = Task.Run(() => { lock (hubGate) { entered.Set(); release.Wait(TimeSpan.FromSeconds(5)); } });
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(3)), Is.True);
            rig.Scenario.Clock.Advance(TimeSpan.FromMilliseconds(arrivalMilliseconds));
            rig.Emit((ulong)arrivalMilliseconds, 0);
            await WaitUntil(() => rig.Session.GetSnapshot().TotalReceivedFrames == 1);
            if (lateBadSample)
            {
                rig.Scenario.Clock.Advance(TimeSpan.FromMilliseconds(3001 - arrivalMilliseconds));
                rig.Emit(3001, 1);
                await WaitUntil(() => rig.Session.GetSnapshot().TotalReceivedFrames == 2);
            }
            rig.Time.Advance(TimeSpan.FromMilliseconds(Math.Max(3000, arrivalMilliseconds)));
            await Task.Delay(50);
        }
        finally { release.Set(); await blocker; }
        Assert.That(await waiting.WaitAsync(TimeSpan.FromSeconds(3)), Is.EqualTo(expected));
        if (expected) Assert.That(runtime.CurrentPreparation[0].Sample!.RawValue, Is.Zero);
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [TestCase(0, true)]
    [TestCase(1, false)]
    public async Task PreparationEnumOffUsesRawValueWithoutReversingOnAndOff(byte raw, bool expected)
    {
        await using var rig = await Rig.Open(preparation: true, enumerated: true);
        await using var runtime = rig.CreateRuntime();
        rig.Emit(0, raw);
        await WaitUntil(() => runtime.LastProcessedSequence > 0);
        Assert.That(await runtime.CheckPreparationAsync(default), Is.EqualTo(expected));
        Assert.That(runtime.CurrentPreparation[0].Condition.Value.Enumeration!.Name, Is.EqualTo("OFF"));
        Assert.That(runtime.CurrentPreparation[0].Sample!.RawValue, Is.EqualTo(raw));
    }

    [Test]
    public async Task PreparationWaitsThroughMissingAndMismatchedSamples()
    {
        await using var rig = await Rig.Open(preparation: true, preparationTimeout: 3000);
        await using var runtime = rig.CreateRuntime();
        var waiting = runtime.CheckPreparationAsync(default).AsTask();
        await WaitUntil(() => runtime.CurrentPreparation.Count == 1);
        Assert.That(runtime.CurrentPreparation[0].State, Is.EqualTo(BmsInjectionPreparationState.Missing));
        rig.Emit(0, 1);
        await WaitUntil(() => runtime.CurrentPreparation[0].State == BmsInjectionPreparationState.Mismatched);
        Assert.That(waiting.IsCompleted, Is.False);
        rig.Advance(100); rig.Emit(100, 0);
        Assert.That(await waiting.WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        Assert.That(runtime.CurrentPreparation[0].Sample!.RawValue, Is.Zero);
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PreparationTimeoutPreservesMissingOrMismatchedEvidence(bool hasSample)
    {
        await using var rig = await Rig.Open(preparation: true, preparationTimeout: 3000);
        await using var runtime = rig.CreateRuntime();
        if (hasSample) { rig.Emit(0, 1); await WaitUntil(() => runtime.LastProcessedSequence > 0); }
        var waiting = runtime.CheckPreparationAsync(default).AsTask();
        await WaitUntil(() => runtime.CurrentPreparation.Count == 1);
        rig.Advance(2999);
        Assert.That(waiting.IsCompleted, Is.False);
        rig.Advance(1);
        Assert.That(await waiting.WaitAsync(TimeSpan.FromSeconds(3)), Is.False);
        Assert.That(runtime.CurrentPreparation[0].State, Is.EqualTo(hasSample ?
            BmsInjectionPreparationState.Mismatched : BmsInjectionPreparationState.Missing));
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task StopWakesPreparationWithoutWaitingForItsTimeout()
    {
        await using var rig = await Rig.Open(preparation: true, preparationTimeout: 3000);
        await using var runtime = rig.CreateRuntime();
        using var stop = new CancellationTokenSource();
        var waiting = runtime.CheckPreparationAsync(stop.Token).AsTask();
        await WaitUntil(() => runtime.CurrentPreparation.Count == 1);
        stop.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await waiting.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task AllPreparationConditionsMustBeFreshAtTheSameTime()
    {
        await using var rig = await Rig.Open(preparation: true, preparationTimeout: 3000, secondPreparation: true);
        await using var runtime = rig.CreateRuntime();
        var waiting = runtime.CheckPreparationAsync(default).AsTask();
        rig.Emit(0, 0);
        await WaitUntil(() => runtime.CurrentPreparation.Count == 2 && runtime.CurrentPreparation[0].State == BmsInjectionPreparationState.Passed);
        Assert.That(waiting.IsCompleted, Is.False);
        rig.Advance(51); rig.Emit(51, 0, 0x200);
        await WaitUntil(() => runtime.CurrentPreparation[1].State == BmsInjectionPreparationState.Passed);
        Assert.That(runtime.CurrentPreparation[0].State, Is.EqualTo(BmsInjectionPreparationState.Expired));
        Assert.That(waiting.IsCompleted, Is.False);
        rig.Emit(51, 0);
        Assert.That(await waiting.WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        Assert.That(runtime.CurrentPreparation.All(c => c.State == BmsInjectionPreparationState.Passed), Is.True);
    }

    [Test]
    public async Task SampleCapturedAfterPreparationDeadlineCannotAuthorizeInjection()
    {
        await using var rig = await Rig.Open(preparation: true, preparationTimeout: 3000);
        await using var runtime = rig.CreateRuntime();
        var waiting = runtime.CheckPreparationAsync(default).AsTask();
        await WaitUntil(() => runtime.CurrentPreparation.Count == 1);
        rig.Advance(3001); rig.Emit(3001, 0);
        Assert.That(await waiting.WaitAsync(TimeSpan.FromSeconds(3)), Is.False);
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task RealClientAndIndependentRxCanCompleteAResponseDuringTheRemainingReplyInterval()
    {
        await using var rig = await Rig.Open();
        await using var runtime = rig.CreateRuntime();
        runtime.ArmResponse();
        var confirmation = await runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default);
        Assert.That(confirmation.Succeeded, Is.True);
        runtime.ConfirmResponse(confirmation);
        rig.Advance(50);
        var interval = runtime.WaitAfterReplyAsync(confirmation.Reply!, TimeSpan.FromMilliseconds(200), default).AsTask();
        rig.Emit(100, 1);
        await WaitUntil(() => runtime.CurrentResponse?.State == BmsInjectionResponseState.Passed);
        Assert.That(interval.IsCompleted, Is.False, "The business result must not wait for all injections.");
        rig.Advance(149);
        Assert.That(interval.IsCompleted, Is.False);
        rig.Advance(1);
        await interval.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
        Assert.That(runtime.CurrentResponse!.ResponseMilliseconds, Is.EqualTo(100m));
    }

    [TestCase(0, true)]
    [TestCase(1, false)]
    public async Task PreparationUsesActualDecodedValuesAndFailsWhenTheConditionIsNotSatisfied(byte value, bool expected)
    {
        await using var rig = await Rig.Open(preparation: true);
        await using var runtime = rig.CreateRuntime();
        rig.Emit(10, value);
        await WaitUntil(() => runtime.LastProcessedSequence > 0);
        Assert.That(await runtime.CheckPreparationAsync(default), Is.EqualTo(expected));
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task AnExpiredPreparationSampleCannotAuthorizeTheFormalInjection()
    {
        await using var rig = await Rig.Open(preparation: true);
        await using var runtime = rig.CreateRuntime();
        rig.Emit(10, 0);
        await WaitUntil(() => runtime.LastProcessedSequence > 0);
        Assert.That(await runtime.CheckPreparationAsync(default), Is.True);
        rig.Emit(61, 0, id: 0x200);
        await WaitUntil(() => runtime.LastProcessedSequence >= 2);
        Assert.That(await runtime.CheckPreparationAsync(default), Is.False);
    }

    [Test]
    public async Task DeviceTimeStallEndsAsUnknownRatherThanABusinessViolation()
    {
        await using var rig = await Rig.Open();
        await using var runtime = rig.CreateRuntime();
        runtime.ArmResponse();
        var confirmation = await runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default);
        runtime.ConfirmResponse(confirmation);
        var waiting = runtime.WaitResponseAsync(default).AsTask();
        rig.Advance(5000);
        var error = Assert.ThrowsAsync<BmsInjectionObservationException>(async () => await waiting.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.That(error!.Code, Is.EqualTo("INJECTION_DEVICE_TIME_STALLED"));
        Assert.That(runtime.CurrentResponse!.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task RecordingFailureWakesAnIntervalAndPreventsTheNextSend()
    {
        await using var rig = await Rig.Open();
        await using var runtime = rig.CreateRuntime();
        var confirmation = await runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default);
        var interval = runtime.WaitAfterReplyAsync(confirmation.Reply!, TimeSpan.FromSeconds(2), default).AsTask();
        rig.ResourceError = "INJECTION_RECORDING_FAILED";
        rig.Advance(25);
        var error = Assert.ThrowsAsync<BmsInjectionObservationException>(async () => await interval.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.That(error!.Code, Is.EqualTo("INJECTION_RECORDING_FAILED"));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task AFailedResourceGuardRejectsConstructionBeforeAnySend()
    {
        await using var rig = await Rig.Open();
        rig.ResourceError = "INJECTION_RECORDING_FAILED";
        Assert.Throws<BmsInjectionObservationException>(() => rig.CreateRuntime());
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task ConstantTimestampTrafficDoesNotHideADeviceClockStall()
    {
        await using var rig = await Rig.Open();
        await using var runtime = rig.CreateRuntime();
        runtime.ArmResponse();
        var confirmation = await runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default);
        runtime.ConfirmResponse(confirmation);
        await WaitUntil(() => runtime.LastProcessedSequence > 0);
        var waiting = runtime.WaitResponseAsync(default).AsTask();
        for (var i = 0; i < 2; i++)
        {
            var previous = runtime.LastProcessedSequence;
            rig.Advance(2000); rig.Emit(0, 0);
            await WaitUntil(() => runtime.LastProcessedSequence > previous);
        }
        rig.Advance(1000);
        var error = Assert.ThrowsAsync<BmsInjectionObservationException>(async () => await waiting.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.That(error!.Code, Is.EqualTo("INJECTION_DEVICE_TIME_STALLED"));
        Assert.That(runtime.CurrentResponse!.State, Is.EqualTo(BmsInjectionResponseState.Indeterminate));
    }

    [Test]
    public async Task AStoppedChannelWakesAnOutstandingInterval()
    {
        await using var rig = await Rig.Open();
        await using var runtime = rig.CreateRuntime();
        var confirmation = await runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default);
        var waiting = runtime.WaitAfterReplyAsync(confirmation.Reply!, TimeSpan.FromSeconds(2), default).AsTask();
        await rig.Session.StopChannelAsync(0);
        rig.Advance(25);
        var error = Assert.ThrowsAsync<BmsInjectionObservationException>(async () => await waiting.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.That(error!.Code, Is.EqualTo("INJECTION_SOURCE_UNAVAILABLE"));
    }

    [Test]
    public async Task CompleteConsumerOverflowCannotBeIgnoredByAnAlreadyPassedResponse()
    {
        await using var rig = await Rig.Open();
        await using var runtime = rig.CreateRuntime();
        runtime.ArmResponse();
        var confirmation = await runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default);
        runtime.ConfirmResponse(confirmation);
        rig.Emit(10, 1);
        await WaitUntil(() => runtime.CurrentResponse?.State == BmsInjectionResponseState.Passed);
        using var slow = rig.Session.Frames.Subscribe("blocked-complete-consumer", 1, OnlineFrameDeliveryClass.Complete);
        rig.Emit(11, 0); rig.Emit(12, 0);
        await WaitUntil(() => rig.Session.GetSnapshot().CompleteSubscriptionOverflows > 0);
        Assert.Throws<BmsInjectionObservationException>(runtime.EnsureHealthy);
        Assert.That(runtime.CurrentResponse!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(runtime.CurrentResponse.ContextError, Is.EqualTo("INJECTION_SOURCE_INCOMPLETE"));
    }

    [Test]
    public async Task DisposingTheItemDoesNotReleaseTheSuitesChannelLease()
    {
        await using var rig = await Rig.Open();
        var runtime = rig.CreateRuntime();
        await runtime.DisposeAsync();
        await runtime.DisposeAsync();
        Assert.That(rig.Lease.State.IsAuthorized(rig.Lease.Id), Is.True);
        Assert.That(rig.Transmitter.GetBmsInjectionClient(0).TryAcquireRun(), Is.Null);
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task AContextFaultWhileSdkIsBlockedKeepsTheActualSubmittedStep()
    {
        await using var rig = await Rig.Open();
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        rig.Scenario.SendSubmitted = (_, _) =>
        { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException(); };
        var run = BmsInjectionSuiteSequencer.RunAsync(rig.Plan.Tests,
            (item, _) => ValueTask.FromResult<IBmsInjectionItemRuntime>(rig.CreateRuntime()), _ => ValueTask.CompletedTask);
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(3)), Is.True);
            rig.ResourceError = "INJECTION_RECORDING_FAILED";
            rig.Advance(25);
            Assert.That(run.IsCompleted, Is.False, "Cleanup must wait for the actual SDK call.");
        }
        finally { release.Set(); }
        var result = await run.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.ObservationFailed));
        Assert.That(result.Tests.Single().Steps.Single().Execution.SubmissionTime, Is.Not.Null);
        Assert.That(result.Tests.Single().Code, Is.EqualTo("INJECTION_RECORDING_FAILED"));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task TheRealSequencerCanRunTwoItemsWithoutReusingTheFirstResponse()
    {
        await using var rig = await Rig.Open();
        var first = rig.Plan.Tests[0].Definition;
        var step = first.Steps[0] with { Id = Guid.NewGuid() };
        var second = first with { Id = Guid.NewGuid(), Steps = [step], Response = first.Response! with { Id = Guid.NewGuid(), TriggerStepId = step.Id } };
        var definition = rig.Plan.Definition with { InjectionSuite = rig.Plan.Definition.InjectionSuite! with { Tests = [first, second] } };
        rig.Plan = BmsInjectionSuitePreflight.Prepare(definition, rig.Plan.CreateDatabaseSnapshot(), rig.Plan.DbcHash).Plan!;
        rig.Scenario.SendSubmitted = (request, _) =>
        {
            var bytes = request.Frame.Data.ToArray(); bytes[6] = 0;
            rig.Scenario.EnqueueReceiveBatch(0,
            [CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, [1, 0, 0, 0, 0, 0, 0, 0]).WithDeviceTimestamp(0),
                CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
        };
        var saved = new List<BmsInjectionItemExecution>();
        var result = await BmsInjectionSuiteSequencer.RunAsync(rig.Plan.Tests,
            (item, _) => ValueTask.FromResult<IBmsInjectionItemRuntime>(rig.CreateRuntime(testId: item.Definition.Id)), value =>
            { saved.Add(value); return ValueTask.CompletedTask; }).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(result.Tests.Count, Is.EqualTo(2));
        Assert.That(saved.Select(x => x.TestId), Is.EqualTo(new[] { first.Id, second.Id }));
        Assert.That(result.Tests.All(x => x.Response?.State == BmsInjectionResponseState.Passed), Is.True);
        Assert.That(result.Tests[1].Response!.Target!.Frame.SessionSequence,
            Is.GreaterThan(result.Tests[0].Response!.Target!.Frame.SessionSequence));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(2));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StartupExclusionBoundaryIsAlreadyProcessedButCannotSeedPreparation(bool preparation)
    {
        await using var rig = await Rig.Open(preparation: preparation);
        rig.Emit(10, 0);
        await WaitUntil(() => rig.Session.GetSnapshot().TotalReceivedFrames > 0);
        await rig.Session.FlushIngressAsync(default);
        var boundary = rig.Session.LastAssignedSequence;
        await using var runtime = rig.CreateRuntime();
        Assert.That(runtime.LastProcessedSequence, Is.EqualTo(boundary));
        Assert.That(await runtime.CheckPreparationAsync(default), Is.EqualTo(!preparation));
    }

    [Test]
    public async Task AScientificNotationValidityCanBeConstructedAndExpiresAtTheNextDeviceTick()
    {
        await using var rig = await Rig.Open(preparation: true, manualValidity: 0.00001);
        await using var runtime = rig.CreateRuntime();
        rig.Emit(10, 0);
        await WaitUntil(() => runtime.LastProcessedSequence > 0);
        Assert.That(await runtime.CheckPreparationAsync(default), Is.True);
        var previous = runtime.LastProcessedSequence;
        rig.Emit(11, 0, id: 0x200);
        await WaitUntil(() => runtime.LastProcessedSequence > previous);
        Assert.That(await runtime.CheckPreparationAsync(default), Is.False);
    }

    [Test]
    public async Task PreparationComparesPhysicalValuesRatherThanRawBytes()
    {
        await using var rig = await Rig.Open(preparation: true, factor: 2, offset: 3, preparationExpected: 13);
        await using var runtime = rig.CreateRuntime();
        rig.Emit(10, 5);
        await WaitUntil(() => runtime.LastProcessedSequence > 0);
        Assert.That(await runtime.CheckPreparationAsync(default), Is.True);
    }

    [Test]
    public async Task DirectDisposalWaitsForSdkExitAndKeepsTheCallersLease()
    {
        await using var rig = await Rig.Open();
        var runtime = rig.CreateRuntime();
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        rig.Scenario.SendSubmitted = (_, _) =>
        { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException(); };
        var execution = runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default).AsTask();
        Task? disposing = null;
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(3)), Is.True);
            disposing = runtime.DisposeAsync().AsTask();
            Assert.That(disposing.IsCompleted, Is.False);
            Assert.That(rig.Lease.State.IsAuthorized(rig.Lease.Id), Is.True);
        }
        finally { release.Set(); }
        var result = await execution.WaitAsync(TimeSpan.FromSeconds(3));
        await (disposing ?? runtime.DisposeAsync().AsTask()).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.Outcome, Is.EqualTo(BmsInjectionOutcome.Canceled));
        Assert.That(result.SubmissionTime, Is.Not.Null);
        Assert.That(rig.Lease.State.IsAuthorized(rig.Lease.Id), Is.True);
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task AReplyIntervalAlreadyElapsedDoesNotRestartTheEntireDelay()
    {
        await using var rig = await Rig.Open();
        await using var runtime = rig.CreateRuntime();
        var confirmation = await runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default);
        rig.Advance(250);
        var waiting = runtime.WaitAfterReplyAsync(confirmation.Reply!, TimeSpan.FromMilliseconds(200), default);
        Assert.That(waiting.IsCompletedSuccessfully, Is.True);
        await waiting;
    }

    [Test]
    public async Task ARecordingFaultIsLatchedAndCannotResumeAfterTheGuardRecovers()
    {
        await using var rig = await Rig.Open();
        await using var runtime = rig.CreateRuntime();
        rig.ResourceError = "INJECTION_RECORDING_FAILED";
        Assert.Throws<BmsInjectionObservationException>(runtime.EnsureHealthy);
        rig.ResourceError = null;
        Assert.Throws<BmsInjectionObservationException>(runtime.EnsureHealthy);
        Assert.That(rig.Scenario.SendCallCount, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task GlobalStopOrRelockImmediatelyEndsAnIntervalEvenIfTheChannelIsUnlockedAgain(bool relock)
    {
        await using var rig = await Rig.Open();
        await using var runtime = rig.CreateRuntime();
        var confirmation = await runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default);
        var waiting = runtime.WaitAfterReplyAsync(confirmation.Reply!, TimeSpan.FromSeconds(2), default).AsTask();
        if (relock) rig.Transmitter.LockChannel(0);
        else await rig.Transmitter.StopAllAsync();
        rig.Transmitter.UnlockChannel(0);
        var error = Assert.ThrowsAsync<BmsInjectionObservationException>(async () => await waiting.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.That(error!.Code, Is.EqualTo("INJECTION_TRANSMISSION_STOPPED"));
        Assert.That(rig.Scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task BusinessReceptionContinuesBeforeTheActualSdkCallReturns()
    {
        await using var rig = await Rig.Open();
        await using var runtime = rig.CreateRuntime();
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        rig.Scenario.SendSubmitted = (request, _) =>
        {
            var bytes = request.Frame.Data.ToArray(); bytes[6] = 0;
            rig.Scenario.EnqueueReceiveBatch(0,
            [CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, [1, 0, 0, 0, 0, 0, 0, 0]).WithDeviceTimestamp(0),
                CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException();
        };
        runtime.ArmResponse();
        var execution = runtime.ExecuteAsync(rig.Plan.Tests[0].Steps[0], default).AsTask();
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(3)), Is.True);
            await WaitUntil(() => runtime.LastProcessedSequence >= 2);
            await WaitUntil(() => runtime.CurrentResponse?.State == BmsInjectionResponseState.Passed);
            Assert.That(execution.IsCompleted, Is.False);
            Assert.That(runtime.CurrentResponse!.ConfirmationSeconds, Is.Not.Null);
        }
        finally { release.Set(); }
        var result = await execution.WaitAsync(TimeSpan.FromSeconds(3));
        runtime.ConfirmResponse(result);
        Assert.That(runtime.CurrentResponse!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(runtime.CurrentResponse.ObservedBeforeConfirmation, Is.True);
    }

    [Test]
    public async Task ExceptionalCleanupStillUnsubscribesFromTransmissionStop()
    {
        await using var rig = await Rig.Open();
        var checks = 0;
        var runtime = new BmsInjectionItemRuntime(rig.Plan, rig.Plan.Tests[0].Definition.Id,
            rig.Session, rig.Transmitter.GetBmsInjectionClient(0), rig.Lease, () =>
            {
                // Construction and the first health check succeed; the manual clock never advances.
                if (Interlocked.Increment(ref checks) > 2) throw new InvalidOperationException("cleanup guard");
                return null;
            }, rig.Time);
        await WaitUntil(() => Volatile.Read(ref checks) >= 2);
        Assert.ThrowsAsync<InvalidOperationException>(async () => await runtime.DisposeAsync());
        var snapshot = runtime.CurrentResponse;
        Assert.That(snapshot!.ContextError, Is.Null);
        await rig.Transmitter.StopAllAsync();
        Assert.That(runtime.CurrentResponse, Is.EqualTo(snapshot), "Disposed items must not receive later stop notifications.");
        Assert.ThrowsAsync<InvalidOperationException>(async () => await runtime.DisposeAsync());
        Assert.That(rig.Lease.State.IsAuthorized(rig.Lease.Id), Is.True);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition()) await Task.Delay(1, timeout.Token);
    }

    private sealed class Rig : IAsyncDisposable
    {
        internal required VirtualDeviceScenario Scenario;
        internal required CanDeviceSessionManager Manager;
        internal required OnlineCanSession Session;
        internal required OnlineCanTransmitCoordinator Transmitter;
        internal required BmsInjectionRunLease Lease;
        internal required BmsInjectionSuitePlan Plan;
        internal ManualInjectionTimeProvider Time { get; } = new();
        internal string? ResourceError;

        internal static async Task<Rig> Open(bool preparation = false, double? manualValidity = null,
            double factor = 1, double offset = 0, int preparationExpected = 0, double preparationTimeout = 0, bool secondPreparation = false,
            bool enumerated = false)
        {
            var scenario = VirtualCanDeviceProviderTests.CreateScenario();
            var manager = new CanDeviceSessionManager([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
            var session = (await manager.OpenAsync((await manager.EnumerateAsync()).Single())).Session!;
            await session.ConfigureChannelAsync(VirtualCanDeviceProviderTests.ClassicConfiguration(0));
            await session.StartChannelAsync(0);
            var transmitter = new OnlineCanTransmitCoordinator(session, null);
            var lease = transmitter.GetBmsInjectionClient(0).TryAcquireRun()!;
            Assert.That(lease, Is.Not.Null);
            var signal = new CanSignalDefinition("Fault", 0, 8, SignalByteOrder.Intel, false, factor, offset, 0, 255, "", [],
                enumerated ? [new(0, "OFF"), new(1, "ON")] : []);
            var messages = new List<CanMessageDefinition> { new(0x100, CanFrameFormat.Standard, "Faults", 8, "BMS", [signal],
                CycleTime: new(50, CanMessageCycleSource.MessageAssignment)) };
            if (secondPreparation) messages.Add(new(0x200, CanFrameFormat.Standard, "Second", 8, "BMS", [signal],
                CycleTime: new(50, CanMessageCycleSource.MessageAssignment)));
            var database = new CanDatabase(messages);
            TestSignalCondition Condition(int value) => new()
            {
                Signal = new(0x100, CanFrameFormat.Standard, null, "Faults", "Fault", ""),
                Value = enumerated ? TestOperand.Enum(value, value == 0 ? "OFF" : "ON") : TestOperand.Numeric(value),
                DataValidity = manualValidity is { } duration ? new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = duration } : new()
            };
            var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
            var item = new TestInjectionDefinition { Name = "runtime", Steps = [step],
                PreparationTimeoutMilliseconds = TestOperand.Numeric(preparationTimeout),
                PreparationConditions = !preparation ? [] : secondPreparation ? [Condition(preparationExpected),
                    Condition(preparationExpected) with { Signal = new(0x200, CanFrameFormat.Standard, null, "Second", "Fault", "") }] : [Condition(preparationExpected)],
                Response = new() { TriggerStepId = step.Id, Target = Condition(1), ResponseMilliseconds = TestOperand.Numeric(100) } };
            var hash = new string('a', 64);
            var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "runtime", Dbc = new("test.dbc", hash),
                InjectionSuite = new() { Tests = [item] } };
            var plan = BmsInjectionSuitePreflight.Prepare(definition, database, hash);
            Assert.That(plan.Issues, Is.Empty);
            scenario.SendSubmitted = (request, _) =>
            {
                var bytes = request.Frame.Data.ToArray(); bytes[6] = 0;
                scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId,
                    CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
            };
            return new() { Scenario = scenario, Manager = manager, Session = session, Transmitter = transmitter,
                Lease = lease, Plan = plan.Plan! };
        }

        internal BmsInjectionItemRuntime CreateRuntime(int capacity = 65536, Guid? testId = null) => new(Plan, testId ?? Plan.Tests[0].Definition.Id,
            Session, Transmitter.GetBmsInjectionClient(0), Lease, () => ResourceError, Time, subscriptionCapacity: capacity);

        internal void Emit(ulong raw, byte value, uint id = 0x100) => Scenario.EnqueueReceiveBatch(0,
            [CanDeviceFrame.CreateClassicDataFrame(id, CanFrameFormat.Standard, [value, 0, 0, 0, 0, 0, 0, 0]).WithDeviceTimestamp(raw)]);

        internal void Advance(int milliseconds)
        { Scenario.Clock.Advance(TimeSpan.FromMilliseconds(milliseconds)); Time.Advance(TimeSpan.FromMilliseconds(milliseconds)); }

        public async ValueTask DisposeAsync()
        { Lease.Dispose(); await Transmitter.DisposeAsync(); await Manager.DisposeAsync(); }
    }
}
