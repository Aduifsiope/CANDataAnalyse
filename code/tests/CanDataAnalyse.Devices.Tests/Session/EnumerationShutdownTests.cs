using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Tests.Session;

public sealed class EnumerationShutdownTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task DisposalWaitsForAllEnumerationsEvenWhenProviderIgnoresCancellation(bool fail)
    {
        var provider = new BlockingProvider(fail);
        var manager = new CanDeviceSessionManager([provider], new SystemHostClock());
        var first = manager.EnumerateAsync().AsTask();
        var second = manager.EnumerateAsync().AsTask();
        var disposing = manager.DisposeAsync().AsTask();
        try
        {
            await provider.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(disposing.IsCompleted, Is.False);
            Assert.ThrowsAsync<ObjectDisposedException>(async () => await manager.EnumerateAsync());
        }
        finally { provider.Release.TrySetResult(); }
        Assert.ThrowsAsync<OperationCanceledException>(async () => await first);
        Assert.ThrowsAsync<OperationCanceledException>(async () => await second);
        await disposing.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class BlockingProvider(bool fail) : ICanDeviceProvider
    {
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CanAdapterDescriptor Adapter { get; } = new("blocked", "Blocked");
        public async ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(CancellationToken token)
        {
            using var registration = token.Register(() => Canceled.TrySetResult());
            await Release.Task;
            if (fail) throw new InvalidOperationException("Enumeration failed");
            return [];
        }
        public ValueTask<ICanDeviceConnection> OpenAsync(CanDeviceDescriptor device, CancellationToken token)
            => throw new NotSupportedException();
    }
}
