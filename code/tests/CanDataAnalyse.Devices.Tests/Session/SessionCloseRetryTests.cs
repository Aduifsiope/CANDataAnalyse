using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;
using CanDataAnalyse.Devices.Tests.Virtual;

namespace CanDataAnalyse.Devices.Tests.Session;

public sealed class SessionCloseRetryTests
{
    [Test]
    public async Task FailedCloseRetainsOwnershipAndCanBeRetriedWithoutDisposingTheConnection()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        await using var manager = new CanDeviceSessionManager([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
        var device = (await manager.EnumerateAsync()).Single();
        var session = (await manager.OpenAsync(device)).Session!;
        try
        {
            scenario.SetCloseResult(CanOperationResult.Failure(CanDeviceErrorCode.CloseFailed, "Synthetic native close failure"));
            var first = await session.CloseAsync();
            Assert.That(first.Error!.Code, Is.EqualTo(CanDeviceErrorCode.CloseFailed));
            Assert.That(session.GetSnapshot().DeviceState, Is.EqualTo(CanDeviceSessionState.Faulted));
            Assert.That(manager.ActiveSession, Is.SameAs(session));
            Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
            Assert.That(scenario.DisposeCallCount, Is.Zero);
            Assert.That((await manager.OpenAsync(device)).Error!.Code, Is.EqualTo(CanDeviceErrorCode.DeviceBusy));
        }
        finally { scenario.SetCloseResult(CanOperationResult.Success()); }
        Assert.That((await session.CloseAsync()).Succeeded, Is.True);
        Assert.That(manager.ActiveSession, Is.Null);
        Assert.That(scenario.CloseCallCount, Is.EqualTo(2));
        Assert.That(scenario.DisposeCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ConcurrentCloseRequestsShareTheSameAttemptAndManagerDisposalPropagatesFailure()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario().SetCloseDelay(TimeSpan.FromMilliseconds(80));
        var manager = new CanDeviceSessionManager([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
        var session = (await manager.OpenAsync((await manager.EnumerateAsync()).Single())).Session!;
        scenario.SetCloseResult(CanOperationResult.Failure(CanDeviceErrorCode.CloseFailed));
        try
        {
            var attempts = Enumerable.Range(0, 8).Select(_ => session.CloseAsync().AsTask()).ToArray();
            Assert.That((await Task.WhenAll(attempts)).All(result => !result.Succeeded), Is.True);
            Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
            Assert.ThrowsAsync<CanDeviceOperationException>(() => manager.DisposeAsync().AsTask());
            Assert.That(manager.ActiveSession, Is.SameAs(session));
        }
        finally { scenario.SetCloseResult(CanOperationResult.Success()); await manager.DisposeAsync(); }
        Assert.That(manager.ActiveSession, Is.Null);
    }
}
