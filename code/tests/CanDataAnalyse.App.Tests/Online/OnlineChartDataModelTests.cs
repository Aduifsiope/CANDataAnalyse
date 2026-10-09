using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Tests.Online;

public sealed class OnlineChartDataModelTests
{
    [Test]
    public async Task ChartBackfillUsesTheActualStreamRingIncludingResizeAndClear()
    {
        var queue = System.Threading.Channels.Channel.CreateUnbounded<OnlineCanFrame>();
        await using var pump = new OnlineCanDisplayPump(max =>
        {
            var frames = new List<OnlineCanFrame>();
            while (frames.Count < max && queue.Reader.TryRead(out var frame)) frames.Add(frame);
            return frames;
        }, async token => { await queue.Reader.WaitToReadAsync(token); });
        pump.SetSource(new OnlineDisplaySource(Session, 0, 0));
        pump.SetCapacity(500_000);
        pump.Model.SetHistoryDuration(TimeSpan.FromHours(4));
        for (var i = 1; i <= 120_001; i++) queue.Writer.TryWrite(Frame(i, 0, 1));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (pump.LastSequence < 120_001) await Task.Delay(5, timeout.Token);
        await pump.Model.SetSelectionAsync(Database(), [Selection], timeout.Token);
        var wide = pump.Model.Drain(-1, int.MaxValue);
        Assert.Multiple(() =>
        {
            Assert.That(pump.Model.RawFrameCapacity, Is.EqualTo(500_000));
            Assert.That(wide.RetainedFrameCount, Is.EqualTo(120_001));
            Assert.That(wide.Samples.Count, Is.EqualTo(120_001));
            Assert.That(wide.Samples[0].SessionSequence, Is.EqualTo(1));
        });
        pump.SetCapacity(10_000);
        await pump.Model.SetSelectionAsync(Database(), [Selection], timeout.Token);
        var narrow = pump.Model.Drain(-1, int.MaxValue);
        Assert.Multiple(() =>
        {
            Assert.That(narrow.RetainedFrameCount, Is.EqualTo(10_000));
            Assert.That(narrow.Samples.Count, Is.EqualTo(10_000));
            Assert.That(narrow.Samples[0].SessionSequence, Is.EqualTo(110_002));
        });
        pump.SetCapacity(500_000);
        await pump.Model.SetSelectionAsync(Database(), [Selection], timeout.Token);
        Assert.That(pump.Model.Drain(-1, int.MaxValue).Samples.Count, Is.EqualTo(10_000));
        var clearRevision = pump.Clear();
        while (pump.Latest?.QueryRevision != clearRevision) await Task.Delay(5, timeout.Token);
        await pump.Model.SetSelectionAsync(Database(), [Selection], timeout.Token);
        Assert.That(pump.Model.Drain(-1, int.MaxValue).Samples, Is.Empty);
    }

    [Test]
    public async Task HistoryDurationShrinksImmediatelyAndGrowingDoesNotRestoreEvictedSamples()
    {
        var model = new OnlineChartDataModel();
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        await model.SetSelectionAsync(Database(), [Selection]);
        for (var i = 0; i <= 3; i++)
            model.Append(Frame(i + 1, 0, 1) with { DeviceRelativeTimeSeconds = i * 60 });
        model.SetHistoryDuration(TimeSpan.FromMinutes(1));
        Assert.That(model.Drain(-1, 10).Samples.Select(sample => sample.TimeSeconds), Is.EqualTo(new[] { 120d, 180d }));
        model.SetHistoryDuration(TimeSpan.FromHours(4));
        await model.SetSelectionAsync(Database(), [Selection]);
        Assert.That(model.Drain(-1, 10).Samples.Select(sample => sample.TimeSeconds), Is.EqualTo(new[] { 120d, 180d }));
        Assert.Throws<ArgumentOutOfRangeException>(() => model.SetHistoryDuration(TimeSpan.FromSeconds(59)));
        Assert.Throws<ArgumentOutOfRangeException>(() => model.SetHistoryDuration(TimeSpan.FromHours(4) + TimeSpan.FromSeconds(1)));
        Assert.That(model.HistoryDuration, Is.EqualTo(TimeSpan.FromHours(4)));
    }

    [Test]
    public async Task NewDeviceEpochDoesNotInheritThePreviousHistoryTimeFloor()
    {
        var model = new OnlineChartDataModel();
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        await model.SetSelectionAsync(Database(), [Selection]);
        model.Append(Frame(1, 0, 1) with { DeviceRelativeTimeSeconds = 3600 });
        model.SetHistoryDuration(TimeSpan.FromMinutes(1));
        model.Append(Frame(2, 0, 2) with { DeviceTimeEpoch = 1, DeviceRelativeTimeSeconds = 0 });
        Assert.That(model.Drain(-1, 10).Samples.Single().TimeSeconds, Is.Zero);
    }

    [Test]
    public async Task ClearingRetainedHistoryDuringBackfillDoesNotDisableLiveDecoding()
    {
        var decoder = new BlockingSignalDecoder();
        var model = new OnlineChartDataModel(signalDecoder: decoder);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        model.Append(Frame(1, 0, 1));
        var backfill = model.SetSelectionAsync(Database(), [Selection]);
        try
        {
            Assert.That(decoder.WaitUntilEntered(TimeSpan.FromSeconds(5)), Is.True);
            model.ClearRetainedHistory();
            model.Append(Frame(2, 0, 2));
        }
        finally { decoder.Release(); }
        await backfill.WaitAsync(TimeSpan.FromSeconds(5));
        model.Append(Frame(3, 0, 3));
        Assert.That(model.Drain(-1, 10).Samples.Select(sample => sample.SessionSequence),
            Is.EqualTo(new long[] { 2, 3 }));
    }

    [TestCase(1, false)]
    [TestCase(1, true)]
    [TestCase(2, false)]
    [TestCase(2, true)]
    public async Task ClearDuringBackfillDiscardsPreClearSnapshotAndCatchUpFrames(int blockCall, bool appendAfterClear)
    {
        var decoder = new BlockingSignalDecoder(blockCall);
        var model = new OnlineChartDataModel(signalDecoder: decoder);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        model.Append(Frame(1, 0, 1));
        model.Append(Frame(2, 0, 2));
        var backfill = model.SetSelectionAsync(Database(), [Selection]);
        try
        {
            Assert.That(decoder.WaitUntilEntered(TimeSpan.FromSeconds(5)), Is.True);
            model.Append(Frame(3, 0, 3));
            model.ClearRetainedHistory();
            Assert.That(model.Drain(-1, 10).Samples, Is.Empty);
            if (appendAfterClear) model.Append(Frame(4, 0, 4));
        }
        finally { decoder.Release(); }
        await backfill.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(model.Drain(-1, 10).Samples.Select(sample => sample.SessionSequence),
            Is.EqualTo(appendAfterClear ? new long[] { 4 } : Array.Empty<long>()));
        model.Append(Frame(5, 0, 5));
        Assert.That(model.Drain(-1, 10).Samples.Select(sample => sample.SessionSequence),
            Is.EqualTo(appendAfterClear ? new long[] { 4, 5 } : new long[] { 5 }));
    }

    [Test]
    public async Task CalendarAnchorUsesFirstValidFrameAfterDisplayStartsAndNotSubsequentPcClock()
    {
        var now = new DateTimeOffset(2026, 10, 8, 12, 30, 0, TimeSpan.FromHours(8));
        var captures = 0;
        var model = new OnlineChartDataModel(localClock: () => { captures++; return now; });
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        await model.SetSelectionAsync(Database(), new[] { Selection });
        model.Append(Frame(1, 0, 1));
        Assert.That(model.Drain(-1, 8).TimeAnchor, Is.Null);
        model.BeginDisplayTimeline();
        Assert.That(model.Drain(-1, 8).Samples, Is.Empty, "Cached frames cannot establish a new PC anchor.");
        model.Append(Frame(2, 1, 9));
        model.Append(Frame(3, 0, 2) with { DeviceRelativeTimeSeconds = null });
        Assert.That(captures, Is.Zero);
        model.Append(Frame(4, 0, 3) with { DeviceRelativeTimeSeconds = 500 });
        var first = model.Drain(-1, 8);
        var anchor = first.TimeAnchor!;
        now = now.AddHours(-2);
        model.Append(Frame(5, 0, 4) with { DeviceRelativeTimeSeconds = 501.25 });
        await model.SetSelectionAsync(Database(), new[] { Selection });
        var next = model.Drain(-1, 8);
        Assert.Multiple(() =>
        {
            Assert.That(anchor.DeviceStartSeconds, Is.EqualTo(500));
            Assert.That(anchor.LocalStartTime.Hour, Is.EqualTo(12));
            Assert.That(anchor.ToUnixSeconds(501.25) - anchor.ToUnixSeconds(500), Is.EqualTo(1.25));
            Assert.That(next.TimeAnchor, Is.EqualTo(anchor));
            Assert.That(captures, Is.EqualTo(1));
            Assert.That(next.Samples.Last().TimeSeconds, Is.EqualTo(501.25), "Device coordinates remain unchanged.");
        });
    }

    [Test]
    public async Task CalendarAnchorRestartsForDisplayRestartChannelSwitchAndDeviceEpoch()
    {
        var now = new DateTimeOffset(2026, 10, 8, 12, 30, 0, TimeSpan.FromHours(8));
        var model = new OnlineChartDataModel(localClock: () => now);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        model.BeginDisplayTimeline();
        await model.SetSelectionAsync(Database(), new[] { Selection });
        model.Append(Frame(1, 0, 1));
        var initial = model.Drain(-1, 8).TimeAnchor!;
        now = now.AddMinutes(1);
        model.EndDisplayTimeline();
        model.BeginDisplayTimeline();
        model.Append(Frame(2, 0, 2));
        var restarted = model.Drain(-1, 8).TimeAnchor!;
        now = now.AddMinutes(1);
        model.SetSource(new OnlineDisplaySource(Session, 1, 2));
        await model.SetSelectionAsync(Database(), new[] { Selection });
        model.Append(Frame(3, 1, 3));
        var switched = model.Drain(-1, 8).TimeAnchor!;
        now = now.AddMinutes(1);
        model.Append(Frame(4, 1, 4) with { DeviceTimeEpoch = 1, DeviceRelativeTimeSeconds = 0 });
        var epoch = model.Drain(-1, 8).TimeAnchor!;
        Assert.Multiple(() =>
        {
            Assert.That(restarted.LocalStartTime - initial.LocalStartTime, Is.EqualTo(TimeSpan.FromMinutes(1)));
            Assert.That(switched.LocalStartTime - restarted.LocalStartTime, Is.EqualTo(TimeSpan.FromMinutes(1)));
            Assert.That(epoch.LocalStartTime - switched.LocalStartTime, Is.EqualTo(TimeSpan.FromMinutes(1)));
            Assert.That(epoch.DeviceStartSeconds, Is.Zero);
        });
    }

    private static readonly Guid Session = Guid.NewGuid();
    private static readonly SelectedSignal Selection = new(
        0x123, CanFrameFormat.Standard, "Status", "Value", "A", "#123456", true);

    [Test]
    public async Task BackfillsOnlySelectedChannelThenAppendsNewSamplesWithoutDuplicate()
    {
        var model = new OnlineChartDataModel(rawFrameCapacity: 8, sampleCapacity: 8);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        model.Append(Frame(1, 0, 1));
        model.Append(Frame(2, 1, 99));
        model.Append(Frame(3, 0, 2));

        await model.SetSelectionAsync(Database(), new[] { Selection });
        var first = model.Drain(-1, 8);
        model.Append(Frame(4, 0, 3));
        var second = model.Drain(first.Revision, 8);

        Assert.Multiple(() =>
        {
            Assert.That(first.Rebuild, Is.True);
            Assert.That(first.Samples.Select(sample => sample.SessionSequence), Is.EqualTo(new long[] { 1, 3 }));
            Assert.That(second.Rebuild, Is.False);
            Assert.That(second.Samples.Select(sample => sample.SessionSequence), Is.EqualTo(new long[] { 4 }));
        });
    }

    [Test]
    public async Task UnknownTimeIsNotPlottedAndNewEpochResetsComparableHistory()
    {
        var model = new OnlineChartDataModel(rawFrameCapacity: 8, sampleCapacity: 8);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        await model.SetSelectionAsync(Database(), new[] { Selection });
        model.Append(Frame(1, 0, 1) with { DeviceRelativeTimeSeconds = null });
        model.Append(Frame(2, 0, 2));
        var first = model.Drain(-1, 8);
        model.Append(Frame(3, 0, 3) with { DeviceTimeEpoch = 1 });
        var second = model.Drain(first.Revision, 8);

        Assert.Multiple(() =>
        {
            Assert.That(first.Samples.Select(sample => sample.SessionSequence), Is.EqualTo(new long[] { 2 }));
            Assert.That(first.RetainedFrameCount, Is.EqualTo(2));
            Assert.That(first.RetainedSampleCount, Is.EqualTo(1));
            Assert.That(second.Rebuild, Is.True);
            Assert.That(second.Samples.Select(sample => sample.SessionSequence), Is.EqualTo(new long[] { 3 }));
        });
    }

    [Test]
    public async Task SwitchingDisplayChannelDropsOldChartHistoryWithoutChangingSessionFrames()
    {
        var model = new OnlineChartDataModel(rawFrameCapacity: 8, sampleCapacity: 8);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        await model.SetSelectionAsync(Database(), new[] { Selection });
        model.Append(Frame(1, 0, 1));
        model.SetSource(new OnlineDisplaySource(Session, 1, 1));
        await model.SetSelectionAsync(Database(), new[] { Selection });
        model.Append(Frame(2, 0, 2));
        model.Append(Frame(3, 1, 3));

        var update = model.Drain(-1, 8);

        Assert.Multiple(() =>
        {
            Assert.That(update.Samples.Select(sample => sample.SessionSequence),
                Is.EqualTo(new long[] { 3 }));
            Assert.That(update.RetainedFrameCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RetainsAtMostConfiguredRealSamples()
    {
        var model = new OnlineChartDataModel(rawFrameCapacity: 8, sampleCapacity: 2);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        await model.SetSelectionAsync(Database(), new[] { Selection });
        model.Append(Frame(1, 0, 1));
        model.Append(Frame(2, 0, 2));
        model.Append(Frame(3, 0, 3));
        var result = model.Drain(-1, 8);

        Assert.Multiple(() =>
        {
            Assert.That(result.Samples.Select(sample => sample.SessionSequence), Is.EqualTo(new long[] { 2, 3 }));
            Assert.That(result.EvictedSampleCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task IncrementalDrainNeverReplaysSamplesAlreadyEvictedFromHistory()
    {
        var model = new OnlineChartDataModel(rawFrameCapacity: 8, sampleCapacity: 8,
            historyDuration: TimeSpan.FromSeconds(1));
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        await model.SetSelectionAsync(Database(), new[] { Selection });
        model.Append(Frame(1, 0, 1) with { DeviceRelativeTimeSeconds = 0 });
        var initial = model.Drain(-1, 8);
        model.Append(Frame(2, 0, 2) with { DeviceRelativeTimeSeconds = 0.5 });
        model.Append(Frame(3, 0, 3) with { DeviceRelativeTimeSeconds = 2 });

        var update = model.Drain(initial.Revision, 8);

        Assert.Multiple(() =>
        {
            Assert.That(update.Rebuild, Is.False);
            Assert.That(update.FirstRetainedSequence, Is.EqualTo(3));
            Assert.That(update.Samples.Select(sample => sample.SessionSequence),
                Is.EqualTo(new long[] { 3 }));
        });
    }

    [Test]
    public async Task BackwardDeviceTimeStartsNewDisplaySegmentAndCannotReenterBackfill()
    {
        var model = new OnlineChartDataModel(rawFrameCapacity: 8, sampleCapacity: 8);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        await model.SetSelectionAsync(Database(), new[] { Selection });
        model.Append(Frame(1, 0, 1) with { DeviceRelativeTimeSeconds = 10 });
        model.Append(Frame(2, 0, 2) with { DeviceRelativeTimeSeconds = 9 });
        var current = model.Drain(-1, 8);
        await model.SetSelectionAsync(Database(), new[] { Selection });
        var afterBackfill = model.Drain(-1, 8);

        Assert.Multiple(() =>
        {
            Assert.That(current.IsIncomplete, Is.True);
            Assert.That(current.Samples.Select(sample => sample.SessionSequence), Is.EqualTo(new long[] { 2 }));
            Assert.That(afterBackfill.Samples.Select(sample => sample.SessionSequence), Is.EqualTo(new long[] { 2 }));
        });
    }

    [Test]
    public async Task SelectionBackfillKeepsOnlyTheLatestTimeEpochDuringConcurrentInput()
    {
        var model = new OnlineChartDataModel(rawFrameCapacity: 20_000, sampleCapacity: 20_000);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        for (var sequence = 1; sequence <= 10_000; sequence++)
            model.Append(Frame(sequence, 0, 1));

        var selection = model.SetSelectionAsync(Database(), new[] { Selection });
        model.Append(Frame(10_001, 0, 7) with { DeviceTimeEpoch = 1 });
        await selection;
        var update = model.Drain(-1, 20_000);

        Assert.Multiple(() =>
        {
            Assert.That(update.Samples.Select(sample => sample.SessionSequence),
                Is.EqualTo(new long[] { 10_001 }));
            Assert.That(update.Samples[0].Value, Is.EqualTo(7));
        });
    }

    [Test]
    public async Task BackfillRetainsAllNewFramesEvenWhenRawRingEvictsThem()
    {
        var decoder = new BlockingSignalDecoder();
        var model = new OnlineChartDataModel(rawFrameCapacity: 2,
            sampleCapacity: 8, signalDecoder: decoder);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        model.Append(Frame(1, 0, 1));
        model.Append(Frame(2, 0, 2));

        var backfill = model.SetSelectionAsync(Database(), new[] { Selection });
        try
        {
            Assert.That(decoder.WaitUntilEntered(TimeSpan.FromSeconds(5)), Is.True);
            model.Append(Frame(3, 0, 3));
            model.Append(Frame(4, 0, 4));
            model.Append(Frame(5, 0, 5));
            model.Append(Frame(6, 0, 6));
        }
        finally
        {
            decoder.Release();
        }
        await backfill.WaitAsync(TimeSpan.FromSeconds(5));
        var update = model.Drain(-1, 8);

        Assert.Multiple(() =>
        {
            Assert.That(update.IsIncomplete, Is.False);
            Assert.That(update.Samples.Select(sample => sample.SessionSequence),
                Is.EqualTo(new long[] { 3, 4, 5, 6 }));
        });
    }

    [Test]
    public async Task DedicatedFrameSubscriptionDecodesHardwareStreamWithoutFileReplay()
    {
        using var hub = new OnlineCanFrameHub(_ => Assert.Fail("Chart must not fault recorder integrity."));
        await using var pump = new OnlineChartFramePump(hub);
        pump.Model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        await pump.Model.SetSelectionAsync(Database(), new[] { Selection });
        hub.Publish(Frame(1, 1, 99));
        hub.Publish(Frame(2, 0, 7));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        OnlineChartUpdate update;
        do
        {
            update = pump.Model.Drain(-1, 8);
            if (update.Samples.Count == 1) break;
            await Task.Delay(5, timeout.Token);
        } while (true);

        Assert.Multiple(() =>
        {
            Assert.That(update.Samples[0].SessionSequence, Is.EqualTo(2));
            Assert.That(update.Samples[0].Value, Is.EqualTo(7));
            Assert.That(pump.RejectedCount, Is.Zero);
            Assert.That(pump.Failure, Is.Null);
        });
    }

    [Test]
    public async Task BackfillOverflowRejectsPartialResultsAndCanBeRetried()
    {
        var decoder = new BlockingSignalDecoder();
        var model = new OnlineChartDataModel(rawFrameCapacity: 2, sampleCapacity: 8,
            signalDecoder: decoder, backfillFrameCapacity: 2);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        model.Append(Frame(1, 0, 1));
        var backfill = model.SetSelectionAsync(Database(), new[] { Selection });
        try
        {
            Assert.That(decoder.WaitUntilEntered(TimeSpan.FromSeconds(5)), Is.True);
            for (var sequence = 2; sequence <= 4; sequence++)
                model.Append(Frame(sequence, 0, (byte)sequence));
        }
        finally { decoder.Release(); }
        Assert.ThrowsAsync<InvalidOperationException>(async () => await backfill);
        var failed = model.Drain(-1, 8);
        Assert.That(failed.Samples, Is.Empty, "Do not commit a partial backfill.");
        Assert.That(failed.IsIncomplete, Is.True);
        await model.SetSelectionAsync(Database(), new[] { Selection });
        Assert.That(model.Drain(-1, 8).Samples.Select(sample => sample.SessionSequence),
            Is.EqualTo(new long[] { 3, 4 }));
    }

    [Test]
    public async Task CatchUpDecodingDoesNotHoldModelLockAndNewFramesJoinExactlyOnce()
    {
        using var historyEntered = new ManualResetEventSlim();
        using var releaseHistory = new ManualResetEventSlim();
        using var catchUpEntered = new ManualResetEventSlim();
        using var releaseCatchUp = new ManualResetEventSlim();
        var decoder = new CallbackSignalDecoder(call =>
        {
            if (call == 1)
            {
                historyEntered.Set();
                if (!releaseHistory.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            }
            if (call == 3)
            {
                catchUpEntered.Set();
                if (!releaseCatchUp.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            }
        });
        var model = new OnlineChartDataModel(rawFrameCapacity: 8, sampleCapacity: 8, signalDecoder: decoder);
        model.SetSource(new OnlineDisplaySource(Session, 0, 0));
        model.Append(Frame(1, 0, 1));
        model.Append(Frame(2, 0, 2));
        var backfill = model.SetSelectionAsync(Database(), new[] { Selection });
        Task? arrival = null;
        try
        {
            Assert.That(historyEntered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            model.Append(Frame(3, 0, 3));
            releaseHistory.Set();
            Assert.That(catchUpEntered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            arrival = Task.Run(() => model.Append(Frame(4, 0, 4)));
            await arrival.WaitAsync(TimeSpan.FromSeconds(1));
        }
        finally { releaseHistory.Set(); releaseCatchUp.Set(); }
        await backfill.WaitAsync(TimeSpan.FromSeconds(5));
        if (arrival is not null) await arrival;
        Assert.That(model.Drain(-1, 8).Samples.Select(sample => sample.SessionSequence),
            Is.EqualTo(new long[] { 1, 2, 3, 4 }));
    }

    private sealed class CallbackSignalDecoder(Action<int> onDecode) : ISignalDecoder
    {
        private readonly CanSignalDecoder _inner = new();
        private int _calls;
        public SignalDecodeResult Decode(CanFrame frame, CanSignalDefinition signal)
        {
            onDecode(Interlocked.Increment(ref _calls));
            return _inner.Decode(frame, signal);
        }
    }

    private static CanDatabase Database() => new(new[]
    {
        new CanMessageDefinition(
            0x123, CanFrameFormat.Standard, "Status", 8, "ECU",
            new[]
            {
                new CanSignalDefinition("Value", 0, 8, SignalByteOrder.Intel,
                    false, 1, 0, null, null, "A", Array.Empty<string>(),
                    Array.Empty<CanValueDescription>())
            })
    });

    private static OnlineCanFrame Frame(long sequence, int channel, byte value) => new(
        Session, "test", "test", channel, CanFrameDirection.Receive,
        DateTimeOffset.UnixEpoch, sequence, (ulong)sequence,
        "domain", 0, sequence / 10d, 0.1, 1, 0, sequence,
        CanFrame.CreateClassicDataFrame(double.NaN, 0x123,
            CanFrameFormat.Standard, new[] { value }));

    private sealed class BlockingSignalDecoder(int blockCall = 1) : ISignalDecoder
    {
        private readonly CanSignalDecoder _inner = new();
        private readonly ManualResetEventSlim _entered = new();
        private readonly ManualResetEventSlim _released = new();
        private int _callCount;

        public bool WaitUntilEntered(TimeSpan timeout) => _entered.Wait(timeout);

        public void Release() => _released.Set();

        public SignalDecodeResult Decode(CanFrame frame, CanSignalDefinition signal)
        {
            if (Interlocked.Increment(ref _callCount) == blockCall)
            {
                _entered.Set();
                if (!_released.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("Backfill decoder was not released.");
            }
            return _inner.Decode(frame, signal);
        }
    }
}
