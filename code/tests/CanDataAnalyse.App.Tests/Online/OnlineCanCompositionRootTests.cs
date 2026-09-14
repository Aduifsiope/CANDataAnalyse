using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.Online;

public sealed class OnlineCanCompositionRootTests
{
    [Test]
    public async Task AppCompositionCanOwnSessionWithoutWindowOrDispatcher()
    {
        var clock = new FakeHostClock();
        var capabilities = new CanDeviceCapabilities(
            2,
            CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }),
            CanDeviceTimestampCapability.None);
        var provider = new VirtualCanDeviceProvider(new VirtualDeviceScenario(
            "composition-test",
            capabilities,
            clock: clock));
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { provider },
            clock);

        var devices = await composition.SessionManager.EnumerateAsync();
        var opened = await composition.SessionManager.OpenAsync(devices.Single());
        var configured = await opened.Session!.ConfigureChannelAsync(
            new CanChannelConfiguration(
                0,
                CanProtocolType.ClassicCan,
                500_000,
                null,
                CanChannelMode.Normal));

        Assert.Multiple(() =>
        {
            Assert.That(opened.Succeeded, Is.True);
            Assert.That(configured.Succeeded, Is.True);
            Assert.That(composition.SessionManager.ActiveSession, Is.SameAs(opened.Session));
        });
    }
}
