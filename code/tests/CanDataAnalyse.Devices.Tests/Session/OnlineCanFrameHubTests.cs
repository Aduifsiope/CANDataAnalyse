using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Tests.Session;

public sealed class OnlineCanFrameHubTests
{
    [Test]
    public void FilteredCompleteSubscriptionIgnoresOtherTrafficAndHasAStableStopBoundary()
    {
        var overflows = 0L;
        using var hub = new OnlineCanFrameHub(count => overflows += count);
        using var subscription = hub.Subscribe("test", 1, OnlineFrameDeliveryClass.Complete,
            new OnlineCanFrameFilter(0, CanFrameDirection.Receive));
        hub.Publish(CreateFrame(1) with { ChannelIndex = 1 });
        hub.Publish(CreateFrame(2) with { Direction = CanFrameDirection.Transmit });
        hub.Publish(CreateFrame(3));
        subscription.Dispose();
        hub.Publish(CreateFrame(4));
        Assert.Multiple(() =>
        {
            Assert.That(subscription.Reader.TryRead(out var received), Is.True);
            Assert.That(received!.SessionSequence, Is.EqualTo(3));
            Assert.That(subscription.Reader.TryRead(out _), Is.False);
            Assert.That(subscription.LastEnqueuedSequence, Is.EqualTo(3));
            Assert.That(subscription.Reader.Completion.IsCompletedSuccessfully, Is.True);
            Assert.That(subscription.RejectedCount, Is.Zero);
            Assert.That(overflows, Is.Zero);
        });
    }

    [Test]
    public async Task SlowDisplaySubscriberDoesNotOverflowCompleteSubscriber()
    {
        var completeOverflows = 0L;
        using var hub = new OnlineCanFrameHub(count => completeOverflows += count);
        using var complete = hub.Subscribe("recorder", 4, OnlineFrameDeliveryClass.Complete);
        using var display = hub.Subscribe("ui", 1, OnlineFrameDeliveryClass.Display);

        hub.Publish(CreateFrame(1));
        hub.Publish(CreateFrame(2));
        var completeFrames = new[]
        {
            await complete.Reader.ReadAsync(),
            await complete.Reader.ReadAsync(),
        };

        Assert.Multiple(() =>
        {
            Assert.That(completeFrames.Select(item => item.SessionSequence), Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(display.Reader.TryRead(out var newest), Is.True);
            Assert.That(newest!.SessionSequence, Is.EqualTo(2));
            Assert.That(display.RejectedCount, Is.EqualTo(1));
            Assert.That(display.FirstRejectedSequence, Is.EqualTo(1));
            Assert.That(display.LastRejectedSequence, Is.EqualTo(1));
            Assert.That(completeOverflows, Is.Zero);
        });
    }

    [Test]
    public void CompleteSubscriberOverflowIsReportedExactly()
    {
        var completeOverflows = 0L;
        using var hub = new OnlineCanFrameHub(count => completeOverflows += count);
        using var complete = hub.Subscribe("recorder", 1, OnlineFrameDeliveryClass.Complete);

        hub.Publish(CreateFrame(1));
        hub.Publish(CreateFrame(2));

        Assert.Multiple(() =>
        {
            Assert.That(completeOverflows, Is.EqualTo(1));
            Assert.That(complete.LastEnqueuedSequence, Is.EqualTo(1));
            Assert.That(complete.RejectedCount, Is.EqualTo(1));
            Assert.That(complete.FirstRejectedSequence, Is.EqualTo(2));
            Assert.That(complete.LastRejectedSequence, Is.EqualTo(2));
        });
    }

    [Test]
    public void ChartBacklogIsDiagnosedWithoutFalselyMarkingRecorderIncomplete()
    {
        var completeOverflows = 0L;
        using var hub = new OnlineCanFrameHub(count => completeOverflows += count);
        using var recorder = hub.Subscribe("recorder", 4, OnlineFrameDeliveryClass.Complete);
        using var chart = hub.Subscribe("chart", 1, OnlineFrameDeliveryClass.DiagnosticDisplay);

        hub.Publish(CreateFrame(1));
        hub.Publish(CreateFrame(2));

        Assert.Multiple(() =>
        {
            Assert.That(chart.RejectedCount, Is.EqualTo(1));
            Assert.That(chart.FirstRejectedSequence, Is.EqualTo(2));
            Assert.That(completeOverflows, Is.Zero);
            Assert.That(recorder.Reader.Count, Is.EqualTo(2));
        });
    }

    private static OnlineCanFrame CreateFrame(long sequence)
    {
        var frame = CanDeviceFrame.CreateClassicDataFrame(
            1,
            CanFrameFormat.Standard,
            new byte[] { (byte)sequence });
        return new OnlineCanFrame(
            Guid.Empty,
            "virtual",
            "device",
            0,
            CanFrameDirection.Receive,
            DateTimeOffset.UnixEpoch,
            0,
            null,
            null,
            0,
            null,
            null,
            1,
            0,
            sequence,
            frame.ToCoreFrame(0, 0, CanFrameDirection.Receive));
    }
}
