using CanDataAnalyse.Devices.CanalystII;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Frames;

namespace CanDataAnalyse.Devices.CanalystII.Tests;

[TestFixture]
[Category("M22AHardware")]
[Explicit("Requires a connected CANalyst-II and its official Windows driver.")]
public sealed class CanalystIIHardwareTests
{
    [Test]
    public async Task EnumeratesConnectedDevice()
    {
        using var provider = new CanalystIIDeviceProvider();

        var devices = await provider.EnumerateAsync(CancellationToken.None);

        foreach (var device in devices)
        {
            var version = device.VersionInfo;
            TestContext.Progress.WriteLine(
                $"{device.DeviceInstanceId} | {device.DisplayName} | " +
                $"channels={device.Capabilities.ChannelCount} | " +
                $"hardware={version?.HardwareVersion} | firmware={version?.FirmwareVersion} | " +
                $"driver={version?.DriverVersion} | interface={version?.InterfaceLibraryVersion}");
        }

        Assert.That(devices, Is.Not.Empty, "No connected CANalyst-II was detected.");
        Assert.That(devices.All(device => device.Capabilities.ChannelCount == 2), Is.True);
    }

    [Test]
    public async Task OpensReadsStatusAndClosesConnectedDevice()
    {
        using var provider = new CanalystIIDeviceProvider();
        var device = (await provider.EnumerateAsync(CancellationToken.None)).First();

        await using var connection = await provider.OpenAsync(device, CancellationToken.None);
        var status = await connection.GetStatusAsync(CancellationToken.None);
        var closeResult = await connection.CloseAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(status.IsConnected, Is.True);
            Assert.That(status.RunningChannels.Values, Is.All.False);
            Assert.That(closeResult.Succeeded, Is.True);
        });
    }

    [Test]
    public async Task DualChannelsSelfReceiveDataAndRemoteFrames()
    {
        using var provider = new CanalystIIDeviceProvider();
        var device = (await provider.EnumerateAsync(CancellationToken.None)).First();
        await using var connection = await provider.OpenAsync(device, CancellationToken.None);
        var startedChannels = new List<int>();

        try
        {
            for (var channelIndex = 0; channelIndex < 2; channelIndex++)
            {
                var configured = await connection.ConfigureChannelAsync(
                    new CanChannelConfiguration(
                        channelIndex,
                        CanProtocolType.ClassicCan,
                        500_000,
                        null,
                        CanChannelMode.SelfReception),
                    CancellationToken.None);
                Assert.That(configured.Succeeded, Is.True, $"CAN{channelIndex + 1} configure failed.");

                var started = await connection.StartChannelAsync(
                    channelIndex,
                    CancellationToken.None);
                Assert.That(started.Succeeded, Is.True, $"CAN{channelIndex + 1} start failed.");
                startedChannels.Add(channelIndex);
            }

            var receiveTasks = Enumerable.Range(0, 2)
                .Select(channelIndex => ReceiveExpectedFramesAsync(
                    connection,
                    channelIndex,
                    0x6A0u + (uint)(channelIndex * 2),
                    0x6A1u + (uint)(channelIndex * 2)))
                .ToArray();

            for (var channelIndex = 0; channelIndex < 2; channelIndex++)
            {
                var dataId = 0x6A0u + (uint)(channelIndex * 2);
                var remoteId = dataId + 1;
                var dataConfirmation = await connection.SendAsync(
                    new CanSendRequest(
                        channelIndex,
                        CanDeviceFrame.CreateClassicDataFrame(
                            dataId,
                            CanFrameFormat.Standard,
                            new byte[] { 0xA5, (byte)channelIndex, 0x5A })),
                    CancellationToken.None);
                var remoteConfirmation = await connection.SendAsync(
                    new CanSendRequest(
                        channelIndex,
                        CanDeviceFrame.CreateClassicRemoteFrame(
                            remoteId,
                            CanFrameFormat.Standard,
                            8)),
                    CancellationToken.None);

                Assert.Multiple(() =>
                {
                    Assert.That(dataConfirmation.Result.Succeeded, Is.True);
                    Assert.That(remoteConfirmation.Result.Succeeded, Is.True);
                });
            }

            var receivedByChannel = await Task.WhenAll(receiveTasks);
            for (var channelIndex = 0; channelIndex < 2; channelIndex++)
            {
                var frames = receivedByChannel[channelIndex];
                var data = frames.Single(frame => frame.Id == 0x6A0u + (uint)(channelIndex * 2));
                var remote = frames.Single(frame => frame.Id == 0x6A1u + (uint)(channelIndex * 2));
                Assert.Multiple(() =>
                {
                    Assert.That(data.Kind, Is.EqualTo(CanFrameKind.Data));
                    Assert.That(data.Data, Is.EqualTo(new byte[] { 0xA5, (byte)channelIndex, 0x5A }));
                    Assert.That(data.DeviceTimestampRaw, Is.Not.Null);
                    Assert.That(remote.Kind, Is.EqualTo(CanFrameKind.Remote));
                    Assert.That(remote.DlcCode, Is.EqualTo(8));
                    Assert.That(remote.Data, Is.Empty);
                    Assert.That(remote.DeviceTimestampRaw, Is.Not.Null);
                });
            }
        }
        finally
        {
            foreach (var channelIndex in startedChannels)
            {
                _ = await connection.StopChannelAsync(channelIndex, CancellationToken.None);
            }

            _ = await connection.CloseAsync(CancellationToken.None);
        }
    }

    [Test]
    public async Task CapturesCrossChannelAndChannelRestartTimestampEvidence()
    {
        using var provider = new CanalystIIDeviceProvider();
        var device = (await provider.EnumerateAsync(CancellationToken.None)).First();
        await using var connection = await provider.OpenAsync(device, CancellationToken.None);
        var startedChannels = new HashSet<int>();

        try
        {
            for (var channelIndex = 0; channelIndex < 2; channelIndex++)
            {
                Assert.That((await connection.ConfigureChannelAsync(
                    new CanChannelConfiguration(
                        channelIndex,
                        CanProtocolType.ClassicCan,
                        500_000,
                        null,
                        CanChannelMode.SelfReception),
                    CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await connection.StartChannelAsync(
                    channelIndex,
                    CancellationToken.None)).Succeeded, Is.True);
                startedChannels.Add(channelIndex);
            }

            var can1Before = await SendAndReceiveDataFrameAsync(connection, 0, 0x6B0);
            var can2 = await SendAndReceiveDataFrameAsync(connection, 1, 0x6B1);
            Assert.That((await connection.StopChannelAsync(0, CancellationToken.None)).Succeeded,
                Is.True);
            startedChannels.Remove(0);
            Assert.That((await connection.StartChannelAsync(0, CancellationToken.None)).Succeeded,
                Is.True);
            startedChannels.Add(0);
            var can1After = await SendAndReceiveDataFrameAsync(connection, 0, 0x6B2);

            var can1BeforeRaw = can1Before.DeviceTimestampRaw!.Value;
            var can2Raw = can2.DeviceTimestampRaw!.Value;
            var can1AfterRaw = can1After.DeviceTimestampRaw!.Value;
            var crossChannelDistance = CircularDistance32(can1BeforeRaw, can2Raw);
            var restartForwardDistance = ForwardDistance32(can1BeforeRaw, can1AfterRaw);
            TestContext.Progress.WriteLine(
                $"CAN1 before={can1BeforeRaw}, CAN2={can2Raw}, " +
                $"CAN1 after restart={can1AfterRaw}, " +
                $"cross-channel distance={crossChannelDistance}, " +
                $"restart forward distance={restartForwardDistance}");

            Assert.Multiple(() =>
            {
                Assert.That(can1Before.DeviceTimestampRaw, Is.Not.Null);
                Assert.That(can2.DeviceTimestampRaw, Is.Not.Null);
                Assert.That(can1After.DeviceTimestampRaw, Is.Not.Null);
                Assert.That(crossChannelDistance, Is.LessThan(100_000),
                    "CAN1 and CAN2 counters were not aligned within 10 seconds.");
                Assert.That(restartForwardDistance, Is.LessThan(100_000),
                    "Restarting CAN1 reset or discontinuously changed its timestamp counter.");
            });
        }
        finally
        {
            foreach (var channelIndex in startedChannels)
            {
                _ = await connection.StopChannelAsync(channelIndex, CancellationToken.None);
            }

            _ = await connection.CloseAsync(CancellationToken.None);
        }
    }

    private static async Task<IReadOnlyList<CanDeviceFrame>> ReceiveExpectedFramesAsync(
        ICanDeviceConnection connection,
        int channelIndex,
        uint dataId,
        uint remoteId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var frames = new Dictionary<uint, CanDeviceFrame>();
        while (frames.Count < 2)
        {
            var batch = await connection.ReceiveAsync(channelIndex, timeout.Token);
            foreach (var frame in batch.Frames)
            {
                if (frame.Id == dataId || frame.Id == remoteId)
                {
                    frames[frame.Id] = frame;
                }
            }
        }

        return frames.Values.ToArray();
    }

    private static async Task<CanDeviceFrame> SendAndReceiveDataFrameAsync(
        ICanDeviceConnection connection,
        int channelIndex,
        uint id)
    {
        var confirmation = await connection.SendAsync(
            new CanSendRequest(
                channelIndex,
                CanDeviceFrame.CreateClassicDataFrame(
                    id,
                    CanFrameFormat.Standard,
                    new byte[] { (byte)channelIndex, 0xA5 })),
            CancellationToken.None);
        Assert.That(confirmation.Result.Succeeded, Is.True);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var batch = await connection.ReceiveAsync(channelIndex, timeout.Token);
            var frame = batch.Frames.FirstOrDefault(candidate => candidate.Id == id);
            if (frame is not null)
            {
                return frame;
            }
        }
    }

    private static ulong CircularDistance32(ulong left, ulong right)
    {
        const ulong modulus = 1UL << 32;
        var direct = left >= right ? left - right : right - left;
        return Math.Min(direct, modulus - direct);
    }

    private static ulong ForwardDistance32(ulong earlier, ulong later) =>
        later >= earlier ? later - earlier : (1UL << 32) - earlier + later;
}
