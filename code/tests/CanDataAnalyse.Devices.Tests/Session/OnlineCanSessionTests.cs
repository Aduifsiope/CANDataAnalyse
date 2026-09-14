using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.Devices.Tests.Virtual;

namespace CanDataAnalyse.Devices.Tests.Session;

public sealed class OnlineCanSessionTests
{
    [Test]
    public async Task RejectsUnsupportedConfigurationBeforeCallingAdapter()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);

        var result = await session.ConfigureChannelAsync(new CanChannelConfiguration(
            3,
            CanProtocolType.ClassicCan,
            500_000,
            null,
            CanChannelMode.Normal));

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ChannelOutOfRange));
            Assert.That(scenario.ConfigureCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task TwoChannelsProduceOneStrictlyIncreasingSessionSequence()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, new byte[] { 1 }),
            CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, new byte[] { 2 }),
        });
        scenario.EnqueueReceiveBatch(1, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, new byte[] { 3 }),
        });
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "test",
            8,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);

        var frames = await ReadFrames(subscription, 3);

        Assert.Multiple(() =>
        {
            Assert.That(frames.Select(frame => frame.SessionSequence), Is.EqualTo(new long[] { 1, 2, 3 }));
            Assert.That(frames.GroupBy(frame => frame.AdapterBatchSequence)
                .Single(group => group.Count() == 2)
                .Select(frame => frame.BatchIndex), Is.EqualTo(new[] { 0, 1 }));
            Assert.That(frames.Select(frame => frame.ChannelIndex), Is.EquivalentTo(new[] { 0, 0, 1 }));
            Assert.That(frames.Select(frame => frame.HostTimestamp).Distinct().Count(), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CompleteSubscriptionOverflowPermanentlyLatchesIncompleteState()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(1, CanFrameFormat.Standard, new byte[] { 1 }),
            CanDeviceFrame.CreateClassicDataFrame(2, CanFrameFormat.Standard, new byte[] { 2 }),
        });
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "blocked-recorder",
            1,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);

        await WaitUntilAsync(() => session.GetSnapshot().Integrity == CanSessionIntegrity.Incomplete);
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Integrity, Is.EqualTo(CanSessionIntegrity.Incomplete));
            Assert.That(snapshot.CompleteSubscriptionOverflows, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task SuccessfulSendEntersFrameStreamButFailedSendDoesNot()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "test",
            4,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        var frame = CanDeviceFrame.CreateClassicDataFrame(
            0x123,
            CanFrameFormat.Standard,
            new byte[] { 1, 2 });

        var success = await session.SendAsync(new CanSendRequest(0, frame));
        var transmitted = await subscription.Reader.ReadAsync();
        scenario.SetSendResult(0, CanOperationResult.Failure(CanDeviceErrorCode.SendFailed));
        var failure = await session.SendAsync(new CanSendRequest(0, frame));

        Assert.Multiple(() =>
        {
            Assert.That(success.Succeeded, Is.True);
            Assert.That(transmitted.Direction, Is.EqualTo(CanFrameDirection.Transmit));
            Assert.That(transmitted.Frame.Data, Is.EqualTo(new byte[] { 1, 2 }));
            Assert.That(failure.Error?.Code, Is.EqualTo(CanDeviceErrorCode.SendFailed));
            Assert.That(subscription.Reader.TryRead(out _), Is.False);
            Assert.That(session.GetSnapshot().TotalTransmittedFrames, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ManagerAllowsOnlyOneActiveSessionAndReleasesItAfterClose()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var devices = await manager.EnumerateAsync();
        var first = await manager.OpenAsync(devices.Single());

        var second = await manager.OpenAsync(devices.Single());
        await first.Session!.CloseAsync();
        var third = await manager.OpenAsync(devices.Single());

        Assert.Multiple(() =>
        {
            Assert.That(first.Succeeded, Is.True);
            Assert.That(second.Error?.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
            Assert.That(third.Succeeded, Is.True);
        });
    }

    [Test]
    public async Task ListenOnlySendIsRejectedBeforeAdapterInvocation()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        var configured = await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(0, CanChannelMode.ListenOnly));
        var started = await session.StartChannelAsync(0);

        var result = await session.SendAsync(new CanSendRequest(
            0,
            CanDeviceFrame.CreateClassicDataFrame(
                0x123,
                CanFrameFormat.Standard,
                new byte[] { 1 })));

        Assert.Multiple(() =>
        {
            Assert.That(configured.Succeeded, Is.True);
            Assert.That(started.Succeeded, Is.True);
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ConfigurationNotSupported));
            Assert.That(scenario.SendCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task ChannelFaultDoesNotStopOtherRunningChannel()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);

        scenario.FaultChannel(0);
        await WaitUntilAsync(() => session.GetSnapshot().Channels[0].State == CanChannelState.Faulted);

        var snapshot = session.GetSnapshot();
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.DeviceState, Is.EqualTo(CanDeviceSessionState.Open));
            Assert.That(snapshot.Channels[0].State, Is.EqualTo(CanChannelState.Faulted));
            Assert.That(snapshot.Channels[1].State, Is.EqualTo(CanChannelState.Running));
        });
    }

    [Test]
    public async Task DeviceDisconnectFaultsAllRunningChannels()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);

        scenario.Disconnect(0);
        await WaitUntilAsync(() => session.GetSnapshot().DeviceState == CanDeviceSessionState.Faulted);

        var snapshot = session.GetSnapshot();
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Channels.Select(channel => channel.State),
                Is.All.EqualTo(CanChannelState.Faulted));
            Assert.That(snapshot.LastError?.Code, Is.EqualTo(CanDeviceErrorCode.DeviceDisconnected));
            Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.DeviceDisconnected));
        });
    }

    [Test]
    public async Task IngressOverflowDropsWholeBatchesAndReportsEveryFrame()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        for (var index = 0; index < 4; index++)
        {
            scenario.EnqueueReceiveBatch(0, new[]
            {
                CanDeviceFrame.CreateClassicDataFrame(
                    (uint)(0x100 + index),
                    CanFrameFormat.Standard,
                    new byte[] { (byte)index, (byte)index }),
            });
        }

        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(IngressBatchCapacity: 1));
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "test",
            8,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);

        await WaitUntilAsync(() => session.GetSnapshot().TotalReceivedFrames == 4);
        await WaitUntilAsync(() => session.GetSnapshot().Channels[0].ApplicationQueueOverflows > 0);
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Integrity, Is.EqualTo(CanSessionIntegrity.Incomplete));
            Assert.That(snapshot.Channels[0].ApplicationQueueOverflows, Is.InRange(1, 3));
            Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.ApplicationQueueOverflow));
        });
    }

    [Test]
    public async Task ClosingSessionCompletesFrameReadersAndIsIdempotent()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "test",
            4,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);

        var first = await session.CloseAsync();
        var second = await session.CloseAsync();

        Assert.Multiple(() =>
        {
            Assert.That(first.Succeeded, Is.True);
            Assert.That(second.Succeeded, Is.True);
            Assert.That(subscription.Reader.Completion.IsCompletedSuccessfully, Is.True);
            Assert.That(session.GetSnapshot().DeviceState, Is.EqualTo(CanDeviceSessionState.Closed));
        });
    }

    [Test]
    public async Task DeviceDropAndOverflowCountersLatchIncompleteIntegrity()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        scenario.EnqueueReceiveBatch(
            1,
            Array.Empty<CanDeviceFrame>(),
            devicePendingFrames: 17,
            knownDeviceDrops: 3,
            knownDeviceOverflows: 2);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 1);

        await WaitUntilAsync(() => session.GetSnapshot().Channels[1].KnownDeviceDrops == 3);
        var channel = session.GetSnapshot().Channels[1];

        Assert.Multiple(() =>
        {
            Assert.That(channel.DevicePendingFrames, Is.EqualTo(17));
            Assert.That(channel.KnownDeviceDrops, Is.EqualTo(3));
            Assert.That(channel.KnownDeviceOverflows, Is.EqualTo(2));
            Assert.That(session.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.Incomplete));
        });
    }

    [Test]
    public async Task SlowChannelReceiveDoesNotBlockOtherChannel()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        scenario.EnqueueReceiveBatch(
            0,
            new[]
            {
                CanDeviceFrame.CreateClassicDataFrame(
                    0x100,
                    CanFrameFormat.Standard,
                    new byte[] { 0 }),
            },
            delay: TimeSpan.FromMilliseconds(300));
        scenario.EnqueueReceiveBatch(1, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(
                0x101,
                CanFrameFormat.Standard,
                new byte[] { 1 }),
        });
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "test",
            4,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var first = await subscription.Reader.ReadAsync(timeout.Token);

        Assert.That(first.ChannelIndex, Is.EqualTo(1));
    }

    [Test]
    public async Task WallClockJumpDoesNotChangeMonotonicRelativeFrameTime()
    {
        var clock = new FakeHostClock();
        var scenario = VirtualCanDeviceProviderTests.CreateScenario(clock);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "test",
            4,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);

        clock.Advance(TimeSpan.FromSeconds(1));
        clock.MoveWallClock(TimeSpan.FromHours(1));
        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(
                0x100,
                CanFrameFormat.Standard,
                new byte[] { 1 }),
        });
        var frame = await subscription.Reader.ReadAsync();

        Assert.Multiple(() =>
        {
            Assert.That(frame.Frame.TimestampSeconds, Is.EqualTo(1).Within(1e-9));
            Assert.That(session.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.Complete));
            Assert.That(session.GetSnapshot().Diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.WallClockJumped));
        });
    }

    [Test]
    public async Task ChannelCanStopAndRestartWithoutAffectingOtherChannel()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);

        var stopped = await session.StopChannelAsync(0);
        var restarted = await session.StartChannelAsync(0);
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(stopped.Succeeded, Is.True);
            Assert.That(restarted.Succeeded, Is.True);
            Assert.That(snapshot.Channels.Select(channel => channel.State),
                Is.All.EqualTo(CanChannelState.Running));
        });
    }

    [Test]
    public async Task StartFailureReturnsChannelToConfiguredState()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetStartResult(0, CanOperationResult.Failure(
                CanDeviceErrorCode.ChannelStateInvalid,
                "Virtual start failure"));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        var configured = await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(0));

        var started = await session.StartChannelAsync(0);

        Assert.Multiple(() =>
        {
            Assert.That(configured.Succeeded, Is.True);
            Assert.That(started.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ChannelStateInvalid));
            Assert.That(session.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Configured));
            Assert.That(scenario.StartCallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CloseCancelsPendingSendAndCompletesWithinOneSecond()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendDelay(0, TimeSpan.FromSeconds(10));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        var sendTask = session.SendAsync(new CanSendRequest(
            0,
            CanDeviceFrame.CreateClassicDataFrame(
                0x123,
                CanFrameFormat.Standard,
                new byte[] { 1 }))).AsTask();
        await WaitUntilAsync(() => scenario.SendCallCount == 1);

        var closeTask = session.CloseAsync().AsTask();
        var completed = await Task.WhenAny(closeTask, Task.Delay(TimeSpan.FromSeconds(1)));
        var sendResult = await sendTask;

        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.SameAs(closeTask));
            Assert.That(sendResult.Error?.Code, Is.EqualTo(CanDeviceErrorCode.Canceled));
            Assert.That(closeTask.Result.Succeeded, Is.True);
        });
    }

    [Test]
    public async Task ReceiveAndSuccessfulTransmitShareOneSequenceSpace()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "test",
            4,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        var receivedFrame = CanDeviceFrame.CreateClassicDataFrame(
            0x100,
            CanFrameFormat.Standard,
            new byte[] { 1 });
        var sentFrame = CanDeviceFrame.CreateClassicDataFrame(
            0x101,
            CanFrameFormat.Standard,
            new byte[] { 2 });

        scenario.EnqueueReceiveBatch(0, new[] { receivedFrame });
        var sent = await session.SendAsync(new CanSendRequest(0, sentFrame));
        var frames = await ReadFrames(subscription, 2);

        Assert.Multiple(() =>
        {
            Assert.That(sent.Succeeded, Is.True);
            Assert.That(frames.Select(frame => frame.SessionSequence),
                Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(frames.Select(frame => frame.Direction),
                Is.EquivalentTo(new[] { CanFrameDirection.Receive, CanFrameDirection.Transmit }));
        });
    }

    [Test]
    public async Task ExplicitSuspendReportPermanentlyLatchesTimeContinuityLoss()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);

        session.ReportTimeContinuityLost();
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Integrity, Is.EqualTo(CanSessionIntegrity.TimeContinuityLost));
            Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.SystemSuspendOrResume));
        });
    }

    private static async Task<OnlineCanSession> OpenSession(CanDeviceSessionManager manager)
    {
        var device = (await manager.EnumerateAsync()).Single();
        var opened = await manager.OpenAsync(device);
        Assert.That(opened.Succeeded, Is.True, opened.Error?.DiagnosticMessage);
        return opened.Session!;
    }

    private static async Task ConfigureAndStart(OnlineCanSession session, int channel)
    {
        var configured = await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(channel));
        var started = await session.StartChannelAsync(channel);
        Assert.Multiple(() =>
        {
            Assert.That(configured.Succeeded, Is.True);
            Assert.That(started.Succeeded, Is.True);
        });
    }

    private static async Task<IReadOnlyList<OnlineCanFrame>> ReadFrames(
        OnlineCanFrameSubscription subscription,
        int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var frames = new List<OnlineCanFrame>(count);
        while (frames.Count < count)
        {
            frames.Add(await subscription.Reader.ReadAsync(timeout.Token));
        }

        return frames;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }
}
