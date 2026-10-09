using System.Threading.Channels;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Tests.Online;

public sealed class OnlineCanDisplayModelTests
{
    private static readonly Guid Session = Guid.NewGuid();

    [TestCase(false, null, "")]
    [TestCase(false, null, "0X")]
    [TestCase(false, "Sequence", "")]
    [TestCase(true, null, "")]
    [TestCase(true, "DataText", "0x")]
    public void RepeatedSmallPagesDoNotAllocateWholeHistoryArrays(bool aggregate, string? sort, string id)
    {
        var model = new OnlineCanDisplayModel();
        model.Append(Enumerable.Range(1, 25_000).Select(i => Frame(i) with
        {
            Frame = CanFrame.CreateClassicDataFrame(i, (uint)i, CanFrameFormat.Extended, [(byte)(i % 8)])
        }).ToArray(), 0);
        var query = new OnlineDisplayQuery(PageSize: 32, Aggregate: aggregate, SortMember: sort, Id: id);
        for (var i = 0; i < 20; i++) model.Read(query, 0);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 200; i++) model.Read(query, i);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Progress.WriteLine($"200 viewport reads (aggregate={aggregate}, sort={sort}, id={id}) allocated {allocated:N0} bytes.");
        Assert.That(allocated, Is.LessThan(2_000_000), "A 32-row page must not copy the entire 20,000-row history.");
    }

    [TestCase(null, false)]
    [TestCase("Sequence", true)]
    [TestCase("DataText", false)]
    [TestCase("DataText", true)]
    public void WrappedHistoryFilteringSortingAndAnchorsMatchFullHistory(string? sort, bool descending)
    {
        var model = new OnlineCanDisplayModel(20_000);
        var input = Enumerable.Range(1, 65_000).Select(i => Frame(i, (byte)(i % 7)) with
        {
            ChannelIndex = i % 2
        }).ToArray();
        model.Append(input, 0);
        var matching = input.TakeLast(20_000).Where(frame => frame.ChannelIndex == 1);
        if (sort == "Sequence") matching = matching.OrderByDescending(frame => frame.SessionSequence);
        if (sort == "DataText") matching = descending
            ? matching.OrderByDescending(frame => frame.Frame.Data[0])
            : matching.OrderBy(frame => frame.Frame.Data[0]);
        var expected = matching.ToArray();
        var query = new OnlineDisplayQuery(Channel: 1, Id: "X12", Follow: false,
            AnchorSequence: expected[130].SessionSequence, PageSize: 32, SortMember: sort, SortDescending: descending);
        var page = model.Read(query, 1);
        Assert.That(page.TotalCount, Is.EqualTo(expected.Length));
        Assert.That(page.Frames, Is.EqualTo(expected.Skip(130).Take(32)));
        model.Read(new(Channel: 0), 2);
        model.Clear();
        Assert.That(page.Frames, Is.EqualTo(expected.Skip(130).Take(32)), "Published pages must not alias scratch storage.");
        Assert.That(model.Read(new(), 3).Frames, Is.Empty);
    }

    [Test]
    public void AggregateSortTiesKeepOriginalKeyOrderAfterUpdates()
    {
        var model = new OnlineCanDisplayModel();
        model.Append([Frame(1), Frame(2) with { ChannelIndex = 1 }, Frame(3)], 0);
        var rows = model.Read(new(Aggregate: true, SortMember: "DataText", SortDescending: true), 0).Aggregates;
        Assert.That(rows.Select(row => row.Frame.ChannelIndex), Is.EqualTo(new[] { 0, 1 }));
        Assert.That(rows.Select(row => row.Count), Is.EqualTo(new long[] { 2, 1 }));
    }

    [Test]
    public void LargeHistoryProducesOnlyViewportRowsAndPreservesHistoryNavigation()
    {
        var model = new OnlineCanDisplayModel(20_000);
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
    public void AggregateKeysSeparateChannelDirectionAndFormatButShareFrameKind()
    {
        var model = new OnlineCanDisplayModel();
        var first = Frame(1);
        model.Append([first, first with { ChannelIndex = 1 },
            first with { Direction = CanFrameDirection.Transmit },
            first with { Frame = CanFrame.CreateClassicDataFrame(0, 0x123, CanFrameFormat.Extended, [1]) },
            first with { Frame = CanFrame.CreateClassicRemoteFrame(0, 0x123, CanFrameFormat.Standard, 1) }], 0);
        var rows = model.Read(new(Aggregate: true), 1).Aggregates;
        Assert.That(rows.Length, Is.EqualTo(4));
        Assert.That(rows[0].Count, Is.EqualTo(2));
        Assert.That(rows[0].Frame.Frame.Kind, Is.EqualTo(CanFrameKind.Remote));
    }

    [Test]
    public void HistoryCapacityShrinksImmediatelyAndGrowthDoesNotRestoreEvictedFrames()
    {
        var model = new OnlineCanDisplayModel();
        Assert.That(model.Capacity, Is.EqualTo(100_000));
        model.Append(Enumerable.Range(1, 12_000).Select(i => Frame(i) with
        {
            Frame = CanFrame.CreateClassicDataFrame(i, (uint)i,
                CanFrameFormat.Extended, [1])
        }).ToArray(), 0);

        model.SetCapacity(10_000);
        var shrunk = model.Read(new(Follow: false), 1);
        Assert.Multiple(() =>
        {
            Assert.That(shrunk.RetainedCount, Is.EqualTo(10_000));
            Assert.That(shrunk.OldestRetainedFrame!.SessionSequence, Is.EqualTo(2_001));
            Assert.That(shrunk.Frames[0].SessionSequence, Is.EqualTo(2_001));
            Assert.That(model.Read(new(Aggregate: true), 2).TotalCount,
                Is.EqualTo(12_000), "Aggregate keys must not be evicted with stream rows.");
        });

        model.SetCapacity(20_000);
        model.Append([Frame(12_001)], 1);
        var grown = model.Read(new(Follow: false), 3);
        Assert.Multiple(() =>
        {
            Assert.That(grown.RetainedCount, Is.EqualTo(10_001));
            Assert.That(grown.OldestRetainedFrame!.SessionSequence, Is.EqualTo(2_001));
            Assert.That(grown.Frames[0].SessionSequence, Is.EqualTo(2_001));
            Assert.That(grown.Capacity, Is.EqualTo(20_000));
        });
    }

    [TestCase(9_999)]
    [TestCase(500_001)]
    public void HistoryCapacityRejectsValuesOutsideConfiguredRange(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OnlineCanDisplayModel(capacity));
        var model = new OnlineCanDisplayModel();
        Assert.Throws<ArgumentOutOfRangeException>(() => model.SetCapacity(capacity));
        Assert.That(model.Capacity, Is.EqualTo(100_000));
    }

    [Test]
    public async Task PumpReceivesWithoutUiTicksAndStopsOnDispose()
    {
        var queue = Channel.CreateUnbounded<OnlineCanFrame>();
        var pump = new OnlineCanDisplayPump(max =>
        {
            var frames = new List<OnlineCanFrame>();
            while (frames.Count < max && queue.Reader.TryRead(out var frame)) frames.Add(frame);
            return frames;
        }, async token => { await queue.Reader.WaitToReadAsync(token); });
        try
        {
            pump.SetSource(new OnlineDisplaySource(Session, 0, 0));
            foreach (var frame in Enumerable.Range(1, 10_000).Select(i => Frame(i)))
                queue.Writer.TryWrite(frame);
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
    public async Task PumpShowsOnlySelectedChannelAndStartsFreshAfterSwitch()
    {
        var queue = Channel.CreateUnbounded<OnlineCanFrame>();
        var pump = new OnlineCanDisplayPump(max =>
        {
            var frames = new List<OnlineCanFrame>();
            while (frames.Count < max && queue.Reader.TryRead(out var frame)) frames.Add(frame);
            return frames;
        }, async token => { await queue.Reader.WaitToReadAsync(token); });
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var firstRevision = pump.SetSource(new OnlineDisplaySource(Session, 0, 0));
            queue.Writer.TryWrite(Frame(1));
            queue.Writer.TryWrite(Frame(2) with { ChannelIndex = 1 });
            queue.Writer.TryWrite(Frame(3));
            while (pump.Latest?.QueryRevision != firstRevision ||
                   pump.Latest.Frames.LastOrDefault()?.SessionSequence != 3)
                await Task.Delay(5, timeout.Token);
            Assert.That(pump.Latest!.Frames.Select(frame => frame.SessionSequence),
                Is.EqualTo(new long[] { 1, 3 }));

            var secondRevision = pump.SetSource(new OnlineDisplaySource(Session, 1, 3));
            queue.Writer.TryWrite(Frame(2) with { ChannelIndex = 1 });
            queue.Writer.TryWrite(Frame(4) with { ChannelIndex = 1 });
            queue.Writer.TryWrite(Frame(5));
            while (pump.Latest?.QueryRevision != secondRevision ||
                   pump.Latest.Frames.LastOrDefault()?.SessionSequence != 4)
                await Task.Delay(5, timeout.Token);
            Assert.That(pump.Latest!.Frames.Select(frame => frame.SessionSequence),
                Is.EqualTo(new long[] { 4 }));

            var stoppedRevision = pump.SetSource(null);
            queue.Writer.TryWrite(Frame(6) with { ChannelIndex = 1 });
            while (pump.Latest?.QueryRevision != stoppedRevision)
                await Task.Delay(5, timeout.Token);
            Assert.That(pump.Latest!.Frames, Is.Empty);
        }
        finally { await pump.DisposeAsync(); }
        Assert.That(pump.Failure, Is.Null);
    }

    [Test]
    public async Task FramesQueuedBeforeSourceNotificationAreFilteredBySwitchSequence()
    {
        var queue = Channel.CreateUnbounded<OnlineCanFrame>();
        var pump = new OnlineCanDisplayPump(max =>
        {
            var frames = new List<OnlineCanFrame>();
            while (frames.Count < max && queue.Reader.TryRead(out var frame)) frames.Add(frame);
            return frames;
        }, async token => { await queue.Reader.WaitToReadAsync(token); });
        try
        {
            queue.Writer.TryWrite(Frame(1));
            queue.Writer.TryWrite(Frame(2));
            await Task.Delay(30);
            var revision = pump.SetSource(new OnlineDisplaySource(Session, 0, 1));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (pump.Latest?.QueryRevision != revision ||
                   pump.Latest.Frames.LastOrDefault()?.SessionSequence != 2)
                await Task.Delay(5, timeout.Token);
            Assert.That(pump.Latest!.Frames.Select(frame => frame.SessionSequence),
                Is.EqualTo(new long[] { 2 }));
        }
        finally { await pump.DisposeAsync(); }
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
            pump.SetSource(new OnlineDisplaySource(Session, 0, 0));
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
