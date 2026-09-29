using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.Devices.Tests.Session;

public sealed class CanDeviceSessionManagerEnumerationTests
{
    [Test]
    public async Task One_unavailable_adapter_does_not_hide_other_devices()
    {
        var clock = new FakeHostClock();
        var available = new VirtualCanDeviceProvider(new VirtualDeviceScenario(
            "available-device",
            new CanDeviceCapabilities(
                2,
                CanProtocolCapabilities.ClassicCan,
                new HashSet<CanChannelMode> { CanChannelMode.Normal },
                CanBitrateCapabilities.Fixed(new[] { 500_000 }),
                CanDeviceTimestampCapability.None),
            clock: clock));
        var unavailable = new UnavailableProvider();
        await using var manager = new CanDeviceSessionManager(
            new ICanDeviceProvider[] { available, unavailable },
            clock);

        var devices = await manager.EnumerateAsync();

        Assert.Multiple(() =>
        {
            Assert.That(devices, Has.Count.EqualTo(1));
            Assert.That(manager.LastEnumerationErrors, Has.Count.EqualTo(1));
            Assert.That(manager.LastEnumerationErrors[0].Code,
                Is.EqualTo(CanDeviceErrorCode.DriverUnavailable));
            Assert.That(manager.LastEnumerationErrors[0].AdapterErrorCode,
                Is.EqualTo("UNAVAILABLE_RUNTIME"));
        });
    }

    private sealed class UnavailableProvider : ICanDeviceProvider
    {
        public CanAdapterDescriptor Adapter { get; } = new("unavailable", "Unavailable");

        public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
            CancellationToken cancellationToken) =>
            ValueTask.FromException<IReadOnlyList<CanDeviceDescriptor>>(
                new CanDeviceOperationException(new CanDeviceError(
                    CanDeviceErrorCode.DriverUnavailable,
                    "UNAVAILABLE_RUNTIME",
                    "The adapter runtime is unavailable.",
                    false)));

        public ValueTask<ICanDeviceConnection> OpenAsync(
            CanDeviceDescriptor device,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
