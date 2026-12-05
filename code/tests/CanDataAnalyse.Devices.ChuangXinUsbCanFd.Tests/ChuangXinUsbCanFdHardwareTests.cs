using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.ChuangXinUsbCanFd;

namespace CanDataAnalyse.Devices.ChuangXinUsbCanFd.Tests;

public sealed class ChuangXinUsbCanFdHardwareTests
{
    [Test]
    [Category("Hardware")]
    public async Task Enumerates_opens_configures_listen_only_and_closes_connected_device()
    {
        if (!string.Equals(
            Environment.GetEnvironmentVariable("CAN_DATA_ANALYSE_RUN_CHUANGXIN_HARDWARE"),
            "1",
            StringComparison.Ordinal))
        {
            Assert.Ignore("Set CAN_DATA_ANALYSE_RUN_CHUANGXIN_HARDWARE=1 for the controlled hardware test.");
        }

        using var provider = new ChuangXinUsbCanFdDeviceProvider();
        var devices = await provider.EnumerateAsync(CancellationToken.None);
        Assert.That(devices, Is.Not.Empty, "未检测到创芯科技 USBCAN FD 设备。");

        var device = devices[0];
        Assert.Multiple(() =>
        {
            Assert.That(device.DeviceInstanceId, Does.Contain(":41:0:"));
            Assert.That(device.DisplayName, Does.Contain("USBCANFD-200U"));
        });

        var connection = await provider.OpenAsync(device, CancellationToken.None);
        var configured = await connection.ConfigureChannelAsync(
            new CanChannelConfiguration(
                0,
                CanProtocolType.ClassicCan,
                500_000,
                DataBitrate: null,
                CanChannelMode.ListenOnly,
                CanAcceptanceFilter.AcceptAll),
            CancellationToken.None);
        var started = await connection.StartChannelAsync(0, CancellationToken.None);
        var status = await connection.GetStatusAsync(CancellationToken.None);
        var stopped = await connection.StopChannelAsync(0, CancellationToken.None);
        var closed = await connection.CloseAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(configured.Succeeded, Is.True);
            Assert.That(started.Succeeded, Is.True);
            Assert.That(status.IsConnected, Is.True);
            Assert.That(status.RunningChannels[0], Is.True);
            Assert.That(stopped.Succeeded, Is.True);
            Assert.That(closed.Succeeded, Is.True);
        });
    }
}
