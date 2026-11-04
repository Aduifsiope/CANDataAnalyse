using System.IO;
using System.Text.Json;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class ProtocolEvidenceReviewTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task ProductionRecordingsResolveRealLinesAndKeepIndependentPhysicalSamples(bool manual)
    {
        await using var input = await Input.CreateAsync(manual);
        var result = await ProtocolEvidenceReviewer.LoadAsync(input.Request());
        Assert.That(result.Locations.Any(location => location.Recording!.SessionSequence == 2 && location.FirstLine == 6 &&
            location.Recording.MetadataLine == 4), Is.True);
        Assert.That(result.Frames.Select(frame => frame.Frame.Channel), Does.Contain(1), "Raw context retains other bus activity.");
        Assert.That(result.Signals.SelectMany(signal => signal.Samples).Select(sample => sample.Source.Recording!.ChannelIndex), Has.All.EqualTo(0));
        Assert.That(result.Signals.Single(signal => signal.Reference.SignalName == "B").Samples.Select(sample => sample.Value),
            Is.EqualTo(new double[] { 13, 11, 13 }));
        Assert.That(result.Frames.Select(frame => frame.Seconds), Is.EqualTo(new[] { 0m, .01m, .02m, .03m }));
        Assert.That(result.LeadingTruncated, Is.True);
        Assert.That(result.TrailingTruncated, Is.True);
        Assert.That(input.Saved.Summary.Rules.Single().Violations, Is.EqualTo(1));
        if (manual)
        {
            input.Scenario.EnqueueReceiveBatch(0, [Frame(150, 1, 0)]);
            await Until(() => input.Workspace.RecordingSnapshot!.FrameCount == 5);
            await input.Workspace.StopRecordingAsync(input.Workspace.RecordingSnapshot!.RecordingId);
            var appended = await ProtocolEvidenceReviewer.LoadAsync(input.Request());
            Assert.That(appended.Frames.Count, Is.EqualTo(result.Frames.Count));
            Assert.That(appended.Signals.SelectMany(signal => signal.Samples).Max(sample => sample.Seconds), Is.EqualTo(.02m));
        }
    }

    [Test]
    public async Task PrefixMutationIsRejectedWhileOrdinaryAppendWasAlreadyCovered()
    {
        await using var input = await Input.CreateAsync(true);
        await input.Workspace.StopRecordingAsync(input.Workspace.RecordingSnapshot!.RecordingId);
        var path = input.Saved.Summary.InputFiles.First().FilePath;
        await using (var edit = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
        { edit.Position = 0; edit.WriteByte((byte)'X'); }
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await ProtocolEvidenceReviewer.LoadAsync(input.Request()));
        Assert.That(error!.Message, Is.EqualTo("REVIEW_FILE_HASH_MISMATCH"));
    }

    [Test]
    public async Task ChangedOnlineRawIdentityCannotLocateAnUnrelatedFrameWithTheSameSequence()
    {
        await using var input = await Input.CreateAsync(false);
        var original = input.Assertion.TriggerSource;
        var changed = input.Assertion with { TriggerSource = original with { Online = original.Online! with { RawTimestamp = 999 } } };
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await ProtocolEvidenceReviewer.LoadAsync(input.Request() with { Assertion = changed }));
        Assert.That(error!.Message, Is.EqualTo("REVIEW_FRAME_IDENTITY_MISMATCH"));
    }

    [Test]
    public async Task RelocationUsesTheSavedHashesAndDoesNotDependOnTheLiveDisplayCache()
    {
        await using var input = await Input.CreateAsync(false);
        var relocated = Path.Combine(input.Root, "moved"); Directory.CreateDirectory(relocated);
        foreach (var file in input.Saved.Summary.InputFiles) File.Move(file.FilePath, Path.Combine(relocated, Path.GetFileName(file.FilePath)));
        var result = await ProtocolEvidenceReviewer.LoadAsync(input.Request() with { InputDirectory = relocated });
        Assert.That(result.Locations.All(location => location.FilePath.StartsWith(relocated, StringComparison.OrdinalIgnoreCase)), Is.True);
        Assert.That(result.Frames, Has.Count.EqualTo(4));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OfflineHistoryUsesFrozenDbcAndCsvTemplateAndIncludesTheEarlierTargetSample(bool csv)
    {
        var root = Path.Combine(Path.GetTempPath(), "offline-review-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var dbc = Path.Combine(root, "input.dbc");
            await File.WriteAllTextAsync(dbc, "BO_ 256 Trigger: 1 ECU\n SG_ A : 0|8@1+ (1,0) [0|1] \"\" ECU\n" +
                "BO_ 257 Target: 1 ECU\n SG_ B : 0|8@1+ (2,3) [3|513] \"V\" ECU\n");
            var definition = new TestCaseDefinition { Name = "Offline review", Dbc = new("input.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
                Rules = [new() { Name = "Earlier target", Trigger = new() { Signal = new(256, CanFrameFormat.Standard, null, "Trigger", "A", ""), Value = TestOperand.Numeric(1) },
                    Target = new() { Signal = new(257, CanFrameFormat.Standard, null, "Target", "B", "V"), Value = TestOperand.Numeric(13) } }] };
            var log = Path.Combine(root, csv ? "input.csv" : "input.asc");
            await File.WriteAllTextAsync(log, csv ? "time,id,dlc,data,channel,direction\n0,100,1,00,2,Tx\n0.005,101,1,05,2,Tx\n0.01,100,1,01,2,Tx\n0.03,100,1,00,2,Tx\n"
                : "date Tue Nov 03 12:00:00.000 PM 2026\nbase hex timestamps absolute\nno internal events logged\n" +
                  "0 2 100 Tx d 1 00\n0.005 2 101 Tx d 1 05\n0.01 2 100 Tx d 1 01\n0.03 2 100 Tx d 1 00\n");
            var template = csv ? new CsvTemplate("Frozen", CsvFileEncoding.Utf8, ",", 1, new(1, 2, 3, 4, Channel: 5, Direction: 6),
                CsvTimestampFormat.RelativeNumber, CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes) : null;
            var saved = await new OfflineProtocolTestService().RunToStoreAsync(definition, dbc, new(log, template), Path.Combine(root, "results"));
            Assert.That(saved.Summary.Rules.Single().Passed, Is.EqualTo(1));
            File.Delete(dbc);
            await using var reader = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
            var assertion = (await reader.ReadAssertionsPageAsync(0, 10)).Entries.Single();
            var review = await ProtocolEvidenceReviewer.LoadAsync(new(saved.DirectoryPath, reader.Definition, reader.Summary!, assertion)
                { BeforeMilliseconds = 0, AfterMilliseconds = 0 });
            Assert.That(review.CoreStart, Is.EqualTo(.01m));
            Assert.That(review.RequestedStart, Is.EqualTo(.005m));
            Assert.That(review.CoreEnd, Is.EqualTo(.01m));
            Assert.That(review.Frames.Select(frame => frame.Seconds), Is.EqualTo(new[] { .005m, .01m }));
            Assert.That(review.Signals.Single(signal => signal.Reference.SignalName == "B").Samples.Single().Value, Is.EqualTo(13));
            Assert.That(review.Frames.All(frame => frame.Frame.Channel == 2 && frame.Frame.Direction == CanFrameDirection.Transmit), Is.True);
            Assert.That(review.Locations.All(source => source.Online is null && source.Recording is null), Is.True);
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public async Task SplitVolumesUseOriginalDeviceTimeAndActualPerVolumeLines()
    {
        await using var input = await Input.CreateAsync(false);
        OnlineAscV1Header header = null!;
        var frames = OnlineAscStandardCodec.ReadVolume(input.Saved.Summary.InputFiles[0].FilePath, value => header = value).ToArray();
        var identities = new List<ProtocolInputFileEvidence>();
        for (var index = 0; index < 2; index++)
        {
            var path = Path.Combine(input.Root, $"split.part{index + 1:D4}.asc");
            var group = index == 0 ? frames[..1] : frames[1..];
            var part = header with { PartIndex = index + 1 };
            using (var asc = new StreamWriter(path))
            using (var metadata = new StreamWriter(OnlineAscStandardCodec.MetadataPath(path)))
            {
                OnlineAscStandardCodec.WriteHeader(asc, DateTimeOffset.Now); OnlineAscV1Codec.WriteHeader(metadata, part);
                var timeline = new OnlineAscStandardTimeline(header.TimestampCapability);
                foreach (var frame in group) { OnlineAscStandardCodec.WriteFrame(asc, frame, timeline); OnlineAscV1Codec.WriteFrameMetadata(metadata, part, frame); }
                OnlineAscStandardCodec.WriteEnd(asc); OnlineAscV1Codec.WriteEnd(metadata, new(group.Length, group[^1].SessionSequence, true, Continues: index == 0));
            }
            foreach (var file in new[] { path, OnlineAscStandardCodec.MetadataPath(path) })
                identities.Add(new(file, TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(file))));
        }
        var summary = input.Saved.Summary with { InputFiles = identities, LogContentHash = OnlineManifestHash(identities) };
        var review = await ProtocolEvidenceReviewer.LoadAsync(input.Request() with { Summary = summary });
        Assert.That(review.Frames.Select(frame => frame.Seconds), Is.EqualTo(new[] { 0m, .01m, .02m, .03m }));
        var trigger = review.Locations.First(source => source.Recording!.SessionSequence == 2);
        Assert.That(trigger.FirstLine, Is.EqualTo(5));
        Assert.That(trigger.Recording!.PartIndex, Is.EqualTo(2));
        Assert.That(trigger.Recording.MetadataLine, Is.EqualTo(3));
        File.Delete(identities[2].FilePath);
        Assert.ThrowsAsync<FileNotFoundException>(async () => await ProtocolEvidenceReviewer.LoadAsync(input.Request() with { Summary = summary }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ReviewLimitsRejectExplicitlyInsteadOfSilentlyTruncatingTheCore(bool frames)
    {
        await using var input = await Input.CreateAsync(false);
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await ProtocolEvidenceReviewer.LoadAsync(input.Request() with
            { MaximumFrames = frames ? 1 : 100, MaximumSamples = frames ? 100 : 1 }));
        Assert.That(error!.Message, Is.EqualTo("REVIEW_RESOURCE_LIMIT"));
    }

    [Test]
    public async Task MismatchedDbcAndCanceledReviewNeverReturnPartialEvidence()
    {
        await using var input = await Input.CreateAsync(false);
        var path = Path.Combine(input.Root, "unrelated.dbc"); await File.WriteAllTextAsync(path, "BO_ 1 Wrong: 1 ECU\n");
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await ProtocolEvidenceReviewer.LoadAsync(input.Request() with { DbcPath = path }));
        Assert.That(error!.Message, Is.EqualTo("REVIEW_FILE_HASH_MISMATCH"));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAsync<TaskCanceledException>(async () => await ProtocolEvidenceReviewer.LoadAsync(input.Request(), cancellation.Token));
    }

    [Test]
    public async Task RawExcerptUsesFrozenManualPrefixEvenAfterAppend()
    {
        await using var input = await Input.CreateAsync(true);
        var review = await ProtocolEvidenceReviewer.LoadAsync(input.Request());
        input.Scenario.EnqueueReceiveBatch(0, [Frame(150, 1, 0)]);
        await Until(() => input.Workspace.RecordingSnapshot!.FrameCount == 5);
        var source = review.Locations.First(location => location.Recording!.SessionSequence == 2);
        var file = input.Saved.Summary.InputFiles.Single(file => file.FilePath == source.FilePath);
        var excerpt = await ProtocolSourceExcerpt.LoadAsync(source, file.ContentHash, byteLength: file.ByteLength);
        Assert.That(excerpt.Text, Does.Contain("01 04"));
        Assert.That(excerpt.Text, Does.Not.Contain("0.05"));
    }

    [Test]
    public async Task NanosecondDeviceCountersRemainExactInTheReviewAndOriginalReferences()
    {
        await using var input = await Input.CreateAsync(false, denominator: 1_000_000_000);
        var review = await ProtocolEvidenceReviewer.LoadAsync(input.Request());
        Assert.That(review.Frames.Select(frame => frame.Seconds), Is.EqualTo(new[] { 0m, .00000001m, .00000002m, .00000003m }));
        Assert.That(review.CoreStart, Is.EqualTo(.00000001m));
        Assert.That(review.Locations.All(source => source.Recording!.TickDurationDenominator == 1_000_000_000), Is.True);
    }

    [Test]
    public async Task StoredTriggerTimeMustMatchTheReferencedRawDeviceCounter()
    {
        await using var input = await Input.CreateAsync(false);
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await ProtocolEvidenceReviewer.LoadAsync(input.Request() with
            { Assertion = input.Assertion with { TriggerSeconds = .011m } }));
        Assert.That(error!.Message, Is.EqualTo("REVIEW_FRAME_IDENTITY_MISMATCH"));
    }

    [TestCase(TestAssertionMode.TimedResponse, .02)]
    [TestCase(TestAssertionMode.ContinuousHold, .01)]
    public async Task CoreCoverageEndsAtTheActualDecisionRatherThanTheUnusedDeadline(TestAssertionMode mode, decimal expectedEnd)
    {
        await using var input = await Input.CreateAsync(false, mode: mode);
        var review = await ProtocolEvidenceReviewer.LoadAsync(input.Request() with { BeforeMilliseconds = 0, AfterMilliseconds = 0 });
        Assert.That(review.CoreStart, Is.EqualTo(.01m)); Assert.That(review.CoreEnd, Is.EqualTo(expectedEnd));
        Assert.That(input.Assertion.DeadlineSeconds, Is.GreaterThan(review.CoreEnd));
    }

    [Test]
    public async Task FocusedReportWindowsDoNotChangeCoreCoverageOrDiscardOriginalLocations()
    {
        await using var input = await Input.CreateAsync(false);
        var review = await ProtocolEvidenceReviewer.LoadAsync(input.Request() with { DisplayWindows = [new(.01m, .01m)] });
        Assert.That(review.Frames, Has.Count.EqualTo(1));
        Assert.That(review.CoreStart, Is.EqualTo(.01m)); Assert.That(review.CoreEnd, Is.EqualTo(.01m));
        Assert.That(review.Warnings, Does.Contain("REVIEW_FOCUSED_SEGMENTS"));
        Assert.That(review.Locations, Is.Not.Empty);
    }

    [Test]
    public async Task TransmitWithoutDeviceTimeIsRetainedBySequenceButNeverDecodedAsReceiveEvidence()
    {
        await using var input = await Input.CreateAsync(false, includeTx: true);
        var review = await ProtocolEvidenceReviewer.LoadAsync(input.Request());
        var tx = review.Frames.Single(frame => frame.Frame.Direction == CanFrameDirection.Transmit);
        Assert.That(tx.Seconds, Is.Null); Assert.That(tx.Source.FilePath, Does.EndWith(".meta.jsonl"));
        Assert.That(review.Warnings, Does.Contain("REVIEW_CONTEXT_TIME_UNALIGNED"));
        Assert.That(review.Signals.Single(signal => signal.Reference.SignalName == "B").Samples.Select(sample => sample.Value), Is.EqualTo(new double[] { 13, 11, 13 }));
    }

    [Test]
    public async Task UndecodablePointCannotBeHiddenByJoiningTheValidSamplesAroundIt()
    {
        await using var input = await Input.CreateAsync(false, shortPayload: true);
        Assert.That(input.Assertion.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        var review = await ProtocolEvidenceReviewer.LoadAsync(input.Request());
        var signal = review.Signals.Single(signal => signal.Reference.SignalName == "B");
        Assert.That(signal.HasDecodeFailure, Is.True); Assert.That(signal.Chart, Is.Null);
        Assert.That(signal.Samples, Has.Count.EqualTo(2)); Assert.That(review.Frames, Has.Count.EqualTo(4));
    }

    [Test]
    public async Task RawEvidenceIncludesUnrelatedCanIdsWithinTheRangeWithoutInventingSignalSamples()
    {
        await using var input = await Input.CreateAsync(false, includeUnrelated: true);
        var review = await ProtocolEvidenceReviewer.LoadAsync(input.Request());
        Assert.That(review.Frames.Select(frame => frame.Frame.Id), Is.EqualTo(new uint[] { 256, 256, 777, 256, 256 }));
        Assert.That(review.Signals.All(signal => signal.Samples.Count == 3), Is.True);
    }

    [Test]
    public async Task RecordedOfflineResultsCanResolveAndVerifyTheirSavedMetadataReferences()
    {
        await using var input = await Input.CreateAsync(false);
        var saved = await new OfflineProtocolTestService().RunToStoreAsync(input.Definition, Path.Combine(input.Root, "input.dbc"),
            new(input.Saved.Summary.InputFiles[0].FilePath), Path.Combine(input.Root, "offline-results"));
        await using var reader = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
        var assertion = (await reader.ReadAssertionsPageAsync(0, 10)).Entries.First();
        Assert.That(assertion.TriggerSource.Recording, Is.Not.Null);
        var review = await ProtocolEvidenceReviewer.LoadAsync(new(saved.DirectoryPath, reader.Definition, saved.Summary, assertion));
        Assert.That(review.Locations.Any(source => source.Recording!.SessionSequence == 2 && source.FirstLine == 6), Is.True);
        var changed = assertion with { TriggerSource = assertion.TriggerSource with
            { Recording = assertion.TriggerSource.Recording! with { RawTimestamp = 999 } } };
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await ProtocolEvidenceReviewer.LoadAsync(
            new(saved.DirectoryPath, reader.Definition, saved.Summary, changed)));
        Assert.That(error!.Message, Is.EqualTo("REVIEW_FRAME_IDENTITY_MISMATCH"));
    }

    private static string OnlineManifestHash(IEnumerable<ProtocolInputFileEvidence> files) => TestCaseSerializer.ContentHash(
        JsonSerializer.SerializeToUtf8Bytes(files.Select(file => new { Name = Path.GetFileName(file.FilePath), file.ByteLength, file.ContentHash })));

    internal static CanDeviceFrame Frame(ulong raw, byte a, byte b) => CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [a, b], raw);
    internal static async Task Until(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!predicate()) await Task.Delay(5, timeout.Token);
    }

    internal sealed record Input(string Root, VirtualDeviceScenario Scenario, OnlineCanCompositionRoot Composition,
        OnlineProtocolTestCoordinator Coordinator, StoredProtocolRun Saved, TestCaseDefinition Definition, ProtocolAssertionResult Assertion) : IAsyncDisposable
    {
        internal OnlineCanWorkspaceService Workspace => Composition.Workspace;
        internal ProtocolEvidenceReviewRequest Request() => new(Saved.DirectoryPath, Definition, Saved.Summary, Assertion);
        internal static async Task<Input> CreateAsync(bool manual, bool mismatch = true, ulong denominator = 1000, bool includeUnrelated = false,
            TestAssertionMode mode = TestAssertionMode.ImmediateState, bool includeTx = false, bool shortPayload = false)
        {
            var root = Path.Combine(Path.GetTempPath(), "m25-review-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            var path = Path.Combine(root, "input.dbc");
            await File.WriteAllTextAsync(path, "BO_ 256 Control: 2 ECU\n SG_ A : 0|8@1+ (1,0) [0|1] \"\" ECU\n SG_ B : 8|8@1+ (2,3) [3|513] \"V\" ECU\n");
            var definition = new TestCaseDefinition { Name = "Saved evidence", Dbc = new("input.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(path))),
                Rules = [new() { Name = "Boundary", Trigger = new() { Signal = new(256, CanFrameFormat.Standard, null, "Control", "A", ""), Value = TestOperand.Numeric(1) },
                    Target = new() { Signal = new(256, CanFrameFormat.Standard, null, "Control", "B", "V"), Value = TestOperand.Numeric(13) } }] };
            if (mode != TestAssertionMode.ImmediateState) definition = definition with { Rules = [definition.Rules[0] with
            {
                AssertionMode = mode, ResponseMilliseconds = mode == TestAssertionMode.TimedResponse ? TestOperand.Numeric(50) : null,
                ResponseSatisfaction = mode == TestAssertionMode.TimedResponse ? TestResponseSatisfaction.ReceiveExpectedValue : null,
                RetriggerPolicy = mode == TestAssertionMode.TimedResponse ? TestRetriggerPolicy.Independent : null,
                ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(20) : null
            }] };
            var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan, new HashSet<CanChannelMode> { CanChannelMode.Normal },
                CanBitrateCapabilities.Fixed([500_000]), CanDeviceTimestampCapability.CreateCounter(true, false, 1, denominator, 32,
                    CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen));
            var scenario = new VirtualDeviceScenario("evidence device", capabilities);
            var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], clock: scenario.Clock);
            var workspace = composition.Workspace;
            await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single());
            for (var channel = 0; channel < 2; channel++) await workspace.ConfigureAndStartChannelAsync(new(channel, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal));
            if (manual) await workspace.StartRecordingAsync(new(Path.Combine(root, "manual.asc"), MinimumFreeBytes: 0));
            var coordinator = new OnlineProtocolTestCoordinator(workspace);
            var run = await coordinator.StartAsync(new(definition, path, Path.Combine(root, "result"), workspace.ActiveSession!.SessionId, 0)
            { RecordingOptions = new(Path.Combine(root, "evidence.asc"), MinimumFreeBytes: 0), NoFramesTimeout = TimeSpan.FromSeconds(30) });
            var batch = new List<CanDeviceFrame> { Frame(100, 0, 5), shortPayload ? CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [1], 110) : Frame(110, 1, mismatch ? (byte)4 : (byte)5) };
            if (includeUnrelated) batch.Add(CanDeviceFrame.CreateClassicDataFrame(777, CanFrameFormat.Standard, [0], 115));
            batch.Add(Frame(120, 0, 5));
            if (includeTx)
            {
                scenario.EnqueueReceiveBatch(0, batch.Take(batch.Count - 1).ToArray());
                await Until(() => run.GetSnapshot().Execution!.AcceptedRecords == batch.Count - 1);
                Assert.That((await workspace.SendOnceAsync(new(0, Frame(115, 1, 0)))).Succeeded, Is.True);
                scenario.EnqueueReceiveBatch(0, [batch[^1]]);
            }
            else scenario.EnqueueReceiveBatch(0, batch);
            await Until(() => run.GetSnapshot().Execution!.AcceptedRecords == batch.Count);
            scenario.EnqueueReceiveBatch(1, [Frame(130, 1, 0)]);
            await Until(() => workspace.RecordingSnapshot!.FrameCount == batch.Count + 1 + (includeTx ? 1 : 0));
            var saved = await run.StopAsync();
            await using var reader = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
            var assertion = (await reader.ReadAssertionsPageAsync(0, 10)).Entries.Single();
            return new(root, scenario, composition, coordinator, saved, reader.Definition, assertion);
        }
        public async ValueTask DisposeAsync()
        {
            await Coordinator.DisposeAsync(); await Composition.DisposeAsync(); Directory.Delete(Root, true);
        }
    }
}
