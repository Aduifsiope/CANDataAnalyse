using System.Diagnostics;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Tests.Virtual;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.Devices.Tests.Session;

public sealed class M21BLocalStressTests
{
    private const int FramesPerChannel = 500_000;
    private const int BatchSize = 500;

    [Test]
    [Explicit]
    [Category("M21BLocal")]
    public async Task TwoChannelsDeliverOneMillionFramesWithoutSequenceOrCountLoss()
    {
        var scenario = VirtualCanDeviceProviderTests.CreateScenario();
        EnqueueFrames(scenario, 0, 0x100);
        EnqueueFrames(scenario, 1, 0x101);
        await using var manager = new CanDeviceSessionManager(
            new[] { new VirtualCanDeviceProvider(scenario) },
            scenario.Clock,
            new OnlineCanSessionOptions(IngressBatchCapacity: 2_100));
        var device = (await manager.EnumerateAsync()).Single();
        var opened = await manager.OpenAsync(device);
        var session = opened.Session!;
        using var complete = session.Frames.Subscribe(
            "stress-recorder",
            65_536,
            OnlineFrameDeliveryClass.Complete);
        using var display = session.Frames.Subscribe(
            "blocked-ui",
            1,
            OnlineFrameDeliveryClass.Display);
        var stopwatch = Stopwatch.StartNew();
        var consumeTask = ConsumeAsync(complete, FramesPerChannel * 2);

        await ConfigureAndStart(session, 0);
        await ConfigureAndStart(session, 1);
        var lastSequence = await consumeTask;
        stopwatch.Stop();

        var snapshot = session.GetSnapshot();
        var process = Process.GetCurrentProcess();
        process.Refresh();
        TestContext.Progress.WriteLine(
            $"M21B 1,000,000 frames: {stopwatch.Elapsed}; peak working set: " +
            $"{process.PeakWorkingSet64 / 1024d / 1024d:F1} MiB");

        Assert.Multiple(() =>
        {
            Assert.That(lastSequence, Is.EqualTo(FramesPerChannel * 2));
            Assert.That(snapshot.TotalReceivedFrames, Is.EqualTo(FramesPerChannel * 2));
            Assert.That(snapshot.Integrity, Is.EqualTo(CanSessionIntegrity.Complete));
            Assert.That(snapshot.CompleteSubscriptionOverflows, Is.Zero);
            Assert.That(snapshot.Channels.All(channel => channel.ApplicationQueueOverflows == 0),
                Is.True);
        });
    }

    private static void EnqueueFrames(
        VirtualDeviceScenario scenario,
        int channel,
        uint id)
    {
        for (var offset = 0; offset < FramesPerChannel; offset += BatchSize)
        {
            var frames = Enumerable.Range(offset, BatchSize)
                .Select(index => CanDeviceFrame.CreateClassicDataFrame(
                    id,
                    CanFrameFormat.Standard,
                    BitConverter.GetBytes(index)))
                .ToArray();
            scenario.EnqueueReceiveBatch(channel, frames);
        }
    }

    private static async Task ConfigureAndStart(OnlineCanSession session, int channel)
    {
        var configured = await session.ConfigureChannelAsync(
            VirtualCanDeviceProviderTests.ClassicConfiguration(channel));
        var started = await session.StartChannelAsync(channel);
        Assert.That(configured.Succeeded && started.Succeeded, Is.True);
    }

    private static async Task<long> ConsumeAsync(
        OnlineCanFrameSubscription subscription,
        int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var expectedSequence = 1L;
        while (expectedSequence <= count)
        {
            if (!await subscription.Reader.WaitToReadAsync(timeout.Token))
            {
                throw new AssertionException("The complete frame stream ended before all frames arrived.");
            }

            while (subscription.Reader.TryRead(out var frame))
            {
                if (frame.SessionSequence != expectedSequence)
                {
                    throw new AssertionException(
                        $"Expected session sequence {expectedSequence}, but received {frame.SessionSequence}.");
                }

                expectedSequence++;
            }
        }

        return expectedSequence - 1;
    }
}
