using CanDataAnalyse.Devices.GcUsbCan;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;

namespace CanDataAnalyse.Devices.GcUsbCan.Tests;

[TestFixture]
[Category("M22CHardware")]
[Explicit("Requires a connected Guangcheng USBCAN device and its installed Windows driver.")]
public sealed class GcUsbCanHardwareTests
{
    [Test]
    public async Task Enumerates_opens_reads_status_and_closes()
    {
        using var provider = new GcUsbCanDeviceProvider();
        var devices = await provider.EnumerateAsync(CancellationToken.None);
        foreach (var device in devices)
        {
            TestContext.Progress.WriteLine(
                $"{device.DeviceInstanceId} | {device.DisplayName} | " +
                $"channels={device.Capabilities.ChannelCount} | " +
                $"firmware={device.VersionInfo?.FirmwareVersion}");
        }

        Assert.That(devices, Is.Not.Empty, "No connected GC USBCAN was detected.");
        await using var connection = await provider.OpenAsync(devices[0], CancellationToken.None);
        var status = await connection.GetStatusAsync(CancellationToken.None);
        var closed = await connection.CloseAsync(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(status.IsConnected, Is.True);
            Assert.That(status.RunningChannels.Values, Is.All.False);
            Assert.That(closed.Succeeded, Is.True);
        });
    }

    [Test]
    public async Task Starts_both_channels_in_listen_only_mode_and_stops_without_transmitting()
    {
        using var provider = new GcUsbCanDeviceProvider();
        var device = (await provider.EnumerateAsync(CancellationToken.None))
            .First(item => item.Capabilities.ChannelCount == 2);
        await using var connection = await provider.OpenAsync(device, CancellationToken.None);
        var started = new List<int>();
        try
        {
            for (var channel = 0; channel < 2; channel++)
            {
                var configured = await connection.ConfigureChannelAsync(
                    new CanChannelConfiguration(channel, CanProtocolType.ClassicCan,
                        500_000, null, CanChannelMode.ListenOnly), CancellationToken.None);
                Assert.That(configured.Succeeded, Is.True,
                    $"CAN{channel + 1} configure: {configured.Error?.AdapterErrorCode}");
                var result = await connection.StartChannelAsync(channel, CancellationToken.None);
                Assert.That(result.Succeeded, Is.True,
                    $"CAN{channel + 1} start: {result.Error?.AdapterErrorCode}");
                started.Add(channel);
            }

            foreach (var channel in started)
            {
                var batch = await connection.ReceiveAsync(channel, CancellationToken.None);
                TestContext.Progress.WriteLine($"CAN{channel + 1}: received {batch.Frames.Count}");
                Assert.That(batch.ChannelIndex, Is.EqualTo(channel));
            }
        }
        finally
        {
            foreach (var channel in started)
            {
                var stopped = await connection.StopChannelAsync(channel, CancellationToken.None);
                Assert.That(stopped.Succeeded, Is.True,
                    $"CAN{channel + 1} stop: {stopped.Error?.AdapterErrorCode}");
            }
        }
    }
}
