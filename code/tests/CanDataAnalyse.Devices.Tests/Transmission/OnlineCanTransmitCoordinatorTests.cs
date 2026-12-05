using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Transmission;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.Devices.Tests.Virtual;

namespace CanDataAnalyse.Devices.Tests.Transmission;

public sealed class OnlineCanTransmitCoordinatorTests
{
    [Test]
    public async Task FailedAuditDisposalRetainsTheRunAndRetriesItsResourceCleanup()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
        var session = await OpenRunningSession(manager);
        var store = new FailingAuditStore(int.MaxValue) { DisposeFailuresRemaining = 1 };
        await using var coordinator = new OnlineCanTransmitCoordinator(session, Capability, null, _ => store);
        coordinator.UnlockChannel(0);
        var definition = new PeriodicTransmitDefinition(Guid.NewGuid(), "cleanup", CreateRequest(0),
            TimeSpan.FromMilliseconds(10), PeriodicTransmitEndMode.Count, 1, TimeSpan.Zero, TimeSpan.Zero);
        Assert.That(coordinator.Start(definition).Succeeded, Is.True);
        await WaitUntilAsync(() => !coordinator.GetSnapshots().Single().IsRunning);
        Assert.ThrowsAsync<IOException>(() => coordinator.DisposeAsync().AsTask());
        Assert.That(store.IsDisposed, Is.False);
        Assert.That(coordinator.GetSnapshots(), Has.Count.EqualTo(1));
        await coordinator.DisposeAsync();
        Assert.That(store.IsDisposed, Is.True);
        Assert.That(coordinator.GetSnapshots(), Is.Empty);
        Assert.That(scenario.SendCallCount, Is.EqualTo(1));
    }
    [Test]
    public async Task PeriodicLifetimeAndInjectionOwnershipAreMutuallyExclusiveAcrossCoordinators()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
        var session = await OpenRunningSession(manager);
        await using var first = new OnlineCanTransmitCoordinator(session, Capability);
        await using var second = new OnlineCanTransmitCoordinator(session, Capability);
        Assert.That(first.UnlockChannel(0).Succeeded, Is.True);
        var client = second.GetBmsInjectionClient(0);
        var definition = new PeriodicTransmitDefinition(Guid.NewGuid(), "lifetime", CreateRequest(0),
            TimeSpan.FromHours(1), PeriodicTransmitEndMode.Count, 2, TimeSpan.Zero, TimeSpan.Zero);
        Assert.That(first.Start(definition).Succeeded, Is.True);
        await WaitUntilAsync(() => scenario.SendCallCount == 1);
        Assert.That(client.TryAcquireRun(), Is.Null, "A sleeping periodic run still owns admission.");
        await first.StopAsync(definition.Id);
        using var lease = client.TryAcquireRun();
        Assert.That(lease, Is.Not.Null);
        var denied = first.Start(definition with { Id = Guid.NewGuid() });
        Assert.That(denied.Error!.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
        lease!.Dispose();
        Assert.That(first.Start(definition with { Id = Guid.NewGuid() }).Succeeded, Is.True);
        await first.StopAllAsync();
    }

    private static SoftwarePeriodicTransmitCapability Capability { get; } = new(
        TimeSpan.FromMilliseconds(10),
        TimeSpan.FromHours(1),
        TimeSpan.FromMilliseconds(1),
        32,
        TimeSpan.FromMilliseconds(5),
        "Test scheduler tolerance.");

    [Test]
    public async Task CountLimitedRunSendsFixedFrameAndRetainsFinalStatistics()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        await using var coordinator = new OnlineCanTransmitCoordinator(
            session,
            Capability with { VerifiedMaximumJitter = TimeSpan.FromMilliseconds(50) });
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var definition = new PeriodicTransmitDefinition(
            Guid.NewGuid(),
            "heartbeat",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(100),
            PeriodicTransmitEndMode.Count,
            3,
            TimeSpan.Zero,
            TimeSpan.Zero);

        var started = coordinator.Start(definition);
        await WaitUntilAsync(() => coordinator.GetSnapshots().Single().IsRunning == false);
        var snapshot = coordinator.GetSnapshots().Single();
        var audit = ReadCompleteAudit(coordinator, definition.Id);

        Assert.Multiple(() =>
        {
            Assert.That(started.Succeeded, Is.True);
            Assert.That(snapshot.EndReason, Is.EqualTo(PeriodicTransmitEndReason.Completed));
            Assert.That(snapshot.PlannedCount, Is.EqualTo(3));
            Assert.That(snapshot.SuccessfulCount, Is.EqualTo(3));
            Assert.That(snapshot.FailedCount, Is.Zero);
            Assert.That(snapshot.MissedCount, Is.Zero);
            Assert.That(snapshot.LastSubmittedAt, Is.Not.Null);
            Assert.That(snapshot.RetainedTransmitAuditCount, Is.EqualTo(3));
            Assert.That(audit.Entries.Select(entry => entry.AttemptNumber),
                Is.EqualTo(new long[] { 1, 2, 3 }));
            Assert.That(audit.Entries.Select(entry => entry.PlannedAt),
                Is.All.Not.Null);
            Assert.That(audit.Entries.Select(entry => entry.SubmittedAt),
                Is.All.Not.Null);
            Assert.That(audit.Entries.Select(entry => entry.Succeeded),
                Is.All.True);
            Assert.That(snapshot.DroppedTransmitAuditCount, Is.Zero);
            Assert.That(audit.DroppedEntryCount, Is.Zero);
            Assert.That(scenario.SendCallCount, Is.EqualTo(3));
        });
    }

    [Test]
    public async Task MissedCyclesRemainIndividuallyAuditableBeyondPreviousRetentionLimit()
    {
        const long requestedCount = 10_050;
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        var fastCapability = new SoftwarePeriodicTransmitCapability(
            TimeSpan.FromTicks(1),
            TimeSpan.FromSeconds(1),
            TimeSpan.FromTicks(1),
            1,
            TimeSpan.Zero,
            "Fast audit test scheduler.");
        await using var coordinator = new OnlineCanTransmitCoordinator(session, fastCapability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var definition = new PeriodicTransmitDefinition(
            Guid.NewGuid(),
            "audit-retention",
            CreateRequest(0),
            TimeSpan.FromTicks(1),
            PeriodicTransmitEndMode.Count,
            requestedCount,
            TimeSpan.Zero,
            TimeSpan.Zero);

        Assert.That(coordinator.Start(definition).Succeeded, Is.True);
        await WaitUntilAsync(() => coordinator.GetSnapshots().Single().IsRunning == false);
        var snapshot = coordinator.GetSnapshots().Single();
        var firstPage = coordinator.GetTransmitAuditPage(definition.Id, 1, 128)!;
        var audit = ReadCompleteAudit(coordinator, definition.Id, 128);

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.PlannedCount, Is.EqualTo(requestedCount));
            Assert.That(snapshot.MissedCount, Is.GreaterThan(0));
            Assert.That(firstPage.Entries, Has.Count.EqualTo(128));
            Assert.That(firstPage.TotalEntryCount, Is.EqualTo(requestedCount));
            Assert.That(firstPage.HasMore, Is.True);
            Assert.That(firstPage.NextAttemptNumber, Is.EqualTo(129));
            Assert.That(audit.Entries, Has.Count.EqualTo(requestedCount));
            Assert.That(audit.Entries.Count(entry => entry.WasMissed),
                Is.EqualTo(snapshot.MissedCount));
            Assert.That(audit.Entries.Where(entry => entry.WasMissed)
                .Select(entry => entry.SubmittedAt), Is.All.Null);
            Assert.That(audit.Entries.Select(entry => entry.AttemptNumber),
                Is.EqualTo(Enumerable.Range(1, (int)requestedCount).Select(value => (long)value)));
            Assert.That(audit.DroppedEntryCount, Is.Zero);
            Assert.That(snapshot.DroppedTransmitAuditCount, Is.Zero);
        });

        var released = coordinator.ReleaseCompletedRun(definition.Id);
        Assert.Multiple(() =>
        {
            Assert.That(released.Succeeded, Is.True);
            Assert.That(coordinator.GetSnapshots(), Is.Empty);
            Assert.That(coordinator.GetTransmitAuditPage(definition.Id, 1, 128), Is.Null);
        });
    }

    [Test]
    public async Task ScheduledPointBeyondJitterToleranceIsMissedInsteadOfSentLate()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        var timeProvider = new ManualTimeProvider();
        await using var coordinator = new OnlineCanTransmitCoordinator(
            session,
            Capability,
            timeProvider);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var definition = new PeriodicTransmitDefinition(
            Guid.NewGuid(),
            "jitter-boundary",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(10),
            PeriodicTransmitEndMode.Count,
            1,
            TimeSpan.Zero,
            TimeSpan.FromMilliseconds(100));

        Assert.That(coordinator.Start(definition).Succeeded, Is.True);
        await timeProvider.TimerCreated.WaitAsync(TimeSpan.FromSeconds(1));
        timeProvider.Advance(TimeSpan.FromMilliseconds(111));
        await WaitUntilAsync(() => coordinator.GetSnapshots().Single().IsRunning == false);
        var snapshot = coordinator.GetSnapshots().Single();
        var audit = coordinator.GetTransmitAuditPage(definition.Id, 1, 1)!.Entries.Single();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.PlannedCount, Is.EqualTo(1));
            Assert.That(snapshot.MissedCount, Is.EqualTo(1));
            Assert.That(snapshot.SuccessfulCount, Is.Zero);
            Assert.That(audit.WasMissed, Is.True);
            Assert.That(audit.SubmittedAt, Is.Null);
            Assert.That(scenario.SendCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task RapidPeriodicProgressNotificationsAreCoalescedButCompletionIsImmediate()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        await using var coordinator = new OnlineCanTransmitCoordinator(
            session,
            Capability with { VerifiedMaximumJitter = TimeSpan.FromMilliseconds(9) });
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var definition = new PeriodicTransmitDefinition(
            Guid.NewGuid(),
            "notification-throttle",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(10),
            PeriodicTransmitEndMode.Count,
            50,
            TimeSpan.Zero,
            TimeSpan.Zero);
        var notificationCount = 0;
        var completed = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.Changed += (_, _) =>
        {
            Interlocked.Increment(ref notificationCount);
            var snapshot = coordinator.GetSnapshots()
                .SingleOrDefault(run => run.DefinitionId == definition.Id);
            if (snapshot is { IsRunning: false })
            {
                completed.TrySetResult();
            }
        };

        Assert.That(coordinator.Start(definition).Succeeded, Is.True);
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var snapshot = coordinator.GetSnapshots().Single();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.EndReason, Is.EqualTo(PeriodicTransmitEndReason.Completed));
            Assert.That(snapshot.SuccessfulCount + snapshot.MissedCount, Is.EqualTo(50));
            Assert.That(notificationCount, Is.LessThan(15));
        });
    }

    [Test]
    public async Task AuditWriteFailureDoesNotTurnSuccessfulTransmitIntoFailedTransmit()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        var auditStore = new FailingAuditStore(successfulAppendLimit: 0);
        await using var coordinator = new OnlineCanTransmitCoordinator(
            session,
            Capability with { VerifiedMaximumJitter = TimeSpan.FromMilliseconds(50) },
            TimeProvider.System,
            _ => auditStore);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var definition = new PeriodicTransmitDefinition(
            Guid.NewGuid(),
            "audit-write-failure",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(100),
            PeriodicTransmitEndMode.Count,
            1,
            TimeSpan.Zero,
            TimeSpan.Zero);

        Assert.That(coordinator.Start(definition).Succeeded, Is.True);
        await WaitUntilAsync(() => coordinator.GetSnapshots().Single().IsRunning == false);
        var snapshot = coordinator.GetSnapshots().Single();
        var page = coordinator.GetTransmitAuditPage(definition.Id, 1, 100)!;

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.EndReason,
                Is.EqualTo(PeriodicTransmitEndReason.AuditPersistenceFailed));
            Assert.That(snapshot.PlannedCount, Is.EqualTo(1));
            Assert.That(snapshot.SuccessfulCount, Is.EqualTo(1));
            Assert.That(snapshot.FailedCount, Is.Zero);
            Assert.That(snapshot.MissedCount, Is.Zero);
            Assert.That(snapshot.RetainedTransmitAuditCount, Is.Zero);
            Assert.That(snapshot.DroppedTransmitAuditCount, Is.EqualTo(1));
            Assert.That(snapshot.AuditPersistenceError, Is.Not.Null);
            Assert.That(
                snapshot.PlannedCount,
                Is.EqualTo(snapshot.SuccessfulCount + snapshot.FailedCount + snapshot.MissedCount));
            Assert.That(
                snapshot.PlannedCount,
                Is.EqualTo(snapshot.RetainedTransmitAuditCount + snapshot.DroppedTransmitAuditCount));
            Assert.That(page.Entries, Is.Empty);
            Assert.That(page.DroppedEntryCount, Is.EqualTo(1));
            Assert.That(scenario.SendCallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task PartialMissedAuditWriteCountsEveryUnpersistedEntryAsDropped()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        var timeProvider = new ManualTimeProvider();
        var auditStore = new FailingAuditStore(successfulAppendLimit: 2);
        await using var coordinator = new OnlineCanTransmitCoordinator(
            session,
            Capability,
            timeProvider,
            _ => auditStore);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var definition = new PeriodicTransmitDefinition(
            Guid.NewGuid(),
            "partial-missed-audit",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(10),
            PeriodicTransmitEndMode.Count,
            5,
            TimeSpan.Zero,
            TimeSpan.FromMilliseconds(100));

        Assert.That(coordinator.Start(definition).Succeeded, Is.True);
        await timeProvider.TimerCreated.WaitAsync(TimeSpan.FromSeconds(1));
        timeProvider.Advance(TimeSpan.FromMilliseconds(156));
        await WaitUntilAsync(() => coordinator.GetSnapshots().Single().IsRunning == false);
        var snapshot = coordinator.GetSnapshots().Single();
        var page = coordinator.GetTransmitAuditPage(definition.Id, 1, 100)!;

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.EndReason,
                Is.EqualTo(PeriodicTransmitEndReason.AuditPersistenceFailed));
            Assert.That(snapshot.PlannedCount, Is.EqualTo(5));
            Assert.That(snapshot.SuccessfulCount, Is.Zero);
            Assert.That(snapshot.FailedCount, Is.Zero);
            Assert.That(snapshot.MissedCount, Is.EqualTo(5));
            Assert.That(snapshot.RetainedTransmitAuditCount, Is.EqualTo(2));
            Assert.That(snapshot.DroppedTransmitAuditCount, Is.EqualTo(3));
            Assert.That(page.Entries, Has.Count.EqualTo(2));
            Assert.That(page.Entries.Select(entry => entry.AttemptNumber),
                Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(page.DroppedEntryCount, Is.EqualTo(3));
            Assert.That(
                snapshot.PlannedCount,
                Is.EqualTo(snapshot.SuccessfulCount + snapshot.FailedCount + snapshot.MissedCount));
            Assert.That(
                snapshot.PlannedCount,
                Is.EqualTo(snapshot.RetainedTransmitAuditCount + snapshot.DroppedTransmitAuditCount));
            Assert.That(scenario.SendCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task AuditStoreCreationDoesNotHoldGateAndLosingStartRaceDisposesStore()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        using var factoryEntered = new ManualResetEventSlim();
        using var releaseFactory = new ManualResetEventSlim();
        var auditStore = new FailingAuditStore(int.MaxValue);
        await using var coordinator = new OnlineCanTransmitCoordinator(
            session,
            Capability,
            TimeProvider.System,
            _ =>
            {
                factoryEntered.Set();
                if (!releaseFactory.Wait(TimeSpan.FromSeconds(2)))
                {
                    throw new TimeoutException("Audit factory was not released by the test.");
                }

                return auditStore;
            });
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var definition = PeriodicTransmitDefinition.Continuous(
            "start-race",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(100));

        var startTask = Task.Run(() => coordinator.Start(definition));
        Assert.That(factoryEntered.Wait(TimeSpan.FromSeconds(1)), Is.True);
        var snapshotsTask = Task.Run(coordinator.GetSnapshots);
        var lockTask = Task.Run(() => coordinator.LockChannel(0));
        var snapshotsCompleted = await Task.WhenAny(
            snapshotsTask,
            Task.Delay(TimeSpan.FromMilliseconds(300)));
        var lockCompleted = await Task.WhenAny(
            lockTask,
            Task.Delay(TimeSpan.FromMilliseconds(300)));
        releaseFactory.Set();
        var result = await startTask.WaitAsync(TimeSpan.FromSeconds(1));
        await Task.WhenAll(snapshotsTask, lockTask).WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Multiple(() =>
        {
            Assert.That(snapshotsCompleted, Is.SameAs(snapshotsTask));
            Assert.That(lockCompleted, Is.SameAs(lockTask));
            Assert.That(snapshotsTask.Result, Is.Empty);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ChannelStateInvalid));
            Assert.That(auditStore.IsDisposed, Is.True);
            Assert.That(coordinator.GetSnapshots(), Is.Empty);
        });
    }

    [Test]
    public async Task StopAllCancelsEveryTaskAndRelocksEveryChannel()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager, 0, 1);
        await using var coordinator = new OnlineCanTransmitCoordinator(
            session,
            Capability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        Assert.That(coordinator.UnlockChannel(1).Succeeded, Is.True);
        coordinator.Start(PeriodicTransmitDefinition.Continuous(
            "CAN1",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(10)));
        coordinator.Start(PeriodicTransmitDefinition.Continuous(
            "CAN2",
            CreateRequest(1),
            TimeSpan.FromMilliseconds(10)));
        await WaitUntilAsync(() => scenario.SendCallCount >= 2);

        await coordinator.StopAllAsync();
        var runs = coordinator.GetSnapshots();
        var channels = session.GetSnapshot().Channels;

        Assert.Multiple(() =>
        {
            Assert.That(runs.Select(run => run.EndReason),
                Is.All.EqualTo(PeriodicTransmitEndReason.StopAll));
            Assert.That(runs.Select(run => run.IsRunning), Is.All.False);
            Assert.That(channels.Select(channel => channel.IsTransmitUnlocked), Is.All.False);
        });
    }

    [Test]
    public async Task StopAllCancelsQueuedAndActiveSingleSendsBeforeReturning()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendDelay(0, TimeSpan.FromSeconds(10));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        await using var coordinator = new OnlineCanTransmitCoordinator(session, Capability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);

        var first = coordinator.SendOnceAsync(CreateRequest(0)).AsTask();
        var second = coordinator.SendOnceAsync(CreateRequest(0)).AsTask();
        await WaitUntilAsync(() => scenario.SendCallCount == 1);

        var stop = coordinator.StopAllAsync().AsTask();
        var completed = await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(1)));
        await stop;
        var sendResults = await Task.WhenAll(first, second)
            .WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.SameAs(stop));
            Assert.That(sendResults.Select(result => result.Error?.Code),
                Is.All.EqualTo(CanDeviceErrorCode.Canceled));
            Assert.That(scenario.SendCallCount, Is.EqualTo(1));
            Assert.That(
                session.GetSnapshot().Channels
                    .Single(channel => channel.ChannelIndex == 0)
                    .IsTransmitUnlocked,
                Is.False);
        });
    }

    [Test]
    public async Task QueuedPeriodicRunDoesNotReportSubmissionBeforeAdapterIsCalled()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendDelay(0, TimeSpan.FromSeconds(10));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        await using var coordinator = new OnlineCanTransmitCoordinator(session, Capability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);

        var activeSend = coordinator.SendOnceAsync(CreateRequest(0)).AsTask();
        await WaitUntilAsync(() => scenario.SendCallCount == 1);
        var definition = new PeriodicTransmitDefinition(
            Guid.NewGuid(),
            "queued",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(100),
            PeriodicTransmitEndMode.Count,
            1,
            TimeSpan.Zero,
            TimeSpan.Zero);

        Assert.That(coordinator.Start(definition).Succeeded, Is.True);
        await WaitUntilAsync(() => coordinator.GetSnapshots().Single().PlannedCount == 1);

        Assert.That(coordinator.GetSnapshots().Single().LastSubmittedAt, Is.Null);

        await coordinator.StopAllAsync();
        var activeSendResult = await activeSend;
        var audit = coordinator.GetTransmitAuditPage(definition.Id, 1, 1)!.Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(activeSendResult.Error?.Code, Is.EqualTo(CanDeviceErrorCode.Canceled));
            Assert.That(audit.SubmittedAt, Is.Null);
            Assert.That(audit.Succeeded, Is.False);
            Assert.That(audit.Error?.Code, Is.EqualTo(CanDeviceErrorCode.Canceled));
        });
    }

    [Test]
    public async Task LockedChannelCannotStartPeriodicTask()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        await using var coordinator = new OnlineCanTransmitCoordinator(
            session,
            Capability);

        var result = coordinator.Start(PeriodicTransmitDefinition.Continuous(
            "locked",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(10)));

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(scenario.SendCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task DeclaredPeriodicCapabilityCanStartWithoutJitterVerificationMetadata()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        var unverifiedCapability = Capability with { VerifiedMaximumJitter = null };
        await using var coordinator = new OnlineCanTransmitCoordinator(
            session,
            unverifiedCapability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);

        var result = coordinator.Start(PeriodicTransmitDefinition.Continuous(
            "unverified",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(10)));

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.DefinitionId, Is.Not.Null);
            Assert.That(coordinator.GetSnapshots().Single().IsRunning, Is.True);
        });
        await coordinator.StopAsync(result.DefinitionId!.Value);
    }

    [Test]
    public async Task LockingChannelImmediatelyStopsSleepingPeriodicTask()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        await using var coordinator = new OnlineCanTransmitCoordinator(session, Capability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var definition = PeriodicTransmitDefinition.Continuous(
            "sleeping",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromMinutes(10));
        Assert.That(coordinator.Start(definition).Succeeded, Is.True);

        coordinator.LockChannel(0);
        await WaitUntilAsync(() => coordinator.GetSnapshots().Single().IsRunning == false);
        var snapshot = coordinator.GetSnapshots().Single();

        Assert.Multiple(() =>
        {
            Assert.That(
                snapshot.EndReason,
                Is.EqualTo(PeriodicTransmitEndReason.TransmissionLocked));
            Assert.That(snapshot.SuccessfulCount, Is.Zero);
            Assert.That(scenario.SendCallCount, Is.Zero);
            Assert.That(
                session.GetSnapshot().Channels
                    .Single(channel => channel.ChannelIndex == 0)
                    .IsTransmitUnlocked,
                Is.False);
        });
    }

    [Test]
    public async Task DeviceDisconnectImmediatelyStopsSleepingPeriodicTask()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        await using var coordinator = new OnlineCanTransmitCoordinator(session, Capability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var definition = PeriodicTransmitDefinition.Continuous(
            "sleeping",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromMinutes(10));
        Assert.That(coordinator.Start(definition).Succeeded, Is.True);

        scenario.Disconnect(0);
        await WaitUntilAsync(() =>
            session.GetSnapshot().DeviceState == CanDeviceSessionState.Faulted);
        await WaitUntilAsync(() => coordinator.GetSnapshots().Single().IsRunning == false);
        var snapshot = coordinator.GetSnapshots().Single();

        Assert.Multiple(() =>
        {
            Assert.That(
                snapshot.EndReason,
                Is.EqualTo(PeriodicTransmitEndReason.DeviceDisconnected));
            Assert.That(snapshot.SuccessfulCount, Is.Zero);
            Assert.That(scenario.SendCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task ChannelDriverFaultStopsOnlyThatChannelsSleepingPeriodicTask()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager, 0, 1);
        await using var coordinator = new OnlineCanTransmitCoordinator(session, Capability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        Assert.That(coordinator.UnlockChannel(1).Succeeded, Is.True);
        var can1 = PeriodicTransmitDefinition.Continuous(
            "CAN1 sleeping",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromMinutes(10));
        var can2 = PeriodicTransmitDefinition.Continuous(
            "CAN2 sleeping",
            CreateRequest(1),
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromMinutes(10));
        Assert.That(coordinator.Start(can1).Succeeded, Is.True);
        Assert.That(coordinator.Start(can2).Succeeded, Is.True);

        scenario.FaultChannel(0);
        await WaitUntilAsync(() =>
            session.GetSnapshot().Channels[0].State == CanChannelState.Faulted);
        await WaitUntilAsync(() =>
            coordinator.GetSnapshots().Single(run => run.DefinitionId == can1.Id).IsRunning == false);
        var snapshots = coordinator.GetSnapshots();

        Assert.Multiple(() =>
        {
            Assert.That(
                snapshots.Single(run => run.DefinitionId == can1.Id).EndReason,
                Is.EqualTo(PeriodicTransmitEndReason.DriverError));
            Assert.That(
                snapshots.Single(run => run.DefinitionId == can2.Id).IsRunning,
                Is.True);
            Assert.That(session.GetSnapshot().Channels[0].IsTransmitUnlocked, Is.False);
            Assert.That(session.GetSnapshot().Channels[1].IsTransmitUnlocked, Is.True);
        });

        await coordinator.StopAllAsync();
    }

    [Test]
    public async Task DriverFailureStopsAndLocksOnlyTheAffectedChannelsWork()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendResult(0, CanOperationResult.Failure(
                CanDeviceErrorCode.InternalError,
                "Virtual driver rejected the transmit request.",
                "VIRTUAL_SEND_FAILED",
                true));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager, 0, 1);
        await using var coordinator = new OnlineCanTransmitCoordinator(session, Capability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        Assert.That(coordinator.UnlockChannel(1).Succeeded, Is.True);
        var can1 = PeriodicTransmitDefinition.Continuous(
            "CAN1 sleeping",
            CreateRequest(0),
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromMinutes(10));
        var can2 = PeriodicTransmitDefinition.Continuous(
            "CAN2 sleeping",
            CreateRequest(1),
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromMinutes(10));
        Assert.That(coordinator.Start(can1).Succeeded, Is.True);
        Assert.That(coordinator.Start(can2).Succeeded, Is.True);

        var result = await coordinator.SendOnceAsync(CreateRequest(0));
        await WaitUntilAsync(() =>
            coordinator.GetSnapshots().Single(run => run.DefinitionId == can1.Id).IsRunning == false);
        var snapshots = coordinator.GetSnapshots();
        var channels = session.GetSnapshot().Channels;

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.InternalError));
            Assert.That(
                snapshots.Single(run => run.DefinitionId == can1.Id).EndReason,
                Is.EqualTo(PeriodicTransmitEndReason.DriverError));
            Assert.That(
                snapshots.Single(run => run.DefinitionId == can2.Id).IsRunning,
                Is.True);
            Assert.That(channels[0].State, Is.EqualTo(CanChannelState.Faulted));
            Assert.That(channels[0].IsTransmitUnlocked, Is.False);
            Assert.That(channels[1].State, Is.EqualTo(CanChannelState.Running));
            Assert.That(channels[1].IsTransmitUnlocked, Is.True);
        });

        await coordinator.StopAllAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OrdinaryPeriodicSendFailureStopsOnlyItsRunAndKeepsReception(bool isRecoverable)
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendResult(0, CanOperationResult.Failure(CanDeviceErrorCode.SendFailed,
                "No frame was transmitted.", isRecoverable: isRecoverable));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) }, scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager, 0, 1);
        using var subscription = session.Frames.Subscribe("periodic-failure-receive", 8,
            OnlineFrameDeliveryClass.Complete);
        await using var coordinator = new OnlineCanTransmitCoordinator(session, Capability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        Assert.That(coordinator.UnlockChannel(1).Succeeded, Is.True);
        var sleeping = PeriodicTransmitDefinition.Continuous("Unaffected run", CreateRequest(0),
            TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(10));
        var failing = PeriodicTransmitDefinition.Continuous("Failing run", CreateRequest(0),
            TimeSpan.FromSeconds(1));
        Assert.That(coordinator.Start(sleeping).Succeeded, Is.True);
        Assert.That(coordinator.Start(failing).Succeeded, Is.True);
        await WaitUntilAsync(() => !coordinator.GetSnapshots().Single(run => run.DefinitionId == failing.Id).IsRunning);
        var snapshot = coordinator.GetSnapshots().Single(run => run.DefinitionId == failing.Id);
        Assert.That(snapshot.EndReason, Is.EqualTo(PeriodicTransmitEndReason.SendFailed));
        Assert.That(snapshot.FailedCount, Is.EqualTo(1));
        Assert.That(snapshot.PlannedCount, Is.EqualTo(1));
        Assert.That(coordinator.GetTransmitAuditPage(failing.Id, 1, 10)!.Entries, Has.Count.EqualTo(1));
        Assert.That(coordinator.GetSnapshots().Single(run => run.DefinitionId == sleeping.Id).IsRunning, Is.True);
        Assert.That(session.GetSnapshot().Channels.Select(channel => channel.State), Is.All.EqualTo(CanChannelState.Running));
        scenario.EnqueueReceiveBatch(0, new[] { CreateRequest(0).Frame });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.That((await subscription.Reader.ReadAsync(timeout.Token)).Direction, Is.EqualTo(CanFrameDirection.Receive));
        scenario.SetSendResult(0, CanOperationResult.Success());
        Assert.That((await coordinator.SendOnceAsync(CreateRequest(0))).Succeeded, Is.True);
        await coordinator.StopAllAsync();
    }

    [Test]
    public async Task LockingChannelCancelsActiveSingleSendBeforeReturningControl()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendDelay(0, TimeSpan.FromSeconds(10));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        await using var coordinator = new OnlineCanTransmitCoordinator(session, Capability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var send = coordinator.SendOnceAsync(CreateRequest(0)).AsTask();
        await WaitUntilAsync(() => scenario.SendCallCount == 1);

        coordinator.LockChannel(0);
        var result = await send.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.Canceled));
            Assert.That(session.GetSnapshot().Channels[0].IsTransmitUnlocked, Is.False);
        });
    }

    [Test]
    public async Task ChannelDriverFaultCancelsActiveSingleSend()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendDelay(0, TimeSpan.FromSeconds(10));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenRunningSession(manager);
        await using var coordinator = new OnlineCanTransmitCoordinator(session, Capability);
        Assert.That(coordinator.UnlockChannel(0).Succeeded, Is.True);
        var send = coordinator.SendOnceAsync(CreateRequest(0)).AsTask();
        await WaitUntilAsync(() => scenario.SendCallCount == 1);

        scenario.FaultChannel(0);
        var result = await send.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.Canceled));
            Assert.That(session.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Faulted));
            Assert.That(session.GetSnapshot().Channels[0].IsTransmitUnlocked, Is.False);
        });
    }

    private static CanSendRequest CreateRequest(int channelIndex) =>
        new(
            channelIndex,
            CanDeviceFrame.CreateClassicDataFrame(
                0x123,
                CanFrameFormat.Standard,
                new byte[] { 1, 2, 3 }));

    private static async Task<OnlineCanSession> OpenRunningSession(
        CanDeviceSessionManager manager,
        params int[] channels)
    {
        if (channels.Length == 0)
        {
            channels = new[] { 0 };
        }

        var device = (await manager.EnumerateAsync()).Single();
        var opened = await manager.OpenAsync(device);
        foreach (var channel in channels)
        {
            await opened.Session!.ConfigureChannelAsync(
                VirtualCanDeviceProviderTests.ClassicConfiguration(channel));
            await opened.Session.StartChannelAsync(channel);
        }

        return opened.Session!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    private static PeriodicTransmitAuditPage ReadCompleteAudit(
        OnlineCanTransmitCoordinator coordinator,
        Guid definitionId,
        int pageSize = 500)
    {
        var entries = new List<PeriodicTransmitAuditEntry>();
        long nextAttemptNumber = 1;
        long totalEntryCount = 0;
        long droppedEntryCount = 0;
        while (true)
        {
            var page = coordinator.GetTransmitAuditPage(
                definitionId,
                nextAttemptNumber,
                pageSize) ?? throw new AssertionException("Audit run was not found.");
            totalEntryCount = page.TotalEntryCount;
            droppedEntryCount = page.DroppedEntryCount;
            entries.AddRange(page.Entries);
            if (!page.HasMore)
            {
                return new PeriodicTransmitAuditPage(
                    definitionId,
                    1,
                    totalEntryCount,
                    entries,
                    droppedEntryCount);
            }

            nextAttemptNumber = page.NextAttemptNumber;
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly object _gate = new();
        private readonly List<ManualTimer> _timers = new();
        private readonly TaskCompletionSource _timerCreated = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private long _timestamp;

        public Task TimerCreated => _timerCreated.Task;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override long GetTimestamp()
        {
            lock (_gate)
            {
                return _timestamp;
            }
        }

        public override DateTimeOffset GetUtcNow() =>
            DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            ArgumentNullException.ThrowIfNull(callback);
            ManualTimer timer;
            lock (_gate)
            {
                timer = new ManualTimer(this, callback, state, dueTime, period);
                _timers.Add(timer);
                _timerCreated.TrySetResult();
            }

            return timer;
        }

        public void Advance(TimeSpan elapsed)
        {
            List<ManualTimer> due;
            lock (_gate)
            {
                _timestamp = checked(_timestamp + elapsed.Ticks);
                due = _timers.Where(timer => timer.IsDue(_timestamp)).ToList();
                foreach (var timer in due)
                {
                    timer.AdvanceAfterFire(_timestamp);
                }
            }

            foreach (var timer in due)
            {
                timer.Fire();
            }
        }

        private void Change(ManualTimer timer, TimeSpan dueTime, TimeSpan period)
        {
            lock (_gate)
            {
                timer.ChangeCore(_timestamp, dueTime, period);
            }
        }

        private void Remove(ManualTimer timer)
        {
            lock (_gate)
            {
                _timers.Remove(timer);
            }
        }

        private sealed class ManualTimer : ITimer
        {
            private readonly ManualTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private long _nextTimestamp;
            private TimeSpan _period;
            private bool _disposed;

            public ManualTimer(
                ManualTimeProvider owner,
                TimerCallback callback,
                object? state,
                TimeSpan dueTime,
                TimeSpan period)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                ChangeCore(owner._timestamp, dueTime, period);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (_disposed)
                {
                    return false;
                }

                _owner.Change(this, dueTime, period);
                return true;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _owner.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }

            public bool IsDue(long timestamp) => !_disposed && timestamp >= _nextTimestamp;

            public void AdvanceAfterFire(long timestamp)
            {
                if (_period == Timeout.InfiniteTimeSpan)
                {
                    _nextTimestamp = long.MaxValue;
                    return;
                }

                _nextTimestamp = checked(timestamp + _period.Ticks);
            }

            public void Fire() => _callback(_state);

            public void ChangeCore(long timestamp, TimeSpan dueTime, TimeSpan period)
            {
                _period = period;
                _nextTimestamp = dueTime == Timeout.InfiniteTimeSpan
                    ? long.MaxValue
                    : checked(timestamp + dueTime.Ticks);
            }
        }
    }

    private sealed class FailingAuditStore : IPeriodicTransmitAuditStore
    {
        private readonly int _successfulAppendLimit;
        private readonly List<PeriodicTransmitAuditEntry> _entries = new();

        public FailingAuditStore(int successfulAppendLimit)
        {
            _successfulAppendLimit = successfulAppendLimit;
        }

        public long Count => _entries.Count;

        public bool IsDisposed { get; private set; }
        public int DisposeFailuresRemaining { get; set; }

        public void Append(PeriodicTransmitAuditEntry entry)
        {
            if (_entries.Count >= _successfulAppendLimit)
            {
                throw new IOException("Injected audit write failure.");
            }

            _entries.Add(entry);
        }

        public PeriodicTransmitAuditStorePage ReadPage(
            long startAttemptNumber,
            int maximumEntries)
        {
            var entries = _entries
                .Where(entry => entry.AttemptNumber >= startAttemptNumber)
                .Take(maximumEntries)
                .ToArray();
            return new PeriodicTransmitAuditStorePage(_entries.Count, entries);
        }

        public void Dispose()
        {
            if (DisposeFailuresRemaining-- > 0) throw new IOException("Injected audit disposal failure.");
            IsDisposed = true;
        }
    }
}
