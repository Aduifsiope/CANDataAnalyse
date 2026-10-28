using System.IO;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class RecordedProtocolInputTests
{
    private string directory = null!;
    private OnlineAscV1Header header = null!;

    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "protocol-recording-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        header = new(Guid.NewGuid(), Guid.NewGuid(), "virtual", "synthetic-device", 1,
            OnlineAscV1TimestampCapability.From(CanDeviceTimestampCapability.CreateCounter(
                true, true, 1, 10000, 32, CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen)));
    }

    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [Test]
    public async Task SavedCrossVolumeRunKeepsExactDeviceEvidenceAndProgressCounts()
    {
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], true);
        var second = WriteVolume(2, [Frame(43, 60100, 0x101, 1)], false);
        var input = await CreateCase();
        var progress = new ProtocolRunProgressState();
        var stored = await new OfflineProtocolTestService().RunToStoreAsync(input.Definition, input.DbcPath, new(second),
            Path.Combine(directory, "result"), progress: progress);
        await using var reopened = await ProtocolRunResultReader.OpenAsync(stored.DirectoryPath);
        var result = (await reopened.ReadAssertionsPageAsync(0, 1)).Entries.Single();
        Assert.That(result.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(result.TriggerSource.FilePath, Is.EqualTo(first));
        Assert.That(result.Target!.Source.FilePath, Is.EqualTo(second));
        Assert.That(result.Target.Source.Recording!.RawTimestamp, Is.EqualTo(60100));
        Assert.That(result.ActualResponseMilliseconds, Is.EqualTo(10m));
        Assert.That(progress.Latest!.ProcessedRecords, Is.EqualTo(4));
        Assert.That(progress.Latest.AssertionCount, Is.EqualTo(1));
        Assert.That(progress.Latest.Stage, Is.EqualTo(ProtocolRunStage.Finished));
    }

    [Test]
    public async Task SelectingTheSecondVolumeUsesDeviceTimeAndKeepsBothEvidenceLocations()
    {
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], true);
        var second = WriteVolume(2, [Frame(43, 60100, 0x101, 1)], false);
        var input = await CreateCase();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestService().RunAsync(input.Definition, input.DbcPath, new(second),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; });

        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        var result = results.Single();
        Assert.That(result.TriggerSeconds, Is.EqualTo(1m));
        Assert.That(result.DeadlineSeconds, Is.EqualTo(1.01m));
        Assert.That(result.ObservationSeconds, Is.EqualTo(1.01m));
        Assert.That(result.ActualResponseMilliseconds, Is.EqualTo(10m));
        Assert.That(result.TriggerSource.FilePath, Is.EqualTo(first));
        Assert.That(result.TriggerSource.FirstLine, Is.EqualTo(7));
        Assert.That(result.Target!.Source.FilePath, Is.EqualTo(second));
        Assert.That(result.Target.Source.FirstLine, Is.EqualTo(5));
        var recording = result.Target.Source.Recording!;
        Assert.That(recording.RecordingId, Is.EqualTo(header.RecordingId));
        Assert.That(recording.SessionId, Is.EqualTo(header.SessionId));
        Assert.That(recording.PartIndex, Is.EqualTo(2));
        Assert.That(recording.SessionSequence, Is.EqualTo(43));
        Assert.That(recording.MetadataPath, Is.EqualTo(OnlineAscStandardCodec.MetadataPath(second)));
        Assert.That(recording.MetadataLine, Is.EqualTo(3));
        Assert.That(recording.TimeDomainId, Is.EqualTo("synthetic-domain"));
        Assert.That(recording.RawTimestamp, Is.EqualTo(60100));
        Assert.That(recording.ZeroRawTimestamp, Is.EqualTo(50000));
        Assert.That(summary.InputFiles.Select(f => f.FilePath), Is.EquivalentTo(new[]
            { first, second, OnlineAscStandardCodec.MetadataPath(first), OnlineAscStandardCodec.MetadataPath(second) }));
        foreach (var file in summary.InputFiles)
            Assert.That(file.ContentHash, Is.EqualTo(TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(file.FilePath))));
    }

    [TestCase(CanDeviceTimestampScope.Channel)]
    [TestCase(CanDeviceTimestampScope.Unknown)]
    public async Task ChannelScopedCountersCannotBeJoinedEvenWithTheSameDomainText(CanDeviceTimestampScope scope)
    {
        header = header with { TimestampCapability = header.TimestampCapability with { Scope = scope } };
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], true);
        WriteVolume(2, [Frame(43, 60100, 0x101, 1, channel: 1)], false);
        var (summary, results) = await Run(first);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(summary.InputIssues.Select(i => i.Code), Does.Contain("RECORDING_TIMELINE_CHANGED"));
        Assert.That(results, Is.Empty);
    }

    [TestCase(60099UL, ProtocolAssertionVerdict.Pass, TestName = "R01_CrossVolumeResponseBeforeDeadline")]
    [TestCase(60100UL, ProtocolAssertionVerdict.Pass, TestName = "R01_CrossVolumeResponseEqualsDeadline")]
    [TestCase(60101UL, ProtocolAssertionVerdict.Violation, TestName = "R01_CrossVolumeResponseAfterDeadline")]
    public async Task DeviceTicksDetermineTheCrossVolumeDeadline(ulong response, ProtocolAssertionVerdict verdict)
    {
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], true);
        WriteVolume(2, [Frame(43, response, 0x101, 1)], false);
        var (_, results) = await Run(first);
        Assert.That(results.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1.01m));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? (response - 50000) / 10000m : 1.01m));
        Assert.That(results.Single().Target!.Source.Recording!.SessionSequence, Is.EqualTo(verdict == ProtocolAssertionVerdict.Pass ? 43 : 41));
    }

    [TestCase(true, TestName = "R02_EqualTickResponseAfterTrigger")]
    [TestCase(false, TestName = "R02_EqualTickResponseBeforeTrigger")]
    public async Task SameCounterDoesNotMergeFramesOrReorderTheirSources(bool responseAfter)
    {
        var frames = responseAfter
            ? new[] { Frame(40, 59900, 0x100, 0), Frame(41, 60000, 0x100, 1), Frame(42, 60000, 0x101, 1, channel: 1, direction: CanFrameDirection.Transmit) }
            : new[] { Frame(40, 59900, 0x100, 0), Frame(41, 60000, 0x101, 1, channel: 1, direction: CanFrameDirection.Transmit), Frame(42, 60000, 0x100, 1) };
        var path = WriteVolume(1, frames, false);
        var (_, results) = await Run(path, d => d with { Rules = [d.Rules[0] with { ResponseMilliseconds = TestOperand.Numeric(0) }] });
        Assert.That(results.Single().Verdict, Is.EqualTo(responseAfter ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation));
        Assert.That(results.Single().Target!.Source.Recording!.ChannelIndex, Is.EqualTo(1));
        Assert.That(results.Single().Target!.Source.Recording!.Direction, Is.EqualTo(CanFrameDirection.Transmit));
        Assert.That(results.Single().Target!.Source.Recording!.SessionSequence, Is.EqualTo(responseAfter ? 42 : 41));
    }

    [TestCase("domain", TestName = "R03_DifferentTimeDomains")]
    [TestCase("epoch", TestName = "R03_DifferentTimeEpochs")]
    [TestCase("zero", TestName = "R03_ZeroChangesWithoutANewEpoch")]
    public async Task IncomparableTimelinesAreRejectedBeforeAnyResult(string variant)
    {
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], true);
        var second = WriteVolume(2, [Frame(43, 60100, 0x101, 1,
            domain: variant == "domain" ? "other-domain" : "synthetic-domain", epoch: variant == "epoch" ? 1 : 0,
            zero: variant == "zero" ? 50001UL : 50000UL)], false);
        var (summary, results) = await Run(first);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(results, Is.Empty);
        var issue = summary.InputIssues.Single(i => i.Code == "RECORDING_TIMELINE_CHANGED");
        Assert.That(issue.Source!.FilePath, Is.EqualTo(second));
        Assert.That(issue.Source.FirstLine, Is.EqualTo(5));
        Assert.That(issue.Source.Recording!.SessionSequence, Is.EqualTo(43));
        Assert.That(issue.Source.Recording.Epoch, Is.EqualTo(variant == "epoch" ? 1 : 0));
    }

    [TestCase("sidecar", "SOURCE_FILE_MISSING", TestName = "R04_MissingSidecar")]
    [TestCase("first", "RECORDING_SET_INVALID", TestName = "R04_MissingFirstVolume")]
    [TestCase("last", "RECORDING_SET_INVALID", TestName = "R04_MissingLastVolume")]
    [TestCase("sequence", "RECORDING_SET_INVALID", TestName = "R04_MissingSequenceBetweenVolumes")]
    [TestCase("payload", "RECORDING_SET_INVALID", TestName = "R04_AscDoesNotMatchMetadata")]
    [TestCase("part", "RECORDING_SET_INVALID", TestName = "R04_PartIndexMismatch")]
    [TestCase("session", "RECORDING_SET_INVALID", TestName = "R04_SessionIdentityMismatch")]
    [TestCase("capability", "RECORDING_SET_INVALID", TestName = "R04_TimestampCapabilityChanges")]
    [TestCase("incomplete", "RECORDING_SET_INVALID", TestName = "R04_IncompleteRecording")]
    public async Task IncompleteOrAlteredRecordingSetsCannotProduceAssertions(string variant, string code)
    {
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], true);
        var replacement = variant == "part" ? header with { PartIndex = 3 }
            : variant == "capability" ? header with { PartIndex = 2, TimestampCapability = header.TimestampCapability with { TickDurationDenominator = 11000 } } : null;
        var second = WriteVolume(2, [Frame(variant == "sequence" ? 44 : 43, 60100, 0x101, 1)], false, replacement, complete: variant != "incomplete");
        var sidecar = OnlineAscStandardCodec.MetadataPath(second);
        if (variant == "sidecar") File.Delete(sidecar);
        if (variant == "first") { File.Delete(first); File.Delete(OnlineAscStandardCodec.MetadataPath(first)); }
        if (variant == "last") { File.Delete(second); File.Delete(sidecar); }
        if (variant == "payload") await File.WriteAllTextAsync(sidecar, (await File.ReadAllTextAsync(sidecar)).Replace("\"DataHex\":\"01\"", "\"DataHex\":\"02\""));
        if (variant == "session") await File.WriteAllTextAsync(sidecar, (await File.ReadAllTextAsync(sidecar)).Replace(header.SessionId.ToString(), Guid.NewGuid().ToString()));
        var (summary, results) = await Run(variant == "first" ? second : first);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.InputIssues.Select(i => i.Code), Does.Contain(code));
        Assert.That(results, Is.Empty);
        if (variant == "sidecar") Assert.That(summary.InputIssues.Single().Source!.FilePath, Is.EqualTo(sidecar));
    }

    [TestCase(false, TestName = "R04_MissingMiddleVolume")]
    [TestCase(true, TestName = "R04_SequenceGapInsideVolume")]
    public async Task MissingMiddleVolumeOrInsideVolumeSequenceGapIsRejected(bool insideGap)
    {
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(insideGap ? 42 : 41, 59950, 0x101, 0), Frame(insideGap ? 43 : 42, 60000, 0x100, 1)], true);
        WriteVolume(insideGap ? 2 : 3, [Frame(insideGap ? 44 : 43, 60100, 0x101, 1)], false);
        var (summary, results) = await Run(first);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(results, Is.Empty);
    }

    [Test]
    public async Task UntimedTransmitFrameCannotBeSkippedToObtainAPass()
    {
        var timed = Frame(43, 60100, 0x101, 1, direction: CanFrameDirection.Transmit);
        var untimed = timed with { DeviceTimestampRaw = null, DeviceRelativeTimeSeconds = null, DeviceTimestampResolutionSeconds = null,
            DeviceTimeZeroRaw = null, Frame = CanFrame.CreateClassicDataFrame(double.NaN, 0x101, CanFrameFormat.Standard, [1], direction: CanFrameDirection.Transmit) };
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], true);
        var second = WriteVolume(2, [untimed], false);
        var (summary, results) = await Run(first);
        Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("RECORDING_DEVICE_TIME_MISSING"));
        Assert.That(summary.InputIssues.Single().Source!.FilePath, Is.EqualTo(OnlineAscStandardCodec.MetadataPath(second)));
        Assert.That(summary.InputIssues.Single().Source!.FirstLine, Is.EqualTo(3));
        Assert.That(summary.InputIssues.Single().Source!.Recording!.RawTimestamp, Is.Null);
        Assert.That(results, Is.Empty);
    }

    [TestCase("relative", "RECORDING_TIME_METADATA_INCONSISTENT")]
    [TestCase("resolution", "RECORDING_TIME_METADATA_INCONSISTENT")]
    [TestCase("raw", "RECORDING_TIME_METADATA_INVALID")]
    [TestCase("regression", "SOURCE_TIME_REGRESSION")]
    [TestCase("domainMissing", "RECORDING_TIME_DOMAIN_MISSING")]
    public async Task InvalidTimeMetadataCannotBeRepairedByTheAscDate(string variant, string code)
    {
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], true);
        var frame = Frame(43, variant == "raw" ? 1UL << 32 : variant == "regression" ? 59999UL : 60100UL, 0x101, 1);
        if (variant == "relative") frame = frame with { DeviceRelativeTimeSeconds = 1.02,
            Frame = CanFrame.CreateClassicDataFrame(1.02, 0x101, CanFrameFormat.Standard, [1]) };
        if (variant == "resolution") frame = frame with { DeviceTimestampResolutionSeconds = 0.001 };
        if (variant == "domainMissing") frame = frame with { DeviceTimeDomainId = null };
        WriteVolume(2, [frame], false);
        var (summary, results) = await Run(first);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(summary.InputIssues.Select(i => i.Code), Does.Contain(code));
        Assert.That(results, Is.Empty);
    }

    [TestCase(null, TestName = "R05_BinaryCounterWrap")]
    [TestCase(1000UL, TestName = "R05_ExplicitCounterModulusWrap")]
    public async Task WrapAcrossVolumesPreservesExactTickTime(ulong? explicitModulus)
    {
        header = header with { TimestampCapability = header.TimestampCapability with
            { CounterBitWidth = explicitModulus is null ? 8 : 16, CounterModulus = explicitModulus } };
        var zero = explicitModulus is null ? 254UL : 998UL;
        var first = WriteVolume(1, [Frame(40, zero, 0x100, 0, zero: zero), Frame(41, zero + 1, 0x101, 0, zero: zero),
            Frame(42, 0, 0x100, 1, zero: zero, wraps: 1)], true);
        WriteVolume(2, [Frame(43, 1, 0x101, 1, zero: zero, wraps: 1)], false);
        var (_, results) = await Run(first, d => d with { Rules = [d.Rules[0] with { ResponseMilliseconds = TestOperand.Numeric(0.1) }] });
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(0.0002m));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(0.0003m));
        Assert.That(results.Single().Target!.Source.Recording!.WrapCount, Is.EqualTo(1));
        Assert.That(results.Single().Target!.Source.Recording!.CounterModulus, Is.EqualTo(explicitModulus));
    }

    [Test]
    public async Task RawNanosecondTicksAreNotCollapsedByTheRecordedDouble()
    {
        header = header with { TimestampCapability = header.TimestampCapability with { CounterBitWidth = 64, TickDurationDenominator = 1000000000 } };
        const ulong tick = 1000000000000000000;
        var first = WriteVolume(1, [Frame(40, tick - 2, 0x100, 0, zero: 0), Frame(41, tick - 1, 0x101, 0, zero: 0),
            Frame(42, tick, 0x100, 1, zero: 0)], true);
        WriteVolume(2, [Frame(43, tick + 1, 0x101, 1, zero: 0)], false);
        var (summary, results) = await Run(first, d => d with { Rules = [d.Rules[0] with { ResponseMilliseconds = TestOperand.Numeric(0.000001) }] });
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed), string.Join(", ", summary.InputIssues.Select(i => i.Code + ":" + i.Source?.FirstLine)));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().TriggerSeconds, Is.EqualTo(1000000000m));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(1000000000.000000001m));
        Assert.That(results.Single().ActualResponseMilliseconds, Is.EqualTo(0.000001m));
    }

    [Test]
    public async Task NonTerminatingCounterResolutionIsExplicitlyRejectedRatherThanRounded()
    {
        header = header with { TimestampCapability = header.TimestampCapability with { TickDurationDenominator = 3 } };
        var path = WriteVolume(1, [Frame(40, 0, 0x100, 0, zero: 0), Frame(41, 1, 0x101, 0, zero: 0), Frame(42, 2, 0x100, 1, zero: 0)], false);
        var (summary, results) = await Run(path);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("RECORDING_TIME_PRECISION_UNSUPPORTED"));
        Assert.That(results, Is.Empty);
    }

    [Test]
    public async Task CanFdSignalAfterTheEighthByteUsesTheSharedDecoder()
    {
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0)], true);
        var target = Frame(43, 60100, 0x101, 1);
        byte[] data = [0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0];
        WriteVolume(2, [Frame(42, 60000, 0x100, 1), target with
            { Frame = CanFrame.CreateCanFdDataFrame(1.01, 0x101, CanFrameFormat.Standard, 9, data) }], false);
        var (_, results) = await Run(first, d => d with
        {
            Rules = [d.Rules[0] with { Target = d.Rules[0].Target with { Signal = d.Rules[0].Target.Signal! with { RequiredProtocol = CanProtocolType.CanFd } } }]
        }, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 12 ECU
             SG_ B : 64|8@1+ (1,0) [0|255] "" ECU
            """);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.EnumRawValue, Is.EqualTo(1));
        Assert.That(results.Single().Target!.Source.Recording!.SessionSequence, Is.EqualTo(43));
    }

    [Test]
    public async Task RemoteFrameAdvancesCoverageButCannotSatisfyTheTarget()
    {
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], true);
        var remote = Frame(43, 60100, 0x101, 1) with
            { Frame = CanFrame.CreateClassicRemoteFrame(1.01, 0x101, CanFrameFormat.Standard, 8) };
        WriteVolume(2, [remote], false);
        var (_, results) = await Run(first);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results.Single().ReasonCode, Is.EqualTo("RESPONSE_TIMEOUT"));
        Assert.That(results.Single().Target!.Source.Recording!.SessionSequence, Is.EqualTo(41));
    }

    [Test]
    public async Task UnknownDirectionIsNotFilteredOutWhenTheMetadataHasValidDeviceTime()
    {
        var first = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], true);
        var second = WriteVolume(2, [Frame(43, 60100, 0x101, 1, direction: CanFrameDirection.Unknown)], false);
        var (_, results) = await Run(first);
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.Source.FilePath, Is.EqualTo(OnlineAscStandardCodec.MetadataPath(second)));
        Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(3));
        Assert.That(results.Single().Target!.Source.Recording!.Direction, Is.EqualTo(CanFrameDirection.Unknown));
        var records = new List<Core.LogParsing.LogRecordEvent>();
        await new RecordedProtocolTestInput(first, OnlineAscRecordingSetLocator.Locate(first)!).ParseEventsAsync(new(first),
            (record, _) => { records.Add(record); return ValueTask.CompletedTask; });
        Assert.That(records.Last().Source.RawRecord, Is.EqualTo(File.ReadLines(OnlineAscStandardCodec.MetadataPath(second)).ElementAt(2)));
    }

    [Test]
    public async Task TimestampUnavailableForTransmitCannotBeSilentlyAccepted()
    {
        header = header with { TimestampCapability = header.TimestampCapability with { SendConfirmationTimestampAvailable = false } };
        var path = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0),
            Frame(42, 60000, 0x100, 1), Frame(43, 60100, 0x101, 1, direction: CanFrameDirection.Transmit)], false);
        var (summary, results) = await Run(path);
        Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("RECORDING_TIME_SOURCE_UNAVAILABLE"));
        Assert.That(results, Is.Empty);
    }

    [Test]
    public async Task FrozenFilesBlockWritesToTheAscAndSidecarDuringReplay()
    {
        var path = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0), Frame(42, 60000, 0x100, 1)], false);
        var input = await CreateCase();
        var summary = await new OfflineProtocolTestService().RunAsync(input.Definition with
        {
            Rules = [input.Definition.Rules[0] with { AssertionMode = TestAssertionMode.ImmediateState,
                ResponseMilliseconds = null, ResponseSatisfaction = null, RetriggerPolicy = null }]
        }, input.DbcPath, new(path), (_, _) =>
        {
            Assert.Throws<IOException>(() => File.WriteAllText(path, "synthetic overwrite"));
            Assert.Throws<IOException>(() => File.WriteAllText(OnlineAscStandardCodec.MetadataPath(path), "synthetic overwrite"));
            return ValueTask.CompletedTask;
        });
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
    }

    [Test]
    public async Task AddedVolumeDuringReplayInvalidatesTheFrozenInputSet()
    {
        var path = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 1), Frame(42, 60000, 0x100, 1)], false);
        var input = await CreateCase();
        var summary = await new OfflineProtocolTestService().RunAsync(input.Definition with
        {
            Rules = [input.Definition.Rules[0] with { AssertionMode = TestAssertionMode.ImmediateState,
                ResponseMilliseconds = null, ResponseSatisfaction = null, RetriggerPolicy = null }]
        }, input.DbcPath, new(path), (_, _) =>
        {
            WriteVolume(2, [Frame(43, 60100, 0x101, 1)], false);
            return ValueTask.CompletedTask;
        });
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputChanged));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.InputIssues.Single().Code, Is.EqualTo("RECORDING_FILE_SET_CHANGED"));
        Assert.That(summary.InputFiles, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task TheAppServiceStillSupportsOrdinaryAscWithoutRecordingMetadata()
    {
        var path = Path.Combine(directory, "ordinary.asc");
        await File.WriteAllTextAsync(path, "date Tue Oct 13 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" +
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1.0 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01");
        var (summary, results) = await Run(path);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().Target!.Source.Recording, Is.Null);
        Assert.That(summary.InputFiles.Single().ContentHash, Is.EqualTo(summary.LogContentHash));
    }

    [Test]
    public async Task RunParameterOverridesAreAppliedToRecordedInputsWithoutChangingTheCaseHash()
    {
        var path = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0),
            Frame(42, 60000, 0x100, 1), Frame(43, 60100, 0x101, 1)], false);
        var input = await CreateCase();
        var definition = input.Definition with
        {
            Parameters = [new() { Name = "Window", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(10) }],
            Rules = [input.Definition.Rules[0] with { ResponseMilliseconds = TestOperand.Reference("Window") }]
        };
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestService().RunAsync(definition, input.DbcPath, new(path),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; },
            parameterOverrides: new Dictionary<string, TestOperand> { ["Window"] = TestOperand.Numeric(5) });
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1.005m));
        Assert.That(summary.Parameters.Single().Source, Is.EqualTo(ProtocolRunParameterSource.Override));
        Assert.That(summary.CaseContentHash, Is.EqualTo(TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(definition))));
    }

    [Test]
    public async Task RecordingDiscoveryIsBackgroundAndDoesNotDelayTheParameterFreeze()
    {
        var path = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0),
            Frame(42, 60000, 0x100, 1), Frame(43, 60100, 0x101, 1)], false);
        var input = await CreateCase();
        var parameters = new List<TestParameterDefinition>
            { new() { Name = "Window", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(20) } };
        var rules = new List<TestRuleDefinition> { input.Definition.Rules[0] with { ResponseMilliseconds = TestOperand.Reference("Window") } };
        var definition = input.Definition with { Parameters = parameters, Rules = rules };
        var hash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(definition));
        var overrides = new Dictionary<string, TestOperand> { ["Window"] = TestOperand.Numeric(10) };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var service = new OfflineProtocolTestService(selected =>
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Synthetic discovery did not resume.");
            return OnlineAscRecordingSetLocator.Locate(selected);
        });
        var results = new List<ProtocolAssertionResult>();
        var run = service.RunAsync(definition, input.DbcPath, new(path),
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; }, parameterOverrides: overrides);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            parameters.Clear();
            rules.Clear();
            overrides["Window"] = TestOperand.Numeric(1);
        }
        finally { release.Set(); }
        var summary = await run;
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(1.01m));
        Assert.That(summary.Parameters.Single().Value.Number, Is.EqualTo(10));
        Assert.That(summary.CaseContentHash, Is.EqualTo(hash));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OutputFailureOrCancellationKeepsRecordingIdentityAndFrozenFileEvidence(bool cancel)
    {
        var path = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0),
            Frame(42, 60000, 0x100, 1), Frame(43, 60100, 0x101, 1)], false);
        var input = await CreateCase();
        using var cancellation = new CancellationTokenSource();
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestService().RunAsync(input.Definition, input.DbcPath, new(path), (result, _) =>
        {
            if (!cancel) throw new IOException("Synthetic output failure.");
            results.Add(result);
            cancellation.Cancel();
            return ValueTask.CompletedTask;
        }, cancellation.Token);
        Assert.That(summary.EndReason, Is.EqualTo(cancel ? ProtocolRunEndReason.Canceled : ProtocolRunEndReason.OutputFailed));
        Assert.That(summary.InputFiles, Has.Count.EqualTo(2));
        if (cancel) Assert.That(results.Single().Target!.Source.Recording!.RecordingId, Is.EqualTo(header.RecordingId));
    }

    [Test]
    public async Task InvalidUtf8MetadataCannotBeDecodedWithReplacementCharacters()
    {
        var path = WriteVolume(1, [Frame(40, 59900, 0x100, 0), Frame(41, 59950, 0x101, 0),
            Frame(42, 60000, 0x100, 1), Frame(43, 60100, 0x101, 1)], false);
        var metadata = OnlineAscStandardCodec.MetadataPath(path);
        var bytes = await File.ReadAllBytesAsync(metadata);
        var prefix = System.Text.Encoding.UTF8.GetBytes("synthetic-domain");
        var position = bytes.AsSpan().IndexOf(prefix);
        Assert.That(position, Is.GreaterThan(0));
        bytes[position] = 0xFF;
        await File.WriteAllBytesAsync(metadata, bytes);
        var (summary, results) = await Run(path);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(summary.InputIssues.Select(i => i.Code), Does.Contain("SOURCE_READ_FAILED"));
        Assert.That(results, Is.Empty);
    }

    private async Task<(ProtocolRunSummary Summary, List<ProtocolAssertionResult> Results)> Run(string selected,
        Func<TestCaseDefinition, TestCaseDefinition>? change = null, string? dbc = null)
    {
        var input = await CreateCase(dbc);
        var results = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestService().RunAsync(change?.Invoke(input.Definition) ?? input.Definition,
            input.DbcPath, new(selected), (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        return (summary, results);
    }

    private async Task<(TestCaseDefinition Definition, string DbcPath)> CreateCase(string? dbc = null)
    {
        var path = Path.Combine(directory, "boundary.dbc");
        await File.WriteAllTextAsync(path, dbc ?? """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        return (new()
        {
            Name = "Independent recording boundary",
            Dbc = new("boundary.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(path))),
            Rules = [new()
            {
                Name = "Recorded response",
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) },
                AssertionMode = TestAssertionMode.TimedResponse, ResponseMilliseconds = TestOperand.Numeric(10),
                ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue, RetriggerPolicy = TestRetriggerPolicy.Independent
            }]
        }, path);
    }

    private OnlineCanFrame Frame(long sequence, ulong raw, uint id, byte value, int channel = 0,
        CanFrameDirection direction = CanFrameDirection.Receive, string domain = "synthetic-domain", long epoch = 0,
        ulong zero = 50000, long wraps = 0)
    {
        var modulus = header.TimestampCapability.CounterModulus is { } explicitModulus
            ? new System.Numerics.BigInteger(explicitModulus) : System.Numerics.BigInteger.One << header.TimestampCapability.CounterBitWidth;
        var seconds = (double)((raw + wraps * modulus - zero) * header.TimestampCapability.TickDurationNumerator) /
            header.TimestampCapability.TickDurationDenominator;
        return new(header.SessionId, header.AdapterType, header.DeviceInstanceId, channel, direction,
            DateTimeOffset.Parse("2026-10-13T10:00:00+08:00"), sequence, raw, domain, epoch, seconds,
            (double)header.TimestampCapability.TickDurationNumerator / header.TimestampCapability.TickDurationDenominator,
            sequence, 0, sequence, CanFrame.CreateClassicDataFrame(seconds, id, CanFrameFormat.Standard, [value], channel, direction), zero, wraps);
    }

    private string WriteVolume(int part, OnlineCanFrame[] frames, bool continues, OnlineAscV1Header? replacement = null, bool complete = true)
    {
        var path = Path.Combine(directory, $"capture.part{part:D4}.asc");
        var volumeHeader = replacement ?? header with { PartIndex = part };
        using var asc = new StreamWriter(path);
        using var metadata = new StreamWriter(OnlineAscStandardCodec.MetadataPath(path));
        OnlineAscStandardCodec.WriteHeader(asc, DateTimeOffset.Parse("2026-10-13T10:00:00+08:00").AddHours(part - 1));
        OnlineAscV1Codec.WriteHeader(metadata, volumeHeader);
        var timeline = new OnlineAscStandardTimeline(volumeHeader.TimestampCapability);
        foreach (var frame in frames)
        {
            OnlineAscStandardCodec.WriteFrame(asc, frame, timeline);
            OnlineAscV1Codec.WriteFrameMetadata(metadata, volumeHeader, frame);
        }
        OnlineAscStandardCodec.WriteEnd(asc);
        OnlineAscV1Codec.WriteEnd(metadata, new(frames.Length, frames.Length == 0 ? 0 : frames[^1].SessionSequence, complete,
            complete ? null : "Synthetic recording incomplete", Continues: continues));
        return path;
    }
}
