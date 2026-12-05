using CanDataAnalyse.Devices.CanalystII;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.CanalystII.Tests;

public sealed class CanalystIIDeviceProviderTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task ReplacedDeviceIsRejectedAndFailedRollbackRemainsRetryable(bool failClose)
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(CreateBoard());
        var provider = new CanalystIIDeviceProvider(native);
        var selected = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        native.Devices[0] = native.Devices[0] with { SerialNumber = "REPLACED" };
        native.CloseResult = failClose ? 0u : 1u;
        var error = Assert.ThrowsAsync<CanDeviceOperationException>(async () => await provider.OpenAsync(selected, CancellationToken.None));
        Assert.That(error!.Error.Code, Is.EqualTo(failClose ? CanDeviceErrorCode.CloseFailed : CanDeviceErrorCode.DeviceNotFound));
        if (failClose)
        {
            Assert.Throws<CanDeviceOperationException>(() => provider.Dispose());
            var busy = Assert.ThrowsAsync<CanDeviceOperationException>(async () => await provider.OpenAsync(selected, CancellationToken.None));
            Assert.That(busy!.Error.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
            native.CloseResult = 1;
        }
        provider.Dispose();
        Assert.That(native.ClosedDeviceIndexes, Has.Count.EqualTo(failClose ? 3 : 1));
    }

    [TestCase(0)]
    [TestCase(1)]
    public async Task DriverFailureCanBeRecoveredByReconfiguringTheFaultedChannel(int channelIndex)
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(CreateBoard());
        var clock = new SequenceClock();
        var provider = new CanalystIIDeviceProvider(native, clock);
        await using var manager = new CanDeviceSessionManager([provider], clock);
        var opened = await manager.OpenAsync((await manager.EnumerateAsync(CancellationToken.None)).Single());
        Assert.That(opened.Succeeded, Is.True);
        var session = opened.Session!;
        var configuration = new CanChannelConfiguration(channelIndex, CanProtocolType.ClassicCan,
            500_000, null, CanChannelMode.Normal);
        Assert.That((await session.ConfigureChannelAsync(configuration)).Succeeded, Is.True);
        Assert.That((await session.StartChannelAsync(channelIndex)).Succeeded, Is.True);
        var otherChannel = 1 - channelIndex;
        Assert.That((await session.ConfigureChannelAsync(configuration with { ChannelIndex = otherChannel })).Succeeded, Is.True);
        Assert.That((await session.StartChannelAsync(otherChannel)).Succeeded, Is.True);
        var request = new CanSendRequest(channelIndex,
            CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, new byte[] { 1 }));
        Assert.That((await session.SendAsync(request)).Succeeded, Is.True);
        native.TransmitException = new CanDeviceOperationException(new CanDeviceError(
            CanDeviceErrorCode.InternalError, "FAKE_DRIVER_FAULT", "Driver fault.", false));
        Assert.That((await session.SendAsync(request)).Error?.Code, Is.EqualTo(CanDeviceErrorCode.InternalError));
        Assert.That(session.GetSnapshot().Channels[channelIndex].State, Is.EqualTo(CanChannelState.Faulted));
        Assert.That((await session.SendAsync(request)).Succeeded, Is.False);
        Assert.That(native.Transmissions, Has.Count.EqualTo(2), "A faulted channel must reject subsequent sends before the SDK.");
        var recovered = await session.ConfigureChannelAsync(configuration);
        Assert.That(recovered.Succeeded, Is.True, recovered.Error?.DiagnosticMessage);
        Assert.That(native.ResetChannels, Is.EqualTo(new[] { channelIndex }), "Recovery must reset only the affected physical channel.");
        Assert.That(session.GetSnapshot().Channels[otherChannel].State, Is.EqualTo(CanChannelState.Running));
        Assert.That(session.GetSnapshot().Channels[channelIndex].IsTransmitUnlocked, Is.False);
        Assert.That((await session.SendAsync(request)).Succeeded, Is.False, "Configuration alone must not resume sending.");
        Assert.That((await session.StartChannelAsync(channelIndex)).Succeeded, Is.True);
        native.TransmitException = null;
        Assert.That((await session.SendAsync(request)).Succeeded, Is.True);
    }

    [Test]
    public async Task FailedRecoveryResetBlocksReinitializationAndCanBeRetried()
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(CreateBoard());
        var clock = new SequenceClock();
        var provider = new CanalystIIDeviceProvider(native, clock);
        await using var manager = new CanDeviceSessionManager([provider], clock);
        var session = (await manager.OpenAsync((await manager.EnumerateAsync(CancellationToken.None)).Single())).Session!;
        var configuration = new CanChannelConfiguration(0, CanProtocolType.ClassicCan,
            500_000, null, CanChannelMode.Normal);
        Assert.That((await session.ConfigureChannelAsync(configuration)).Succeeded, Is.True);
        Assert.That((await session.StartChannelAsync(0)).Succeeded, Is.True);
        native.TransmitException = new InvalidOperationException("Driver failure.");
        var request = new CanSendRequest(0,
            CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, new byte[] { 1 }));
        Assert.That((await session.SendAsync(request)).Succeeded, Is.False);
        native.ResetResult = 0;
        var recovery = await session.ConfigureChannelAsync(configuration);
        Assert.That(recovery.Succeeded, Is.False);
        Assert.That(recovery.Error?.AdapterErrorCode, Does.Contain("RESET"));
        Assert.That(session.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Faulted));
        Assert.That(native.Initializations, Has.Count.EqualTo(1), "Do not initialize after a failed physical reset.");
        Assert.That((await session.StartChannelAsync(0)).Succeeded, Is.False);
        native.ResetResult = 1;
        Assert.That((await session.ConfigureChannelAsync(configuration)).Succeeded, Is.True);
        Assert.That(native.ResetChannels, Is.EqualTo(new[] { 0, 0 }), "A failed reset must remain retryable after the old receive task is disposed.");
        Assert.That((await session.StartChannelAsync(0)).Succeeded, Is.True);
    }

    [TestCase(0, false)]
    [TestCase(1, false)]
    [TestCase(0, true)]
    public async Task OrdinaryTransmitFailureDoesNotResetOrStopRunningChannel(int channelIndex, bool throwSendFailure)
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(CreateBoard());
        var clock = new SequenceClock();
        var provider = new CanalystIIDeviceProvider(native, clock);
        await using var manager = new CanDeviceSessionManager([provider], clock);
        var session = (await manager.OpenAsync((await manager.EnumerateAsync(CancellationToken.None)).Single())).Session!;
        Assert.That((await session.ConfigureChannelAsync(new CanChannelConfiguration(channelIndex,
            CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal))).Succeeded, Is.True);
        Assert.That((await session.StartChannelAsync(channelIndex)).Succeeded, Is.True);
        var request = new CanSendRequest(channelIndex,
            CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, new byte[] { 1 }));
        native.TransmitResult = 0;
        if (throwSendFailure)
            native.TransmitException = new CanDeviceOperationException(new CanDeviceError(
                CanDeviceErrorCode.SendFailed, "FAKE_NO_ACK", "No frame transmitted.", false));
        for (var attempt = 0; attempt < 3; attempt++)
            Assert.That((await session.SendAsync(request)).Error?.Code, Is.EqualTo(CanDeviceErrorCode.SendFailed));
        Assert.That(session.GetSnapshot().Channels[channelIndex].State, Is.EqualTo(CanChannelState.Running));
        Assert.That(native.Transmissions, Has.Count.EqualTo(3));
        Assert.That(native.ResetChannels, Is.Empty);
        Assert.That(native.StartedChannels, Is.EqualTo(new[] { channelIndex }));
        native.TransmitResult = null;
        native.TransmitException = null;
        Assert.That((await session.SendAsync(request)).Succeeded, Is.True);
    }

    [Test]
    public async Task EnumeratesCanalystIIWithClassicDualChannelCapabilities()
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(new CanalystBoardInfo(
            0,
            "CX24090001",
            "CANalyst-II",
            2,
            0x0101,
            0x0203,
            0x0304,
            0x020A));
        var provider = new CanalystIIDeviceProvider(native);

        var devices = await provider.EnumerateAsync(CancellationToken.None);

        Assert.That(devices, Has.Count.EqualTo(1));
        var device = devices[0];
        Assert.Multiple(() =>
        {
            Assert.That(device.AdapterType, Is.EqualTo(CanalystIIDeviceProvider.AdapterType));
            Assert.That(device.DeviceInstanceId, Is.EqualTo("canalyst-ii:0:CX24090001"));
            Assert.That(device.DisplayName, Does.Contain("CANalyst-II"));
            Assert.That(device.DisplayName, Does.Contain("CX24090001"));
            Assert.That(device.Capabilities.ChannelCount, Is.EqualTo(2));
            Assert.That(device.Capabilities.Protocols, Is.EqualTo(CanProtocolCapabilities.ClassicCan));
            Assert.That(device.Capabilities.ChannelModes, Is.EquivalentTo(new[]
            {
                CanChannelMode.Normal,
                CanChannelMode.ListenOnly,
                CanChannelMode.SelfReception,
            }));
            Assert.That(device.Capabilities.Bitrates.Supports(
                CanDataAnalyse.Core.Domain.CanProtocolType.ClassicCan,
                500_000,
                null), Is.True);
            Assert.That(device.Capabilities.Bitrates.Supports(
                CanDataAnalyse.Core.Domain.CanProtocolType.CanFd,
                500_000,
                2_000_000), Is.False);
            Assert.That(device.Capabilities.SoftwarePeriodicTransmit, Is.Not.Null);
            Assert.That(
                device.Capabilities.SoftwarePeriodicTransmit!.MinimumPeriod,
                Is.EqualTo(TimeSpan.FromMilliseconds(10)));
            Assert.That(device.Capabilities.TransmitQueueCapacity, Is.EqualTo(256));
            Assert.That(
                device.Capabilities.DeviceTimestamp.ReceiveTimestampAvailable,
                Is.True);
            Assert.That(
                device.Capabilities.DeviceTimestamp.SendConfirmationTimestampAvailable,
                Is.False);
            Assert.That(
                device.Capabilities.DeviceTimestamp.SecondsPerTick,
                Is.EqualTo(0.0001).Within(1e-12));
            Assert.That(
                device.Capabilities.DeviceTimestamp.CounterBitWidth,
                Is.EqualTo(32));
            Assert.That(
                device.Capabilities.DeviceTimestamp.Scope,
                Is.EqualTo(CanDeviceTimestampScope.Unknown));
            Assert.That(device.VersionInfo, Is.Not.Null);
            Assert.That(device.VersionInfo!.HardwareType, Is.EqualTo("CANalyst-II"));
            Assert.That(device.VersionInfo.SerialNumber, Is.EqualTo("CX24090001"));
            Assert.That(device.VersionInfo.HardwareVersion, Is.EqualTo("1.01"));
            Assert.That(device.VersionInfo.FirmwareVersion, Is.EqualTo("2.03"));
            Assert.That(device.VersionInfo.DriverVersion, Is.EqualTo("3.04"));
            Assert.That(device.VersionInfo.InterfaceLibraryVersion, Is.EqualTo("2.0A"));
        });
    }

    [Test]
    public async Task OpensConfiguresStartsStopsAndClosesSelectedDevice()
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(CreateBoard());
        var provider = new CanalystIIDeviceProvider(native, new FakeClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();

        await using var connection = await provider.OpenAsync(
            descriptor,
            CancellationToken.None);
        var configured = await connection.ConfigureChannelAsync(
            new CanChannelConfiguration(
                1,
                CanDataAnalyse.Core.Domain.CanProtocolType.ClassicCan,
                500_000,
                null,
                CanChannelMode.ListenOnly),
            CancellationToken.None);
        var started = await connection.StartChannelAsync(1, CancellationToken.None);
        var stopped = await connection.StopChannelAsync(1, CancellationToken.None);
        var closed = await connection.CloseAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(configured.Succeeded, Is.True);
            Assert.That(started.Succeeded, Is.True);
            Assert.That(stopped.Succeeded, Is.True);
            Assert.That(closed.Succeeded, Is.True);
            Assert.That(native.OpenedDeviceIndexes, Is.EqualTo(new[] { 0 }));
            Assert.That(native.Initializations, Has.Count.EqualTo(1));
            Assert.That(native.Initializations[0].ChannelIndex, Is.EqualTo(1));
            Assert.That(native.Initializations[0].Configuration, Is.EqualTo(
                new CanalystInitConfiguration(
                    0,
                    uint.MaxValue,
                    1,
                    0x00,
                    0x1C,
                    1)));
            Assert.That(native.ClearedChannels, Is.EqualTo(new[] { 1 }));
            Assert.That(native.StartedChannels, Is.EqualTo(new[] { 1 }));
            Assert.That(native.ResetChannels, Is.EqualTo(new[] { 1 }));
            Assert.That(native.ClosedDeviceIndexes, Is.EqualTo(new[] { 0 }));
        });
    }

    [Test]
    public async Task NativeCloseFailureIsNotReportedAsDeviceDisconnect()
    {
        var native = new FakeCanalystNativeApi
        {
            CloseResult = 0,
        };
        native.Devices.Add(CreateBoard());
        var provider = new CanalystIIDeviceProvider(native, new FakeClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        var configuration = new CanChannelConfiguration(
            0,
            CanProtocolType.ClassicCan,
            500_000,
            null,
            CanChannelMode.Normal);
        Assert.That(
            (await connection.ConfigureChannelAsync(configuration, CancellationToken.None))
                .Succeeded,
            Is.True);
        Assert.That(
            (await connection.StartChannelAsync(0, CancellationToken.None)).Succeeded,
            Is.True);

        var firstResult = await connection.CloseAsync(CancellationToken.None);
        var statusAfterFailure = await connection.GetStatusAsync(CancellationToken.None);
        var configureAfterFailure = await connection.ConfigureChannelAsync(
            configuration,
            CancellationToken.None);
        var startAfterFailure = await connection.StartChannelAsync(0, CancellationToken.None);
        var sendAfterFailure = await connection.SendAsync(
            new CanSendRequest(
                0,
                CanDeviceFrame.CreateClassicDataFrame(
                    0x123,
                    CanFrameFormat.Standard,
                    new byte[] { 1 })),
            CancellationToken.None);
        var receiveAfterFailure = Assert.ThrowsAsync<CanDeviceOperationException>(async () =>
            await connection.ReceiveAsync(0, CancellationToken.None));
        var stopAfterFailure = await connection.StopChannelAsync(0, CancellationToken.None);
        var busy = Assert.ThrowsAsync<CanDeviceOperationException>(async () =>
            await provider.OpenAsync(descriptor, CancellationToken.None));
        native.CloseResult = 1;
        var retryResult = await connection.CloseAsync(CancellationToken.None);
        await using var reopened = await provider.OpenAsync(descriptor, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(firstResult.Succeeded, Is.False);
            Assert.That(firstResult.Error?.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(firstResult.Error?.AdapterErrorCode, Does.Contain("CLOSE"));
            Assert.That(statusAfterFailure.IsConnected, Is.False);
            Assert.That(statusAfterFailure.RunningChannels.Values, Is.All.False);
            Assert.That(statusAfterFailure.LastError?.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(configureAfterFailure.Error?.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(startAfterFailure.Error?.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(sendAfterFailure.Result.Error?.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(receiveAfterFailure?.Error.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(stopAfterFailure.Error?.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(busy?.Error.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
            Assert.That(retryResult.Succeeded, Is.True);
            Assert.That(native.ClosedDeviceIndexes, Is.EqualTo(new[] { 0, 0 }));
            Assert.That(native.ResetChannels, Is.EqualTo(new[] { 0 }));
            Assert.That(native.Transmissions, Is.Empty);
        });
    }

    [TestCase(CanAcceptanceFilterMode.AllFrameFormats, 1)]
    [TestCase(CanAcceptanceFilterMode.StandardOnly, 2)]
    [TestCase(CanAcceptanceFilterMode.ExtendedOnly, 3)]
    public async Task ChannelConfigurationPassesAcceptanceFilterToSdk(
        CanAcceptanceFilterMode filterMode,
        byte expectedNativeFilter)
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(CreateBoard());
        var provider = new CanalystIIDeviceProvider(native, new FakeClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        await using var connection = await provider.OpenAsync(descriptor, CancellationToken.None);

        var result = await connection.ConfigureChannelAsync(
            new CanChannelConfiguration(
                0,
                CanProtocolType.ClassicCan,
                500_000,
                null,
                CanChannelMode.Normal,
                new CanAcceptanceFilter(
                    0x24600000,
                    0x001FFFFF,
                    filterMode)),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(native.Initializations.Single().Configuration.AcceptanceCode,
                Is.EqualTo(0x24600000));
            Assert.That(native.Initializations.Single().Configuration.AcceptanceMask,
                Is.EqualTo(0x001FFFFF));
            Assert.That(
                native.Initializations.Single().Configuration.Filter,
                Is.EqualTo(expectedNativeFilter));
        });
    }

    [Test]
    public async Task ReceivesSdkBatchWithoutChangingOrderOrTimestampMeaning()
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(CreateBoard());
        native.ReceiveCounts.Enqueue(2);
        native.ReceiveCounts.Enqueue(0);
        native.ReceiveResults.Enqueue(new CanalystReceiveResult(2, new[]
        {
            new CanalystCanObject(
                0x123,
                100,
                true,
                0,
                false,
                false,
                2,
                new byte[] { 0x11, 0x22 }),
            new CanalystCanObject(
                0x18FF50E5,
                101,
                true,
                0,
                true,
                true,
                8,
                new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF, 0x11, 0x22 }),
        }));
        var clock = new SequenceClock();
        var provider = new CanalystIIDeviceProvider(native, clock);
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        await using var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        await connection.ConfigureChannelAsync(
            new CanChannelConfiguration(0, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal),
            CancellationToken.None);
        await connection.StartChannelAsync(0, CancellationToken.None);

        var batch = await connection.ReceiveAsync(0, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(batch.Frames, Has.Count.EqualTo(2));
            Assert.That(batch.ArrivalTime!.LocalTimestamp, Is.EqualTo(
                DateTimeOffset.UnixEpoch.AddMilliseconds(1)));
            Assert.That(batch.DevicePendingFrames, Is.Zero);
            Assert.That(batch.Frames[0].Id, Is.EqualTo(0x123));
            Assert.That(batch.Frames[0].Data, Is.EqualTo(new byte[] { 0x11, 0x22 }));
            Assert.That(batch.Frames[0].DeviceTimestampRaw, Is.EqualTo(100));
            Assert.That(batch.Frames[1].Id, Is.EqualTo(0x18FF50E5));
            Assert.That(batch.Frames[1].Format, Is.EqualTo(CanFrameFormat.Extended));
            Assert.That(batch.Frames[1].Kind, Is.EqualTo(CanFrameKind.Remote));
            Assert.That(batch.Frames[1].DlcCode, Is.EqualTo(8));
            Assert.That(batch.Frames[1].Data, Is.Empty);
            Assert.That(batch.Frames[1].DeviceTimestampRaw, Is.EqualTo(101));
        });
    }

    [Test]
    public async Task OnlineSessionUsesCanalystDeviceCounterAsPrimaryRelativeTime()
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(CreateBoard());
        native.ReceiveCounts.Enqueue(3);
        native.ReceiveCounts.Enqueue(0);
        native.ReceiveResults.Enqueue(new CanalystReceiveResult(3, new[]
        {
            new CanalystCanObject(
                0x123,
                10_000,
                true,
                0,
                false,
                false,
                1,
                new byte[] { 0x11 }),
            new CanalystCanObject(
                0x123,
                10_000,
                true,
                0,
                false,
                false,
                1,
                new byte[] { 0x22 }),
            new CanalystCanObject(
                0x123,
                10_003,
                true,
                0,
                false,
                false,
                1,
                new byte[] { 0x33 }),
        }));
        var clock = new SequenceClock();
        var provider = new CanalystIIDeviceProvider(native, clock);
        await using var manager = new CanDeviceSessionManager(new[] { provider }, clock);
        var descriptor = (await manager.EnumerateAsync(CancellationToken.None)).Single();
        var opened = await manager.OpenAsync(descriptor, cancellationToken: CancellationToken.None);
        Assert.That(opened.Succeeded, Is.True);
        var session = opened.Session!;
        using var subscription = session.Frames.Subscribe(
            "canalyst-time-test",
            4,
            OnlineFrameDeliveryClass.Complete);
        Assert.That((await session.ConfigureChannelAsync(
            new CanChannelConfiguration(
                0,
                CanProtocolType.ClassicCan,
                500_000,
                null,
                CanChannelMode.Normal))).Succeeded, Is.True);
        Assert.That((await session.StartChannelAsync(0)).Succeeded, Is.True);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        var first = await subscription.Reader.ReadAsync(timeout.Token);
        var second = await subscription.Reader.ReadAsync(timeout.Token);
        var third = await subscription.Reader.ReadAsync(timeout.Token);

        Assert.Multiple(() =>
        {
            Assert.That(first.DeviceRelativeTimeSeconds, Is.Zero.Within(1e-12));
            Assert.That(second.DeviceRelativeTimeSeconds, Is.Zero.Within(1e-12));
            Assert.That(second.SessionSequence, Is.EqualTo(first.SessionSequence + 1));
            Assert.That(third.DeviceRelativeTimeSeconds, Is.EqualTo(0.0003).Within(1e-12));
            Assert.That(third.Frame.TimestampSeconds, Is.EqualTo(0.0003).Within(1e-12));
            Assert.That(third.DeviceTimestampResolutionSeconds,
                Is.EqualTo(0.0001).Within(1e-12));
            Assert.That(first.DeviceTimeDomainId, Is.EqualTo(second.DeviceTimeDomainId));
            Assert.That(second.DeviceTimeDomainId, Is.EqualTo(third.DeviceTimeDomainId));
        });
    }

    [Test]
    public async Task EmptyPollDoesNotCaptureTimeOrConsumeBatchSequence()
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(CreateBoard());
        native.ReceiveCounts.Enqueue(0);
        native.ReceiveCounts.Enqueue(1);
        native.ReceiveCounts.Enqueue(0);
        native.ReceiveResults.Enqueue(new CanalystReceiveResult(1, new[]
        {
            new CanalystCanObject(
                0x123,
                1,
                true,
                0,
                false,
                false,
                1,
                new byte[] { 0x42 }),
        }));
        var clock = new SequenceClock();
        var provider = new CanalystIIDeviceProvider(native, clock);
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        await using var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        await connection.ConfigureChannelAsync(
            new CanChannelConfiguration(0, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal),
            CancellationToken.None);
        await connection.StartChannelAsync(0, CancellationToken.None);

        var empty = await connection.ReceiveAsync(0, CancellationToken.None);
        var populated = await connection.ReceiveAsync(0, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(empty.Frames, Is.Empty);
            Assert.That(empty.AdapterBatchSequence, Is.Zero);
            Assert.That(empty.ArrivalTime, Is.Null);
            Assert.That(populated.AdapterBatchSequence, Is.EqualTo(1));
            Assert.That(populated.ArrivalTime!.CaptureSequence, Is.EqualTo(1));
            Assert.That(clock.CaptureCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task SendsClassicFrameAndCapturesConfirmationAfterSdkSuccess()
    {
        var native = new FakeCanalystNativeApi();
        native.Devices.Add(CreateBoard());
        var clock = new SequenceClock();
        var provider = new CanalystIIDeviceProvider(native, clock);
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        await using var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        await connection.ConfigureChannelAsync(
            new CanChannelConfiguration(1, CanProtocolType.ClassicCan, 250_000, null, CanChannelMode.Normal),
            CancellationToken.None);
        await connection.StartChannelAsync(1, CancellationToken.None);
        HostTimeSample? reportedSubmission = null;
        var request = new CanSendRequest(
            1,
            CanDeviceFrame.CreateClassicDataFrame(
                0x18FF50E5,
                CanFrameFormat.Extended,
                new byte[] { 0xAA, 0x55 }),
            time =>
            {
                Assert.That(native.Transmissions, Is.Empty, "Submission must be reported before calling the SDK.");
                reportedSubmission = time;
            });

        var confirmation = await connection.SendAsync(request, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(confirmation.Result.Succeeded, Is.True);
            Assert.That(reportedSubmission, Is.SameAs(confirmation.SubmissionTime));
            Assert.That(confirmation.SubmissionTime?.LocalTimestamp, Is.EqualTo(
                DateTimeOffset.UnixEpoch.AddMilliseconds(1)));
            Assert.That(confirmation.ConfirmationTime?.LocalTimestamp, Is.EqualTo(
                DateTimeOffset.UnixEpoch.AddMilliseconds(2)));
            Assert.That(clock.CaptureCount, Is.EqualTo(2));
            Assert.That(native.Transmissions, Has.Count.EqualTo(1));
            Assert.That(native.Transmissions[0].ChannelIndex, Is.EqualTo(1));
            var frame = native.Transmissions[0].Frames.Single();
            Assert.That(frame.Id, Is.EqualTo(0x18FF50E5));
            Assert.That(frame.IsExtended, Is.True);
            Assert.That(frame.IsRemote, Is.False);
            Assert.That(frame.DataLength, Is.EqualTo(2));
            Assert.That(frame.Data, Is.EqualTo(new byte[] { 0xAA, 0x55 }));
        });
    }

    private static CanalystBoardInfo CreateBoard() => new(
        0,
        "CX24090001",
        "CANalyst-II",
        2,
        0x0101,
        0x0203,
        0x0304,
        0x020A);

    private sealed class FakeClock : IHostClock
    {
        public long MonotonicFrequency => 1_000;

        public HostTimeSample Capture() => new(
            DateTimeOffset.UnixEpoch,
            0,
            1);
    }

    private sealed class SequenceClock : IHostClock
    {
        private long _sequence;

        public long MonotonicFrequency => 1_000;

        public long CaptureCount => Interlocked.Read(ref _sequence);

        public HostTimeSample Capture()
        {
            var sequence = Interlocked.Increment(ref _sequence);
            return new HostTimeSample(
                DateTimeOffset.UnixEpoch.AddMilliseconds(sequence),
                sequence,
                sequence);
        }
    }
}
