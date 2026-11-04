using System.IO;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class OnlineProtocolExecutionTests
{
    private string directory = null!;
    private Guid sessionId;
    private Guid recordingId;
    private OnlineAscV1Header header = null!;

    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "m25-execution-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory); sessionId = Guid.NewGuid(); recordingId = Guid.NewGuid();
        header = new(recordingId, sessionId, "virtual", "m25-correlation", 1,
            OnlineAscV1TimestampCapability.From(CanDeviceTimestampCapability.CreateCounter(true, false,
                1, 10000, 32, CanDeviceTimestampScope.Channel, CanDeviceTimestampResetBehavior.ChannelStart)));
    }

    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [TestCase(TestAssertionMode.ImmediateState, "0.01")]
    [TestCase(TestAssertionMode.TimedResponse, "0.02")]
    [TestCase(TestAssertionMode.ContinuousHold, "0.03")]
    [TestCase(TestAssertionMode.ContinuousConstraint, "0.04")]
    public async Task TheSameRecordedFramesProduceTheSameOnlineAndOfflineDecision(TestAssertionMode mode, string observed)
    {
        var frames = new[] { Frame(1, 0, 0, 5), Frame(2, 100, 1, 5), Frame(3, 200, 1, 5),
            Frame(4, 300, 1, 5), Frame(5, 400, 0, 0) };
        var (definition, database, hash) = await Definition(mode);
        var path = WriteRecording(frames);
        var online = await RunOnline(definition, database, hash, frames, path);
        var offline = await new OfflineProtocolTestService().RunToStoreAsync(definition, Path.Combine(directory, "input.dbc"),
            new(path), Path.Combine(directory, "offline-result"));
        await using var reader = await ProtocolRunResultReader.OpenAsync(offline.DirectoryPath);
        var replayed = (await reader.ReadAssertionsPageAsync(0, 10)).Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(online.Result.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
            Assert.That(online.Result.AssertionMode, Is.EqualTo(mode));
            Assert.That(online.Result.ReasonCode, Is.EqualTo(replayed.ReasonCode));
            Assert.That(online.Result.TriggerSeconds, Is.EqualTo(replayed.TriggerSeconds).And.EqualTo(0.01m));
            Assert.That(online.Result.ObservationSeconds, Is.EqualTo(replayed.ObservationSeconds)
                .And.EqualTo(decimal.Parse(observed, System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(online.Result.DeadlineSeconds, Is.EqualTo(replayed.DeadlineSeconds));
            Assert.That(online.Result.Target!.NumericValue, Is.EqualTo(replayed.Target!.NumericValue));
            Assert.That(online.Result.TriggerSource.Online!.SessionSequence, Is.EqualTo(replayed.TriggerSource.Recording!.SessionSequence));
            Assert.That(online.Result.Target.Source.Online!.SessionSequence, Is.EqualTo(replayed.Target.Source.Recording!.SessionSequence));
            Assert.That(online.Result.TriggerSource.FirstLine, Is.Zero);
            Assert.That(online.Summary.Rules.Single().Passed, Is.EqualTo(1));
        });
    }

    [TestCase(300ul, false, ProtocolAssertionVerdict.Violation)]
    [TestCase(301ul, false, ProtocolAssertionVerdict.Pass)]
    [TestCase(300ul, true, ProtocolAssertionVerdict.Violation)]
    public async Task HoldEndpointAndLaterEqualTimeFramesUseTheClosedInterval(ulong badTime, bool goodAtEndpoint,
        ProtocolAssertionVerdict expected)
    {
        var frames = new List<OnlineCanFrame> { Frame(1, 0, 0, 5), Frame(2, 100, 1, 5) };
        if (goodAtEndpoint) frames.Add(Frame(3, 300, 1, 5));
        frames.Add(Frame(frames.Count + 1, badTime, 1, 4));
        frames.Add(Frame(frames.Count + 1, 400, 0, 5));
        var (definition, database, hash) = await Definition(TestAssertionMode.ContinuousHold);
        var path = WriteRecording(frames.ToArray());
        var online = await RunOnline(definition, database, hash, frames, path);
        Assert.That(online.Result.Verdict, Is.EqualTo(expected));
        Assert.That(online.Result.ObservationSeconds, Is.EqualTo(0.03m));
    }

    private async Task<(ProtocolAssertionResult Result, ProtocolRunSummary Summary)> RunOnline(TestCaseDefinition definition,
        CanDatabase database, string hash, IReadOnlyList<OnlineCanFrame> frames, string path)
    {
        var resultDirectory = Path.Combine(directory, "online-result"); var runId = Guid.NewGuid();
        ProtocolRunSummary summary;
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(resultDirectory, runId, definition))
        {
            var execution = new ProtocolTestExecution(definition, database, hash, writer.AppendAssertionAsync,
                writer.AppendAuditAsync, runId: runId);
            var adapter = new OnlineProtocolFrameAdapter(new(sessionId, recordingId, 0, path, "virtual", "m25-correlation"), header.TimestampCapability);
            foreach (var frame in frames) await execution.AcceptAsync(adapter.Adapt(frame)!);
            Assert.That(execution.GetSnapshot().FinalSummary, Is.Null);
            summary = await execution.FinishAsync(ProtocolRunEndReason.Completed);
            await writer.CompleteAsync(summary);
        }
        await using var reader = await ProtocolRunResultReader.OpenAsync(resultDirectory);
        Assert.That(reader.IsFinalized, Is.True);
        return ((await reader.ReadAssertionsPageAsync(0, 10)).Entries.Single(), summary);
    }

    private async Task<(TestCaseDefinition Definition, CanDatabase Database, string Hash)> Definition(TestAssertionMode mode)
    {
        var dbc = Path.Combine(directory, "input.dbc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Control: 2 ECU\n SG_ A : 0|8@1+ (1,0) [0|1] \"\" ECU\n SG_ B : 8|8@1+ (2,3) [0|513] \"V\" ECU\n");
        var parsed = new CustomDbcParser().ParseFile(dbc);
        Assert.That(parsed.Diagnostics, Is.Empty);
        var hash = TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc));
        var rule = new TestRuleDefinition { Name = "Shared production engine", AssertionMode = mode,
            Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Control", "A", ""), Value = TestOperand.Numeric(1) },
            Target = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Control", "B", "V"), Value = TestOperand.Numeric(13) },
            ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(20) : null,
            ResponseMilliseconds = mode == TestAssertionMode.TimedResponse ? TestOperand.Numeric(100) : null,
            ResponseSatisfaction = mode == TestAssertionMode.TimedResponse ? TestResponseSatisfaction.ReceiveExpectedValue : null,
            RetriggerPolicy = mode == TestAssertionMode.TimedResponse ? TestRetriggerPolicy.Independent : null };
        return (new() { Name = "Online/offline synthetic correlation", Dbc = new("input.dbc", hash), Rules = [rule] }, parsed.Database, hash);
    }

    private OnlineCanFrame Frame(long sequence, ulong raw, byte a, byte b)
    {
        var seconds = raw / 10000d;
        return new(sessionId, "virtual", "m25-correlation", 0, CanFrameDirection.Receive,
            DateTimeOffset.Now, sequence, raw, "fixed-domain", 0, seconds, 0.0001,
            sequence, 0, sequence, CanFrame.CreateClassicDataFrame(seconds, 0x100, CanFrameFormat.Standard,
                [a, b], 1, CanFrameDirection.Receive), 0);
    }

    private string WriteRecording(OnlineCanFrame[] frames)
    {
        var path = Path.Combine(directory, "evidence.part0001.asc");
        using var asc = File.CreateText(path); using var metadata = File.CreateText(OnlineAscStandardCodec.MetadataPath(path));
        OnlineAscStandardCodec.WriteHeader(asc, new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.FromHours(8)));
        OnlineAscV1Codec.WriteHeader(metadata, header);
        var timeline = new OnlineAscStandardTimeline(header.TimestampCapability);
        foreach (var frame in frames)
        { OnlineAscV1Codec.WriteFrameMetadata(metadata, header, frame); OnlineAscStandardCodec.WriteFrame(asc, frame, timeline); }
        OnlineAscStandardCodec.WriteEnd(asc);
        OnlineAscV1Codec.WriteEnd(metadata, new(frames.Length, frames[^1].SessionSequence, true));
        return path;
    }
}
