using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.Devices.Tests.Virtual;

namespace CanDataAnalyse.Devices.Tests.Session;

public sealed class OnlineCanSessionTests
{
    [Test]
    public async Task ExplicitTransmitLockBlocksSendUntilNormalRunningChannelIsUnlocked()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        var request = new CanSendRequest(
            0,
            CanDeviceFrame.CreateClassicDataFrame(
                0x123,
                CanFrameFormat.Standard,
                new byte[] { 1 }));

        var locked = await session.SendAsync(request);
        var unlocked = session.UnlockTransmission(0);
        var sent = await session.SendAsync(request);

        Assert.Multiple(() =>
        {
            Assert.That(locked.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ChannelStateInvalid));
            Assert.That(unlocked.Succeeded, Is.True);
            Assert.That(sent.Succeeded, Is.True);
            Assert.That(session.GetSnapshot().Channels[0].IsTransmitUnlocked, Is.True);
            Assert.That(scenario.SendCallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task StartingChannelAgainRelocksTransmission()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        Assert.That(session.UnlockTransmission(0).Succeeded, Is.True);

        await session.StopChannelAsync(0);
        await session.StartChannelAsync(0);
        var snapshot = session.GetSnapshot().Channels[0];
        var result = await session.SendAsync(new CanSendRequest(
            0,
            CanDeviceFrame.CreateClassicDataFrame(
                0x123,
                CanFrameFormat.Standard,
                new byte[] { 1 })));

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Configuration?.Mode, Is.EqualTo(CanChannelMode.Normal));
            Assert.That(snapshot.IsTransmitUnlocked, Is.False);
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ChannelStateInvalid));
            Assert.That(scenario.SendCallCount, Is.Zero);
        });
    }

    [Test]
    public async Task ListenOnlyChannelCannotBeUnlocked()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenSession(manager);
        await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(0, CanChannelMode.ListenOnly));
        await session.StartChannelAsync(0);

        var result = session.UnlockTransmission(0);

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ChannelStateInvalid));
            Assert.That(session.GetSnapshot().Channels[0].IsTransmitUnlocked, Is.False);
        });
    }

    [Test]
    public async Task StartReturnsWhileSynchronouslyCompletingAdapterContinuesReceiving()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetContinuousReceive(
                0,
                CanDeviceFrame.CreateClassicDataFrame(
                    0x100,
                    CanFrameFormat.Standard,
                    new byte[] { 1 }));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(IngressBatchCapacity: 64));
        var session = await OpenSession(manager);
        var configured = await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(0));
        Assert.That(configured.Succeeded, Is.True);

        var startTask = Task.Run(async () => await session.StartChannelAsync(0));
        await WaitUntilAsync(() => scenario.GetReceiveCallCount(0) >= 100);
        var completed = await Task.WhenAny(startTask, Task.Delay(TimeSpan.FromMilliseconds(100)));

        scenario.StopContinuousReceive(0);
        var startResult = await startTask.WaitAsync(TimeSpan.FromSeconds(1));
        await session.CloseAsync();

        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.SameAs(startTask));
            Assert.That(startResult.Succeeded, Is.True);
        });
    }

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
    public async Task DriverFailureFaultsAndRelocksOnlyTheAffectedChannel()
    {
        var failure = CanOperationResult.Failure(
            CanDeviceErrorCode.InternalError,
            "Virtual driver rejected the transmit request.",
            "VIRTUAL_SEND_FAILED",
            true);
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendResult(0, failure);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);
        Assert.That(session.UnlockTransmission(0).Succeeded, Is.True);
        Assert.That(session.UnlockTransmission(1).Succeeded, Is.True);
        var result = await session.SendAsync(new CanSendRequest(
            0,
            CanDeviceFrame.CreateClassicDataFrame(
                0x123,
                CanFrameFormat.Standard,
                new byte[] { 1 })));
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.InternalError));
            Assert.That(snapshot.DeviceState, Is.EqualTo(CanDeviceSessionState.Open));
            Assert.That(snapshot.Channels[0].State, Is.EqualTo(CanChannelState.Faulted));
            Assert.That(snapshot.Channels[0].IsTransmitUnlocked, Is.False);
            Assert.That(snapshot.Channels[1].State, Is.EqualTo(CanChannelState.Running));
            Assert.That(snapshot.Channels[1].IsTransmitUnlocked, Is.True);
            Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.ChannelFaulted));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OrdinarySendFailureKeepsReceivingAndAllowsExplicitRetry(bool isRecoverable)
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendResult(0, CanOperationResult.Failure(CanDeviceErrorCode.SendFailed,
                "No frame was transmitted.", isRecoverable: isRecoverable));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) }, scenario.Clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe("receive-after-send-failure", 8,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);
        Assert.That(session.UnlockTransmission(0).Succeeded, Is.True);
        var frame = CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, new byte[] { 1 });
        Assert.That((await session.SendAsync(new CanSendRequest(0, frame))).Error?.Code,
            Is.EqualTo(CanDeviceErrorCode.SendFailed));
        var snapshot = session.GetSnapshot();
        Assert.That(snapshot.Channels.Select(channel => channel.State), Is.All.EqualTo(CanChannelState.Running));
        Assert.That(snapshot.Channels[0].IsTransmitUnlocked, Is.True);
        Assert.That(snapshot.LastError?.Code, Is.EqualTo(CanDeviceErrorCode.SendFailed));
        Assert.That(snapshot.Diagnostics.Select(item => item.Code), Does.Not.Contain(CanSessionDiagnosticCode.ChannelFaulted));
        scenario.EnqueueReceiveBatch(0, new[] { frame });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var received = await subscription.Reader.ReadAsync(timeout.Token);
        Assert.That(received.Direction, Is.EqualTo(CanFrameDirection.Receive));
        Assert.That(session.GetSnapshot().TotalTransmittedFrames, Is.Zero);
        scenario.SetSendResult(0, CanOperationResult.Success());
        Assert.That((await session.SendAsync(new CanSendRequest(0, frame))).Succeeded, Is.True);
        Assert.That((await subscription.Reader.ReadAsync(timeout.Token)).Direction, Is.EqualTo(CanFrameDirection.Transmit));
        Assert.That(scenario.StartCallCount, Is.EqualTo(2), "Retry must not restart either channel.");
    }

    [Test]
    public async Task SendReportingDeviceDisconnectFaultsSessionAndAllChannels()
    {
        var disconnected = CanOperationResult.Failure(
            CanDeviceErrorCode.DeviceDisconnected,
            "Virtual device disconnected during send.");
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendResult(0, disconnected);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);

        var result = await session.SendAsync(new CanSendRequest(
            0,
            CanDeviceFrame.CreateClassicDataFrame(
                0x123,
                CanFrameFormat.Standard,
                new byte[] { 1 })));
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.DeviceDisconnected));
            Assert.That(snapshot.DeviceState, Is.EqualTo(CanDeviceSessionState.Faulted));
            Assert.That(snapshot.Channels.Select(channel => channel.State),
                Is.All.EqualTo(CanChannelState.Faulted));
        });
    }

    [Test]
    public async Task ConfigureReportingDeviceDisconnectFaultsSession()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetConfigureResult(0, CanOperationResult.Failure(
                CanDeviceErrorCode.DeviceDisconnected,
                "Virtual device disconnected during configuration."));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);

        var result = await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(0));

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.DeviceDisconnected));
            Assert.That(session.GetSnapshot().DeviceState, Is.EqualTo(CanDeviceSessionState.Faulted));
        });
    }

    [Test]
    public async Task StartReportingDeviceDisconnectFaultsSession()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetStartResult(0, CanOperationResult.Failure(
                CanDeviceErrorCode.DeviceDisconnected,
                "Virtual device disconnected during start."));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(0));

        var result = await session.StartChannelAsync(0);

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.DeviceDisconnected));
            Assert.That(session.GetSnapshot().DeviceState, Is.EqualTo(CanDeviceSessionState.Faulted));
            Assert.That(session.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Faulted));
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
    public async Task DeviceDisconnectDrainsIngressBeforeFaultingCompleteFrameStream()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) }, scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "disconnect-recorder", 8, OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(0x120, CanFrameFormat.Standard, new byte[] { 1 }),
            CanDeviceFrame.CreateClassicDataFrame(0x121, CanFrameFormat.Standard, new byte[] { 2 }),
        });
        scenario.Disconnect(0);

        var frames = await ReadFrames(subscription, 2);
        var error = Assert.ThrowsAsync<CanDeviceOperationException>(async () =>
            await subscription.Reader.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Multiple(() =>
        {
            Assert.That(error!.Error.Code, Is.EqualTo(CanDeviceErrorCode.DeviceDisconnected));
            Assert.That(frames.Select(frame => frame.Frame.Id),
                Is.EqualTo(new uint[] { 0x120, 0x121 }));
            Assert.That(session.GetSnapshot().DeviceState, Is.EqualTo(CanDeviceSessionState.Faulted));
        });
    }

    [Test]
    public async Task ReceiveDisconnectFaultsConfiguredChannelsToo()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(1));

        scenario.Disconnect(0);
        await WaitUntilAsync(() =>
            session.GetSnapshot().DeviceState == CanDeviceSessionState.Faulted);
        var snapshot = session.GetSnapshot();

        Assert.That(snapshot.Channels.Select(channel => channel.State),
            Is.All.EqualTo(CanChannelState.Faulted));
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
    public async Task EmptyReceiveBatchDoesNotPublishOrChangeLastReceiveTime()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .EnqueueReceiveBatch(0, Array.Empty<CanDeviceFrame>());
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "empty-batch",
            4,
            OnlineFrameDeliveryClass.Complete);

        await ConfigureAndStart(session, 0);
        await WaitUntilAsync(() => scenario.GetReceiveCallCount(0) == 1);
        await Task.Delay(25);
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Channels[0].LastReceiveTime, Is.Null);
            Assert.That(snapshot.Channels[0].IngressQueueDepth, Is.Zero);
            Assert.That(snapshot.Integrity, Is.EqualTo(CanSessionIntegrity.Complete));
            Assert.That(subscription.Reader.TryRead(out _), Is.False);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ErrorFramesProduceDiagnosticWithoutDroppingValidFramesOrMarkingDataLoss(
        bool includeDataFrame)
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        var frames = includeDataFrame
            ? new[] { CanDeviceFrame.CreateClassicDataFrame(
                0x123,
                CanFrameFormat.Standard,
                new byte[] { 1 }) }
            : Array.Empty<CanDeviceFrame>();
        scenario.EnqueueReceiveBatch(0, frames, reportedErrorFrames: 1);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);

        await WaitUntilAsync(() => session.GetSnapshot().Diagnostics.Any(item =>
            item.Code == CanSessionDiagnosticCode.DeviceErrorFrameReported));
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Integrity, Is.EqualTo(CanSessionIntegrity.Complete));
            Assert.That(snapshot.Channels[0].State, Is.EqualTo(CanChannelState.Running));
            Assert.That(snapshot.Channels[0].TotalReceivedFrames,
                Is.EqualTo(includeDataFrame ? 1 : 0));
            Assert.That(snapshot.Channels[0].LastReceiveTime.HasValue,
                Is.EqualTo(includeDataFrame));
        });
    }

    [Test]
    public async Task IngressQueueDepthReturnsToZeroAfterAllBatchesAreDispatched()
    {
        const int batchCount = 2_000;
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        for (var index = 0; index < batchCount; index++)
        {
            scenario.EnqueueReceiveBatch(0, new[]
            {
                CanDeviceFrame.CreateClassicDataFrame(
                    0x100,
                    CanFrameFormat.Standard,
                    BitConverter.GetBytes(index)),
            });
        }

        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(IngressBatchCapacity: batchCount));
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "queue-depth",
            batchCount,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);

        await ReadFrames(subscription, batchCount);
        await WaitUntilAsync(() =>
            session.GetSnapshot().Channels[0].IngressQueueDepth == 0);
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(snapshot.TotalReceivedFrames, Is.EqualTo(batchCount));
            Assert.That(snapshot.Channels[0].IngressQueueDepth, Is.Zero);
            Assert.That(snapshot.Channels[0].ApplicationQueueOverflows, Is.Zero);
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
    public async Task WallClockJumpDoesNotChangeDeviceRelativeFrameTime()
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
            Assert.That(frame.Frame.TimestampSeconds, Is.Zero.Within(1e-9));
            Assert.That(frame.DeviceRelativeTimeSeconds, Is.Zero.Within(1e-9));
            Assert.That(session.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.Complete));
            Assert.That(session.GetSnapshot().Diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.WallClockJumped));
        });
    }

    [Test]
    public async Task ReceiveFramesUseDeclaredDeviceCounterResolution()
    {
        var clock = new FakeHostClock();
        var scenario = VirtualCanDeviceProviderTests.CreateScenario(clock);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "device-time-test",
            4,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);

        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(
                0x100,
                CanFrameFormat.Standard,
                new byte[] { 1 },
                deviceTimestampRaw: 50_000),
        });
        var first = await subscription.Reader.ReadAsync();
        clock.Advance(TimeSpan.FromHours(3));
        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(
                0x100,
                CanFrameFormat.Standard,
                new byte[] { 2 },
                deviceTimestampRaw: 50_250),
        });
        var second = await subscription.Reader.ReadAsync();
        var snapshot = session.GetSnapshot();
        var timeDomain = snapshot.DeviceTimeDomains.Single();

        Assert.Multiple(() =>
        {
            Assert.That(first.DeviceRelativeTimeSeconds, Is.Zero.Within(1e-12));
            Assert.That(second.DeviceRelativeTimeSeconds, Is.EqualTo(0.25).Within(1e-12));
            Assert.That(second.Frame.TimestampSeconds, Is.EqualTo(0.25).Within(1e-12));
            Assert.That(second.DeviceTimestampResolutionSeconds,
                Is.EqualTo(0.001).Within(1e-12));
            Assert.That(first.DeviceTimeZeroRaw, Is.EqualTo(50_000));
            Assert.That(second.DeviceTimeZeroRaw, Is.EqualTo(50_000));
            Assert.That(first.DeviceTimeWrapCount, Is.Zero);
            Assert.That(second.DeviceTimeWrapCount, Is.Zero);
            Assert.That(second.HostTimestamp - first.HostTimestamp,
                Is.EqualTo(TimeSpan.FromHours(3)));
            Assert.That(snapshot.PrimaryTimeSource,
                Is.EqualTo(CanSessionPrimaryTimeSource.DeviceRelativeTime));
            Assert.That(snapshot.DeviceTimestampCapability,
                Is.SameAs(session.Device.Capabilities.DeviceTimestamp));
            Assert.That(timeDomain.DomainId, Is.EqualTo(second.DeviceTimeDomainId));
            Assert.That(timeDomain.ZeroRawTimestamp, Is.EqualTo(50_000));
            Assert.That(timeDomain.Epoch, Is.Zero);
            Assert.That(timeDomain.WrapCount, Is.Zero);
            Assert.That(timeDomain.Continuity,
                Is.EqualTo(CanDeviceTimeDomainContinuity.Continuous));
        });
    }

    [Test]
    public async Task InvalidDeviceTimestampDoesNotFallBackToHostTime()
    {
        var clock = new FakeHostClock();
        var scenario = VirtualCanDeviceProviderTests.CreateScenario(clock);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "invalid-device-time-test",
            2,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        clock.Advance(TimeSpan.FromHours(2));
        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(
                0x100,
                CanFrameFormat.Standard,
                new byte[] { 1 },
                deviceTimestampRaw: (ulong)uint.MaxValue + 1),
        });

        var frame = await subscription.Reader.ReadAsync();
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(frame.DeviceRelativeTimeSeconds, Is.Null);
            Assert.That(frame.Frame.TimestampSeconds, Is.NaN);
            Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.DeviceTimestampUnavailable));
        });
    }

    [Test]
    public async Task UnexpectedForwardDeviceTimestampJumpStartsNewSessionEpoch()
    {
        var clock = new FakeHostClock();
        var scenario = VirtualCanDeviceProviderTests.CreateScenario(clock);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "device-time-jump-test",
            4,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(
                0x100,
                CanFrameFormat.Standard,
                new byte[] { 1 },
                deviceTimestampRaw: 100),
            CanDeviceFrame.CreateClassicDataFrame(
                0x100,
                CanFrameFormat.Standard,
                new byte[] { 2 },
                deviceTimestampRaw: uint.MaxValue - 100UL),
        });

        _ = await subscription.Reader.ReadAsync();
        var afterJump = await subscription.Reader.ReadAsync();
        var snapshot = session.GetSnapshot();
        var domain = snapshot.DeviceTimeDomains.Single();

        Assert.Multiple(() =>
        {
            Assert.That(afterJump.DeviceRelativeTimeSeconds, Is.Zero);
            Assert.That(afterJump.DeviceTimeEpoch, Is.EqualTo(1));
            Assert.That(snapshot.Integrity,
                Is.EqualTo(CanSessionIntegrity.TimeContinuityLost));
            Assert.That(domain.ZeroRawTimestamp, Is.EqualTo(uint.MaxValue - 100UL));
            Assert.That(domain.Continuity,
                Is.EqualTo(CanDeviceTimeDomainContinuity.ContinuityLost));
            Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.DeviceTimestampContinuityLost));
        });
    }

    [Test]
    public async Task BackwardDeviceTimestampFrameIsNotPublishedAndTheTimelineResumes()
    {
        var clock = new FakeHostClock();
        var scenario = VirtualCanDeviceProviderTests.CreateScenario(clock);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "device-time-backward-test",
            4,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, new byte[] { 1 }, deviceTimestampRaw: 100),
            CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, new byte[] { 2 }, deviceTimestampRaw: 90),
            CanDeviceFrame.CreateClassicDataFrame(0x100, CanFrameFormat.Standard, new byte[] { 3 }, deviceTimestampRaw: 101),
        });

        var first = await subscription.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        var resumed = await subscription.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        await session.FlushIngressAsync(CancellationToken.None);
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(first.Frame.Data.Single(), Is.EqualTo(1));
            Assert.That(resumed.Frame.Data.Single(), Is.EqualTo(3));
            Assert.That(resumed.DeviceTimeEpoch, Is.Zero);
            Assert.That(resumed.DeviceRelativeTimeSeconds, Is.GreaterThan(first.DeviceRelativeTimeSeconds));
            Assert.That(subscription.Reader.TryRead(out _), Is.False);
            Assert.That(snapshot.Integrity, Is.EqualTo(CanSessionIntegrity.TimeContinuityLost));
            Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.DeviceTimestampContinuityLost));
            Assert.That(snapshot.IntegrityAlertVersion, Is.EqualTo(1));
            Assert.That(snapshot.DeviceTimeDomains.Single().Continuity, Is.EqualTo(CanDeviceTimeDomainContinuity.Continuous));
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
    public async Task StartAdapterExceptionRestoresConfiguredState()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetStartException(0, new CanDeviceError(
                CanDeviceErrorCode.ChannelStateInvalid,
                "VIRTUAL_START_EXCEPTION",
                "Virtual start exception.",
                true));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(0));

        var result = await session.StartChannelAsync(0);

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.ChannelStateInvalid));
            Assert.That(session.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Configured));
        });
    }

    [Test]
    public async Task UnexpectedStartExceptionReturnsInternalErrorAndRestoresConfiguredState()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetStartException(0, new InvalidOperationException("Unexpected start failure."));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(0));

        var result = await session.StartChannelAsync(0);

        Assert.Multiple(() =>
        {
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.InternalError));
            Assert.That(session.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Configured));
        });
    }

    [Test]
    public async Task ConfigureSuccessDoesNotOverwriteConcurrentDeviceDisconnect()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetConfigureDelay(
                1,
                TimeSpan.FromMilliseconds(100),
                ignoreCancellation: true);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        var configureTask = session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(1)).AsTask();
        await WaitUntilAsync(() => scenario.ConfigureCallCount == 2);

        scenario.Disconnect(0);
        await WaitUntilAsync(() =>
            session.GetSnapshot().DeviceState == CanDeviceSessionState.Faulted);
        var result = await configureTask;
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.DeviceDisconnected));
            Assert.That(snapshot.Channels[1].State, Is.EqualTo(CanChannelState.Faulted));
        });
    }

    [Test]
    public async Task StartSuccessDoesNotOverwriteConcurrentDeviceDisconnect()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(1));
        scenario.SetStartDelay(
            1,
            TimeSpan.FromMilliseconds(100),
            ignoreCancellation: true);
        var startTask = session.StartChannelAsync(1).AsTask();
        await WaitUntilAsync(() => scenario.StartCallCount == 2);

        scenario.Disconnect(0);
        await WaitUntilAsync(() =>
            session.GetSnapshot().DeviceState == CanDeviceSessionState.Faulted);
        var result = await startTask;
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.DeviceDisconnected));
            Assert.That(snapshot.Channels[1].State, Is.EqualTo(CanChannelState.Faulted));
        });
    }

    [Test]
    public async Task StopCanceledWhileWaitingForCommandReturnsCanceledResult()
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
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await session.StopChannelAsync(0, cancellation.Token);
        await session.CloseAsync();
        await sendTask;

        Assert.That(result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.Canceled));
    }

    [Test]
    public async Task CloseCancelsPendingConfigureAndCompletesWithinOneSecond()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetConfigureDelay(0, TimeSpan.FromSeconds(10));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var operationCancellation = new CancellationTokenSource();
        var configureTask = session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(0),
            operationCancellation.Token).AsTask();
        await WaitUntilAsync(() => scenario.ConfigureCallCount == 1);

        var closeTask = session.CloseAsync().AsTask();
        var completed = await Task.WhenAny(closeTask, Task.Delay(TimeSpan.FromSeconds(1)));
        operationCancellation.Cancel();
        var configureResult = await configureTask;
        await closeTask;

        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.SameAs(closeTask));
            Assert.That(configureResult.Error?.Code, Is.EqualTo(CanDeviceErrorCode.Canceled));
        });
    }

    [Test]
    public async Task CloseCancelsPendingStartAndCompletesWithinOneSecond()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetStartDelay(0, TimeSpan.FromSeconds(10));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(0));
        using var operationCancellation = new CancellationTokenSource();
        var startTask = session.StartChannelAsync(0, operationCancellation.Token).AsTask();
        await WaitUntilAsync(() => scenario.StartCallCount == 1);

        var closeTask = session.CloseAsync().AsTask();
        var completed = await Task.WhenAny(closeTask, Task.Delay(TimeSpan.FromSeconds(1)));
        operationCancellation.Cancel();
        var startResult = await startTask;
        await closeTask;

        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.SameAs(closeTask));
            Assert.That(startResult.Error?.Code, Is.EqualTo(CanDeviceErrorCode.Canceled));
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
        await WaitUntilAsync(() => session.GetSnapshot().TotalReceivedFrames == 1);
        scenario.Clock.Advance(TimeSpan.FromSeconds(1));
        var sent = await session.SendAsync(new CanSendRequest(0, sentFrame));
        var frames = await ReadFrames(subscription, 2);

        Assert.Multiple(() =>
        {
            Assert.That(sent.Succeeded, Is.True);
            Assert.That(frames.Select(frame => frame.SessionSequence),
                Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(frames.Select(frame => frame.Direction),
                Is.EqualTo(new[] { CanFrameDirection.Receive, CanFrameDirection.Transmit }));
            Assert.That(session.GetSnapshot().Diagnostics.Select(item => item.Code),
                Does.Not.Contain(CanSessionDiagnosticCode.MonotonicClockMovedBackward));
        });
    }

    [Test]
    public async Task ConcurrentSendRequestsAreSerializedAtTheAdapterBoundary()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetSendDelay(0, TimeSpan.FromMilliseconds(30))
            .SetSendDelay(1, TimeSpan.FromMilliseconds(30));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);

        var sends = await Task.WhenAll(
            session.SendAsync(new CanSendRequest(
                0,
                CanDeviceFrame.CreateClassicDataFrame(
                    0x100,
                    CanFrameFormat.Standard,
                    new byte[] { 1 }))).AsTask(),
            session.SendAsync(new CanSendRequest(
                1,
                CanDeviceFrame.CreateClassicDataFrame(
                    0x101,
                    CanFrameFormat.Standard,
                    new byte[] { 2 }))).AsTask());

        Assert.Multiple(() =>
        {
            Assert.That(sends.All(result => result.Succeeded), Is.True);
            Assert.That(scenario.SendCallCount, Is.EqualTo(2));
            Assert.That(scenario.MaximumConcurrentSendCalls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task SendPreservesDeviceConfirmationTimeWhenSessionObservesItLater()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .SetPostSendCaptureClockAdvance(0, TimeSpan.FromSeconds(5));
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "test",
            2,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        scenario.Clock.Advance(TimeSpan.FromSeconds(1));

        var result = await session.SendAsync(new CanSendRequest(
            0,
            CanDeviceFrame.CreateClassicDataFrame(
                0x100,
                CanFrameFormat.Standard,
                new byte[] { 1 })));
        var frame = await subscription.Reader.ReadAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(frame.HostMonotonicTicks, Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(frame.Frame.TimestampSeconds, Is.Zero.Within(1e-9));
            Assert.That(frame.DeviceRelativeTimeSeconds, Is.Zero.Within(1e-9));
            Assert.That(scenario.Clock.Capture().MonotonicTicks,
                Is.EqualTo(6 * TimeSpan.TicksPerSecond));
        });
    }

    [Test]
    public async Task QueuedReceiveIsPublishedBeforeLaterTransmit()
    {
        const int leadingFrameCount = 100_000;
        var leadingFrame = CanDeviceFrame.CreateClassicDataFrame(
            0x100,
            CanFrameFormat.Standard,
            new byte[] { 1 });
        var queuedFrame = CanDeviceFrame.CreateClassicDataFrame(
            0x101,
            CanFrameFormat.Standard,
            new byte[] { 2 });
        var transmitFrame = CanDeviceFrame.CreateClassicDataFrame(
            0x102,
            CanFrameFormat.Standard,
            new byte[] { 3 });
        var scenario = VirtualCanDeviceProviderTests.CreateScenario()
            .EnqueueReceiveBatch(0, Enumerable.Repeat(leadingFrame, leadingFrameCount))
            .EnqueueReceiveBatch(0, new[] { queuedFrame });
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(IngressBatchCapacity: 4));
        var session = await OpenSession(manager);
        using var display = session.Frames.Subscribe(
            "ordered-display",
            2,
            OnlineFrameDeliveryClass.Display);
        await ConfigureAndStart(session, 0);
        await WaitUntilAsync(() =>
        {
            var channel = session.GetSnapshot().Channels[0];
            return channel.TotalReceivedFrames == leadingFrameCount + 1 &&
                channel.IngressQueueDepth == 1;
        });
        scenario.Clock.Advance(TimeSpan.FromSeconds(1));

        var sent = await session.SendAsync(new CanSendRequest(0, transmitFrame));
        await WaitUntilAsync(() =>
            session.GetSnapshot().Channels[0].IngressQueueDepth == 0);
        var retainedFrames = new List<OnlineCanFrame>();
        while (display.Reader.TryRead(out var frame))
        {
            retainedFrames.Add(frame);
        }

        Assert.Multiple(() =>
        {
            Assert.That(sent.Succeeded, Is.True);
            Assert.That(retainedFrames.Select(frame => frame.Frame.Id),
                Is.EqualTo(new uint[] { 0x101, 0x102 }));
            Assert.That(retainedFrames.Select(frame => frame.Direction),
                Is.EqualTo(new[] { CanFrameDirection.Receive, CanFrameDirection.Transmit }));
            Assert.That(retainedFrames.Select(frame => frame.SessionSequence), Is.Ordered);
            Assert.That(session.GetSnapshot().Diagnostics.Select(item => item.Code),
                Does.Not.Contain(CanSessionDiagnosticCode.MonotonicClockMovedBackward));
        });
    }

    [Test]
    public async Task DelayedEarlierAdapterTimestampDoesNotCauseFalseClockFailure()
    {
        var earlierFrame = CanDeviceFrame.CreateClassicDataFrame(
            0x100,
            CanFrameFormat.Standard,
            new byte[] { 1 });
        var laterFrame = CanDeviceFrame.CreateClassicDataFrame(
            0x101,
            CanFrameFormat.Standard,
            new byte[] { 2 });
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        var provider = new BlockingReceiveReturnProvider(
            new VirtualCanDeviceProvider(scenario),
            blockedChannelIndex: 0);
        await using var manager = new CanDeviceSessionManager(
            new[] { provider },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "test",
            4,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);

        scenario.EnqueueReceiveBatch(0, new[] { earlierFrame });
        await provider.BlockedReceiveCaptured;
        scenario.Clock.Advance(TimeSpan.FromSeconds(1));
        scenario.EnqueueReceiveBatch(1, new[] { laterFrame });
        var first = await subscription.Reader.ReadAsync();
        provider.ReleaseBlockedReceive();
        var second = await subscription.Reader.ReadAsync();

        Assert.Multiple(() =>
        {
            Assert.That(first.ChannelIndex, Is.EqualTo(1));
            Assert.That(second.ChannelIndex, Is.EqualTo(0));
            Assert.That(first.HostMonotonicTicks, Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(second.HostMonotonicTicks, Is.Zero);
            Assert.That(session.GetSnapshot().Diagnostics.Select(item => item.Code),
                Does.Not.Contain(CanSessionDiagnosticCode.MonotonicClockMovedBackward));
            Assert.That(session.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.Complete));
        });
    }

    [Test]
    public async Task DelayedEarlierAdapterTimestampCannotHideRealClockRegression()
    {
        var delayedFrame = CanDeviceFrame.CreateClassicDataFrame(
            0x100,
            CanFrameFormat.Standard,
            new byte[] { 1 });
        var regressedFrame = CanDeviceFrame.CreateClassicDataFrame(
            0x101,
            CanFrameFormat.Standard,
            new byte[] { 2 });
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        var provider = new BlockingReceiveReturnProvider(
            new VirtualCanDeviceProvider(scenario),
            blockedChannelIndex: 0);
        await using var manager = new CanDeviceSessionManager(
            new[] { provider },
            scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "test",
            4,
            OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);

        scenario.Clock.Advance(TimeSpan.FromTicks(100));
        scenario.EnqueueReceiveBatch(0, new[] { delayedFrame });
        await provider.BlockedReceiveCaptured;
        scenario.Clock.MoveMonotonicTicks(-50);
        scenario.EnqueueReceiveBatch(1, new[] { regressedFrame });
        var first = await subscription.Reader.ReadAsync();
        provider.ReleaseBlockedReceive();
        var second = await subscription.Reader.ReadAsync();
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(first.ChannelIndex, Is.EqualTo(1));
            Assert.That(second.ChannelIndex, Is.EqualTo(0));
            Assert.That(first.HostMonotonicTicks, Is.EqualTo(50));
            Assert.That(second.HostMonotonicTicks, Is.EqualTo(100));
            Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                Does.Contain(CanSessionDiagnosticCode.MonotonicClockMovedBackward));
            Assert.That(snapshot.Integrity,
                Is.EqualTo(CanSessionIntegrity.TimeContinuityLost));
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

    [Test]
    public async Task StopDrainsAdapterSoftwareBufferBeforeStoppingChannel()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        var bufferedFrames = new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(0x120, CanFrameFormat.Standard, [1], 10),
            CanDeviceFrame.CreateClassicDataFrame(0x121, CanFrameFormat.Standard, [2], 20),
        };
        var provider = new BufferedReceiveProvider(
            new VirtualCanDeviceProvider(scenario), scenario.Clock, bufferedFrames);
        await using var manager = new CanDeviceSessionManager([provider], scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "stop-buffer-drain", 4, OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);

        var stopped = await session.StopChannelAsync(0);
        var received = await ReadFrames(subscription, bufferedFrames.Length);

        Assert.Multiple(() =>
        {
            Assert.That(stopped.Succeeded, Is.True);
            Assert.That(received.Select(frame => frame.Frame.Id), Is.EqualTo(new uint[] { 0x120, 0x121 }));
            Assert.That(session.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.Complete));
        });
    }

    [Test]
    public async Task CloseAfterDisconnectDoesNotFlushAnAlreadyClosedIngressQueue()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        var provider = new BufferedReceiveProvider(
            new VirtualCanDeviceProvider(scenario), scenario.Clock, []);
        await using var manager = new CanDeviceSessionManager([provider], scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "disconnect-close", 4, OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);

        scenario.Disconnect(0);
        var disconnect = Assert.ThrowsAsync<CanDeviceOperationException>(async () =>
            await subscription.Reader.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        var closed = await session.CloseAsync();

        Assert.Multiple(() =>
        {
            Assert.That(disconnect!.Error.Code, Is.EqualTo(CanDeviceErrorCode.DeviceDisconnected));
            Assert.That(closed.Succeeded, Is.True, closed.Error?.DiagnosticMessage);
            Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CloseAfterDisconnectDoesNotDiscardAlreadyDrainedBufferedFrames()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        var bufferedFrames = Enumerable.Range(0, 625)
            .Select(index => CanDeviceFrame.CreateClassicDataFrame(
                0x120, CanFrameFormat.Standard, [(byte)index], (ulong)(index + 1)))
            .ToArray();
        var provider = new BufferedReceiveProvider(
            new VirtualCanDeviceProvider(scenario), scenario.Clock, bufferedFrames);
        await using var manager = new CanDeviceSessionManager([provider], scenario.Clock);
        var session = await OpenSession(manager);
        using var subscription = session.Frames.Subscribe(
            "disconnect-buffer-close", 1_024, OnlineFrameDeliveryClass.Complete);
        await ConfigureAndStart(session, 0);

        scenario.Disconnect(0);
        var received = await ReadFrames(subscription, bufferedFrames.Length);
        Assert.ThrowsAsync<CanDeviceOperationException>(async () =>
            await subscription.Reader.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        var closed = await session.CloseAsync();
        var snapshot = session.GetSnapshot();

        Assert.Multiple(() =>
        {
            Assert.That(closed.Succeeded, Is.True, closed.Error?.DiagnosticMessage);
            Assert.That(received, Has.Count.EqualTo(bufferedFrames.Length));
            Assert.That(session.LastAssignedSequence, Is.EqualTo(bufferedFrames.Length));
            Assert.That(snapshot.Integrity, Is.EqualTo(CanSessionIntegrity.Complete));
            Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                Does.Not.Contain(CanSessionDiagnosticCode.BufferedFramesDiscardedAfterDisconnect));
            Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                Does.Not.Contain(CanSessionDiagnosticCode.ApplicationQueueOverflow));
            Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task DisconnectDrainsAdapterSoftwareBufferIntoAscBeforeCompletingFrameStream()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        var deliveredFrames = Enumerable.Range(0, 625)
            .Select(index => CanDeviceFrame.CreateClassicDataFrame(
                0x120, CanFrameFormat.Standard, [(byte)index], (ulong)(index + 1)))
            .ToArray();
        var bufferedFrames = Enumerable.Range(625, 625)
            .Select(index => CanDeviceFrame.CreateClassicDataFrame(
                0x120, CanFrameFormat.Standard, [(byte)index], (ulong)(index + 1)))
            .ToArray();
        var provider = new BufferedReceiveProvider(
            new VirtualCanDeviceProvider(scenario), scenario.Clock, bufferedFrames);
        await using var manager = new CanDeviceSessionManager([provider], scenario.Clock);
        var session = await OpenSession(manager);
        var path = Path.Combine(
            Path.GetTempPath(), $"disconnect-buffer-{Guid.NewGuid():N}.asc");
        var header = new OnlineAscV1Header(
            Guid.NewGuid(), session.SessionId, session.Device.AdapterType,
            session.Device.DeviceInstanceId, 1,
            OnlineAscV1TimestampCapability.From(session.Device.Capabilities.DeviceTimestamp));
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                session.Frames,
                header,
                new OnlineAscRecordingOptions(
                    path, MinimumFreeBytes: 0, MaximumVolumeBytes: null,
                    SubscriptionCapacity: 2_048, EnableTimeRotation: false),
                session.GetSnapshot,
                session.ReportRecordingDiagnostic);
            await ConfigureAndStart(session, 0);

            scenario.EnqueueReceiveBatch(0, deliveredFrames);
            await WaitUntilAsync(() => session.LastAssignedSequence == deliveredFrames.Length);
            scenario.Disconnect(0);
            await WaitUntilAsync(() => !recorder.GetSnapshot().IsRecording);
            var stopped = await recorder.StopAsync();
            using var ascReader = new StreamReader(stopped.CurrentPath);
            using var metadataReader = new StreamReader(
                OnlineAscStandardCodec.MetadataPath(stopped.CurrentPath));
            var recorded = OnlineAscStandardCodec.ReadRecords(
                    ascReader, metadataReader, allowIncompleteEnd: true)
                .Select(item => item.Frame)
                .ToArray();
            var snapshot = session.GetSnapshot();

            Assert.Multiple(() =>
            {
                Assert.That(stopped.FrameCount, Is.EqualTo(1_250));
                Assert.That(recorded, Has.Length.EqualTo(1_250));
                Assert.That(recorded[^1].Frame.Data[0], Is.EqualTo((byte)(1_249 & 0xFF)));
                Assert.That(snapshot.Integrity, Is.EqualTo(CanSessionIntegrity.Incomplete));
                Assert.That(snapshot.Diagnostics.Select(item => item.Code),
                    Does.Not.Contain(CanSessionDiagnosticCode.BufferedFramesDiscardedAfterDisconnect));
            });
        }
        finally
        {
            File.Delete(path);
            File.Delete(OnlineAscStandardCodec.MetadataPath(path));
        }
    }

    [Test]
    public async Task CloseStartedBeforeDisconnectDoesNotCompeteForBufferedFrames()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        var deliveredFrames = Enumerable.Range(0, 625)
            .Select(index => CanDeviceFrame.CreateClassicDataFrame(
                0x120, CanFrameFormat.Standard, [(byte)index], (ulong)(index + 1)))
            .ToArray();
        var bufferedFrames = Enumerable.Range(625, 625)
            .Select(index => CanDeviceFrame.CreateClassicDataFrame(
                0x120, CanFrameFormat.Standard, [(byte)index], (ulong)(index + 1)))
            .ToArray();
        scenario.EnqueueReceiveBatch(0, deliveredFrames);
        var provider = new CloseRaceBufferedReceiveProvider(
            new VirtualCanDeviceProvider(scenario), scenario.Clock, bufferedFrames);
        await using var manager = new CanDeviceSessionManager([provider], scenario.Clock);
        var session = await OpenSession(manager);
        var path = Path.Combine(
            Path.GetTempPath(), $"close-disconnect-buffer-{Guid.NewGuid():N}.asc");
        var header = new OnlineAscV1Header(
            Guid.NewGuid(), session.SessionId, session.Device.AdapterType,
            session.Device.DeviceInstanceId, 1,
            OnlineAscV1TimestampCapability.From(session.Device.Capabilities.DeviceTimestamp));
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                session.Frames,
                header,
                new OnlineAscRecordingOptions(
                    path, MinimumFreeBytes: 0, MaximumVolumeBytes: null,
                    SubscriptionCapacity: 2_048, EnableTimeRotation: false),
                session.GetSnapshot,
                session.ReportRecordingDiagnostic);
            await ConfigureAndStart(session, 0);
            await WaitUntilAsync(() => session.LastAssignedSequence == deliveredFrames.Length);
            await provider.SecondReceiveStarted;

            var closeTask = session.CloseAsync().AsTask();
            Assert.That(await Task.WhenAny(closeTask, Task.Delay(100)), Is.Not.SameAs(closeTask));
            scenario.Disconnect(0);
            var closed = await closeTask.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() => !recorder.GetSnapshot().IsRecording);
            var stopped = await recorder.StopAsync();
            using var ascReader = new StreamReader(stopped.CurrentPath);
            using var metadataReader = new StreamReader(
                OnlineAscStandardCodec.MetadataPath(stopped.CurrentPath));
            var recorded = OnlineAscStandardCodec.ReadRecords(
                    ascReader, metadataReader, allowIncompleteEnd: true)
                .Select(item => item.Frame)
                .ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(closed.Succeeded, Is.True, closed.Error?.DiagnosticMessage);
                Assert.That(stopped.FrameCount, Is.EqualTo(1_250));
                Assert.That(recorded, Has.Length.EqualTo(1_250));
                Assert.That(session.GetSnapshot().Diagnostics.Select(item => item.Code),
                    Does.Not.Contain(CanSessionDiagnosticCode.BufferedFramesDiscardedAfterDisconnect));
            });
        }
        finally
        {
            File.Delete(path);
            File.Delete(OnlineAscStandardCodec.MetadataPath(path));
        }
    }

    [Test]
    public async Task OtherChannelDisconnectCannotCloseIngressBeforeBufferedFlush()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        var channel0Frames = Enumerable.Range(0, 625)
            .Select(index => CanDeviceFrame.CreateClassicDataFrame(
                0x120, CanFrameFormat.Standard, [(byte)index], (ulong)(index + 1)))
            .ToArray();
        var channel1Frames = Enumerable.Range(625, 625)
            .Select(index => CanDeviceFrame.CreateClassicDataFrame(
                0x121, CanFrameFormat.Standard, [(byte)index], (ulong)(index + 1)))
            .ToArray();
        var provider = new DualChannelFlushRaceProvider(
            new VirtualCanDeviceProvider(scenario),
            scenario.Clock,
            [channel0Frames, channel1Frames],
            () => scenario.Disconnect(1));
        await using var manager = new CanDeviceSessionManager([provider], scenario.Clock);
        var session = await OpenSession(manager);
        var path = Path.Combine(
            Path.GetTempPath(), $"dual-channel-flush-{Guid.NewGuid():N}.asc");
        var header = new OnlineAscV1Header(
            Guid.NewGuid(), session.SessionId, session.Device.AdapterType,
            session.Device.DeviceInstanceId, 1,
            OnlineAscV1TimestampCapability.From(session.Device.Capabilities.DeviceTimestamp));
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                session.Frames,
                header,
                new OnlineAscRecordingOptions(
                    path, MinimumFreeBytes: 0, MaximumVolumeBytes: null,
                    SubscriptionCapacity: 2_048, EnableTimeRotation: false),
                session.GetSnapshot,
                session.ReportRecordingDiagnostic);
            await ConfigureAndStart(session, 0);
            await ConfigureAndStart(session, 1);
            await provider.Channel1ReceiveStarted;

            var closed = await session.CloseAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() => !recorder.GetSnapshot().IsRecording);
            var stopped = await recorder.StopAsync();
            using var ascReader = new StreamReader(stopped.CurrentPath);
            using var metadataReader = new StreamReader(
                OnlineAscStandardCodec.MetadataPath(stopped.CurrentPath));
            var recorded = OnlineAscStandardCodec.ReadRecords(
                    ascReader, metadataReader, allowIncompleteEnd: true)
                .Select(item => item.Frame)
                .ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(recorded, Has.Length.EqualTo(1_250));
                Assert.That(recorded.Count(item => item.ChannelIndex == 0), Is.EqualTo(625));
                Assert.That(recorded.Count(item => item.ChannelIndex == 1), Is.EqualTo(625));
                Assert.That(closed.Succeeded, Is.True, closed.Error?.DiagnosticMessage);
                Assert.That(closed.Error, Is.Null);
            });
        }
        finally
        {
            File.Delete(path);
            File.Delete(OnlineAscStandardCodec.MetadataPath(path));
        }
    }

    [Test]
    public async Task ManagerDisposeWaitsForInProgressOpenAndRejectsLateSession()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        var provider = new BlockingOpenProvider(new VirtualCanDeviceProvider(scenario));
        var manager = new CanDeviceSessionManager(new[] { provider }, scenario.Clock);
        var device = (await manager.EnumerateAsync()).Single();
        var openTask = manager.OpenAsync(device).AsTask();
        await provider.OpenStarted;

        var disposeTask = manager.DisposeAsync().AsTask();
        var premature = await Task.WhenAny(disposeTask, Task.Delay(TimeSpan.FromMilliseconds(100)));
        provider.ReleaseOpen();
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(1));
        var openResult = await openTask;

        Assert.Multiple(() =>
        {
            Assert.That(premature, Is.Not.SameAs(disposeTask));
            Assert.That(openResult.Succeeded, Is.False);
            Assert.That(manager.ActiveSession, Is.Null);
        });
    }

    [Test]
    public async Task LateOpenedSessionRemainsOwnedIfManagerShutdownCannotCloseIt()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        scenario.SetCloseResult(CanOperationResult.Failure(CanDeviceErrorCode.CloseFailed));
        var provider = new BlockingOpenProvider(new VirtualCanDeviceProvider(scenario), ignoresCancellation: true);
        var manager = new CanDeviceSessionManager([provider], scenario.Clock);
        var opening = manager.OpenAsync((await manager.EnumerateAsync()).Single()).AsTask();
        await provider.OpenStarted;
        try
        {
            var disposing = manager.DisposeAsync().AsTask();
            provider.ReleaseOpen();
            Assert.ThrowsAsync<CanDeviceOperationException>(() => disposing);
            Assert.That((await opening).Succeeded, Is.False);
            Assert.That(manager.ActiveSession!.GetSnapshot().DeviceState, Is.EqualTo(CanDeviceSessionState.Faulted));
            Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
            Assert.That(scenario.DisposeCallCount, Is.Zero);
        }
        finally
        {
            scenario.SetCloseResult(CanOperationResult.Success());
            provider.ReleaseOpen();
            await manager.DisposeAsync();
        }
        Assert.That(manager.ActiveSession, Is.Null);
        Assert.That(scenario.CloseCallCount, Is.EqualTo(2));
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

    private sealed class BlockingOpenProvider : ICanDeviceProvider
    {
        private readonly ICanDeviceProvider _inner;
        private readonly bool _ignoresCancellation;
        private readonly TaskCompletionSource _openStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _openRelease =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BlockingOpenProvider(ICanDeviceProvider inner, bool ignoresCancellation = false)
        {
            _inner = inner;
            _ignoresCancellation = ignoresCancellation;
        }

        public CanAdapterDescriptor Adapter => _inner.Adapter;

        public Task OpenStarted => _openStarted.Task;

        public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
            CancellationToken cancellationToken) =>
            _inner.EnumerateAsync(cancellationToken);

        public async ValueTask<ICanDeviceConnection> OpenAsync(
            CanDeviceDescriptor device,
            CancellationToken cancellationToken)
        {
            _openStarted.TrySetResult();
            await _openRelease.Task.ConfigureAwait(false);
            return await _inner.OpenAsync(device, _ignoresCancellation ? CancellationToken.None : cancellationToken).ConfigureAwait(false);
        }

        public void ReleaseOpen() => _openRelease.TrySetResult();
    }

    private sealed class BlockingReceiveReturnProvider : ICanDeviceProvider
    {
        private readonly ICanDeviceProvider _inner;
        private readonly int _blockedChannelIndex;
        private readonly TaskCompletionSource _blockedReceiveCaptured =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _blockedReceiveRelease =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BlockingReceiveReturnProvider(
            ICanDeviceProvider inner,
            int blockedChannelIndex)
        {
            _inner = inner;
            _blockedChannelIndex = blockedChannelIndex;
        }

        public CanAdapterDescriptor Adapter => _inner.Adapter;

        public Task BlockedReceiveCaptured => _blockedReceiveCaptured.Task;

        public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
            CancellationToken cancellationToken) =>
            _inner.EnumerateAsync(cancellationToken);

        public async ValueTask<ICanDeviceConnection> OpenAsync(
            CanDeviceDescriptor device,
            CancellationToken cancellationToken)
        {
            var connection = await _inner.OpenAsync(device, cancellationToken)
                .ConfigureAwait(false);
            return new BlockingReceiveReturnConnection(
                connection,
                _blockedChannelIndex,
                _blockedReceiveCaptured,
                _blockedReceiveRelease);
        }

        public void ReleaseBlockedReceive() => _blockedReceiveRelease.TrySetResult();
    }

    private sealed class BufferedReceiveProvider(
        ICanDeviceProvider inner,
        IHostClock clock,
        IReadOnlyList<CanDeviceFrame> frames) : ICanDeviceProvider
    {
        public CanAdapterDescriptor Adapter => inner.Adapter;

        public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
            CancellationToken cancellationToken) => inner.EnumerateAsync(cancellationToken);

        public async ValueTask<ICanDeviceConnection> OpenAsync(
            CanDeviceDescriptor device,
            CancellationToken cancellationToken) =>
            new BufferedReceiveConnection(
                await inner.OpenAsync(device, cancellationToken).ConfigureAwait(false),
                clock,
                frames);
    }

    private sealed class BufferedReceiveConnection(
        ICanDeviceConnection inner,
        IHostClock clock,
        IReadOnlyList<CanDeviceFrame> frames) : ICanDeviceConnection, IBufferedCanDeviceConnection
    {
        private int drained;
        private readonly HashSet<int> startedChannels = [];
        public CanDeviceDescriptor Device => inner.Device;
        public ValueTask<CanOperationResult> ConfigureChannelAsync(CanChannelConfiguration configuration, CancellationToken token) =>
            inner.ConfigureChannelAsync(configuration, token);
        public async ValueTask<CanOperationResult> StartChannelAsync(int channelIndex, CancellationToken token)
        {
            var result = await inner.StartChannelAsync(channelIndex, token);
            if (result.Succeeded) lock (startedChannels) startedChannels.Add(channelIndex);
            return result;
        }
        public async ValueTask<CanOperationResult> StopChannelAsync(int channelIndex, CancellationToken token)
        {
            lock (startedChannels)
                if (!startedChannels.Contains(channelIndex))
                    return CanOperationResult.Failure(CanDeviceErrorCode.ChannelStateInvalid);
            var result = await inner.StopChannelAsync(channelIndex, token);
            if (result.Succeeded) lock (startedChannels) startedChannels.Remove(channelIndex);
            return result;
        }
        public ValueTask<CanReceiveBatch> ReceiveAsync(int channelIndex, CancellationToken token) =>
            inner.ReceiveAsync(channelIndex, token);
        public ValueTask<CanSendConfirmation> SendAsync(CanSendRequest request, CancellationToken token) =>
            inner.SendAsync(request, token);
        public ValueTask<CanDeviceRuntimeStatus> GetStatusAsync(CancellationToken token) =>
            inner.GetStatusAsync(token);
        public ValueTask<CanOperationResult> CloseAsync(CancellationToken token) => inner.CloseAsync(token);
        public ValueTask DisposeAsync() => inner.DisposeAsync();

        public ValueTask<CanReceiveBatch> DrainBufferedReceiveAsync(int channelIndex, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Interlocked.Exchange(ref drained, 1) == 0
                ? new CanReceiveBatch(channelIndex, 1, clock.Capture(), frames, 0)
                : CanReceiveBatch.Empty(channelIndex));
        }
    }

    private sealed class CloseRaceBufferedReceiveProvider(
        ICanDeviceProvider inner,
        IHostClock clock,
        IReadOnlyList<CanDeviceFrame> frames) : ICanDeviceProvider
    {
        private readonly TaskCompletionSource secondReceiveStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CanAdapterDescriptor Adapter => inner.Adapter;
        public Task SecondReceiveStarted => secondReceiveStarted.Task;

        public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
            CancellationToken cancellationToken) => inner.EnumerateAsync(cancellationToken);

        public async ValueTask<ICanDeviceConnection> OpenAsync(
            CanDeviceDescriptor device,
            CancellationToken cancellationToken)
        {
            var buffered = new BufferedReceiveConnection(
                await inner.OpenAsync(device, cancellationToken).ConfigureAwait(false),
                clock,
                frames);
            return new CloseRaceBufferedReceiveConnection(buffered, secondReceiveStarted);
        }
    }

    private sealed class CloseRaceBufferedReceiveConnection(
        BufferedReceiveConnection inner,
        TaskCompletionSource secondReceiveStarted) : ICanDeviceConnection, IBufferedCanDeviceConnection
    {
        private int receiveCalls;
        public CanDeviceDescriptor Device => inner.Device;
        public ValueTask<CanOperationResult> ConfigureChannelAsync(CanChannelConfiguration configuration, CancellationToken token) =>
            inner.ConfigureChannelAsync(configuration, token);
        public ValueTask<CanOperationResult> StartChannelAsync(int channelIndex, CancellationToken token) =>
            inner.StartChannelAsync(channelIndex, token);
        public ValueTask<CanOperationResult> StopChannelAsync(int channelIndex, CancellationToken token) =>
            inner.StopChannelAsync(channelIndex, token);
        public ValueTask<CanReceiveBatch> ReceiveAsync(int channelIndex, CancellationToken token)
        {
            if (Interlocked.Increment(ref receiveCalls) == 1)
                return inner.ReceiveAsync(channelIndex, token);
            secondReceiveStarted.TrySetResult();
            return inner.ReceiveAsync(channelIndex, CancellationToken.None);
        }
        public ValueTask<CanSendConfirmation> SendAsync(CanSendRequest request, CancellationToken token) =>
            inner.SendAsync(request, token);
        public ValueTask<CanDeviceRuntimeStatus> GetStatusAsync(CancellationToken token) =>
            inner.GetStatusAsync(token);
        public ValueTask<CanOperationResult> CloseAsync(CancellationToken token) =>
            inner.CloseAsync(token);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
        public ValueTask<CanReceiveBatch> DrainBufferedReceiveAsync(int channelIndex, CancellationToken token) =>
            inner.DrainBufferedReceiveAsync(channelIndex, token);
    }

    private sealed class DualChannelFlushRaceProvider(
        ICanDeviceProvider inner,
        IHostClock clock,
        IReadOnlyList<IReadOnlyList<CanDeviceFrame>> framesByChannel,
        Action disconnectChannel1) : ICanDeviceProvider
    {
        private readonly TaskCompletionSource channel1ReceiveStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource channel1DisconnectObserved =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CanAdapterDescriptor Adapter => inner.Adapter;
        public Task Channel1ReceiveStarted => channel1ReceiveStarted.Task;

        public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
            CancellationToken cancellationToken) => inner.EnumerateAsync(cancellationToken);

        public async ValueTask<ICanDeviceConnection> OpenAsync(
            CanDeviceDescriptor device,
            CancellationToken cancellationToken) =>
            new DualChannelFlushRaceConnection(
                await inner.OpenAsync(device, cancellationToken).ConfigureAwait(false),
                clock,
                framesByChannel,
                disconnectChannel1,
                channel1ReceiveStarted,
                channel1DisconnectObserved);
    }

    private sealed class DualChannelFlushRaceConnection(
        ICanDeviceConnection inner,
        IHostClock clock,
        IReadOnlyList<IReadOnlyList<CanDeviceFrame>> framesByChannel,
        Action disconnectChannel1,
        TaskCompletionSource channel1ReceiveStarted,
        TaskCompletionSource channel1DisconnectObserved) : ICanDeviceConnection, IBufferedCanDeviceConnection
    {
        private readonly bool[] drained = new bool[framesByChannel.Count];
        public CanDeviceDescriptor Device => inner.Device;
        public ValueTask<CanOperationResult> ConfigureChannelAsync(CanChannelConfiguration configuration, CancellationToken token) =>
            inner.ConfigureChannelAsync(configuration, token);
        public ValueTask<CanOperationResult> StartChannelAsync(int channelIndex, CancellationToken token) =>
            inner.StartChannelAsync(channelIndex, token);
        public ValueTask<CanOperationResult> StopChannelAsync(int channelIndex, CancellationToken token) =>
            inner.StopChannelAsync(channelIndex, token);
        public async ValueTask<CanReceiveBatch> ReceiveAsync(int channelIndex, CancellationToken token)
        {
            if (channelIndex != 1)
                return await inner.ReceiveAsync(channelIndex, token).ConfigureAwait(false);

            channel1ReceiveStarted.TrySetResult();
            try
            {
                return await inner.ReceiveAsync(channelIndex, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                channel1DisconnectObserved.TrySetResult();
                throw;
            }
        }
        public ValueTask<CanSendConfirmation> SendAsync(CanSendRequest request, CancellationToken token) =>
            inner.SendAsync(request, token);
        public ValueTask<CanDeviceRuntimeStatus> GetStatusAsync(CancellationToken token) =>
            inner.GetStatusAsync(token);
        public ValueTask<CanOperationResult> CloseAsync(CancellationToken token) =>
            inner.CloseAsync(token);
        public ValueTask DisposeAsync() => inner.DisposeAsync();

        public async ValueTask<CanReceiveBatch> DrainBufferedReceiveAsync(
            int channelIndex,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (drained[channelIndex])
                return CanReceiveBatch.Empty(channelIndex);

            drained[channelIndex] = true;
            if (channelIndex == 0)
            {
                disconnectChannel1();
                await channel1DisconnectObserved.Task.WaitAsync(TimeSpan.FromSeconds(2));
                await Task.Delay(25, token);
            }

            return new CanReceiveBatch(
                channelIndex,
                1,
                clock.Capture(),
                framesByChannel[channelIndex],
                0);
        }
    }

    private sealed class BlockingReceiveReturnConnection : ICanDeviceConnection
    {
        private readonly ICanDeviceConnection _inner;
        private readonly int _blockedChannelIndex;
        private readonly TaskCompletionSource _blockedReceiveCaptured;
        private readonly TaskCompletionSource _blockedReceiveRelease;
        private int _hasBlocked;

        public BlockingReceiveReturnConnection(
            ICanDeviceConnection inner,
            int blockedChannelIndex,
            TaskCompletionSource blockedReceiveCaptured,
            TaskCompletionSource blockedReceiveRelease)
        {
            _inner = inner;
            _blockedChannelIndex = blockedChannelIndex;
            _blockedReceiveCaptured = blockedReceiveCaptured;
            _blockedReceiveRelease = blockedReceiveRelease;
        }

        public CanDeviceDescriptor Device => _inner.Device;

        public ValueTask<CanOperationResult> ConfigureChannelAsync(
            CanChannelConfiguration configuration,
            CancellationToken cancellationToken) =>
            _inner.ConfigureChannelAsync(configuration, cancellationToken);

        public ValueTask<CanOperationResult> StartChannelAsync(
            int channelIndex,
            CancellationToken cancellationToken) =>
            _inner.StartChannelAsync(channelIndex, cancellationToken);

        public ValueTask<CanOperationResult> StopChannelAsync(
            int channelIndex,
            CancellationToken cancellationToken) =>
            _inner.StopChannelAsync(channelIndex, cancellationToken);

        public async ValueTask<CanReceiveBatch> ReceiveAsync(
            int channelIndex,
            CancellationToken cancellationToken)
        {
            var batch = await _inner.ReceiveAsync(channelIndex, cancellationToken)
                .ConfigureAwait(false);
            if (channelIndex == _blockedChannelIndex &&
                Interlocked.Exchange(ref _hasBlocked, 1) == 0)
            {
                _blockedReceiveCaptured.TrySetResult();
                await _blockedReceiveRelease.Task.WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            return batch;
        }

        public ValueTask<CanSendConfirmation> SendAsync(
            CanSendRequest request,
            CancellationToken cancellationToken) =>
            _inner.SendAsync(request, cancellationToken);

        public ValueTask<CanDeviceRuntimeStatus> GetStatusAsync(
            CancellationToken cancellationToken) =>
            _inner.GetStatusAsync(cancellationToken);

        public ValueTask<CanOperationResult> CloseAsync(CancellationToken cancellationToken) =>
            _inner.CloseAsync(cancellationToken);

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
