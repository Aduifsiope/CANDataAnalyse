using System.IO;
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

public sealed class OnlineProtocolTestCoordinatorTests
{
    private string directory = null!;
    private string dbcPath = null!;
    private VirtualDeviceScenario scenario = null!;
    private OnlineCanCompositionRoot composition = null!;
    private OnlineProtocolTestCoordinator coordinator = null!;
    private ManualTime time = null!;
    private TestCaseDefinition definition = null!;
    private OnlineCanWorkspaceService Workspace => composition.Workspace;

    [SetUp]
    public async Task SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "m25-device-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        dbcPath = Path.Combine(directory, "input.dbc");
        await File.WriteAllTextAsync(dbcPath,
            "BO_ 256 Control: 2 ECU\n SG_ A : 0|8@1+ (1,0) [0|1] \"\" ECU\n SG_ B : 8|8@1+ (2,3) [0|513] \"V\" ECU\n");
        var hash = TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbcPath));
        definition = new() { Name = "Production device pipeline", Dbc = new("input.dbc", hash), Rules = [new()
        {
            Name = "Independent check", Trigger = new()
            { Signal = new(256, CanFrameFormat.Standard, null, "Control", "A", ""), Value = TestOperand.Numeric(1) },
            Target = new() { Signal = new(256, CanFrameFormat.Standard, null, "Control", "B", "V"), Value = TestOperand.Numeric(13) }
        }] };
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal }, CanBitrateCapabilities.Fixed([500_000]),
            CanDeviceTimestampCapability.CreateCounter(true, true, 1, 1000, 32,
                CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen));
        scenario = new("m25-software-device", capabilities);
        composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], clock: scenario.Clock);
        Assert.That((await Workspace.ConnectAsync((await Workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        foreach (var channel in new[] { 0, 1 })
            Assert.That((await Workspace.ConfigureAndStartChannelAsync(
                new(channel, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal))).Succeeded, Is.True);
        time = new();
        coordinator = new(Workspace, time);
    }

    [TearDown]
    public async Task TearDown()
    {
        await coordinator.DisposeAsync();
        await composition.DisposeAsync();
        Directory.Delete(directory, true);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RealSessionAndRecorderProduceReopenableResultsWithoutStoppingChannels(bool manual)
    {
        if (manual) Assert.That((await Workspace.StartRecordingAsync(Options("manual.asc"))).Succeeded, Is.True);
        var run = await coordinator.StartAsync(Request());
        var id = Workspace.RecordingSnapshot!.RecordingId;
        scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 5), Frame(110, 1, 5), Frame(120, 0, 5)]);
        await WaitUntil(() => run.GetSnapshot().Execution?.AcceptedRecords == 3);
        Assert.That(run.GetSnapshot().Execution!.FinalSummary, Is.Null);
        Workspace.SelectDisplayChannel(1);
        scenario.EnqueueReceiveBatch(1, [Frame(130, 1, 0)]);
        await WaitUntil(() => Workspace.ActiveSession!.LastAssignedSequence == 4);
        scenario.Clock.Advance(TimeSpan.FromMilliseconds(140));
        Assert.That((await Workspace.SendOnceAsync(new(1, Frame(140, 1, 0)))).Succeeded, Is.True);
        await WaitUntil(() => Workspace.RecordingSnapshot!.FrameCount == 5);
        var stored = await run.StopAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Multiple(() =>
        {
            Assert.That(stored.IsFinalized, Is.True, stored.StorageErrorCode);
            Assert.That(stored.Summary.Rules.Single().Passed, Is.EqualTo(1));
            Assert.That(stored.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
            Assert.That(stored.Summary.Online!.EvidenceComplete, Is.True);
            Assert.That(stored.Summary.Online.OwnsRecording, Is.EqualTo(!manual));
            Assert.That(stored.Summary.Online.LastEvaluatedSequence, Is.EqualTo(3));
            Assert.That(stored.Summary.Online.StopInclusiveSequence, Is.EqualTo(3));
            Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.EqualTo(manual));
            Assert.That(Workspace.RecordingSnapshot.RecordingId, Is.EqualTo(id));
            Assert.That(Workspace.ActiveSession!.GetSnapshot().Channels.All(c => c.State == CanChannelState.Running), Is.True);
            Assert.That(Workspace.DisplaySource!.ChannelIndex, Is.EqualTo(1));
            Assert.That(scenario.SendCallCount, Is.EqualTo(1), "Testing must not create transmissions.");
        });
        await VerifyEvidence(stored.Summary);
        await using var reader = await ProtocolRunResultReader.OpenAsync(stored.DirectoryPath);
        Assert.That(reader.IsFinalized, Is.True);
        var assertion = (await reader.ReadAssertionsPageAsync(0, 10)).Entries.Single();
        Assert.That(assertion.Target!.NumericValue, Is.EqualTo(13));
        Assert.That(assertion.TriggerSource.Online!.RecordingId, Is.EqualTo(id));
        Assert.That(reader.Summary!.Online, Is.EqualTo(stored.Summary.Online));
        Assert.That(TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(Path.Combine(stored.DirectoryPath, "dbc.snapshot.dbc"))),
            Is.EqualTo(stored.Summary.DbcContentHash));
        if (manual)
        {
            var sizes = stored.Summary.InputFiles.Select(f => f.ByteLength).ToArray();
            scenario.EnqueueReceiveBatch(0, [Frame(150, 1, 5)]);
            await WaitUntil(() => Workspace.RecordingSnapshot!.FrameCount == 6);
            await Workspace.StopRecordingAsync(id);
            await VerifyEvidence(stored.Summary);
            Assert.That(stored.Summary.InputFiles.Select(f => f.ByteLength), Is.EqualTo(sizes));
        }
        var frames = OnlineAscStandardCodec.ReadVolume(Workspace.RecordingSnapshot!.CurrentPath).ToArray();
        Assert.That(frames.Any(f => f.ChannelIndex == 1 && f.Direction == CanFrameDirection.Transmit), Is.True);
    }

    [Test]
    public async Task OtherChannelAndTxDoNotPreventNoFrameTimeout()
    {
        var run = await coordinator.StartAsync(Request());
        scenario.EnqueueReceiveBatch(1, [Frame(100, 1, 5)]);
        await WaitUntil(() => Workspace.ActiveSession!.LastAssignedSequence == 1);
        scenario.Clock.Advance(TimeSpan.FromMilliseconds(110));
        await Workspace.SendOnceAsync(new(0, Frame(110, 1, 5)));
        await WaitUntil(() => Workspace.ActiveSession!.LastAssignedSequence == 2);
        time.Advance(TimeSpan.FromSeconds(5));
        var stored = await run.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(stored.IsFinalized, Is.True);
        Assert.That(stored.Summary.Online!.EndCode, Is.EqualTo("ONLINE_NO_FRAMES_TIMEOUT"));
        Assert.That(stored.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(stored.Summary.Online.LastEvaluatedSequence, Is.Zero);
        Assert.That(stored.Summary.Rules.Single().TriggerCount, Is.Zero);
    }

    [Test]
    public async Task DurationDoesNotAdvanceDeviceBusinessDeadlineAndIsNotUserCancellation()
    {
        var timed = definition.Rules.Single() with { AssertionMode = TestAssertionMode.TimedResponse,
            ResponseMilliseconds = TestOperand.Numeric(100), ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue,
            RetriggerPolicy = TestRetriggerPolicy.Independent };
        var run = await coordinator.StartAsync(Request() with { Definition = definition with { Rules = [timed] },
            MaximumDuration = TimeSpan.FromSeconds(1) });
        scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 0), Frame(110, 1, 0)]);
        await WaitUntil(() => run.GetSnapshot().Execution?.AcceptedRecords == 2);
        time.Advance(TimeSpan.FromSeconds(1));
        var stored = await run.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(stored.IsFinalized, Is.True);
        Assert.That(stored.Summary.Online!.EndCode, Is.EqualTo("DURATION_ELAPSED"));
        Assert.That(stored.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
        await using var reader = await ProtocolRunResultReader.OpenAsync(stored.DirectoryPath);
        var assertion = (await reader.ReadAssertionsPageAsync(0, 10)).Entries.Single();
        Assert.That(assertion.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
        Assert.That(run.GetSnapshot().Execution!.ObservedSeconds, Is.EqualTo(0.01m));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SourceFailureStopsPendingChecksAndKeepsManualRecordingOwnership(bool disconnect)
    {
        Assert.That((await Workspace.StartRecordingAsync(Options("manual.asc"))).Succeeded, Is.True);
        var rule = definition.Rules.Single() with { AssertionMode = TestAssertionMode.ContinuousHold,
            ContinuousMilliseconds = TestOperand.Numeric(20) };
        var run = await coordinator.StartAsync(Request() with { Definition = definition with { Rules = [rule] } });
        scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 5), Frame(110, 1, 5)]);
        await WaitUntil(() => run.GetSnapshot().Execution?.AcceptedRecords == 2);
        if (disconnect) scenario.Disconnect(0); else scenario.FaultChannel(0);
        var stored = await run.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(stored.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(stored.Summary.Online!.OwnsRecording, Is.False);
        Assert.That(stored.Summary.Rules.Single().Indeterminate, Is.EqualTo(1));
        Assert.That(stored.Summary.Online.EndCode, Does.StartWith("ONLINE_"));
        if (!disconnect) Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.True);
    }

    [Test]
    public async Task DuplicateStartIsRejectedAndUserStopPreservesPreviousTerminalResults()
    {
        var run = await coordinator.StartAsync(Request());
        Assert.ThrowsAsync<InvalidOperationException>(async () => await coordinator.StartAsync(Request("second")));
        scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 5), Frame(110, 1, 0), Frame(120, 0, 5), Frame(130, 1, 5)]);
        await WaitUntil(() => run.GetSnapshot().Execution?.AcceptedRecords == 4);
        var stored = await run.StopAsync();
        Assert.That(stored.IsFinalized, Is.True);
        Assert.That(stored.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(stored.Summary.Rules.Single().Violations, Is.EqualTo(1));
        Assert.That(stored.Summary.Rules.Single().Passed, Is.EqualTo(1));
        var next = await coordinator.StartAsync(Request("second"));
        Assert.That((await next.StopAsync()).IsFinalized, Is.True);
    }

    [Test]
    public async Task InvalidDbcAndCanceledPreparationNeverLeaveATestRecording()
    {
        var wrong = definition with { Dbc = definition.Dbc! with { Sha256 = new string('0', 64) } };
        Assert.ThrowsAsync<ProtocolTestConfigurationException>(async () =>
            await coordinator.StartAsync(Request() with { Definition = wrong }));
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await coordinator.StartAsync(Request("canceled"), canceled.Token));
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
        var run = await coordinator.StartAsync(Request("valid"));
        Assert.That((await run.StopAsync()).IsFinalized, Is.True);
    }

    [Test]
    public async Task ChangedSourceCaseIsRejectedBeforeRecordingAndOldFilesAreUntouched()
    {
        var sourcePath = Path.Combine(directory, "case.cantest.json");
        var bytes = TestCaseSerializer.Serialize(definition);
        await File.WriteAllBytesAsync(sourcePath, bytes);
        var source = new ProtocolCaseSource(sourcePath, TestCaseSerializer.ContentHash(bytes));
        await File.AppendAllTextAsync(sourcePath, " ");
        var error = Assert.ThrowsAsync<InvalidDataException>(async () =>
            await coordinator.StartAsync(Request() with { SourceCase = source }));
        Assert.That(error!.Message, Is.EqualTo("TEST_SOURCE_CASE_CHANGED"));
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
        Assert.That(Directory.Exists(Path.Combine(directory, "result")), Is.False);
        Assert.That((await File.ReadAllTextAsync(sourcePath)).EndsWith(' '), Is.True);
    }

    [Test]
    public async Task ClosingDuringPreparationWaitsForRollbackAndNeverStartsRecording()
    {
        using var files = new BlockingCreateFiles();
        await coordinator.DisposeAsync(); coordinator = new(Workspace, time, files);
        var starting = coordinator.StartAsync(Request());
        Task? closing = null;
        try
        {
            await files.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            closing = coordinator.DisposeAsync().AsTask();
            Assert.That(closing.IsCompleted, Is.False);
            Assert.That(Workspace.RecordingSnapshot, Is.Null);
        }
        finally { files.Release.Set(); }
        Assert.CatchAsync<OperationCanceledException>(async () => await starting);
        await closing!;
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
        Assert.That(Workspace.ActiveSession!.GetSnapshot().Channels.All(c => c.State == CanChannelState.Running), Is.True);
    }

    [Test]
    public async Task RecordingStartFailureRollsBackAndDoesNotStopChannels()
    {
        Assert.ThrowsAsync<IOException>(async () => await coordinator.StartAsync(Request() with
        { RecordingOptions = Options(Path.Combine("missing-directory", "evidence.asc")) }));
        Assert.That(Workspace.RecordingSnapshot?.IsRecording, Is.Not.True);
        Assert.That(Workspace.ActiveSession!.GetSnapshot().Channels.All(c => c.State == CanChannelState.Running), Is.True);
        await using var reader = await ProtocolRunResultReader.OpenAsync(Path.Combine(directory, "result"));
        Assert.That(reader.IsFinalized, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task LossOrDeviceTimeResetEndsWithUnknownPendingResults(bool resetTime)
    {
        var rule = definition.Rules.Single() with { AssertionMode = TestAssertionMode.ContinuousHold,
            ContinuousMilliseconds = TestOperand.Numeric(20) };
        var run = await coordinator.StartAsync(Request() with { Definition = definition with { Rules = [rule] } });
        scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 5), Frame(110, 1, 5)]);
        await WaitUntil(() => run.GetSnapshot().Execution?.AcceptedRecords == 2);
        scenario.EnqueueReceiveBatch(0, [Frame(resetTime ? 109ul : 115ul, 1, 5)], knownDeviceDrops: resetTime ? 0 : 1);
        var stored = await run.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(stored.IsFinalized, Is.True, stored.StorageErrorCode);
        Assert.That(stored.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(stored.Summary.Rules.Single().Indeterminate, Is.EqualTo(1));
        Assert.That(stored.Summary.Rules.Single().Passed, Is.Zero);
        if (!resetTime) Assert.That(stored.Summary.Online!.EvidenceComplete, Is.False);
        Assert.That(Workspace.ActiveSession!.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SlowResultDiskDoesNotBlockStopAndOverflowIsNotSilentlyIgnored(bool overflow)
    {
        var files = new ControlledFiles();
        await coordinator.DisposeAsync(); coordinator = new(Workspace, time, files);
        var run = await coordinator.StartAsync(Request() with { SubscriptionCapacity = overflow ? 2 : 8 });
        try
        {
            scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 5), Frame(110, 1, 5), Frame(120, 0, 5)]);
            await files.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var count = overflow ? 32 : 2;
            scenario.EnqueueReceiveBatch(0, Enumerable.Range(0, count).Select(i => Frame((ulong)(130 + i), (byte)(i % 2), 5)));
            await WaitUntil(() => Workspace.ActiveSession!.LastAssignedSequence == 3 + count);
            if (overflow)
            {
                await WaitUntil(() => run.GetSnapshot().RejectedFrames > 0);
                run.RequestStop();
            }
            else
            {
                await WaitUntil(() => run.GetSnapshot().LastReceivedSequence == 5);
                run.RequestStop();
            }
            Assert.That(run.Completion.IsCompleted, Is.False);
        }
        finally { files.Release.TrySetResult(); }
        var stored = await run.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(stored.IsFinalized, Is.True, stored.StorageErrorCode);
        Assert.That(stored.Summary.EndReason, Is.EqualTo(overflow ? ProtocolRunEndReason.InputRejected : ProtocolRunEndReason.Canceled));
        if (overflow)
        {
            Assert.That(run.GetSnapshot().RejectedFrames, Is.GreaterThan(0));
            Assert.That(stored.Summary.Online!.EndCode, Is.EqualTo("ONLINE_SOURCE_INCOMPLETE"));
        }
        else
        {
            Assert.That(run.GetSnapshot().Execution!.AcceptedRecords, Is.EqualTo(5));
            Assert.That(stored.Summary.Online!.LastEvaluatedSequence, Is.EqualTo(5));
        }
    }

    [Test]
    public async Task ResultWriteFailureIsNotInventedAsABmsViolationAndReleasesOwnRecording()
    {
        var files = new ControlledFiles(fail: true);
        files.Release.TrySetResult();
        await coordinator.DisposeAsync(); coordinator = new(Workspace, time, files);
        var run = await coordinator.StartAsync(Request());
        scenario.EnqueueReceiveBatch(0, [Frame(100, 0, 5), Frame(110, 1, 5), Frame(120, 0, 5)]);
        var stored = await run.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(stored.IsFinalized, Is.False);
        Assert.That(stored.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(stored.Summary.Rules.Single().Violations, Is.Zero);
        Assert.That(stored.StorageErrorCode, Is.EqualTo("RESULT_STORAGE_FAILED"));
        Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.False);
        Assert.That(Workspace.ActiveSession!.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
        await using var reader = await ProtocolRunResultReader.OpenAsync(stored.DirectoryPath);
        Assert.That(reader.IsFinalized, Is.False);
        Assert.That(reader.AssertionCount, Is.Zero);
    }

    [Test]
    public async Task ExistingSessionFramesAreNotClaimedByAnEmptyNewTest()
    {
        scenario.EnqueueReceiveBatch(0, [Frame(100, 1, 5)]);
        await WaitUntil(() => Workspace.ActiveSession!.LastAssignedSequence == 1);
        var run = await coordinator.StartAsync(Request());
        var stored = await run.StopAsync();
        Assert.That(stored.IsFinalized, Is.True);
        Assert.That(stored.Summary.Online!.StartExclusiveSequence, Is.EqualTo(1));
        Assert.That(stored.Summary.Online.StopInclusiveSequence, Is.EqualTo(1));
        Assert.That(stored.Summary.Online.LastEvaluatedSequence, Is.Zero);
        Assert.That(stored.Summary.Online.EvidenceComplete, Is.True);
        Assert.That(stored.Summary.Rules.Single().TriggerCount, Is.Zero);
    }

    [Test]
    public async Task ReplacedManualRecordingIsNeverStoppedByTheOldTest()
    {
        Assert.That((await Workspace.StartRecordingAsync(Options("manual.asc"))).Succeeded, Is.True);
        var old = Workspace.RecordingSnapshot!.RecordingId;
        var run = await coordinator.StartAsync(Request());
        await Workspace.StopRecordingAsync(old);
        Assert.That((await Workspace.StartRecordingAsync(Options("replacement.asc"))).Succeeded, Is.True);
        var replacement = Workspace.RecordingSnapshot!.RecordingId;
        var stored = await run.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(stored.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(stored.Summary.Online!.EvidenceComplete, Is.False);
        Assert.That(Workspace.RecordingSnapshot.RecordingId, Is.EqualTo(replacement));
        Assert.That(Workspace.RecordingSnapshot.IsRecording, Is.True);
    }

    private OnlineProtocolTestRequest Request(string name = "result") => new(definition, dbcPath,
        Path.Combine(directory, name), Workspace.ActiveSession!.SessionId, 0) { RecordingOptions = Options(name + ".asc") };
    private OnlineAscRecordingOptions Options(string name) => new(Path.Combine(directory, name), MinimumFreeBytes: 0);
    private static CanDeviceFrame Frame(ulong raw, byte a, byte b) =>
        CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [a, b], raw);

    private static async Task WaitUntil(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!predicate()) await Task.Delay(5, timeout.Token);
    }

    private static async Task VerifyEvidence(ProtocolRunSummary summary)
    {
        Assert.That(summary.InputFiles, Has.Count.GreaterThanOrEqualTo(2));
        foreach (var file in summary.InputFiles)
        {
            await using var stream = new FileStream(file.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bytes = new byte[checked((int)file.ByteLength!.Value)];
            await stream.ReadExactlyAsync(bytes);
            Assert.That(TestCaseSerializer.ContentHash(bytes), Is.EqualTo(file.ContentHash));
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public void Advance(TimeSpan amount) => Interlocked.Add(ref ticks, amount.Ticks);
    }

    private sealed class ControlledFiles(bool fail = false) : IProtocolResultFileFactory
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Stream CreateNew(string path) => path.EndsWith("assertions.jsonl", StringComparison.Ordinal)
            ? new ControlledStream(path, this, fail)
            : new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
    }

    private sealed class BlockingCreateFiles : IProtocolResultFileFactory, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public Stream CreateNew(string path)
        {
            Entered.TrySetResult();
            if (!Release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        }
        public void Dispose() => Release.Dispose();
    }

    private sealed class ControlledStream(string path, ControlledFiles owner, bool fail)
        : FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read)
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            owner.Entered.TrySetResult();
            await owner.Release.Task.WaitAsync(token);
            if (fail) throw new IOException("Synthetic disk failure");
            await base.WriteAsync(buffer, token);
        }
    }
}
