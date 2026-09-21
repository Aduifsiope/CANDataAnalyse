using System.Threading.Channels;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Tests.Online;

public sealed class OnlineCanDisplayModelTests
{
    private static readonly Guid Session = Guid.NewGuid();

    [Test]
    public void LargeHistoryProducesOnlyViewportRowsAndPreservesHistoryNavigation()
    {
        var model = new OnlineCanDisplayModel();
        model.Append(Enumerable.Range(1, 25_000).Select(i => Frame(i)).ToArray(), 100);
        var tail = model.Read(new(PageSize: 32), 1);
        var history = model.Read(new(Follow: false, Offset: 0, PageSize: 32), 2);
        Assert.Multiple(() =>
        {
            Assert.That(tail.TotalCount, Is.EqualTo(20_000));
            Assert.That(tail.Frames, Has.Length.EqualTo(32));
            Assert.That(tail.Frames[^1].SessionSequence, Is.EqualTo(25_000));
            Assert.That(history.Frames[0].SessionSequence, Is.EqualTo(5_001));
        });
        model.Append([Frame(25_001)], 200);
        var anchored = model.Read(new(Follow: false, AnchorSequence: 6000), 3);
        Assert.That(anchored.Frames[0].SessionSequence, Is.EqualTo(6000));
    }

    [Test]
    public void AggregateKeepsEveryCountAndIntermediateByteChangeWithoutUiConsumption()
    {
        var model = new OnlineCanDisplayModel();
        model.Append([Frame(1, 1), Frame(2, 2), Frame(3, 1)], 100);
        var row = model.Read(new(Aggregate: true), 1).Aggregates.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.Count, Is.EqualTo(3));
            Assert.That(row.Frame.Frame.Data[0], Is.EqualTo(1));
            Assert.That(row.PeriodSeconds, Is.EqualTo(0.001).Within(1e-9));
            Assert.That(row.ChangedUntil[0], Is.EqualTo(850));
        });
    }

    [Test]
    public void FiltersAndClearAndSessionReplacementDoNotLeakOldRows()
    {
        var model = new OnlineCanDisplayModel();
        model.Append([Frame(1), Frame(2) with { ChannelIndex = 1 }], 1);
        Assert.That(model.Read(new(Channel: 1), 1).Frames.Single().SessionSequence, Is.EqualTo(2));
        Assert.That(model.Read(new(Id: "bad"), 2).TotalCount, Is.Zero);
        model.Clear();
        Assert.That(model.Read(new(Aggregate: true), 3).TotalCount, Is.Zero);
        model.Append([Frame(3), Frame(1) with { SessionId = Guid.NewGuid() }], 2);
        Assert.That(model.Read(new(), 4).TotalCount, Is.EqualTo(1));
    }

    [Test]
    public void SortingIsAppliedToHistoryBeforeTakingThePage()
    {
        var model = new OnlineCanDisplayModel();
        model.Append(Enumerable.Range(1, 1000).Select(i => Frame(i)).ToArray(), 0);
        var page = model.Read(new(Follow: false, PageSize: 10,
            SortMember: "Sequence", SortDescending: true), 1);
        Assert.That(page.Frames.Select(frame => frame.SessionSequence),
            Is.EqualTo(Enumerable.Range(991, 10).Reverse().Select(i => (long)i)));
    }

    [Test]
    public void AggregateKeysSeparateChannelDirectionFormatAndKind()
    {
        var model = new OnlineCanDisplayModel();
        var first = Frame(1);
        model.Append([first, first with { ChannelIndex = 1 },
            first with { Direction = CanFrameDirection.Transmit },
            first with { Frame = CanFrame.CreateClassicDataFrame(0, 0x123, CanFrameFormat.Extended, [1]) },
            first with { Frame = CanFrame.CreateClassicRemoteFrame(0, 0x123, CanFrameFormat.Standard, 1) }], 0);
        Assert.That(model.Read(new(Aggregate: true), 1).Aggregates.Length, Is.EqualTo(5));
    }

    [Test]
    public async Task PumpReceivesWithoutUiTicksAndStopsOnDispose()
    {
        var queue = Channel.CreateUnbounded<OnlineCanFrame>();
        foreach (var frame in Enumerable.Range(1, 10_000).Select(i => Frame(i)))
            queue.Writer.TryWrite(frame);
        var pump = new OnlineCanDisplayPump(max =>
        {
            var frames = new List<OnlineCanFrame>();
            while (frames.Count < max && queue.Reader.TryRead(out var frame)) frames.Add(frame);
            return frames;
        }, async token => { await queue.Reader.WaitToReadAsync(token); });
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (pump.Latest?.Frames.LastOrDefault()?.SessionSequence != 10_000)
                await Task.Delay(10, timeout.Token);
            Assert.That(pump.Latest!.Frames.Length, Is.LessThanOrEqualTo(40));
            Assert.That(pump.Failure, Is.Null);
        }
        finally { await pump.DisposeAsync(); }
        Assert.That(pump.Completion.IsCompletedSuccessfully, Is.True);
    }

    [Test]
    public async Task PumpReusesPendingReceiveWaitAcrossQueriesAndClear()
    {
        var waitCalls = 0;
        var pump = new OnlineCanDisplayPump(_ => Array.Empty<OnlineCanFrame>(), token =>
        {
            Interlocked.Increment(ref waitCalls);
            return new ValueTask(Task.Delay(Timeout.Infinite, token));
        });
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            for (var i = 0; i < 10; i++)
            {
                var revision = i % 2 == 0 ? pump.SetQuery(new(Channel: i)) : pump.Clear();
                while (pump.Latest?.QueryRevision != revision)
                    await Task.Delay(1, timeout.Token);
            }
            Assert.That(waitCalls, Is.EqualTo(1), "Idle queries reuse one receive wait, without polling or cancellation churn.");
        }
        finally { await pump.DisposeAsync(); }
        Assert.That(pump.Completion.IsCompletedSuccessfully, Is.True);
        Assert.That(pump.Failure, Is.Null);
    }

    internal static OnlineCanFrame Frame(long sequence, byte value = 1) => new(
        Session, "test", "test", 0, CanFrameDirection.Receive, DateTimeOffset.UnixEpoch,
        sequence, (ulong)sequence, "test", 0, sequence / 1000.0, 0.001, 1, 0, sequence,
        CanFrame.CreateClassicDataFrame(sequence / 1000.0, 0x123, CanFrameFormat.Standard, [value]));
}
