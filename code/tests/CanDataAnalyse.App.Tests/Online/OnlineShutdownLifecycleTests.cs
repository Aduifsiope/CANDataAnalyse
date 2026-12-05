using CanDataAnalyse.App.Online;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Virtual;
using System.IO;

namespace CanDataAnalyse.App.Tests.Online;

public sealed class OnlineShutdownLifecycleTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task ShutdownCancelsAnOpeningAdapterAndAwaitsItsCompletion(bool ignoresCancellation)
    {
        var scenario = Scenario();
        var provider = new PendingOpenProvider(new VirtualCanDeviceProvider(scenario), ignoresCancellation);
        await using var runtime = OnlineCanCompositionRoot.Create([provider], scenario.Clock);
        var opening = runtime.Workspace.ConnectAsync((await runtime.Workspace.EnumerateAsync()).Single()).AsTask();
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            var shutdown = runtime.Workspace.ShutdownAsync().AsTask();
            if (ignoresCancellation)
            {
                await Task.Delay(50);
                Assert.That(shutdown.IsCompleted, Is.False);
                provider.Release.TrySetResult();
            }
            Assert.That((await shutdown.WaitAsync(TimeSpan.FromSeconds(2))).Succeeded, Is.True);
            Assert.That((await opening).Error!.Code, Is.EqualTo(CanDeviceErrorCode.Canceled));
            Assert.That(runtime.Workspace.ActiveSession, Is.Null);
            Assert.That(scenario.CloseCallCount, Is.EqualTo(ignoresCancellation ? 1 : 0));
            Assert.That(scenario.StartCallCount, Is.Zero);
        }
        finally { provider.Release.TrySetResult(); await opening; }
    }
    [Test]
    public async Task ShutdownCancelsPendingInitializationBeforeWaitingForTheWorkspaceCommandGate()
    {
        var scenario = Scenario().SetConfigureDelay(0, TimeSpan.FromSeconds(30));
        await using var runtime = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
        var workspace = runtime.Workspace;
        await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single());
        var configuration = workspace.ConfigureAndStartChannelAsync(new(0, CanProtocolType.ClassicCan, 500000, null, CanChannelMode.Normal)).AsTask();
        await Until(() => scenario.ConfigureCallCount == 1);
        var result = await workspace.ShutdownAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(result.Succeeded, Is.True);
        Assert.That((await configuration).Error!.Code, Is.EqualTo(CanDeviceErrorCode.Canceled));
        Assert.That(workspace.ActiveSession, Is.Null);
        Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task DisplayPumpDisposalIsSharedAndLateQueriesCannotTouchRetiredSynchronizationObjects()
    {
        var scenario = Scenario();
        await using var runtime = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
        var pump = runtime.Workspace.DisplayPump;
        pump.SetQuery(new());
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => pump.DisposeAsync().AsTask()));
        Assert.DoesNotThrow(() => { pump.SetQuery(new()); pump.SetSource(null); pump.Clear(); pump.SetCapacity(10000); });
        Assert.That(pump.Completion.IsCompleted, Is.True);
        Assert.That(pump.Failure, Is.Null);
    }

    [Test]
    public async Task ShutdownDrainsManualRecordingAndCompositionDisposalDoesNotCloseTheDeviceTwice()
    {
        var root = Path.Combine(Path.GetTempPath(), "shutdown-recording-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var scenario = Scenario();
        await using var runtime = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], scenario.Clock);
        var workspace = runtime.Workspace;
        try
        {
            await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single());
            await workspace.ConfigureAndStartChannelAsync(new(0, CanProtocolType.ClassicCan, 500000, null, CanChannelMode.Normal));
            Assert.That((await workspace.StartRecordingAsync(new(Path.Combine(root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
            scenario.EnqueueReceiveBatch(0, Enumerable.Range(0, 100).Select(i => CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, [(byte)i])));
            await Until(() => workspace.ActiveSession!.GetSnapshot().TotalReceivedFrames == 100);
            await Task.WhenAll(runtime.DisposeAsync().AsTask(), runtime.DisposeAsync().AsTask());
            Assert.That(workspace.RecordingSnapshot!.FrameCount, Is.EqualTo(100));
            Assert.That(workspace.RecordingSnapshot.IsRecording, Is.False);
            Assert.That(workspace.RecordingSnapshot.IsComplete, Is.True);
            Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
            Assert.That(scenario.DisposeCallCount, Is.EqualTo(1));
        }
        finally { await runtime.DisposeAsync(); Directory.Delete(root, true); }
    }

    [Test]
    public async Task ProviderDisposalFailureCanRetryWithoutReclosingTheSession()
    {
        var scenario = Scenario();
        var provider = new FailingProvider(new VirtualCanDeviceProvider(scenario));
        await using var runtime = OnlineCanCompositionRoot.Create([provider], scenario.Clock);
        await runtime.Workspace.ConnectAsync((await runtime.Workspace.EnumerateAsync()).Single());
        Assert.ThrowsAsync<IOException>(() => runtime.DisposeAsync().AsTask());
        Assert.That(provider.DisposeCount, Is.EqualTo(1));
        Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
        await runtime.DisposeAsync();
        Assert.That(provider.DisposeCount, Is.EqualTo(2));
        Assert.That(scenario.CloseCallCount, Is.EqualTo(1));
        Assert.That(scenario.DisposeCallCount, Is.EqualTo(1));
    }

    private static VirtualDeviceScenario Scenario() => new("shutdown-test", new(2, CanProtocolCapabilities.ClassicCan,
        new HashSet<CanChannelMode> { CanChannelMode.Normal }, CanBitrateCapabilities.Fixed([500000]),
        CanDeviceTimestampCapability.CreateCounter(true, false, 1, 1000, 32, CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen)));

    private static async Task Until(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!ready()) await Task.Delay(5, timeout.Token);
    }
    private sealed class FailingProvider(ICanDeviceProvider inner) : ICanDeviceProvider, IDisposable
    {
        public int DisposeCount { get; private set; }
        public CanAdapterDescriptor Adapter => inner.Adapter;
        public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(CancellationToken token) => inner.EnumerateAsync(token);
        public ValueTask<ICanDeviceConnection> OpenAsync(CanDeviceDescriptor device, CancellationToken token) => inner.OpenAsync(device, token);
        public void Dispose() { if (++DisposeCount == 1) throw new IOException("Injected provider disposal failure."); }
    }
    private sealed class PendingOpenProvider(ICanDeviceProvider inner, bool ignoresCancellation) : ICanDeviceProvider
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CanAdapterDescriptor Adapter => inner.Adapter;
        public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(CancellationToken token) => inner.EnumerateAsync(token);
        public async ValueTask<ICanDeviceConnection> OpenAsync(CanDeviceDescriptor device, CancellationToken token)
        {
            var effectiveToken = ignoresCancellation ? CancellationToken.None : token;
            Started.TrySetResult(); await Release.Task.WaitAsync(effectiveToken);
            return await inner.OpenAsync(device, effectiveToken);
        }
    }
}
