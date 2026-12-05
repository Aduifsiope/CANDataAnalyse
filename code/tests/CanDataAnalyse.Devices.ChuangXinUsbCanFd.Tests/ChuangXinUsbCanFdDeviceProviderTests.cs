using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.ChuangXinUsbCanFd.Tests;

public sealed class ChuangXinUsbCanFdDeviceProviderTests
{
    [Test]
    public async Task FailedIdentityRollbackRetainsHandleUntilDisposalRetrySucceeds()
    {
        var native = CreateNative();
        var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var selected = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        native.Devices[0] = native.Devices[0] with { SerialNumber = "REPLACED" };
        native.CloseResult = 0;
        var error = Assert.ThrowsAsync<CanDeviceOperationException>(async () => await provider.OpenAsync(selected, CancellationToken.None));
        Assert.That(error!.Error.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
        Assert.Throws<CanDeviceOperationException>(() => provider.Dispose());
        var busy = Assert.ThrowsAsync<CanDeviceOperationException>(async () => await provider.OpenAsync(selected, CancellationToken.None));
        Assert.That(busy!.Error.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
        native.CloseResult = 1;
        provider.Dispose();
        Assert.That(native.ClosedDeviceHandles, Has.Count.EqualTo(3));
        Assert.That(native.ClosedDeviceHandles.Distinct().Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task Enumerate_reports_chuangxin_usbcanfd_capabilities()
    {
        var native = CreateNative();
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());

        var devices = await provider.EnumerateAsync(CancellationToken.None);

        var device = devices.Single();
        Assert.Multiple(() =>
        {
            Assert.That(device.AdapterType, Is.EqualTo(ChuangXinUsbCanFdDeviceProvider.AdapterType));
            Assert.That(device.Capabilities.ChannelCount, Is.EqualTo(2));
            Assert.That(device.Capabilities.Protocols,
                Is.EqualTo(CanProtocolCapabilities.ClassicCan | CanProtocolCapabilities.CanFd));
            Assert.That(device.Capabilities.ChannelModes, Does.Contain(CanChannelMode.Normal));
            Assert.That(device.Capabilities.ChannelModes, Does.Contain(CanChannelMode.ListenOnly));
            Assert.That(device.Capabilities.ChannelModes, Does.Not.Contain(CanChannelMode.SelfReception));
            Assert.That(device.Capabilities.Bitrates.ArbitrationBitrates, Does.Contain(500_000));
            Assert.That(device.Capabilities.DeviceTimestamp.ReceiveTimestampAvailable, Is.True);
            Assert.That(device.Capabilities.DeviceTimestamp.SendConfirmationTimestampAvailable, Is.False);
            Assert.That(device.Capabilities.DeviceTimestamp.SecondsPerTick, Is.EqualTo(0.000001));
            Assert.That(device.Capabilities.DeviceTimestamp.CounterBitWidth, Is.EqualTo(64));
            Assert.That(device.Capabilities.DeviceTimestamp.Scope, Is.EqualTo(CanDeviceTimestampScope.Unknown));
            Assert.That(device.Capabilities.DeviceTimestamp.ResetBehavior,
                Is.EqualTo(CanDeviceTimestampResetBehavior.Unknown));
            Assert.That(device.VersionInfo!.SerialNumber, Is.EqualTo("CHUANGXIN0001"));
            Assert.That(device.VersionInfo.InterfaceLibraryVersion, Is.EqualTo("1.23.0"));
        });
    }

    [Test]
    public async Task Open_rejects_device_replaced_after_enumeration()
    {
        var native = CreateNative();
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var selected = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        native.Devices[0] = native.Devices[0] with { SerialNumber = "CHUANGXIN9999" };

        var exception = Assert.ThrowsAsync<CanDeviceOperationException>(async () =>
            await provider.OpenAsync(selected, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(exception?.Error.Code, Is.EqualTo(CanDeviceErrorCode.DeviceNotFound));
            Assert.That(native.ClosedDeviceHandles, Has.Count.EqualTo(1));
            Assert.That(native.Initializations, Is.Empty);
            Assert.That(native.Transmissions, Is.Empty);
        });
    }

    [Test]
    public async Task Configure_sets_channel_bitrate_before_initialization()
    {
        var native = CreateNative();
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var connection = await OpenAsync(provider);
        var configuration = CreateConfiguration(1, 500_000, CanChannelMode.ListenOnly);

        var result = await connection.ConfigureChannelAsync(configuration, CancellationToken.None);

        Assert.That(result.Succeeded, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(native.BaudRates.Single().ChannelIndex, Is.EqualTo(1));
            Assert.That(native.BaudRates.Single().DeviceType,
                Is.EqualTo(ChuangXinUsbCanFdDeviceProfile.UsbCanFd200U.DeviceType));
            Assert.That(native.BaudRates.Single().Bitrate, Is.EqualTo(500_000));
            Assert.That(native.Initializations.Single().ChannelIndex, Is.EqualTo(1));
            Assert.That(native.Initializations.Single().Configuration.Mode, Is.EqualTo(1));
            Assert.That(native.Initializations.Single().Configuration.AcceptanceMask,
                Is.EqualTo(uint.MaxValue));
        });
    }

    [Test]
    public async Task Enumerate_and_configure_exposes_usbcanfd_200u_hardware_capabilities()
    {
        var native = new FakeChuangXinUsbCanFdNativeApi();
        native.Devices.Add(new ChuangXinUsbCanFdBoardInfo(
            ChuangXinUsbCanFdDeviceProfile.UsbCanFd200U,
            0,
            "D07C2E7010D805F4E9A0",
            "USBCANFD-200U",
            2,
            "1.0.0",
            "2.0.0",
            "3.0.0",
            "1.23.0"));
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());

        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        var configured = await connection.ConfigureChannelAsync(
            CreateConfiguration(0, 500_000, CanChannelMode.ListenOnly),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(descriptor.DisplayName, Does.Contain("USBCANFD-200U"));
            Assert.That(descriptor.DeviceInstanceId, Does.Contain(":41:0:"));
            Assert.That(descriptor.Capabilities.Protocols,
                Is.EqualTo(CanProtocolCapabilities.ClassicCan | CanProtocolCapabilities.CanFd));
            Assert.That(descriptor.Capabilities.SupportsTermination, Is.True);
            Assert.That(descriptor.Capabilities.Bitrates.DataBitrates,
                Does.Contain(2_000_000));
            Assert.That(descriptor.Capabilities.Bitrates.ArbitrationBitrates,
                Does.Not.Contain(20_000));
            Assert.That(configured.Succeeded, Is.True);
            Assert.That(native.OpenedDevices.Single().DeviceType,
                Is.EqualTo(ChuangXinUsbCanFdDeviceProfile.UsbCanFd200U.DeviceType));
            Assert.That(native.BaudRates.Single().DeviceType,
                Is.EqualTo(ChuangXinUsbCanFdDeviceProfile.UsbCanFd200U.DeviceType));
            Assert.That(native.Initializations.Single().DeviceType,
                Is.EqualTo(ChuangXinUsbCanFdDeviceProfile.UsbCanFd200U.DeviceType));
        });
    }

    [Test]
    public async Task Configure_can_fd_sets_protocol_bitrates_and_termination_in_sdk_order()
    {
        var native = CreateCanFdNative();
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        var configuration = new CanChannelConfiguration(
            0,
            CanProtocolType.CanFd,
            500_000,
            2_000_000,
            CanChannelMode.Normal,
            CanAcceptanceFilter.AcceptAll,
            TerminationEnabled: true);

        var result = await connection.ConfigureChannelAsync(configuration, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(native.Protocols.Single().Protocol, Is.EqualTo(CanProtocolType.CanFd));
            Assert.That(native.BaudRates.Single().Bitrate, Is.EqualTo(500_000));
            Assert.That(native.DataBitrates.Single().Bitrate, Is.EqualTo(2_000_000));
            Assert.That(native.Initializations, Has.Count.EqualTo(1));
            Assert.That(native.Terminations.Single().Enabled, Is.True);
            Assert.That(native.Calls, Is.EqualTo(new[] { "protocol", "termination", "initialize" }));
        });
    }

    [Test]
    public async Task Can_fd_channel_receives_and_transmits_fd_frames()
    {
        var native = CreateCanFdNative();
        native.ReceiveCounts.Enqueue(0);
        native.ReceiveCounts.Enqueue(1);
        native.ReceiveCounts.Enqueue(0);
        native.ReceiveCounts.Enqueue(0);
        native.CanFdReceiveResults.Enqueue(new ChuangXinCanFdReceiveResult(1,
        [
            new ChuangXinCanFdObject(0x123, 12, Enumerable.Range(0, 12).Select(i => (byte)i).ToArray(),
                Flags: 1, Timestamp: 1234),
        ]));
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        var configuration = new CanChannelConfiguration(0, CanProtocolType.CanFd, 500_000, 2_000_000,
            CanChannelMode.Normal, CanAcceptanceFilter.AcceptAll, true);
        Assert.That((await connection.ConfigureChannelAsync(configuration, CancellationToken.None)).Succeeded, Is.True);
        Assert.That((await connection.StartChannelAsync(0, CancellationToken.None)).Succeeded, Is.True);

        var batch = await connection.ReceiveAsync(0, CancellationToken.None);
        var frame = CanDeviceFrame.CreateCanFdDataFrame(0x456, CanFrameFormat.Standard, 9,
            Enumerable.Range(0, 12).Select(i => (byte)i).ToArray(), bitRateSwitch: true);
        var sent = await connection.SendAsync(new CanSendRequest(0, frame), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(batch.Frames.Single().Protocol, Is.EqualTo(CanProtocolType.CanFd));
            Assert.That(batch.Frames.Single().DlcCode, Is.EqualTo(9));
            Assert.That(batch.Frames.Single().BitRateSwitch, Is.True);
            Assert.That(sent.Result.Succeeded, Is.True);
            Assert.That(native.CanFdTransmissions.Single().Frames.Single().DataLength, Is.EqualTo(12));
        });
    }

    [Test]
    public async Task Mixed_classic_and_fd_backlog_remains_ordered_across_batches()
    {
        const int halfBatch = 1250;
        var native = CreateCanFdNative();
        foreach (var count in new uint[]
                 {
                     2500, 2500, 1250, 1250,
                     1250, 1250, 0, 0,
                 })
            native.ReceiveCounts.Enqueue(count);
        native.ReceiveResults.Enqueue(new ChuangXinUsbCanFdReceiveResult(
            halfBatch,
            Enumerable.Range(1000, halfBatch)
                .Select(timestamp => new ChuangXinUsbCanFdObject(0x100, 1, [0x01], (ulong)timestamp))
                .ToArray()));
        native.CanFdReceiveResults.Enqueue(new ChuangXinCanFdReceiveResult(
            halfBatch,
            Enumerable.Range(0, halfBatch)
                .Select(timestamp => new ChuangXinCanFdObject(0x200, 1, [0x02], 0, (ulong)timestamp))
                .ToArray()));
        native.ReceiveResults.Enqueue(new ChuangXinUsbCanFdReceiveResult(
            halfBatch,
            Enumerable.Range(2250, halfBatch)
                .Select(timestamp => new ChuangXinUsbCanFdObject(0x100, 1, [0x01], (ulong)timestamp))
                .ToArray()));
        native.CanFdReceiveResults.Enqueue(new ChuangXinCanFdReceiveResult(
            halfBatch,
            Enumerable.Range(1250, halfBatch)
                .Select(timestamp => new ChuangXinCanFdObject(0x200, 1, [0x02], 0, (ulong)timestamp))
                .ToArray()));
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        var configuration = new CanChannelConfiguration(0, CanProtocolType.CanFd, 500_000, 2_000_000,
            CanChannelMode.Normal, CanAcceptanceFilter.AcceptAll, true);
        Assert.That((await connection.ConfigureChannelAsync(configuration, CancellationToken.None)).Succeeded, Is.True);
        Assert.That((await connection.StartChannelAsync(0, CancellationToken.None)).Succeeded, Is.True);

        var first = await connection.ReceiveAsync(0, CancellationToken.None);
        var second = await connection.ReceiveAsync(0, CancellationToken.None);
        var third = await connection.ReceiveAsync(0, CancellationToken.None);
        var timestamps = first.Frames.Concat(second.Frames).Concat(third.Frames)
            .Select(frame => frame.DeviceTimestampRaw!.Value)
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(timestamps, Has.Length.EqualTo(halfBatch * 4));
            Assert.That(timestamps, Is.Ordered.Ascending);
        });
    }

    [Test]
    public async Task Filtered_classic_error_frame_does_not_advance_fd_release_watermark()
    {
        var native = CreateCanFdNative();
        foreach (var count in new uint[] { 2, 2, 1, 1, 1, 1, 0, 0 })
            native.ReceiveCounts.Enqueue(count);
        native.ReceiveResults.Enqueue(new ChuangXinUsbCanFdReceiveResult(1,
            [new ChuangXinUsbCanFdObject(0x20000000 | 0x4, 0, [], 10)]));
        native.CanFdReceiveResults.Enqueue(new ChuangXinCanFdReceiveResult(1,
            [new ChuangXinCanFdObject(0x200, 1, [0x02], 0, 100)]));
        native.ReceiveResults.Enqueue(new ChuangXinUsbCanFdReceiveResult(1,
            [new ChuangXinUsbCanFdObject(0x100, 1, [0x01], 50)]));
        native.CanFdReceiveResults.Enqueue(new ChuangXinCanFdReceiveResult(1,
            [new ChuangXinCanFdObject(0x200, 1, [0x03], 0, 110)]));
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        var configuration = new CanChannelConfiguration(0, CanProtocolType.CanFd, 500_000, 2_000_000,
            CanChannelMode.Normal, CanAcceptanceFilter.AcceptAll, true);
        Assert.That((await connection.ConfigureChannelAsync(configuration, CancellationToken.None)).Succeeded, Is.True);
        Assert.That((await connection.StartChannelAsync(0, CancellationToken.None)).Succeeded, Is.True);

        var first = await connection.ReceiveAsync(0, CancellationToken.None);
        var second = await connection.ReceiveAsync(0, CancellationToken.None);
        var timestamps = first.Frames.Concat(second.Frames)
            .Select(frame => frame.DeviceTimestampRaw!.Value)
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(timestamps, Is.EqualTo(new ulong[] { 50, 100, 110 }));
            Assert.That(first.ReportedErrorFrames + second.ReportedErrorFrames, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Stop_reports_undelivered_software_buffer_instead_of_discarding_it()
    {
        const int halfBatch = 1250;
        var native = CreateCanFdNative();
        foreach (var count in new uint[] { 2500, 2500, 1250, 1250 })
            native.ReceiveCounts.Enqueue(count);
        native.ReceiveResults.Enqueue(new ChuangXinUsbCanFdReceiveResult(
            halfBatch,
            Enumerable.Range(2500, halfBatch)
                .Select(timestamp => new ChuangXinUsbCanFdObject(0x100, 1, [0x01], (ulong)timestamp))
                .ToArray()));
        native.CanFdReceiveResults.Enqueue(new ChuangXinCanFdReceiveResult(
            halfBatch,
            Enumerable.Range(0, halfBatch)
                .Select(timestamp => new ChuangXinCanFdObject(0x200, 1, [0x02], 0, (ulong)timestamp))
                .ToArray()));
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var descriptor = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        var connection = await provider.OpenAsync(descriptor, CancellationToken.None);
        var configuration = new CanChannelConfiguration(0, CanProtocolType.CanFd, 500_000, 2_000_000,
            CanChannelMode.Normal, CanAcceptanceFilter.AcceptAll, true);
        Assert.That((await connection.ConfigureChannelAsync(configuration, CancellationToken.None)).Succeeded, Is.True);
        Assert.That((await connection.StartChannelAsync(0, CancellationToken.None)).Succeeded, Is.True);

        var first = await connection.ReceiveAsync(0, CancellationToken.None);
        var stopped = await connection.StopChannelAsync(0, CancellationToken.None);
        var drained = await ((IBufferedCanDeviceConnection)connection)
            .DrainBufferedReceiveAsync(0, CancellationToken.None);
        var stoppedAfterDrain = await connection.StopChannelAsync(0, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first.Frames, Has.Count.EqualTo(halfBatch));
            Assert.That(stopped.Succeeded, Is.False);
            Assert.That(stopped.Error?.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
            Assert.That(stopped.Error?.AdapterErrorCode, Is.EqualTo("CHUANGXIN_RECEIVE_BUFFER_NOT_DRAINED"));
            Assert.That(drained.Frames, Has.Count.EqualTo(halfBatch));
            Assert.That(drained.Frames.Select(frame => frame.DeviceTimestampRaw), Is.Ordered.Ascending);
            Assert.That(stoppedAfterDrain.Succeeded, Is.True);
            Assert.That(native.ResetChannelHandles, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Configure_rejects_unverified_frame_format_filter()
    {
        var native = CreateNative();
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var connection = await OpenAsync(provider);
        var configuration = CreateConfiguration(
            0,
            500_000,
            CanChannelMode.Normal,
            new CanAcceptanceFilter(0, uint.MaxValue, CanAcceptanceFilterMode.StandardOnly));

        var result = await connection.ConfigureChannelAsync(configuration, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Error!.Code, Is.EqualTo(CanDeviceErrorCode.ConfigurationNotSupported));
            Assert.That(native.BaudRates, Is.Empty);
            Assert.That(native.Initializations, Is.Empty);
        });
    }

    [Test]
    public async Task Receive_preserves_each_sdk_timestamp_and_frame_flags()
    {
        var native = CreateNative();
        native.ReceiveCounts.Enqueue(3);
        native.ReceiveCounts.Enqueue(0);
        native.ReceiveResults.Enqueue(new ChuangXinUsbCanFdReceiveResult(
            3,
            new[]
            {
                new ChuangXinUsbCanFdObject(0x123, 2, new byte[] { 0x11, 0x22 }, 1_000_001),
                new ChuangXinUsbCanFdObject(0x80000000 | 0x18FF50E5, 1, new byte[] { 0x33 }, 1_000_001),
                new ChuangXinUsbCanFdObject(0x40000000 | 0x456, 8, Array.Empty<byte>(), 1_000_125),
            }));
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var connection = await OpenStartedAsync(provider, 0);

        var batch = await connection.ReceiveAsync(0, CancellationToken.None);

        Assert.That(batch.Frames, Has.Count.EqualTo(3));
        Assert.Multiple(() =>
        {
            Assert.That(batch.Frames[0].Id, Is.EqualTo(0x123));
            Assert.That(batch.Frames[0].DeviceTimestampRaw, Is.EqualTo(1_000_001));
            Assert.That(batch.Frames[1].Format, Is.EqualTo(CanFrameFormat.Extended));
            Assert.That(batch.Frames[1].Id, Is.EqualTo(0x18FF50E5));
            Assert.That(batch.Frames[1].DeviceTimestampRaw, Is.EqualTo(1_000_001));
            Assert.That(batch.Frames[2].Kind, Is.EqualTo(CanFrameKind.Remote));
            Assert.That(batch.Frames[2].DlcCode, Is.EqualTo(8));
            Assert.That(batch.Frames[2].Data, Is.Empty);
            Assert.That(batch.Frames[2].DeviceTimestampRaw, Is.EqualTo(1_000_125));
        });
    }

    [Test]
    public async Task Error_frame_in_mixed_batch_keeps_valid_frames_and_channel_running()
    {
        var native = CreateNative();
        native.ReceiveCounts.Enqueue(3);
        native.ReceiveCounts.Enqueue(0);
        native.ReceiveResults.Enqueue(new ChuangXinUsbCanFdReceiveResult(3,
            new[]
            {
                new ChuangXinUsbCanFdObject(0x123, 1, new byte[] { 0x11 }, 100),
                new ChuangXinUsbCanFdObject(0x20000000 | 0x4, 0, Array.Empty<byte>(), 101),
                new ChuangXinUsbCanFdObject(0x124, 1, new byte[] { 0x22 }, 102),
            }));
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var connection = await OpenStartedAsync(provider, 0);

        var batch = await connection.ReceiveAsync(0, CancellationToken.None);
        var status = await connection.GetStatusAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(batch.Frames.Select(frame => frame.Id), Is.EqualTo(new uint[] { 0x123, 0x124 }));
            Assert.That(batch.ReportedErrorFrames, Is.EqualTo(1));
            Assert.That(status.IsConnected, Is.True);
            Assert.That(status.RunningChannels[0], Is.True);
        });
    }

    [Test]
    public async Task Error_only_batch_reports_diagnostic_without_data_frames()
    {
        var native = CreateNative();
        native.ReceiveCounts.Enqueue(1);
        native.ReceiveCounts.Enqueue(0);
        native.ReceiveResults.Enqueue(new ChuangXinUsbCanFdReceiveResult(1,
            new[] { new ChuangXinUsbCanFdObject(0x20000000 | 0x4, 0, Array.Empty<byte>(), 101) }));
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var connection = await OpenStartedAsync(provider, 0);

        var batch = await connection.ReceiveAsync(0, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(batch.Frames, Is.Empty);
            Assert.That(batch.ReportedErrorFrames, Is.EqualTo(1));
            Assert.That(batch.ArrivalTime, Is.Not.Null);
        });
    }

    [Test]
    public async Task Send_encodes_extended_identifier_without_claiming_device_timestamp()
    {
        var native = CreateNative();
        var clock = new FakeHostClock();
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, clock);
        var connection = await OpenStartedAsync(provider, 1);
        var request = new CanSendRequest(
            1,
            CanDeviceFrame.CreateClassicDataFrame(
                0x18FF50E5,
                CanFrameFormat.Extended,
                new byte[] { 1, 2, 3 }));

        var confirmation = await connection.SendAsync(request, CancellationToken.None);

        Assert.That(confirmation.Result.Succeeded, Is.True);
        Assert.That(confirmation.DeviceTimestampRaw, Is.Null);
        var transmitted = native.Transmissions.Single();
        Assert.Multiple(() =>
        {
            Assert.That(transmitted.ChannelHandle, Is.EqualTo((nint)1001));
            Assert.That(transmitted.Frames.Single().CanId, Is.EqualTo(0x80000000 | 0x18FF50E5));
            Assert.That(transmitted.Frames.Single().Data, Is.EqualTo(new byte[] { 1, 2, 3 }));
        });
    }

    [Test]
    public async Task Listen_only_channel_cannot_send()
    {
        var native = CreateNative();
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var connection = await OpenAsync(provider);
        Assert.That((await connection.ConfigureChannelAsync(
            CreateConfiguration(0, 500_000, CanChannelMode.ListenOnly),
            CancellationToken.None)).Succeeded, Is.True);
        Assert.That((await connection.StartChannelAsync(0, CancellationToken.None)).Succeeded, Is.True);

        var confirmation = await connection.SendAsync(
            new CanSendRequest(
                0,
                CanDeviceFrame.CreateClassicDataFrame(
                    0x123,
                    CanFrameFormat.Standard,
                    new byte[] { 1 })),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(confirmation.Result.Succeeded, Is.False);
            Assert.That(confirmation.Result.Error!.Code, Is.EqualTo(CanDeviceErrorCode.ChannelStateInvalid));
            Assert.That(native.Transmissions, Is.Empty);
        });
    }

    [Test]
    public async Task Generic_success_status_is_not_treated_as_device_online()
    {
        var native = CreateNative();
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var connection = await OpenStartedAsync(provider, 0);
        native.OnlineResult = ChuangXinUsbCanFdNativeLibrary.StatusOk;

        var status = await connection.GetStatusAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(status.IsConnected, Is.False);
            Assert.That(status.LastError!.Code, Is.EqualTo(CanDeviceErrorCode.DeviceDisconnected));
        });
    }

    [Test]
    public async Task Close_failure_faults_connection_but_allows_close_retry()
    {
        var native = CreateNative();
        using var provider = new ChuangXinUsbCanFdDeviceProvider(native, new FakeHostClock());
        var connection = await OpenStartedAsync(provider, 0);
        native.CloseResult = 0;

        var failed = await connection.CloseAsync(CancellationToken.None);
        var status = await connection.GetStatusAsync(CancellationToken.None);
        var configure = await connection.ConfigureChannelAsync(
            CreateConfiguration(1, 500_000, CanChannelMode.Normal),
            CancellationToken.None);
        native.CloseResult = 1;
        var retried = await connection.CloseAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(failed.Error!.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(status.IsConnected, Is.False);
            Assert.That(status.RunningChannels.Values, Is.All.False);
            Assert.That(configure.Error!.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(retried.Succeeded, Is.True);
            Assert.That(native.ClosedDeviceHandles, Has.Count.EqualTo(2));
        });
    }

    private static FakeChuangXinUsbCanFdNativeApi CreateNative()
    {
        var native = new FakeChuangXinUsbCanFdNativeApi();
        native.Devices.Add(new ChuangXinUsbCanFdBoardInfo(
            ChuangXinUsbCanFdDeviceProfile.UsbCanFd200U,
            0,
            "CHUANGXIN0001",
            "USBCANFD-200U",
            2,
            "1.0.0",
            "2.0.0",
            "3.0.0",
            "1.23.0"));
        return native;
    }

    private static FakeChuangXinUsbCanFdNativeApi CreateCanFdNative()
    {
        var native = new FakeChuangXinUsbCanFdNativeApi();
        native.Devices.Add(new ChuangXinUsbCanFdBoardInfo(
            ChuangXinUsbCanFdDeviceProfile.UsbCanFd200U,
            0,
            "CHUANGXINFD0001",
            "USBCANFD-200U",
            2,
            "1.0.0",
            "2.0.0",
            "3.0.0",
            "1.23.0"));
        return native;
    }

    private static async Task<CanDataAnalyse.Devices.Adapters.ICanDeviceConnection> OpenAsync(
        ChuangXinUsbCanFdDeviceProvider provider)
    {
        var device = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        return await provider.OpenAsync(device, CancellationToken.None);
    }

    private static async Task<CanDataAnalyse.Devices.Adapters.ICanDeviceConnection> OpenStartedAsync(
        ChuangXinUsbCanFdDeviceProvider provider,
        int channelIndex)
    {
        var connection = await OpenAsync(provider);
        var configured = await connection.ConfigureChannelAsync(
            CreateConfiguration(channelIndex, 500_000, CanChannelMode.Normal),
            CancellationToken.None);
        var started = await connection.StartChannelAsync(channelIndex, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(configured.Succeeded, Is.True);
            Assert.That(started.Succeeded, Is.True);
        });
        return connection;
    }

    private static CanChannelConfiguration CreateConfiguration(
        int channelIndex,
        int bitrate,
        CanChannelMode mode,
        CanAcceptanceFilter? filter = null) =>
        new(
            channelIndex,
            CanProtocolType.ClassicCan,
            bitrate,
            DataBitrate: null,
            mode,
            filter);
}
