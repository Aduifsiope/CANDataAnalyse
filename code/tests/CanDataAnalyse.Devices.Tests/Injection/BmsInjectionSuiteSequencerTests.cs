using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Time;

namespace CanDataAnalyse.Devices.Tests.Injection;

public sealed class BmsInjectionSuiteSequencerTests
{
    [Test]
    public async Task PreparationAndFormalStepsRunInOrderWithObservationAlreadyActive()
    {
        var item = Item(); var runtime = new Runtime(item);
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(runtime.Calls, Is.EqualTo(new[] { "observe", "send:prep1", "send:prep2", "ready", "arm",
            "send:step1", "confirm", "wait:200", "send:step2", "response", "dispose" }));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(4));
        Assert.That(runtime.PreviousReply, Is.SameAs(result.Tests.Single().Steps[2].Execution.Reply));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AFixedBusinessResultDoesNotSkipLaterExplicitStepsAndCanContinueTheSuite(bool violation)
    {
        var first = Item(); var second = Item();
        var a = new Runtime(first) { Verdict = violation ? BmsInjectionResponseState.Violation : BmsInjectionResponseState.Passed };
        var b = new Runtime(second);
        var result = await Run([first, second], a, b);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(result.Tests.Count, Is.EqualTo(2));
        Assert.That(a.Calls, Does.Contain("send:step2"));
        Assert.That(b.Calls, Does.Contain("send:prep1"));
        Assert.That(result.Tests[0].Response!.State, Is.EqualTo(a.Verdict));
    }

    [TestCase("prep1")]
    [TestCase("prep2")]
    [TestCase("step1")]
    [TestCase("step2")]
    public async Task CommunicationFailureStopsWithoutRetryRestoreOrNextTest(string failing)
    {
        var first = Item(); var second = Item();
        var a = new Runtime(first) { FailStep = failing }; var b = new Runtime(second);
        var result = await Run([first, second], a, b);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.CommunicationFailed));
        Assert.That(result.Tests.Count, Is.EqualTo(1));
        Assert.That(a.Calls.Count(c => c == "send:" + failing), Is.EqualTo(1));
        Assert.That(b.Calls, Is.Empty);
        Assert.That(result.Tests[0].Steps.Last().Execution.Outcome, Is.EqualTo(BmsInjectionOutcome.Rejected));
    }

    [Test]
    public async Task PreparationConditionsMustSucceedBeforeTheFirstFormalSubmission()
    {
        var item = Item(); var runtime = new Runtime(item) { Ready = false };
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.PreparationFailed));
        Assert.That(runtime.Calls, Does.Not.Contain("arm"));
        Assert.That(runtime.Calls, Does.Not.Contain("send:step1"));
    }

    [Test]
    public async Task StopDuringTheIntervalKeepsTheConfirmedStepsButDoesNotRestoreOrStartTheNextItem()
    {
        var item = Item(); var runtime = new Runtime(item); using var stop = new CancellationTokenSource();
        runtime.OnWait = () => stop.Cancel();
        var result = await Run([item, Item()], stop.Token, runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Canceled));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(3));
        Assert.That(runtime.Calls, Does.Not.Contain("send:step2"));
        Assert.That(runtime.Calls.Last(), Is.EqualTo("dispose"));
    }

    [Test]
    public async Task ResponseCanCompleteDuringTheIntervalRatherThanAfterAllInjections()
    {
        var item = Item(); var runtime = new Runtime(item);
        runtime.OnWait = () => runtime.Calls.Add("business-result-fixed");
        await Run([item], runtime);
        Assert.That(runtime.Calls.IndexOf("business-result-fixed"), Is.LessThan(runtime.Calls.IndexOf("send:step2")));
    }

    [Test]
    public async Task UnknownCoverageStopsTheSuiteInsteadOfBeingTreatedAsABusinessViolation()
    {
        var item = Item(); var a = new Runtime(item) { Verdict = BmsInjectionResponseState.Indeterminate };
        var b = new Runtime(Item()); var result = await Run([item, b.Item], a, b);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.ObservationFailed));
        Assert.That(b.Calls, Is.Empty);
    }

    [Test]
    public async Task AContextFaultAfterBusinessSuccessStillStopsTheNextStep()
    {
        var item = Item(); var runtime = new Runtime(item);
        runtime.OnWait = () => runtime.Healthy = false;
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.ObservationFailed));
        Assert.That(runtime.Calls, Does.Not.Contain("send:step2"));
    }

    [Test]
    public async Task CancellationAtTheSuccessfulReplyPreservesTheConfirmedResponseBeforeStopping()
    {
        var item = Item(); var runtime = new Runtime(item); using var stop = new CancellationTokenSource();
        runtime.OnExecute = name => { if (name == "step1") stop.Cancel(); };
        var result = await Run([item, Item()], stop.Token, runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Canceled));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(3));
        Assert.That(result.Tests.Single().Response?.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(runtime.Calls, Does.Contain("confirm"));
        Assert.That(runtime.Calls, Does.Not.Contain("send:step2"));
    }

    [Test]
    public async Task SnapshotFailureStillDisposesTheRuntimeAndStopsTheNextItem()
    {
        var item = Item(); var runtime = new Runtime(item) { ThrowSnapshot = true };
        var next = new Runtime(Item());
        var result = await Run([item, next.Item], runtime, next);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.InternalError));
        Assert.That(runtime.Calls.Last(), Is.EqualTo("dispose"));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(4));
        Assert.That(result.Tests.Single().Response?.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(next.Calls, Is.Empty);
    }

    [Test]
    public async Task CleanupFailurePreservesAuditAndPreventsTheNextItem()
    {
        var item = Item(); var runtime = new Runtime(item) { ThrowDispose = true };
        var next = new Runtime(Item());
        var result = await Run([item, next.Item], runtime, next);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.InternalError));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(4));
        Assert.That(result.Tests.Single().Response?.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(next.Calls, Is.Empty);
    }

    [Test]
    public async Task AFinalContextFaultCannotBeOverwrittenByAPreviouslySuccessfulWait()
    {
        var item = Item(); var runtime = new Runtime(item) { SnapshotContextError = "FINAL_SOURCE_FAULT" };
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.ObservationFailed));
        Assert.That(result.Tests.Single().Response!.ContextError, Is.EqualTo("FINAL_SOURCE_FAULT"));
    }

    [Test]
    public async Task StoppingBeforeStartDoesNotCreateAnObserverOrSend()
    {
        var item = Item(); var runtime = new Runtime(item); using var stop = new CancellationTokenSource();
        stop.Cancel();
        var result = await Run([item], stop.Token, runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Canceled));
        Assert.That(result.Tests, Is.Empty);
        Assert.That(runtime.Calls, Is.Empty);
    }

    [Test]
    public async Task AnItemWithoutAResponseCheckExecutesOnlyItsExplicitActions()
    {
        var original = Item(); var item = original with { Definition = original.Definition with { Response = null } };
        var runtime = new Runtime(item);
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(result.Tests.Single().Response, Is.Null);
        Assert.That(runtime.Calls, Does.Not.Contain("arm"));
        Assert.That(runtime.Calls, Does.Not.Contain("response"));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(4));
    }

    [TestCase(BmsInjectionOutcome.SendFailed)]
    [TestCase(BmsInjectionOutcome.TimedOut)]
    [TestCase(BmsInjectionOutcome.ReservedResult)]
    [TestCase(BmsInjectionOutcome.Busy)]
    [TestCase(BmsInjectionOutcome.ChannelUnavailable)]
    [TestCase(BmsInjectionOutcome.IntegrityLost)]
    [TestCase(BmsInjectionOutcome.InternalError)]
    [TestCase(BmsInjectionOutcome.Canceled)]
    public async Task EveryUnconfirmedOutcomePreservesItsCauseAndStopsTheSuite(BmsInjectionOutcome outcome)
    {
        var item = Item(); var runtime = new Runtime(item) { ForcedOutcome = outcome };
        var next = new Runtime(Item());
        var result = await Run([item, next.Item], runtime, next);
        Assert.That(result.End, Is.EqualTo(outcome == BmsInjectionOutcome.Canceled
            ? BmsInjectionSuiteEnd.Canceled : BmsInjectionSuiteEnd.CommunicationFailed));
        Assert.That(result.Tests.Single().Steps.Single().Execution.Outcome, Is.EqualTo(outcome));
        Assert.That(result.Tests.Single().Code, Is.EqualTo("INJECTION_STEP_" + outcome.ToString().ToUpperInvariant()));
        Assert.That(next.Calls, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ConfirmedWithoutTheActualSubmissionOrReplyCannotAdvance(bool missingReply)
    {
        var item = Item(); var runtime = new Runtime(item) { MissingReply = missingReply, MissingSubmission = !missingReply };
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.CommunicationFailed));
        Assert.That(result.Tests.Single().Code, Is.EqualTo("INJECTION_CONFIRMATION_INVALID"));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(1));
        Assert.That(runtime.Calls, Does.Not.Contain("send:prep2"));
    }

    [Test]
    public async Task TheResponseAnchorFollowsTheStableStepIdRatherThanTheFirstPosition()
    {
        var original = Item();
        var item = original with { Definition = original.Definition with
            { Response = original.Definition.Response! with { TriggerStepId = original.Steps[1].Definition.Id } } };
        var runtime = new Runtime(item);
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(runtime.Calls, Is.EqualTo(new[] { "observe", "send:prep1", "send:prep2", "ready",
            "send:step1", "wait:200", "arm", "send:step2", "confirm", "response", "dispose" }));
        Assert.That(result.Tests.Single().Response!.TriggerStepId, Is.EqualTo(item.Steps[1].Definition.Id));
    }

    [Test]
    public async Task TheNextItemCannotStartBeforeTheCurrentResultIsSaved()
    {
        var first = Item(); var next = new Runtime(Item()); var runtime = new Runtime(first);
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new List<BmsInjectionItemExecution>();
        var run = Run([first, next.Item], default, async result =>
        {
            if (saved.Count == 0) { saving.TrySetResult(); await release.Task; }
            saved.Add(result);
        }, runtime, next);
        try
        {
            await saving.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(next.Calls, Is.Empty);
            Assert.That(runtime.Calls.Last(), Is.EqualTo("dispose"));
        }
        finally { release.TrySetResult(); }
        var result = await run;
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(saved.Select(x => x.TestId), Is.EqualTo(new[] { first.Definition.Id, next.Item.Definition.Id }));
    }

    [Test]
    public async Task AResultSaveFailureStopsTheSuiteAndKeepsTheUnsavedResult()
    {
        var item = Item(); var runtime = new Runtime(item); var next = new Runtime(Item());
        var attempts = 0;
        var result = await Run([item, next.Item], default, _ =>
        {
            attempts++;
            throw new IOException("Result store failed");
        }, runtime, next);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.PersistenceFailed));
        Assert.That(result.ErrorCode, Is.EqualTo("INJECTION_RESULT_PERSISTENCE_FAILED"));
        Assert.That(result.Tests.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(4));
        Assert.That(attempts, Is.EqualTo(1));
        Assert.That(next.Calls, Is.Empty);
    }

    [Test]
    public async Task AUserStopDoesNotCancelSavingTheCurrentPartialResult()
    {
        var item = Item(); var runtime = new Runtime(item); using var stop = new CancellationTokenSource();
        runtime.OnWait = () => stop.Cancel();
        var saved = new List<BmsInjectionItemExecution>();
        var result = await Run([item, Item()], stop.Token, value =>
        {
            Assert.That(stop.IsCancellationRequested, Is.True);
            saved.Add(value);
            return ValueTask.CompletedTask;
        }, runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Canceled));
        Assert.That(saved.Single(), Is.SameAs(result.Tests.Single()));
        Assert.That(saved.Single().Steps.Count, Is.EqualTo(3));
        Assert.That(saved.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
    }

    [TestCase("missing-request")]
    [TestCase("wrong-request")]
    [TestCase("wrong-reply-request")]
    public async Task ConfirmationMustBelongToTheSelectedAction(string defect)
    {
        var item = Item(); var runtime = new Runtime(item);
        runtime.TransformExecution = (_, value) => defect switch
        {
            "missing-request" => value with { Request = null },
            "wrong-request" => value with { Request = BmsInjectionRequest.Cancel(0x0101, 0) },
            _ => value with { Reply = new(BmsInjectionRequest.Set(0x0101, 2m, 0), 0, value.Reply!.Evidence) }
        };
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.CommunicationFailed));
        Assert.That(result.Tests.Single().Code, Is.EqualTo("INJECTION_CONFIRMATION_INVALID"));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task ReusingThePreviousPreparationsReplyDoesNotConfirmTheNextPreparation()
    {
        var item = Item(); var runtime = new Runtime(item);
        BmsInjectionExecutionResult? first = null;
        runtime.TransformExecution = (name, value) => name == "prep1" ? first = value : first!;
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.CommunicationFailed));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(2));
        Assert.That(runtime.Calls, Does.Not.Contain("send:step1"));
    }

    [Test]
    public async Task AClientAssignedSequenceIsAcceptedWithoutChangingTheSelectedAction()
    {
        var item = Item(); var runtime = new Runtime(item) { AssignedSequence = 73 };
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
        Assert.That(result.Tests.Single().Steps.All(s => s.Execution.Request!.Sequence == 73), Is.True);
    }

    [Test]
    public async Task TheFinalSnapshotCannotChangeAnAlreadyFixedVerdict()
    {
        var item = Item(); var runtime = new Runtime(item);
        runtime.TransformSnapshot = (_, value) => value with { State = BmsInjectionResponseState.Violation };
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.ObservationFailed));
        Assert.That(result.Tests.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(result.Tests.Single().Response!.ContextError, Is.EqualTo("INJECTION_RESPONSE_RESULT_CHANGED"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AnotherTestsSnapshotIsNeverAttachedToThisItem(bool canceled)
    {
        var item = Item(); var runtime = new Runtime(item); using var stop = new CancellationTokenSource();
        runtime.TransformSnapshot = (_, value) => value with { TestId = Guid.NewGuid() };
        if (canceled) runtime.OnExecute = name => { if (name == "step1") stop.Cancel(); };
        var result = await Run([item], stop.Token, runtime);
        Assert.That(result.End, Is.EqualTo(canceled ? BmsInjectionSuiteEnd.Canceled : BmsInjectionSuiteEnd.ObservationFailed));
        Assert.That(result.Tests.Single().Response?.TestId, canceled ? Is.Null : Is.EqualTo(item.Definition.Id));
    }

    [Test]
    public async Task CleanupAndSnapshotFailureCannotEraseTheResponseAlreadyConfirmedWhenStopping()
    {
        var item = Item(); var runtime = new Runtime(item) { ThrowDispose = true, ThrowSnapshotAfterDispose = true };
        using var stop = new CancellationTokenSource();
        runtime.OnExecute = name => { if (name == "step1") stop.Cancel(); };
        var result = await Run([item], stop.Token, runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.InternalError));
        Assert.That(result.Tests.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(3));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AResponseWaitCannotAttachEvidenceWithAnotherTestOrAnchorIdentity(bool wrongAnchor)
    {
        var item = Item(); var runtime = new Runtime(item);
        runtime.TransformWait = value => wrongAnchor ? value with { TriggerStepId = Guid.NewGuid() } :
            value with { TestId = Guid.NewGuid() };
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.ObservationFailed));
        Assert.That(result.Tests.Single().Code, Is.EqualTo("INJECTION_RESPONSE_IDENTITY_CHANGED"));
        Assert.That(result.Tests.Single().Response!.TestId, Is.EqualTo(item.Definition.Id));
        Assert.That(result.Tests.Single().Response!.TriggerStepId, Is.EqualTo(item.Definition.Response!.TriggerStepId));
    }

    [Test]
    public async Task KeepingTheSameVerdictCannotReplaceItsFixedEvidence()
    {
        var item = Item(); var runtime = new Runtime(item);
        OnlineCanFrame? originalEvidence = null, unrelatedEvidence = null;
        runtime.TransformExecution = (name, value) =>
        {
            if (name == "step1") originalEvidence = value.Reply!.Evidence;
            if (name == "step2") unrelatedEvidence = value.Reply!.Evidence;
            return value;
        };
        runtime.TransformWait = value => value with { ConfirmationEvidence = originalEvidence };
        runtime.TransformSnapshot = (_, value) => value with { ConfirmationEvidence = unrelatedEvidence };
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.ObservationFailed));
        Assert.That(result.Tests.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(result.Tests.Single().Response!.ConfirmationEvidence, Is.SameAs(originalEvidence));
        Assert.That(result.Tests.Single().Response!.ContextError, Is.EqualTo("INJECTION_RESPONSE_RESULT_CHANGED"));
    }

    [Test]
    public async Task AnAsynchronousSaveFailureStopsBeforeCreatingTheNextRuntime()
    {
        var item = Item(); var runtime = new Runtime(item); var next = new Runtime(Item());
        var result = await Run([item, next.Item], default, async _ =>
        {
            await Task.Yield();
            throw new IOException("Async result store failed");
        }, runtime, next);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.PersistenceFailed));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(4));
        Assert.That(next.Calls, Is.Empty);
    }

    [Test]
    public async Task StoppingDuringASuspendedSaveWaitsForThatSaveAndDoesNotStartTheNextItem()
    {
        var item = Item(); var runtime = new Runtime(item); var next = new Runtime(Item());
        using var stop = new CancellationTokenSource();
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new List<BmsInjectionItemExecution>();
        var run = Run([item, next.Item], stop.Token, async value =>
        {
            saving.TrySetResult();
            await release.Task;
            saved.Add(value);
        }, runtime, next);
        try
        {
            await saving.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stop.Cancel();
            Assert.That(run.IsCompleted, Is.False);
            Assert.That(next.Calls, Is.Empty);
        }
        finally { release.TrySetResult(); }
        var result = await run;
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.Canceled));
        Assert.That(saved.Single(), Is.SameAs(result.Tests.Single()));
        Assert.That(next.Calls, Is.Empty);
    }

    [Test]
    public async Task AnExecutionCanceledByAContextFaultIsNotReportedAsUserStop()
    {
        var item = Item(); var runtime = new Runtime(item) { ForcedOutcome = BmsInjectionOutcome.Canceled };
        runtime.OnExecute = _ => runtime.Healthy = false;
        var result = await Run([item], runtime);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.ObservationFailed));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(1));
        Assert.That(result.Tests.Single().Steps[0].Execution.SubmissionTime, Is.Not.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AContextFaultDuringDrainStopsTheSuiteEvenWithoutAResponseCheck(bool withoutResponse)
    {
        var original = Item();
        var item = withoutResponse ? original with { Definition = original.Definition with { Response = null } } : original;
        var runtime = new Runtime(item); var next = new Runtime(Item());
        runtime.OnDispose = () => runtime.Healthy = false;
        var result = await Run([item, next.Item], runtime, next);
        Assert.That(result.End, Is.EqualTo(BmsInjectionSuiteEnd.ObservationFailed));
        Assert.That(result.Tests.Single().Steps.Count, Is.EqualTo(4));
        Assert.That(next.Calls, Is.Empty);
    }

    private static Task<BmsInjectionSuiteExecution> Run(PreparedBmsInjectionTest[] items, params Runtime[] runtimes) => Run(items, default, runtimes);
    private static Task<BmsInjectionSuiteExecution> Run(PreparedBmsInjectionTest[] items, CancellationToken token, params Runtime[] runtimes)
        => Run(items, token, _ => ValueTask.CompletedTask, runtimes);

    private static Task<BmsInjectionSuiteExecution> Run(PreparedBmsInjectionTest[] items, CancellationToken token,
        Func<BmsInjectionItemExecution, ValueTask> save, params Runtime[] runtimes)
    {
        var index = 0;
        return BmsInjectionSuiteSequencer.RunAsync(items, (item, _) =>
        {
            var runtime = runtimes[index++]; runtime.Calls.Add("observe");
            return ValueTask.FromResult<IBmsInjectionItemRuntime>(runtime);
        }, save, token);
    }

    private static PreparedBmsInjectionTest Item()
    {
        PreparedBmsInjectionStep Step(decimal value, int delay = 0) => new(new() { Id = Guid.NewGuid(),
            ParameterId = 0x0101, Value = new() { PhysicalValue = value } }, BmsInjectionRequest.Set(0x0101, value, 0), TimeSpan.FromMilliseconds(delay));
        var p = new[] { Step(3.6m), Step(3.7m) };
        var s = new[] { Step(2m), Step(3.6m, 200) };
        var definition = new TestInjectionDefinition { Name = "test", Preparation = p.Select(x => x.Definition).ToArray(),
            Steps = s.Select(x => x.Definition).ToArray(), Response = new() { TriggerStepId = s[0].Definition.Id } };
        return new(definition, p, s, TimeSpan.FromMilliseconds(100));
    }

    private sealed class Runtime(PreparedBmsInjectionTest item) : IBmsInjectionItemRuntime
    {
        public PreparedBmsInjectionTest Item => item;
        public List<string> Calls { get; } = [];
        public bool Ready = true, Healthy = true;
        public string? FailStep;
        public Action? OnWait;
        public Action? OnDispose;
        public Action<string>? OnExecute;
        public bool ThrowSnapshot, ThrowDispose, MissingReply, MissingSubmission;
        public BmsInjectionOutcome? ForcedOutcome;
        public byte AssignedSequence;
        public Func<string, BmsInjectionExecutionResult, BmsInjectionExecutionResult>? TransformExecution;
        public Func<bool, BmsInjectionResponseSnapshot, BmsInjectionResponseSnapshot>? TransformSnapshot;
        public Func<BmsInjectionResponseSnapshot, BmsInjectionResponseSnapshot>? TransformWait;
        public bool ThrowSnapshotAfterDispose;
        public string? SnapshotContextError;
        public BmsInjectionReply? PreviousReply;
        public BmsInjectionResponseState Verdict = BmsInjectionResponseState.Passed;
        private bool confirmed, disposed;
        public BmsInjectionResponseSnapshot? CurrentResponse
        {
            get
            {
                if (ThrowSnapshot || disposed && ThrowSnapshotAfterDispose) throw new IOException("Snapshot failed");
                if (!confirmed) return null;
                var value = new BmsInjectionResponseSnapshot(item.Definition.Id, item.Definition.Response!.TriggerStepId,
                    Verdict, "TEST_RESULT", ContextError: SnapshotContextError);
                return TransformSnapshot?.Invoke(disposed, value) ?? value;
            }
        }
        public void EnsureHealthy() { if (!Healthy) throw new BmsInjectionObservationException("TEST_SOURCE_FAULT"); }
        public ValueTask<bool> CheckPreparationAsync(CancellationToken token) { Calls.Add("ready"); return ValueTask.FromResult(Ready); }
        public void ArmResponse() => Calls.Add("arm");
        public void ConfirmResponse(BmsInjectionExecutionResult confirmation) { Calls.Add("confirm"); confirmed = true; }
        public ValueTask WaitAfterReplyAsync(BmsInjectionReply previous, TimeSpan interval, CancellationToken token)
        { PreviousReply = previous; Calls.Add("wait:" + interval.TotalMilliseconds); OnWait?.Invoke(); token.ThrowIfCancellationRequested(); return ValueTask.CompletedTask; }
        public ValueTask<BmsInjectionExecutionResult> ExecuteAsync(PreparedBmsInjectionStep step, CancellationToken token)
        {
            var n = item.Preparation.ToList().IndexOf(step);
            var name = n >= 0 ? "prep" + (n + 1) : "step" + (item.Steps.ToList().IndexOf(step) + 1);
            Calls.Add("send:" + name);
            OnExecute?.Invoke(name);
            var request = step.RequestTemplate.WithSequence(AssignedSequence);
            var frame = new OnlineCanFrame(Guid.NewGuid(), "virtual", "test", 0, CanFrameDirection.Receive,
                DateTimeOffset.UnixEpoch, 100, 1000, "domain", 0, 1, 0.001, 1, 0, 1,
                CanFrame.CreateClassicDataFrame(1, BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, request.Frame.Data, 0, CanFrameDirection.Receive), 0);
            var result = new BmsInjectionExecutionResult(ForcedOutcome ??
                (name == FailStep ? BmsInjectionOutcome.Rejected : BmsInjectionOutcome.Confirmed), request,
                MissingSubmission ? null : new HostTimeSample(DateTimeOffset.UnixEpoch, 90, 1),
                MissingReply ? null : new BmsInjectionReply(request, 0, frame));
            return ValueTask.FromResult(TransformExecution?.Invoke(name, result) ?? result);
        }
        public ValueTask<BmsInjectionResponseSnapshot?> WaitResponseAsync(CancellationToken token)
        {
            Calls.Add("response");
            var value = new BmsInjectionResponseSnapshot(item.Definition.Id, item.Definition.Response!.TriggerStepId, Verdict, "TEST_RESULT");
            return ValueTask.FromResult<BmsInjectionResponseSnapshot?>(TransformWait?.Invoke(value) ?? value);
        }
        public ValueTask DisposeAsync()
        { Calls.Add("dispose"); disposed = true; OnDispose?.Invoke(); if (ThrowDispose) throw new IOException("Cleanup failed"); return ValueTask.CompletedTask; }
    }
}
