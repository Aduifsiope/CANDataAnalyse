using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class BmsInjectionOnlineRunTests
{
    [Test]
    public async Task ContinuousHoldReopensWithTheClosingObservationAndItsSupportingFrame()
    {
        var item = request.Definition.InjectionSuite!.Tests[0];
        var check = item.Responses.Single() with { RequireContinuousHold = true };
        var definition = request.Definition with
        {
            InjectionSuite = request.Definition.InjectionSuite with { Tests = [item with { Responses = [check] }] }
        };
        scenario.SendSubmitted = (send, _) => scenario.EnqueueReceiveBatch(0,
        [
            CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId,
                CanFrameFormat.Extended, send.Frame.Data.ToArray()).WithDeviceTimestamp(0),
            CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [5]).WithDeviceTimestamp(0),
            CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [5]).WithDeviceTimestamp(80),
            CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [0]).WithDeviceTimestamp(101)
        ]);
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request with { Definition = definition })
            .WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        var result = reopened.Items.Single().Execution.Responses.Single();
        Assert.That(result.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(result.Code, Is.EqualTo("INJECTION_HOLD_COMPLETED"));
        Assert.That(result.ObservationSeconds, Is.EqualTo(0.1m));
        Assert.That(result.Target!.Seconds, Is.EqualTo(0.08m));
        Assert.That(reopened.Presentation!.Definition.InjectionSuite!.Tests.Single().Responses.Single().RequireContinuousHold, Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ParallelChecksObserveDuringLaterSendsAndReopenWithTheirOwnAnchors(bool shareAnchor)
    {
        var item = request.Definition.InjectionSuite!.Tests[0];
        var first = item.Steps[0];
        var second = first with { Id = Guid.NewGuid(), ParameterId = 0x0102 };
        var check = item.Responses.Single();
        var other = check with { Id = Guid.NewGuid(), TriggerStepId = shareAnchor ? first.Id : second.Id,
            Target = check.Target with { Value = TestOperand.Numeric(15) }, ResponseMilliseconds = TestOperand.Numeric(60) };
        item = item with { Steps = [first, second], Responses = [check, other] };
        var definition = request.Definition with { InjectionSuite = request.Definition.InjectionSuite with { Tests = [item] } };
        var sends = 0;
        scenario.SendSubmitted = (send, _) =>
        {
            var count = Interlocked.Increment(ref sends);
            var bytes = send.Frame.Data.ToArray();
            var reply = CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes);
            if (count == 1) scenario.EnqueueReceiveBatch(0, [reply.WithDeviceTimestamp(0)]);
            else scenario.EnqueueReceiveBatch(0, [reply.WithDeviceTimestamp(20),
                CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [5]).WithDeviceTimestamp(25),
                CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [6]).WithDeviceTimestamp(40)]);
        };
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request with { Definition = definition }).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(sends, Is.EqualTo(2));
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        var checks = reopened.Items.Single().Execution.Responses;
        Assert.That(checks.Select(check => check.ResponseId), Is.EqualTo(new[] { check.Id, other.Id }));
        Assert.That(checks.Select(check => check.State), Is.All.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(checks.Select(check => check.DeadlineSeconds), Is.EqualTo(new[] { 0.1m, shareAnchor ? 0.06m : 0.08m }));
        Assert.That(checks.Select(check => check.Target!.Frame.Frame.Data.Single()), Is.EqualTo(new byte[] { 5, 6 }));
        Assert.That(checks[1].ConfirmationEvidence!.SessionSequence == checks[0].ConfirmationEvidence!.SessionSequence, Is.EqualTo(shareAnchor));
        using var identity = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(run.DirectoryPath, "injection-run.json")));
        var database = new CanDataAnalyse.Core.Dbc.CustomDbcParser().ParseFile(request.DbcPath).Database;
        var report = BmsInjectionReportData.Create(reopened.Presentation!.OriginalDefinition, reopened.Presentation.Definition,
            database, identity.RootElement, reopened, CancellationToken.None);
        var responseTable = report.Tables.Single(table => table.Name == "业务响应");
        var idColumn = Array.IndexOf(responseTable.Columns, "检查 ID");
        Assert.That(responseTable.Rows.Select(row => row.Cells[idColumn]), Is.EqualTo(new[] { check.Id, other.Id }));
        var evidenceTable = report.Tables.Single(table => table.Name == "关键原帧");
        var related = Array.IndexOf(evidenceTable.Columns, "检查 ID");
        Assert.That(evidenceTable.Rows.Where(row => Equals(row.Cells[1], "业务采样")).Select(row => row.Cells[related]),
            Is.EqualTo(new[] { check.Id, other.Id }));
    }

    [Test]
    public async Task InsufficientDataDoesNotEraseAnotherChecksViolation()
    {
        await File.AppendAllTextAsync(request.DbcPath, "BO_ 258 Missing: 1 ECU\n SG_ MissingFault : 0|8@1+ (2,3) [0|513] \"V\" ECU\n");
        var hash = TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(request.DbcPath));
        var item = request.Definition.InjectionSuite!.Tests[0];
        var check = item.Responses.Single();
        var missing = check with { Id = Guid.NewGuid(), Target = check.Target with
            { Signal = new(258, CanFrameFormat.Standard, null, "Missing", "MissingFault", "V") } };
        item = item with { Responses = [missing, check] };
        var definition = request.Definition with { Dbc = request.Definition.Dbc! with { Sha256 = hash },
            InjectionSuite = request.Definition.InjectionSuite with { Tests = [item] } };
        scenario.SendSubmitted = (send, _) => scenario.EnqueueReceiveBatch(0,
        [
            CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, send.Frame.Data.ToArray()).WithDeviceTimestamp(0),
            CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [0]).WithDeviceTimestamp(1),
            CanDeviceFrame.CreateClassicDataFrame(257, CanFrameFormat.Standard, [0]).WithDeviceTimestamp(101)
        ]);
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request with { Definition = definition }).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        var execution = (await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath)).Items.Single().Execution;
        Assert.That(execution.Responses.Select(check => check.State),
            Is.EqualTo(new[] { BmsInjectionResponseState.Indeterminate, BmsInjectionResponseState.Violation }));
        Assert.That(execution.BusinessState, Is.EqualTo(BmsInjectionResponseState.Violation));
        Assert.That(execution.DecisiveResponse!.ResponseId, Is.EqualTo(check.Id));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ClearAllRunsAsOneCommandAndItsWireEvidenceReopens(bool reject)
    {
        var first = request.Definition.InjectionSuite!.Tests[0];
        var clear = new TestInjectionStep { ParameterId = 0xFFFF, Operation = TestInjectionOperation.Cancel };
        var definition = request.Definition with { InjectionSuite = request.Definition.InjectionSuite with
            { Tests = [first with { Preparation = [clear] }] } };
        var reply = scenario.SendSubmitted!;
        scenario.SendSubmitted = (send, clock) =>
        {
            if (reject && send.Frame.Data[0] == 255 && send.Frame.Data[1] == 255)
            {
                var bytes = send.Frame.Data.ToArray(); bytes[6] = 4;
                scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId,
                    CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
            }
            else reply(send, clock);
        };
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request with { Definition = definition });
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        Assert.That(run.Execution.End, Is.EqualTo(reject ? BmsInjectionSuiteEnd.CommunicationFailed : BmsInjectionSuiteEnd.Completed));
        Assert.That(scenario.SendCallCount, Is.EqualTo(reject ? 1 : 2));
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        var execution = reopened.Items.Single().Execution.Steps[0].Execution;
        Assert.That(execution.Request!.Frame.Data, Is.EqualTo(new byte[] { 255, 255, 0, 0, 0, 0, 1, 0 }));
        Assert.That(execution.InjectionConfirmed, Is.EqualTo(!reject));
    }

    private string root = null!;
    private OnlineCanCompositionRoot composition = null!;
    private VirtualDeviceScenario scenario = null!;
    private BmsInjectionRunRequest request = null!;
    private OnlineCanWorkspaceService Workspace => composition.Workspace;

    [SetUp]
    public async Task SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), "m26-online-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbc = Path.Combine(root, "input.dbc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Status: 1 ECU\n SG_ Fault : 0|8@1+ (2,3) [0|513] \"V\" ECU\n");
        var hash = TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc));
        var caps = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal }, CanBitrateCapabilities.Fixed([500_000]),
            CanDeviceTimestampCapability.CreateCounter(true, false, 1, 1000, 32,
                CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen));
        scenario = new("m26-persistence", caps);
        composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], clock: scenario.Clock);
        Assert.That((await Workspace.ConnectAsync((await Workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        Assert.That((await Workspace.ConfigureAndStartChannelAsync(new(0, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal))).Succeeded, Is.True);
        TestInjectionDefinition Item(string name)
        {
            var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
            return new() { Name = name, Steps = [step], Response = new() { TriggerStepId = step.Id,
                Target = new() { Signal = new(256, CanFrameFormat.Standard, null, "Status", "Fault", "V"), Value = TestOperand.Numeric(13) },
                ResponseMilliseconds = TestOperand.Numeric(100) } };
        }
        var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Live result persistence", Dbc = new("input.dbc", hash),
            InjectionSuite = new() { Tests = [Item("first"), Item("second")] } };
        request = new(definition, dbc, Path.Combine(root, "result"), Workspace.ActiveSession!.SessionId, 0)
        { RecordingOptions = new(Path.Combine(root, "evidence.asc"), MinimumFreeBytes: 0) };
        scenario.SendSubmitted = (send, _) =>
        {
            var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
            scenario.EnqueueReceiveBatch(0,
            [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [5]).WithDeviceTimestamp(0),
                CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
        };
    }

    [TearDown]
    public async Task TearDown()
    {
        await composition.DisposeAsync();
        Directory.Delete(root, true);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RealPipelinePersistsTwoItemsAndReopensPhysicalEvidence(bool manual)
    {
        if (manual) Assert.That((await Workspace.StartRecordingAsync(new(Path.Combine(root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(run.Execution.Tests.Count, Is.EqualTo(2));
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        Assert.That(reopened.Completion!.EvidenceComplete, Is.True);
        Assert.That(reopened.Items.Select(i => i.Ordinal), Is.EqualTo(new[] { 1, 2 }));
        Assert.That(reopened.Items.Select(i => i.ItemRunId).Distinct().Count(), Is.EqualTo(2));
        Assert.That(reopened.Items.All(i => i.RunId == run.RunId), Is.True);
        Assert.That(reopened.Items.All(i => i.Execution.Response!.Target!.NumericValue == 13), Is.True);
        Assert.That(reopened.Items[0].Execution.Steps[0].Execution.Request!.Frame.Data,
            Is.EqualTo(new byte[] { 1, 1, 0xD0, 7, 0, 0, 0, 0 }));
        Assert.That(reopened.Items[1].Execution.Steps[0].Execution.Request!.Sequence, Is.EqualTo(1));
        Assert.That(reopened.Items[0].Execution.Response!.Target!.Frame.Frame.Data, Is.EqualTo(new byte[] { 5 }));
        Assert.That(reopened.Items[0].Execution.Response!.ObservedBeforeConfirmation, Is.True);
        Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.EqualTo(manual));
        Assert.That(scenario.SendCallCount, Is.EqualTo(2));
        Assert.That(File.Exists(Path.Combine(run.DirectoryPath, "injection-writer.lock")), Is.False);
    }

    [Test]
    public async Task PreparationWaitsForTheNextPeriodicStateBeforeSendingTheFormalStep()
    {
        var first = request.Definition.InjectionSuite!.Tests[0];
        var condition = first.Response!.Target with { Value = TestOperand.Numeric(3) };
        var prep = first.Steps[0] with { Id = Guid.NewGuid(), ParameterId = 0x0301, Value = new() { RawBytes = new byte[] { 1, 0, 0, 0 } } };
        var item = first with { Preparation = [prep], PreparationConditions = [condition] };
        var definition = request.Definition with { InjectionSuite = request.Definition.InjectionSuite with { Tests = [item] } };
        var firstReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sends = 0;
        scenario.SendSubmitted = (send, _) =>
        {
            var count = Interlocked.Increment(ref sends);
            var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
            if (count > 1) scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [5]).WithDeviceTimestamp(101)]);
            scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes)
                .WithDeviceTimestamp(count == 1 ? 0ul : 101ul)]);
            if (count == 1) firstReply.TrySetResult();
        };
        var pending = BmsInjectionOnlineRunService.RunAsync(Workspace, request with { Definition = definition });
        await firstReply.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(100);
        Assert.That(scenario.SendCallCount, Is.EqualTo(1), "Do not send formal injection before the preparation status arrives.");
        scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [0]).WithDeviceTimestamp(100)]);
        var run = await pending.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed), run.Execution.Tests.FirstOrDefault()?.Code);
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        Assert.That(scenario.SendCallCount, Is.EqualTo(2));
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        var check = reopened.Items.Single().Execution.PreparationChecks.Single();
        Assert.That(check.State, Is.EqualTo(BmsInjectionPreparationState.Passed));
        Assert.That(check.Sample!.NumericValue, Is.EqualTo(3m));
        Assert.That(check.Sample.RawValue, Is.Zero);
        Assert.That(check.Condition.Value.Number, Is.EqualTo(3));
    }

    [Test]
    public async Task LegacyHistoryIsReadWithoutRewritingItsVerifiedBytes()
    {
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request).WaitAsync(TimeSpan.FromSeconds(8));
        string FilePath(string name) => Path.Combine(run.DirectoryPath, name);
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(FilePath("injection-run.json")))!.AsObject();
        var completion = JsonNode.Parse(await File.ReadAllTextAsync(FilePath("injection-completion.json")))!.AsObject();
        foreach (var (name, key) in new[] { ("case.original.json", "OriginalSnapshotHash"), ("case.snapshot.json", "ExecutionSnapshotHash") })
        {
            var snapshot = JsonNode.Parse(await File.ReadAllTextAsync(FilePath(name)))!.AsObject();
            snapshot["FormatVersion"] = 2;
            foreach (var test in snapshot["InjectionSuite"]!["Tests"]!.AsArray().Select(test => test!.AsObject()))
            {
                var response = test["Responses"]![0]!.DeepClone().AsObject();
                response.Remove("Id");
                test.Remove("Responses"); test["Response"] = response;
            }
            var bytes = Encoding.UTF8.GetBytes(snapshot.ToJsonString());
            await File.WriteAllBytesAsync(FilePath(name), bytes);
            manifest[key] = TestCaseSerializer.ContentHash(bytes);
            Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(bytes));
        }
        var journal = (await File.ReadAllLinesAsync(FilePath("injection-items.jsonl"))).Select(line =>
        {
            var row = JsonNode.Parse(line)!.AsObject();
            var item = row["Execution"]!.AsObject();
            var response = item["Responses"]![0]!.DeepClone().AsObject();
            response.Remove("ResponseId");
            item.Remove("Responses"); item["Response"] = response;
            return row.ToJsonString();
        });
        var oldJournal = Encoding.UTF8.GetBytes(string.Join("\n", journal) + "\n");
        await File.WriteAllBytesAsync(FilePath("injection-items.jsonl"), oldJournal);
        completion["ItemsHash"] = TestCaseSerializer.ContentHash(oldJournal);
        completion["ExecutionSnapshotHash"] = manifest["ExecutionSnapshotHash"]!.DeepClone();
        await File.WriteAllTextAsync(FilePath("injection-run.json"), manifest.ToJsonString());
        await File.WriteAllTextAsync(FilePath("injection-completion.json"), completion.ToJsonString());
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        var result = reopened.Items[0].Execution.Responses.Single();
        Assert.That(result.ResponseId, Is.EqualTo(reopened.Presentation!.Definition.InjectionSuite!.Tests[0].Responses.Single().Id));
        Assert.That(result.Target!.NumericValue, Is.EqualTo(13m));
        Assert.That(await File.ReadAllBytesAsync(FilePath("injection-items.jsonl")), Is.EqualTo(oldJournal));
    }

    [Test]
    public async Task ItemWriteFailureStopsBeforeTheSecondSendAndKeepsTheActualResultInMemory()
    {
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request, files: new FailItemWrites()).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.PersistenceFailed));
        Assert.That(run.Execution.Tests.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(run.IsFinalized, Is.False);
        Assert.That(scenario.SendCallCount, Is.EqualTo(1));
        Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.False);
        Assert.That(File.Exists(Path.Combine(run.DirectoryPath, "injection-completion.json")), Is.False);
    }

    [Test]
    public async Task ThePreviousItemIsDurablySavedBeforeTheNextSend()
    {
        var reply = scenario.SendSubmitted!;
        var count = 0;
        scenario.SendSubmitted = (send, time) =>
        {
            if (Interlocked.Increment(ref count) == 2)
                Assert.That(File.ReadAllLines(Path.Combine(request.ResultDirectory, "injection-items.jsonl")).Length, Is.EqualTo(1));
            reply(send, time);
        };
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        Assert.That(count, Is.EqualTo(2));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StopWhileSavingKeepsTheCompletedItemAndPreventsTheNextSend(bool globalStop)
    {
        using var stop = new CancellationTokenSource();
        var files = new PausingFiles();
        var pending = BmsInjectionOnlineRunService.RunAsync(Workspace, request, stop.Token, files);
        await files.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            if (globalStop) { await Workspace.StopAllSendingAsync(); Workspace.UnlockChannel(0); }
            else stop.Cancel();
            Assert.That(pending.IsCompleted, Is.False, "Stop must not cancel already acquired result persistence.");
        }
        finally { files.Continue.TrySetResult(); }
        var run = await pending.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.Execution.Tests.Count, Is.EqualTo(1));
        Assert.That(run.Execution.Tests[0].Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(run.Execution.End, Is.EqualTo(globalStop ? BmsInjectionSuiteEnd.ObservationFailed : BmsInjectionSuiteEnd.Canceled));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        Assert.That(reopened.Items.Count, Is.EqualTo(1));
        Assert.That(scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ACompletionWriteFailureCannotDiscardTheTwoSavedItems()
    {
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request, files: new FailCompletionFiles()).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.Execution.Tests.Count, Is.EqualTo(2));
        Assert.That(run.IsFinalized, Is.False);
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        Assert.That(reopened.Items.Count, Is.EqualTo(2));
        Assert.That(reopened.Completion, Is.Null);
        Assert.That(scenario.SendCallCount, Is.EqualTo(2));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StopAfterSuccessfulReplyPreservesConfirmationWhileWaitingForSdkCleanup(bool sdkFailure)
    {
        if (sdkFailure) scenario.SetSendResult(0, CanDataAnalyse.Devices.Errors.CanOperationResult.Failure(
            CanDataAnalyse.Devices.Errors.CanDeviceErrorCode.SendFailed));
        using var stop = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var reply = scenario.SendSubmitted!;
        scenario.SendSubmitted = (send, time) =>
        {
            reply(send, time);
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        };
        var progress = new BmsInjectionSuiteProgressState();
        var pending = BmsInjectionOnlineRunService.RunAsync(Workspace, request, stop.Token, progress: progress);
        try
        {
            await UntilAsync(() => Workspace.ActiveSession!.GetSnapshot().TotalReceivedFrames == 2);
            await Workspace.ActiveSession!.FlushIngressAsync(CancellationToken.None);
            await UntilAsync(() => progress.Latest?.Response?.ConfirmationSeconds is not null);
            stop.Cancel();
            await Task.Delay(30);
            Assert.That(pending.IsCompleted, Is.False, "Stopping must wait for the outstanding SDK call.");
        }
        finally { release.Set(); }
        var run = await pending.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Canceled));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        var item = run.Execution.Tests.Single();
        Assert.That(item.Steps.Single().Execution.Reply?.Succeeded, Is.True);
        Assert.That(item.Steps.Single().Execution.InjectionConfirmed, Is.True);
        Assert.That(item.Steps.Single().Execution.SendResult?.Succeeded, Is.EqualTo(!sdkFailure));
        Assert.That(item.Response!.ConfirmationSeconds, Is.Not.Null);
        Assert.That(item.Response.ConfirmationEvidence, Is.Not.Null);
        Assert.That(item.Response.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        Assert.That(reopened.Items.Single().Execution.Response!.ConfirmationSeconds, Is.EqualTo(item.Response.ConfirmationSeconds));
        Assert.That(reopened.Items.Single().Execution.Steps.Single().Execution.SendResult, Is.EqualTo(item.Steps.Single().Execution.SendResult));
        Assert.That(scenario.SendCallCount, Is.EqualTo(1), "No next step or automatic cancellation may be sent.");
    }

    [TestCase(BmsInjectionResponseState.Pending, true)]
    [TestCase(BmsInjectionResponseState.Pending, false)]
    [TestCase(BmsInjectionResponseState.Passed, true)]
    [TestCase(BmsInjectionResponseState.Violation, true)]
    public async Task FramesCapturedAfterStopCannotCreateOrReplaceTheBusinessVerdict(BmsInjectionResponseState beforeStop, bool matchesAfterStop)
    {
        using var stop = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        scenario.SendSubmitted = (send, _) =>
        {
            var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
            scenario.EnqueueReceiveBatch(0,
                [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [beforeStop == BmsInjectionResponseState.Passed ? (byte)5 : (byte)0]).WithDeviceTimestamp(0),
                 CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        };
        var progress = new BmsInjectionSuiteProgressState();
        var pending = BmsInjectionOnlineRunService.RunAsync(Workspace, request, stop.Token, progress: progress);
        BmsInjectionResponseSnapshot? established = null;
        try
        {
            await UntilAsync(() => progress.Latest?.Response?.ConfirmationSeconds is not null);
            if (beforeStop == BmsInjectionResponseState.Violation)
                scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(0x200, CanFrameFormat.Standard, [0]).WithDeviceTimestamp(101)]);
            await UntilAsync(() => progress.Latest?.Response?.State == beforeStop);
            established = progress.Latest!.Response!;
            stop.Cancel();
            scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [matchesAfterStop ? (byte)5 : (byte)0])
                .WithDeviceTimestamp(beforeStop == BmsInjectionResponseState.Violation ? 102ul : matchesAfterStop ? 1ul : 101ul)]);
            await UntilAsync(() => Workspace.ActiveSession!.GetSnapshot().TotalReceivedFrames >= (beforeStop == BmsInjectionResponseState.Violation ? 4 : 3));
            await Workspace.ActiveSession!.FlushIngressAsync(CancellationToken.None);
            await Task.Delay(40);
            Assert.That(pending.IsCompleted, Is.False, "SDK cleanup must still complete before resources are released.");
        }
        finally { release.Set(); }
        var run = await pending.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Canceled));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        var observed = run.Execution.Tests.Single().Response!;
        Assert.That(observed.State, Is.EqualTo(beforeStop == BmsInjectionResponseState.Pending ? BmsInjectionResponseState.Indeterminate : beforeStop));
        Assert.That(observed.ContextError, Is.EqualTo("INJECTION_SUITE_STOPPED"));
        Assert.That(observed.ConfirmationSeconds, Is.EqualTo(established!.ConfirmationSeconds));
        Assert.That(observed.Target?.Frame.SessionSequence, Is.EqualTo(established.Target?.Frame.SessionSequence));
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        Assert.That(reopened.Items.Single().Execution.Response!.State, Is.EqualTo(observed.State));
        Assert.That(reopened.Items.Single().Execution.Response!.ContextError, Is.EqualTo(observed.ContextError));
        Assert.That(scenario.SendCallCount, Is.EqualTo(1));
    }

    [TestCase("case.original.json", false)]
    [TestCase("case.original.json", true)]
    [TestCase("case.source.json", false)]
    [TestCase("case.source.json", true)]
    public async Task ReopenVerifiesOriginalAndSourceCopies(string name, bool remove)
    {
        var source = Path.Combine(root, "source.cantest.json");
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(
            JsonNode.Parse(TestCaseSerializer.Serialize(request.Definition))!.ToJsonString(new() { WriteIndented = true }) + "\r\n")).ToArray();
        await File.WriteAllBytesAsync(source, bytes);
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request with
            { SourceCase = new(source, TestCaseSerializer.ContentHash(bytes)) }).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        File.Delete(source);
        Assert.That((await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath)).Completion, Is.Not.Null,
            "Reopening must use saved copies, not require the external source to still exist.");
        var saved = Path.Combine(run.DirectoryPath, name);
        if (remove) File.Delete(saved); else await File.AppendAllTextAsync(saved, " ");
        Assert.ThrowsAsync<InvalidDataException>(async () => await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath));
    }

    private static async Task UntilAsync(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (!ready())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException();
            await Task.Delay(5);
        }
    }

    [Test]
    public async Task ReopenRejectsModifiedJournalBytes()
    {
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request).WaitAsync(TimeSpan.FromSeconds(8));
        await File.AppendAllTextAsync(Path.Combine(run.DirectoryPath, "injection-items.jsonl"), " ");
        Assert.ThrowsAsync<InvalidDataException>(async () => await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath));
    }

    [Test]
    public async Task PartialLastLineIsNotInventedAsACompletedItem()
    {
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request).WaitAsync(TimeSpan.FromSeconds(8));
        File.Delete(Path.Combine(run.DirectoryPath, "injection-completion.json"));
        await File.AppendAllTextAsync(Path.Combine(run.DirectoryPath, "injection-items.jsonl"), "{\"RunId\":");
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        Assert.That(reopened.Items.Count, Is.EqualTo(2));
        Assert.That(reopened.Completion, Is.Null);
    }

    [TestCase("step")]
    [TestCase("response-test")]
    [TestCase("response-trigger")]
    public async Task PartialReopenRejectsForeignNestedIdentities(string field)
    {
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request).WaitAsync(TimeSpan.FromSeconds(8));
        File.Delete(Path.Combine(run.DirectoryPath, "injection-completion.json"));
        var path = Path.Combine(run.DirectoryPath, "injection-items.jsonl");
        var rows = await File.ReadAllLinesAsync(path);
        var item = JsonNode.Parse(rows[0])!;
        var execution = item["Execution"]!;
        if (field == "step") execution["Steps"]![0]!["StepId"] = Guid.NewGuid();
        else execution["Responses"]![0]![field == "response-test" ? "TestId" : "TriggerStepId"] = Guid.NewGuid();
        rows[0] = item.ToJsonString();
        await File.WriteAllLinesAsync(path, rows);
        Assert.ThrowsAsync<InvalidDataException>(async () => await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath));
    }

    [Test]
    public async Task ItemRunIdentitiesAreAssignedBeforeAnyHardwareSubmission()
    {
        var reply = scenario.SendSubmitted!;
        Guid[]? assigned = null;
        scenario.SendSubmitted = (send, time) =>
        {
            using var metadata = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(request.ResultDirectory, "injection-run.json")));
            if (metadata.RootElement.TryGetProperty("ItemRunIds", out var ids)) assigned = ids.EnumerateArray().Select(x => x.GetGuid()).ToArray();
            reply(send, time);
        };
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(assigned, Is.Not.Null, "Item run identities must exist at the first SDK boundary, not be invented when saving.");
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        Assert.That(reopened.Items.Select(x => x.ItemRunId), Is.EqualTo(assigned));
    }

    [Test]
    public async Task ReopenRejectsChangedRecordingEvidence()
    {
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request).WaitAsync(TimeSpan.FromSeconds(8));
        var saved = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        var path = saved.Completion!.EvidenceFiles.First(f => f.FilePath.EndsWith(".asc", StringComparison.OrdinalIgnoreCase)).FilePath;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            await stream.WriteAsync(new byte[] { (byte)'!' });
        Assert.ThrowsAsync<InvalidDataException>(async () => await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath));
    }

    [Test]
    public async Task AppendingManualRecordingDoesNotInvalidateItsSavedPrefix()
    {
        Assert.That((await Workspace.StartRecordingAsync(new(Path.Combine(root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request).WaitAsync(TimeSpan.FromSeconds(8));
        var before = Workspace.RecordingSnapshot!.FrameCount;
        scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [9]).WithDeviceTimestamp(10)]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (Workspace.RecordingSnapshot!.FrameCount <= before) await Task.Delay(1, timeout.Token);
        await Workspace.StopRecordingAsync(Workspace.RecordingSnapshot.RecordingId);
        var saved = await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath);
        Assert.That(saved.Completion!.EvidenceComplete, Is.True);
        Assert.That(saved.Items.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task MultiplePreparationsAndFormalActionsRetainTheirActualOrderAfterAnEarlyPass()
    {
        var item = request.Definition.InjectionSuite!.Tests[0];
        var first = item.Steps[0];
        item = item with { Preparation = [new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } },
                new() { ParameterId = 0x0201, Value = new() { PhysicalValue = 25m } }],
            Steps = [first, new() { ParameterId = 0x0201, Value = new() { PhysicalValue = 60m } }] };
        var definition = request.Definition with { InjectionSuite = request.Definition.InjectionSuite with { Tests = [item] } };
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request with { Definition = definition }).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        var stored = (await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath)).Items.Single().Execution;
        Assert.That(stored.Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(stored.Steps.Select(s => s.IsPreparation), Is.EqualTo(new[] { true, true, false, false }));
        Assert.That(stored.Steps.Select(s => s.Execution.Request!.RawValue), Is.EqualTo(new uint[] { 3600, 250, 2000, 600 }));
        Assert.That(scenario.SendCallCount, Is.EqualTo(4), "Business pass does not skip later explicit actions.");
    }

    [Test]
    public async Task ARejectedPreparationStopsTheSuiteAndReopensTheActualReply()
    {
        var first = request.Definition.InjectionSuite!.Tests[0];
        var definition = request.Definition with { InjectionSuite = request.Definition.InjectionSuite with
        { Tests = [first with { Preparation = [new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } }] },
            request.Definition.InjectionSuite.Tests[1]] } };
        scenario.SendSubmitted = (send, _) =>
        {
            var bytes = send.Frame.Data.ToArray(); bytes[6] = 2;
            scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId,
                CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
        };
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request with { Definition = definition }).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.CommunicationFailed));
        var stored = (await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath)).Items.Single().Execution;
        Assert.That(stored.Steps.Single().Execution.Outcome, Is.EqualTo(BmsInjectionOutcome.Rejected));
        Assert.That(stored.Steps[0].Execution.Reply!.ResultCode, Is.EqualTo(2));
        Assert.That(stored.Steps[0].IsPreparation, Is.True);
        Assert.That(scenario.SendCallCount, Is.EqualTo(1));
    }

    [Test]
    public void HistoricalExternalRequestKeepsItsOriginalWireEvidence()
    {
        var recorded = BmsInjectionRequest.RestoreExternalEvidence(0x0301, 0xAB563412, 42);
        var json = JsonSerializer.SerializeToUtf8Bytes(recorded, BmsInjectionResultJson.Options);
        var restored = JsonSerializer.Deserialize<BmsInjectionRequest>(json, BmsInjectionResultJson.Options)!;
        Assert.That(restored.RawValue, Is.EqualTo(0xAB563412u));
        Assert.That(restored.Frame.Data, Is.EqualTo(new byte[] { 1, 3, 0x12, 0x34, 0x56, 0xAB, 0, 42 }));
        Assert.That(scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task SignedRawAndExplicitCancelActionsReopenWithoutChangingWireBytes()
    {
        var first = request.Definition.InjectionSuite!.Tests[0];
        var item = first with { Steps =
        [first.Steps[0], new() { ParameterId = 0x0201, Value = new() { PhysicalValue = -12.3m } },
            new() { ParameterId = 0x0501, Value = new() { PhysicalValue = -1234m } },
            new() { ParameterId = 0x0301, Value = new() { RawBytes = new byte[] { 1, 0, 0, 0 } } },
            new() { ParameterId = 0x0201, Operation = TestInjectionOperation.Cancel }] };
        var definition = request.Definition with { InjectionSuite = request.Definition.InjectionSuite with { Tests = [item] } };
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request with { Definition = definition }).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        var stored = (await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath)).Items.Single().Execution;
        Assert.That(stored.Steps.Select(s => s.Execution.Request!.RawValue),
            Is.EqualTo(new uint[] { 2000, unchecked((uint)-123), unchecked((uint)-1234), 1, 0 }));
        Assert.That(stored.Steps.Last().Execution.Request!.Operation, Is.EqualTo(BmsInjectionOperation.Cancel));
        for (var i = 0; i < stored.Steps.Count; i++)
        {
            var actual = stored.Steps[i].Execution;
            Assert.That(actual.Request!.Frame.Data, Is.EqualTo(run.Execution.Tests[0].Steps[i].Execution.Request!.Frame.Data));
            Assert.That(actual.Reply!.Request.Frame.Data, Is.EqualTo(actual.Request.Frame.Data));
            Assert.That(actual.Succeeded, Is.True);
        }
        Assert.That(scenario.SendCallCount, Is.EqualTo(5));
    }

    [Test]
    public async Task BusinessViolationStillRunsTheNextItemAndReleasesTheSuiteLease()
    {
        var submitted = 0;
        scenario.SendSubmitted = (send, _) =>
        {
            var first = Interlocked.Increment(ref submitted) == 1;
            var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
            scenario.EnqueueReceiveBatch(0,
            [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [first ? (byte)0 : (byte)5]).WithDeviceTimestamp(first ? 0UL : 101UL),
                CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(first ? 0UL : 101UL)]);
            if (first) scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(257, CanFrameFormat.Standard, [0]).WithDeviceTimestamp(101)]);
        };
        var run = await BmsInjectionOnlineRunService.RunAsync(Workspace, request).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed), JsonSerializer.Serialize(run.Execution, BmsInjectionResultJson.Options));
        Assert.That(run.IsFinalized, Is.True, run.ErrorCode);
        var results = (await BmsInjectionOnlineRunService.OpenAsync(run.DirectoryPath)).Items;
        Assert.That(results.Select(x => x.Execution.Response!.State), Is.EqualTo(new[] { BmsInjectionResponseState.Violation, BmsInjectionResponseState.Passed }));
        scenario.SendSubmitted = null;
        Assert.That((await Workspace.SendOnceAsync(new(0, CanDeviceFrame.CreateClassicDataFrame(0x123, CanFrameFormat.Standard, [0])))).Succeeded, Is.True);
    }

    private sealed class PausingFiles : IProtocolResultFileFactory
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Stream CreateNew(string path) => new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        public Stream OpenAppend(string path) => Path.GetFileName(path) == "injection-items.jsonl"
            ? new PausingJournal(path, this) : new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
    }
    private sealed class PausingJournal(string path, PausingFiles control) : FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read)
    {
        private int written;
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref written) == 1) { control.Entered.TrySetResult(); await control.Continue.Task; }
            await base.WriteAsync(buffer, cancellationToken);
        }
    }
    private sealed class FailCompletionFiles : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path) => Path.GetFileName(path) == ".injection-completion.tmp"
            ? throw new IOException("completion unavailable") : new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
    }

    private sealed class FailItemWrites : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path) => new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        public Stream OpenAppend(string path) => Path.GetFileName(path) == "injection-items.jsonl"
            ? new BrokenJournal(path) : new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
    }
    private sealed class BrokenJournal(string path) : FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read)
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new IOException("item write failed"));
    }
}
