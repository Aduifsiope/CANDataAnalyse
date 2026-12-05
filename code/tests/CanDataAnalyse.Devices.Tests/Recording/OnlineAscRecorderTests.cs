using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Tests.Recording;

public sealed class OnlineAscRecorderTests
{
    [Test]
    public async Task DurableCheckpointDoesNotStopManualRecordingOrChangeWhenMoreFramesArrive()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(hub, header, Options(path), EmptySnapshot);
            hub.Publish(Frame(header, 1, 0, CanFrameDirection.Receive));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var checkpoint = await recorder.CreateCheckpointAsync(1, timeout.Token);
            Assert.That(recorder.GetSnapshot().IsRecording, Is.True);
            Assert.That(checkpoint.IsComplete, Is.True);
            Assert.That(checkpoint.LastWrittenSequence, Is.EqualTo(1));
            Assert.That(checkpoint.Files, Has.Count.EqualTo(2));
            var lengths = checkpoint.Files.Select(file => file.ByteLength).ToArray();
            hub.Publish(Frame(header, 2, 0, CanFrameDirection.Receive));
            var stopped = await recorder.StopAsync();
            Assert.That(stopped.FrameCount, Is.EqualTo(2));
            Assert.That(checkpoint.Files.Select(file => file.ByteLength), Is.EqualTo(lengths));
            foreach (var file in checkpoint.Files)
                Assert.That(new FileInfo(file.FilePath).Length, Is.GreaterThan(file.ByteLength));
            var final = await recorder.CreateCheckpointAsync(2, timeout.Token);
            Assert.That(final.LastWrittenSequence, Is.EqualTo(2));
        }
        finally { DeleteVolumes(path); }
    }

    [Test]
    public async Task BacklogIsDetectedWithoutUiPollingAndRecoversWithoutDeclaringDataLoss()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var calls = 0;
        var warning = new TaskCompletionSource<CanSessionDiagnostic>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new TaskCompletionSource<CanSessionDiagnostic>(TaskCreationOptions.RunContinuationsAsynchronously);
        var warningCount = 0;
        OnlineCanSessionSnapshot Snapshot()
        {
            if (Interlocked.Increment(ref calls) == 2)
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException();
            }
            return EmptySnapshot();
        }
        void Report(CanSessionDiagnostic diagnostic)
        {
            if (diagnostic.Code == CanSessionDiagnosticCode.RecordingBacklog)
            {
                Interlocked.Increment(ref warningCount);
                warning.TrySetResult(diagnostic);
            }
            if (diagnostic.Code == CanSessionDiagnosticCode.RecordingBacklogRecovered)
                recovery.TrySetResult(diagnostic);
        }
        OnlineAscRecorder? recorder = null;
        async Task WaitForSampledPeak(int count)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (recorder!.GetSnapshot().PeakPendingFrameCount < count)
                await Task.Delay(5, timeout.Token);
        }
        try
        {
            recorder = await OnlineAscRecorder.StartAsync(hub, header,
                Options(path) with { SubscriptionCapacity = 8 }, Snapshot, Report);
            Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            for (var i = 1; i <= 5; i++) hub.Publish(Frame(header, i, 0, CanFrameDirection.Receive));
            await WaitForSampledPeak(5);
            Assert.That(warning.Task.IsCompleted, Is.False);
            hub.Publish(Frame(header, 6, 0, CanFrameDirection.Receive));
            var diagnostic = await warning.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var pending = recorder.GetSnapshot();
            Assert.Multiple(() =>
            {
                Assert.That(diagnostic.RecordingId, Is.EqualTo(header.RecordingId));
                Assert.That(pending.PendingFrameCount, Is.EqualTo(6));
                Assert.That(pending.QueueCapacity, Is.EqualTo(8));
                Assert.That(pending.BacklogWarningThreshold, Is.EqualTo(6));
                Assert.That(pending.BacklogRecoveryThreshold, Is.EqualTo(4));
                Assert.That(pending.IsBacklogged, Is.True);
                Assert.That(pending.IsComplete, Is.True);
            });
            hub.Publish(Frame(header, 7, 0, CanFrameDirection.Receive));
            await WaitForSampledPeak(7);
            Assert.That(warningCount, Is.EqualTo(1));
            release.Set();
            await recovery.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var stopped = await recorder.StopAsync();
            Assert.Multiple(() =>
            {
                Assert.That(stopped.IsComplete, Is.True);
                Assert.That(stopped.IsBacklogged, Is.False);
                Assert.That(stopped.PendingFrameCount, Is.Zero);
                Assert.That(stopped.FrameCount, Is.EqualTo(7));
                Assert.That(stopped.PeakPendingFrameCount, Is.EqualTo(7));
            });
        }
        finally
        {
            release.Set();
            if (recorder is not null) await recorder.DisposeAsync();
            DeleteVolumes(path);
        }
    }

    [Test]
    public void RecordingSnapshotExposesPendingQueueAndBacklogState()
    {
        var type = typeof(OnlineAscRecordingSnapshot);
        Assert.Multiple(() =>
        {
            Assert.That(type.GetProperty("PendingFrameCount"), Is.Not.Null);
            Assert.That(type.GetProperty("QueueCapacity"), Is.Not.Null);
            Assert.That(type.GetProperty("IsBacklogged"), Is.Not.Null);
        });
    }

    [Test]
    public async Task IntegrityAlertRaisedAfterStartMarksRecordingIncompleteEvenWithoutSequenceGap()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        var alertVersion = 0;
        OnlineCanSessionSnapshot Snapshot() => EmptySnapshot() with
        {
            IntegrityAlertVersion = Volatile.Read(ref alertVersion),
        };

        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(hub, header, Options(path), Snapshot);
            Volatile.Write(ref alertVersion, 1);

            var live = recorder.GetSnapshot();
            var stopped = await recorder.StopAsync();

            Assert.Multiple(() =>
            {
                Assert.That(live.IsComplete, Is.False);
                Assert.That(stopped.IsComplete, Is.False);
                Assert.That(stopped.Diagnostic, Is.Not.Empty);
            });
        }
        finally { DeleteVolumes(path); }
    }

    [Test]
    public async Task SnapshotReportsLiveDurationFileBytesAndFreezesAfterStopping()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(hub, header, Options(path), EmptySnapshot);
            var initial = recorder.GetSnapshot();
            for (var i = 1; i <= 256; i++) hub.Publish(Frame(header, i, 0, CanFrameDirection.Receive));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (recorder.GetSnapshot().LastSuccessfulFlush is null) await Task.Delay(5, timeout.Token);
            var live = recorder.GetSnapshot();
            var stopped = await recorder.StopAsync();
            await Task.Delay(20, timeout.Token);
            var later = recorder.GetSnapshot();
            Assert.Multiple(() =>
            {
                Assert.That(live.Duration, Is.GreaterThan(initial.Duration));
                Assert.That(live.CurrentFileBytes, Is.GreaterThan(0));
                Assert.That(live.CurrentMetadataBytes, Is.GreaterThan(0));
                Assert.That(stopped.CurrentFileBytes, Is.EqualTo(new FileInfo(stopped.CurrentPath).Length));
                Assert.That(stopped.CurrentMetadataBytes, Is.EqualTo(new FileInfo(OnlineAscStandardCodec.MetadataPath(stopped.CurrentPath)).Length));
                Assert.That(stopped.StoppedAt, Is.Not.Null);
                Assert.That(later.Duration, Is.EqualTo(stopped.Duration));
                Assert.That(later.CurrentFileBytes, Is.EqualTo(stopped.CurrentFileBytes));
            });
        }
        finally { DeleteVolumes(path); }
    }

    [Test]
    public void StandardTimelineUsesExactCounterDeltaAndResetsPerDomainAndEpoch()
    {
        var header = Header();
        var timeline = new OnlineAscStandardTimeline(header.TimestampCapability);
        var first = Frame(header, 1, 0, CanFrameDirection.Receive) with
        {
            DeviceTimestampRaw = uint.MaxValue - 1,
        };
        var wrapped = Frame(header, 2, 0, CanFrameDirection.Receive) with
        {
            DeviceTimestampRaw = 1,
            DeviceTimeWrapCount = 1,
        };
        var otherDomain = Frame(header, 3, 1, CanFrameDirection.Receive) with
        {
            DeviceTimeDomainId = "other-domain",
        };
        var nextEpoch = Frame(header, 4, 0, CanFrameDirection.Receive) with
        {
            DeviceTimeEpoch = 1,
        };
        Assert.Multiple(() =>
        {
            Assert.That(timeline.Normalize(first), Is.EqualTo("0"));
            Assert.That(timeline.Normalize(wrapped), Is.EqualTo("0.0003"));
            Assert.That(timeline.Normalize(otherDomain), Is.EqualTo("0"));
            Assert.That(timeline.Normalize(nextEpoch), Is.EqualTo("0"));
        });
    }

    [Test]
    public async Task RecordedAscContainsOnlyVectorHeaderEventsAndFrameLines()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                hub, header, Options(path), EmptySnapshot);
            hub.Publish(Frame(header, 1, 0, CanFrameDirection.Receive));
            hub.Publish(Frame(header, 2, 0, CanFrameDirection.Receive));
            hub.Publish(Frame(header, 3, 0, CanFrameDirection.Transmit));
            var result = await recorder.StopAsync();
            var lines = File.ReadAllLines(result.CurrentPath);
            var parser = new AscIncrementalLogLineParser();
            var parsed = lines.Select(parser.ParseLine).ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(lines[0], Does.StartWith("date "));
                Assert.That(lines, Does.Contain("base hex timestamps absolute"));
                Assert.That(lines, Does.Contain("no internal events logged"));
                Assert.That(lines.Any(line => line.StartsWith("Begin Triggerblock ")), Is.True);
                Assert.That(lines[^1], Is.EqualTo("End TriggerBlock"));
                Assert.That(lines.Any(line => line.StartsWith("// CANDataAnalyse:")), Is.False);
                Assert.That(lines, Does.Contain("               0 1   123       Rx d 2 AA BB"));
                Assert.That(lines, Does.Contain("          0.0001 1   123       Rx d 2 AA BB"));
                Assert.That(parsed.Count(row => row.Kind == IncrementalLogLineParseKind.DataFrame), Is.EqualTo(2));
                Assert.That(parser.BuildSummary(LogParseStatus.Completed).ErrorLines, Is.Zero);
                Assert.That(OnlineAscStandardCodec.ReadVolume(result.CurrentPath)
                    .First().DeviceRelativeTimeSeconds, Is.EqualTo(0.0001));
            });
        }
        finally
        {
            DeleteVolumes(path);
        }
    }

    [Test]
    public async Task MissingOrAlteredMetadataIsNotAcceptedAsACompleteRecordingSet()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                hub, header, Options(path), EmptySnapshot);
            hub.Publish(Frame(header, 1, 0, CanFrameDirection.Receive));
            var volume = (await recorder.StopAsync()).CurrentPath;
            Assert.That(OnlineAscV1RecordingSetReader.Verify([volume]).FrameCount, Is.EqualTo(1));

            var contents = File.ReadAllText(volume);
            File.WriteAllText(volume, contents.Replace("AA BB", "AA CC", StringComparison.Ordinal));
            Assert.Throws<InvalidDataException>(() =>
                OnlineAscV1RecordingSetReader.Verify([volume]));

            File.WriteAllText(volume, contents);
            File.Delete(OnlineAscStandardCodec.MetadataPath(volume));
            Assert.Throws<InvalidDataException>(() =>
                OnlineAscV1RecordingSetReader.Verify([volume]));
        }
        finally
        {
            DeleteVolumes(path);
        }
    }

    [Test]
    public async Task RecordedCanFdLineUsesVectorFieldOrder()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                hub, header, Options(path), EmptySnapshot);
            var frame = Frame(header, 1, 0, CanFrameDirection.Receive);
            hub.Publish(frame with
            {
                Frame = CanFrame.CreateCanFdDataFrame(0.0001, 0x1028D4D2,
                    CanFrameFormat.Extended, 8, Enumerable.Range(0, 8)
                        .Select(value => (byte)value).ToArray(), 0,
                    CanFrameDirection.Receive, bitRateSwitch: true),
            });
            var volume = (await recorder.StopAsync()).CurrentPath;
            var lines = File.ReadAllLines(volume);
            var fdLine = lines.Single(line => line.Contains("CANFD", StringComparison.Ordinal));
            var parser = new AscIncrementalLogLineParser();
            foreach (var line in lines.Take(4)) parser.ParseLine(line);
            var parsed = parser.ParseLine(fdLine);
            Assert.Multiple(() =>
            {
                Assert.That(fdLine, Does.Contain("CANFD 1   Rx 1028D4D2x 1 0 8 8"));
                Assert.That(parsed.Kind, Is.EqualTo(IncrementalLogLineParseKind.DataFrame));
                Assert.That(OnlineAscStandardCodec.ReadVolume(volume).Single().Frame.Id,
                    Is.EqualTo(0x1028D4D2u));
            });
        }
        finally
        {
            DeleteVolumes(path);
        }
    }

    [Test]
    public void ExistingPrivateAscCanBeConvertedWithoutChangingItsFrames()
    {
        var legacyPath = TemporaryPath();
        var convertedPath = TemporaryPath();
        var header = Header();
        try
        {
            using (var writer = new StreamWriter(legacyPath))
            {
                OnlineAscV1Codec.WriteHeader(writer, header);
                OnlineAscV1Codec.WriteFrame(writer, header,
                    Frame(header, 1, 0, CanFrameDirection.Receive));
                OnlineAscV1Codec.WriteFrame(writer, header,
                    Frame(header, 2, 1, CanFrameDirection.Transmit));
                OnlineAscV1Codec.WriteEnd(writer, new OnlineAscV1End(2, 2, true));
            }

            OnlineAscLegacyVolumeConverter.Convert(legacyPath, convertedPath);
            var converted = OnlineAscStandardCodec.ReadVolume(convertedPath).ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllLines(convertedPath)[0], Does.StartWith("date "));
                Assert.That(converted.Select(frame => frame.SessionSequence),
                    Is.EqualTo(new long[] { 1, 2 }));
                Assert.That(converted[1].DeviceRelativeTimeSeconds, Is.Null);
                Assert.That(OnlineAscV1RecordingSetReader.Verify([convertedPath]).FrameCount,
                    Is.EqualTo(2));
                Assert.That(File.ReadAllText(legacyPath), Does.StartWith("// CANDataAnalyse:1 header"));
            });
        }
        finally
        {
            File.Delete(legacyPath);
            File.Delete(convertedPath);
            File.Delete(OnlineAscStandardCodec.MetadataPath(convertedPath));
        }
    }

    [Test]
    public async Task StopDrainsBothChannelsAndTransmitIntoReadableAsc()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                hub, header, Options(path), EmptySnapshot);
            hub.Publish(Frame(header, 1, 0, CanFrameDirection.Receive));
            hub.Publish(Frame(header, 2, 1, CanFrameDirection.Receive));
            hub.Publish(Frame(header, 3, 0, CanFrameDirection.Transmit));

            var result = await recorder.StopAsync();
            var rows = ReadAll(result.CurrentPath);
            Assert.Multiple(() =>
            {
                Assert.That(result.IsRecording, Is.False);
                Assert.That(result.IsComplete, Is.True);
                Assert.That(result.FrameCount, Is.EqualTo(3));
                Assert.That(result.LastWrittenSequence, Is.EqualTo(3));
                Assert.That(rows.Select(row => row.SessionSequence), Is.EqualTo(new long[] { 1, 2, 3 }));
                Assert.That(rows.Select(row => row.ChannelIndex), Is.EqualTo(new[] { 0, 1, 0 }));
                Assert.That(rows.Last().Direction, Is.EqualTo(CanFrameDirection.Transmit));
                Assert.That(rows.Last().DeviceRelativeTimeSeconds, Is.Null);
            });
        }
        finally
        {
            DeleteVolumes(path);
        }
    }

    [Test]
    public async Task CompleteSubscriptionOverflowCannotProduceCompleteRecording()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                hub, header, Options(path) with { SubscriptionCapacity = 1 }, EmptySnapshot);
            for (var i = 1; i <= 10_000; i++)
                hub.Publish(Frame(header, i, 0, CanFrameDirection.Receive));

            await WaitForAutomaticStop(recorder);
            var result = await recorder.StopAsync();
            Assert.Multiple(() =>
            {
                Assert.That(result.IsComplete, Is.False);
                Assert.That(result.RejectedFrameCount, Is.GreaterThan(0));
                Assert.That(result.FirstRejectedSequence, Is.Not.Null);
                Assert.That(result.Diagnostic, Does.Contain("sequence"));
            });
            Assert.Throws<InvalidDataException>(() =>
                OnlineAscStandardCodec.ReadVolume(result.CurrentPath).ToArray());
        }
        finally
        {
            DeleteVolumes(path);
        }
    }

    [Test]
    public async Task KnownDeviceDropMarksIncompleteButContinuesDrainingUntilStopped()
    {
        var path = TemporaryPath();
        var header = Header();
        var drops = 0L;
        OnlineCanSessionSnapshot Snapshot() => EmptySnapshot() with
        {
            Channels = [new CanChannelStatusSnapshot(0, CanChannelState.Running,
                null, false, 0, 0, 0, null, null, 0, null, Interlocked.Read(ref drops), 0, 0)],
        };
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(hub, header, Options(path), Snapshot);
            hub.Publish(Frame(header, 1, 0, CanFrameDirection.Receive));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (recorder.GetSnapshot().FrameCount != 1)
                await Task.Delay(5, timeout.Token);
            Interlocked.Exchange(ref drops, 1);
            while (recorder.GetSnapshot().IsComplete)
                await Task.Delay(20, timeout.Token);
            Assert.That(recorder.GetSnapshot().IsRecording, Is.True,
                "An integrity warning must not discard valid frames still queued for recording.");
            hub.Publish(Frame(header, 2, 0, CanFrameDirection.Receive));
            while (recorder.GetSnapshot().FrameCount != 2)
                await Task.Delay(5, timeout.Token);
            var result = await recorder.StopAsync();
            Assert.Multiple(() =>
            {
                Assert.That(result.IsRecording, Is.False);
                Assert.That(result.IsComplete, Is.False);
                Assert.That(result.FrameCount, Is.EqualTo(2));
                var metadata = File.ReadAllText(OnlineAscStandardCodec.MetadataPath(result.CurrentPath));
                Assert.That(metadata, Does.Contain("\"SessionSequence\":1"));
                Assert.That(metadata, Does.Contain("\"SessionSequence\":2"));
                Assert.That(metadata, Does.Contain("\"Complete\":false"));
            });
        }
        finally { DeleteVolumes(path); }
    }

    private static async Task WaitForAutomaticStop(OnlineAscRecorder recorder)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (recorder.GetSnapshot().IsRecording && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.That(recorder.GetSnapshot().IsRecording, Is.False,
            "Integrity loss must stop recording without a manual StopAsync call.");
    }

    [Test]
    public async Task MissingSequenceStopsRecordingButDoesNotStopDisplaySubscription()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        using var display = hub.Subscribe("display", 8, OnlineFrameDeliveryClass.Display);
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(hub, header, Options(path), EmptySnapshot);
            hub.Publish(Frame(header, 1, 0, CanFrameDirection.Receive));
            hub.Publish(Frame(header, 3, 0, CanFrameDirection.Receive));
            await WaitForAutomaticStop(recorder);
            hub.Publish(Frame(header, 4, 0, CanFrameDirection.Receive));
            var displayed = new List<long>();
            while (display.Reader.TryRead(out var frame)) displayed.Add(frame.SessionSequence);
            Assert.That(displayed, Is.EqualTo(new long[] { 1, 3, 4 }));
            var result = await recorder.StopAsync();
            Assert.That(result.LastWrittenSequence, Is.EqualTo(1));
            Assert.That(result.IsComplete, Is.False);
            Assert.That(File.ReadAllText(OnlineAscStandardCodec.MetadataPath(result.CurrentPath)),
                Does.Contain("\"Complete\":false"));
        }
        finally { DeleteVolumes(path); }
    }

    [Test]
    public async Task RollsLargeRecordingIntoIndependentlyReadableVolumes()
    {
        var path = TemporaryPath();
        var header = Header();
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                hub, header, Options(path) with
                {
                    MaximumVolumeBytes = 10_000_000,
                    SubscriptionCapacity = 40_000,
                }, EmptySnapshot);
            const int count = 25_000;
            for (var i = 1; i <= count; i++)
                hub.Publish(Frame(header, i, i % 2, CanFrameDirection.Receive));

            var result = await recorder.StopAsync();
            var volumes = VolumePaths(path);
            Assert.That(result.IsComplete, Is.True);
            Assert.That(volumes.Length, Is.GreaterThan(1));
            var set = OnlineAscV1RecordingSetReader.Verify(volumes);
            Assert.That(set.FrameCount, Is.EqualTo(count));
            var sequences = new List<long>();
            for (var index = 0; index < volumes.Length; index++)
            {
                using var reader = new StreamReader(OnlineAscStandardCodec.MetadataPath(volumes[index]));
                var part = OnlineAscV1Codec.ReadHeader(reader);
                Assert.That(part.PartIndex, Is.EqualTo(index + 1));
                Assert.That(part.RecordingId, Is.EqualTo(header.RecordingId));
                sequences.AddRange(OnlineAscStandardCodec.ReadVolume(volumes[index])
                    .Select(frame => frame.SessionSequence));
            }
            Assert.That(sequences, Is.EqualTo(Enumerable.Range(1, count).Select(i => (long)i)));
        }
        finally
        {
            DeleteVolumes(path);
        }
    }

    [Test]
    public async Task NextVolumeCreationFailureLeavesCurrentVolumeMarkedIncomplete()
    {
        var path = TemporaryPath();
        var second = Path.Combine(Path.GetDirectoryName(path)!,
            Path.GetFileNameWithoutExtension(path) + ".part0002.asc");
        File.WriteAllText(second, "existing file");
        var header = Header();
        var diagnostics = new List<CanSessionDiagnostic>();
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                hub, header, Options(path) with
                {
                    MaximumVolumeBytes = 10_000_000,
                    SubscriptionCapacity = 40_000,
                }, EmptySnapshot, diagnostics.Add);
            for (var i = 1; i <= 25_000; i++)
                hub.Publish(Frame(header, i, 0, CanFrameDirection.Receive));

            var result = await recorder.StopAsync();
            Assert.That(result.IsComplete, Is.False);
            Assert.That(result.PartIndex, Is.EqualTo(1));
            Assert.That(diagnostics, Has.Count.EqualTo(1));
            Assert.That(diagnostics[0].Code, Is.EqualTo(CanSessionDiagnosticCode.RecordingFailed));
            Assert.That(diagnostics[0].RecordingId, Is.EqualTo(header.RecordingId));
            Assert.That(diagnostics[0].LastSuccessfulWriteAt, Is.Not.Null);
            Assert.That(diagnostics[0].MissingRange, Does.Contain("Unknown"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("existing file"));
            Assert.Throws<InvalidDataException>(() =>
                OnlineAscStandardCodec.ReadVolume(result.CurrentPath).ToArray());
        }
        finally
        {
            DeleteVolumes(path);
        }
    }

    [Test]
    public async Task CompletedRecordingDoesNotInheritLaterDeviceDrops()
    {
        var path = TemporaryPath();
        var header = Header();
        var drops = 0L;
        OnlineCanSessionSnapshot Snapshot() => EmptySnapshot() with
        {
            Channels = [new CanChannelStatusSnapshot(0, CanChannelState.Running,
                null, false, 0, 0, 0, null, null, 0, null, drops, 0, 0)],
        };
        using var hub = new OnlineCanFrameHub(_ => { });
        try
        {
            await using var recorder = await OnlineAscRecorder.StartAsync(
                hub, header, Options(path), Snapshot);
            hub.Publish(Frame(header, 1, 0, CanFrameDirection.Receive));
            Assert.That((await recorder.StopAsync()).IsComplete, Is.True);
            drops = 1;
            Assert.That(recorder.GetSnapshot().IsComplete, Is.True);
        }
        finally
        {
            DeleteVolumes(path);
        }
    }

    [Test]
    public void InsufficientFreeSpacePreventsRecordingStart()
    {
        var path = TemporaryPath();
        using var hub = new OnlineCanFrameHub(_ => { });
        Assert.ThrowsAsync<IOException>(async () =>
            await OnlineAscRecorder.StartAsync(hub, Header(),
                Options(path) with { MinimumFreeBytes = long.MaxValue }, EmptySnapshot));
        Assert.That(VolumePaths(path), Is.Empty);
    }

    private static OnlineCanSessionSnapshot EmptySnapshot() => new(
        Guid.Empty, CanDeviceSessionState.Open, CanSessionIntegrity.Complete,
        CanSessionPrimaryTimeSource.DeviceRelativeTime,
        CanDeviceTimestampCapability.None, [], 1, 0, 0, 0, [], null, []);

    private static OnlineAscV1Header Header() => new(
        Guid.NewGuid(), Guid.NewGuid(), "virtual", "device-1", 1,
        OnlineAscV1TimestampCapability.From(CanDeviceTimestampCapability.CreateCounter(
            true, false, 1, 10_000, 32, CanDeviceTimestampScope.Device,
            CanDeviceTimestampResetBehavior.DeviceOpen)));

    private static OnlineCanFrame Frame(
        OnlineAscV1Header header, long sequence, int channel, CanFrameDirection direction)
    {
        var time = direction == CanFrameDirection.Receive ? sequence / 10_000d : (double?)null;
        return new OnlineCanFrame(
            header.SessionId, header.AdapterType, header.DeviceInstanceId,
            channel, direction, DateTimeOffset.UnixEpoch.AddMilliseconds(sequence),
            sequence, time is null ? null : (ulong)sequence,
            time is null ? null : "device", 0, time,
            time is null ? null : 0.0001, sequence, 0, sequence,
            CanFrame.CreateClassicDataFrame(time ?? double.NaN, 0x123,
                CanFrameFormat.Standard, [0xAA, 0xBB], channel, direction),
            time is null ? null : 0, 0);
    }

    private static OnlineAscRecordingOptions Options(string path) => new(
        path, MinimumFreeBytes: 0, EnableTimeRotation: false);

    private static string TemporaryPath() =>
        System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            $"online-recorder-{Guid.NewGuid():N}.asc");

    private static string[] VolumePaths(string path) =>
        Directory.GetFiles(System.IO.Path.GetDirectoryName(path)!,
            System.IO.Path.GetFileNameWithoutExtension(path) + ".part*.asc")
            .OrderBy(file => file, StringComparer.Ordinal).ToArray();

    private static void DeleteVolumes(string path)
    {
        foreach (var volume in VolumePaths(path))
        {
            File.Delete(volume);
            File.Delete(OnlineAscStandardCodec.MetadataPath(volume));
        }
    }

    private static OnlineCanFrame[] ReadAll(string path)
    {
        return OnlineAscStandardCodec.ReadVolume(path).ToArray();
    }
}
