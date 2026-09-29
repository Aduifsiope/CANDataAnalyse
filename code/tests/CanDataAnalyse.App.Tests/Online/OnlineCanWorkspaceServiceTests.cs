using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.Online;

public sealed class OnlineCanWorkspaceServiceTests
{
    [Test]
    public async Task EmptyDisplayDrainDoesNotAllocateBatchBuffers()
    {
        var clock = new FakeHostClock();
        await using var composition = OnlineCanCompositionRoot.Create(new[] { CreateProvider(clock) }, clock);
        var workspace = composition.Workspace;
        var device = (await workspace.EnumerateAsync()).Single();
        Assert.That((await workspace.ConnectAsync(device)).Succeeded, Is.True);
        workspace.DrainDisplayFrames(4096);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) workspace.DrainDisplayFrames(4096);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Progress.WriteLine($"1,000 empty drains allocated {allocated:N0} bytes.");
        Assert.That(allocated, Is.LessThan(64_000));
    }

    [Test]
    public async Task SlowSynchronousDeviceScanReturnsControlToUiCallerImmediately()
    {
        var provider = new SlowSynchronousProvider(TimeSpan.FromMilliseconds(300));
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { provider },
            new FakeHostClock(),
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var pending = composition.Workspace.EnumerateAsync().AsTask();
        var callElapsed = stopwatch.Elapsed;
        var devices = await pending;

        Assert.Multiple(() =>
        {
            Assert.That(callElapsed, Is.LessThan(TimeSpan.FromMilliseconds(100)));
            Assert.That(devices, Is.Empty);
        });
    }

    [Test]
    public async Task ConfiguringStartingAndStoppingChannelKeepsSafetyLockInSync()
    {
        var clock = new FakeHostClock();
        var provider = CreateProvider(clock);
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { provider },
            clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var device = (await composition.Workspace.EnumerateAsync()).Single();
        var connected = await composition.Workspace.ConnectAsync(device);

        var started = await composition.Workspace.ConfigureAndStartChannelAsync(
            Configuration(0));
        var unlocked = composition.Workspace.UnlockChannel(0);
        var stopped = await composition.Workspace.StopChannelAsync(0);
        var channel = connected.Session!.GetSnapshot().Channels[0];

        Assert.Multiple(() =>
        {
            Assert.That(started.Succeeded, Is.True);
            Assert.That(unlocked.Succeeded, Is.True);
            Assert.That(stopped.Succeeded, Is.True);
            Assert.That(channel.State, Is.EqualTo(CanChannelState.Configured));
            Assert.That(channel.IsTransmitUnlocked, Is.False);
            Assert.That(channel.Configuration, Is.EqualTo(Configuration(0)));
        });
    }

    [Test]
    public async Task DisplayDrainReceivesFramesWithoutOwningAdapterConnection()
    {
        var clock = new FakeHostClock();
        var scenario = new VirtualDeviceScenario(
            "online-workspace",
            CreateCapabilities(),
            clock: clock);
        var provider = new VirtualCanDeviceProvider(scenario);
        await using var composition = OnlineCanCompositionRoot.Create(
            new[] { provider },
            clock,
            new OnlineCanSessionOptions(RequireExplicitTransmitUnlock: true));
        var device = (await composition.Workspace.EnumerateAsync()).Single();
        await composition.Workspace.ConnectAsync(device);
        await composition.Workspace.ConfigureAndStartChannelAsync(Configuration(0));
        scenario.EnqueueReceiveBatch(0, new[]
        {
            CanDeviceFrame.CreateClassicDataFrame(
                0x321,
                CanFrameFormat.Standard,
                new byte[] { 0x11, 0x22 }),
        });

        IReadOnlyList<OnlineCanFrame> frames = Array.Empty<OnlineCanFrame>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (frames.Count == 0)
        {
            timeout.Token.ThrowIfCancellationRequested();
            frames = composition.Workspace.DrainDisplayFrames(10);
            await Task.Delay(5, timeout.Token);
        }

        Assert.Multiple(() =>
        {
            Assert.That(frames.Single().Frame.Id, Is.EqualTo(0x321));
            Assert.That(frames.Single().Frame.Data, Is.EqualTo(new byte[] { 0x11, 0x22 }));
        });
    }

    [Test]
    public async Task DisplayAvailabilityWaitSurvivesConnectAndReconnectWithoutConsumingFrames()
    {
        var scenario = new VirtualDeviceScenario("display-wakeup", CreateCapabilities());
        await using var composition = OnlineCanCompositionRoot.Create(new[] { new VirtualCanDeviceProvider(scenario) });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var workspace = composition.Workspace;
        var device = (await workspace.EnumerateAsync(timeout.Token)).Single();
        var available = workspace.WaitForDisplayFramesAsync(timeout.Token).AsTask();
        Assert.That(available.IsCompleted, Is.False, "No busy polling while disconnected.");

        for (var connection = 0; connection < 2; connection++)
        {
            Assert.That((await workspace.ConnectAsync(device, timeout.Token)).Succeeded, Is.True);
            Assert.That((await workspace.ConfigureAndStartChannelAsync(Configuration(0), timeout.Token)).Succeeded, Is.True);
            Assert.That(available.IsCompleted, Is.False, "Connection changes are not frame arrivals.");
            scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(
                0x321, CanFrameFormat.Standard, [(byte)connection])]);
            await available;
            var frames = workspace.DrainDisplayFrames(10);
            Assert.That(frames.Single().Frame.Data, Is.EqualTo(new byte[] { (byte)connection }),
                "Waiting must not consume the frame that woke the display.");
            available = workspace.WaitForDisplayFramesAsync(timeout.Token).AsTask();
            Assert.That((await workspace.DisconnectAsync(timeout.Token)).Succeeded, Is.True);
            Assert.That(available.IsCompleted, Is.False);
        }

        timeout.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await available);
    }

    [Test]
    public async Task WaitingWithoutAConnectionCanBeCanceled()
    {
        await using var composition = OnlineCanCompositionRoot.Create(Array.Empty<ICanDeviceProvider>());
        using var cancellation = new CancellationTokenSource();
        var available = composition.Workspace.WaitForDisplayFramesAsync(cancellation.Token).AsTask();
        cancellation.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await available.WaitAsync(TimeSpan.FromSeconds(1)));
    }

    private static VirtualCanDeviceProvider CreateProvider(FakeHostClock clock) =>
        new(new VirtualDeviceScenario("online-workspace", CreateCapabilities(), clock: clock));

    private static CanDeviceCapabilities CreateCapabilities() =>
        new(
            2,
            CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode>
            {
                CanChannelMode.Normal,
                CanChannelMode.ListenOnly,
                CanChannelMode.SelfReception,
            },
            CanBitrateCapabilities.Fixed(new[] { 500_000 }),
            CreateTimestampCapability());

    private static CanDeviceTimestampCapability CreateTimestampCapability() =>
        CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: true,
            tickDurationNumerator: 1,
            tickDurationDenominator: 1_000,
            counterBitWidth: 32,
            scope: CanDeviceTimestampScope.Device,
            resetBehavior: CanDeviceTimestampResetBehavior.DeviceOpen);

    private static CanChannelConfiguration Configuration(int channelIndex) =>
        new(
            channelIndex,
            CanProtocolType.ClassicCan,
            500_000,
            null,
            CanChannelMode.Normal);

    private sealed class SlowSynchronousProvider : ICanDeviceProvider
    {
        private readonly TimeSpan _delay;

        public SlowSynchronousProvider(TimeSpan delay)
        {
            _delay = delay;
        }

        public CanAdapterDescriptor Adapter { get; } = new("slow", "Slow provider");

        public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
            CancellationToken cancellationToken)
        {
            Thread.Sleep(_delay);
            return ValueTask.FromResult<IReadOnlyList<CanDeviceDescriptor>>(
                Array.Empty<CanDeviceDescriptor>());
        }

        public ValueTask<ICanDeviceConnection> OpenAsync(
            CanDeviceDescriptor device,
            CancellationToken cancellationToken) =>
            ValueTask.FromException<ICanDeviceConnection>(new CanDeviceOperationException(
                new CanDeviceError(
                    CanDeviceErrorCode.DeviceNotFound,
                    string.Empty,
                    string.Empty,
                    false)));
    }
}
