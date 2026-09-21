using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.Devices.Tests.Virtual;

public sealed class VirtualCanDeviceProviderTests
{
    [Test]
    public async Task EnumeratesAndOpensConfiguredVirtualDevice()
    {
        var scenario = CreateScenario();
        var provider = new VirtualCanDeviceProvider(scenario);

        var devices = await provider.EnumerateAsync(CancellationToken.None);
        await using var connection = await provider.OpenAsync(devices.Single(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(devices.Single().DeviceInstanceId, Is.EqualTo("virtual-1"));
            Assert.That(connection.Device.Capabilities.ChannelCount, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task RejectsSecondOpenUntilFirstConnectionCloses()
    {
        var provider = new VirtualCanDeviceProvider(CreateScenario());
        var device = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        var first = await provider.OpenAsync(device, CancellationToken.None);

        var error = Assert.ThrowsAsync<CanDeviceOperationException>(async () =>
            await provider.OpenAsync(device, CancellationToken.None));
        Assert.That(error!.Error.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));

        await first.CloseAsync(CancellationToken.None);
        await using var reopened = await provider.OpenAsync(device, CancellationToken.None);
    }

    [Test]
    public async Task ReceiveBatchUsesOneArrivalTimeForEveryFrameAndPreservesOrder()
    {
        var scenario = CreateScenario();
        var frames = new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(1, CanFrameFormat.Standard, new byte[] { 1 }),
            CanDeviceFrame.CreateClassicDataFrame(2, CanFrameFormat.Standard, new byte[] { 2 }),
        };
        scenario.EnqueueReceiveBatch(1, frames);
        var provider = new VirtualCanDeviceProvider(scenario);
        var device = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        await using var connection = await provider.OpenAsync(device, CancellationToken.None);
        await connection.ConfigureChannelAsync(ClassicConfiguration(1), CancellationToken.None);
        await connection.StartChannelAsync(1, CancellationToken.None);

        var batch = await connection.ReceiveAsync(1, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(batch.Frames.Select(frame => frame.Id), Is.EqualTo(new uint[] { 1, 2 }));
            Assert.That(batch.ArrivalTime!.LocalTimestamp,
                Is.EqualTo(scenario.Clock.Capture().LocalTimestamp));
            Assert.That(batch.ArrivalTime!.MonotonicTicks,
                Is.EqualTo(scenario.Clock.Capture().MonotonicTicks));
            Assert.That(batch.ArrivalTime!.CaptureSequence, Is.GreaterThan(0));
            Assert.That(batch.ChannelIndex, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task WaitingReceiveHonorsCancellation()
    {
        var provider = new VirtualCanDeviceProvider(CreateScenario());
        var device = (await provider.EnumerateAsync(CancellationToken.None)).Single();
        await using var connection = await provider.OpenAsync(device, CancellationToken.None);
        await connection.ConfigureChannelAsync(ClassicConfiguration(0), CancellationToken.None);
        await connection.StartChannelAsync(0, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();

        var receive = connection.ReceiveAsync(0, cancellation.Token).AsTask();
        cancellation.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(async () => await receive);
    }

    internal static VirtualDeviceScenario CreateScenario(FakeHostClock? clock = null)
    {
        var capabilities = new CanDeviceCapabilities(
            2,
            CanProtocolCapabilities.ClassicCan | CanProtocolCapabilities.CanFd,
            new HashSet<CanChannelMode>
            {
                CanChannelMode.Normal,
                CanChannelMode.ListenOnly,
            },
            CanBitrateCapabilities.Fixed(
                new[] { 500_000 },
                new[] { 2_000_000 }),
            CanDeviceTimestampCapability.CreateCounter(
                receiveTimestampAvailable: true,
                sendConfirmationTimestampAvailable: true,
                tickDurationNumerator: 1,
                tickDurationDenominator: 1_000,
                counterBitWidth: 32,
                scope: CanDeviceTimestampScope.Device,
                resetBehavior: CanDeviceTimestampResetBehavior.DeviceOpen));
        return new VirtualDeviceScenario("virtual-1", capabilities, clock: clock);
    }

    internal static CanChannelConfiguration ClassicConfiguration(
        int channel,
        CanChannelMode mode = CanChannelMode.Normal) =>
        new(channel, CanProtocolType.ClassicCan, 500_000, null, mode);
}
