using System.Text.Json.Serialization;

namespace CanDataAnalyse.Devices.Injection;

public enum BmsInjectionSuiteEnd { Completed, Canceled, PreparationFailed, CommunicationFailed, ObservationFailed, PersistenceFailed, InternalError }
public sealed record BmsInjectionStepExecution(Guid StepId, bool IsPreparation, BmsInjectionExecutionResult Execution);
public sealed record BmsInjectionItemExecution
{
    private IReadOnlyList<BmsInjectionResponseSnapshot> responses = [];
    [JsonConstructor]
    public BmsInjectionItemExecution(Guid testId, BmsInjectionSuiteEnd end, string code,
        IReadOnlyList<BmsInjectionStepExecution> steps)
    {
        TestId = testId; End = end; Code = code; Steps = steps;
    }
    public BmsInjectionItemExecution(Guid testId, BmsInjectionSuiteEnd end, string code, IReadOnlyList<BmsInjectionStepExecution> steps,
        BmsInjectionResponseSnapshot? response) : this(testId, end, code, steps) { Response = response; }
    public Guid TestId { get; init; }
    public BmsInjectionSuiteEnd End { get; init; }
    public string Code { get; init; }
    public IReadOnlyList<BmsInjectionStepExecution> Steps { get; init; }
    [JsonRequired]
    public IReadOnlyList<BmsInjectionResponseSnapshot> Responses { get => responses; init => responses = value; }
    [JsonIgnore]
    public BmsInjectionResponseSnapshot? Response { get => responses.FirstOrDefault(); init => responses = value is null ? [] : [value]; }
    [JsonIgnore]
    public BmsInjectionResponseSnapshot? DecisiveResponse => Responses.FirstOrDefault(check => check.State == BmsInjectionResponseState.Violation) ??
        Responses.FirstOrDefault(check => check.State == BmsInjectionResponseState.Indeterminate) ?? Response;
    [JsonIgnore]
    public BmsInjectionResponseState BusinessState => Responses.Any(check => check.State == BmsInjectionResponseState.Violation)
        ? BmsInjectionResponseState.Violation : Responses.Count > 0 && Responses.All(check => check.State == BmsInjectionResponseState.Passed)
            ? BmsInjectionResponseState.Passed : BmsInjectionResponseState.Indeterminate;
    public IReadOnlyList<BmsInjectionPreparationSnapshot> PreparationChecks { get; init; } = [];
}
public sealed record BmsInjectionSuiteExecution(BmsInjectionSuiteEnd End, IReadOnlyList<BmsInjectionItemExecution> Tests,
    string? ErrorCode = null);
internal sealed class BmsInjectionObservationException(string code) : Exception(code)
{ internal string Code { get; } = code; }

// A live runtime must own a continuous complete Rx subscription before it is returned by the factory.
// Its interval wait uses the original reply boundary, never the time this sequencer resumes.
internal interface IBmsInjectionItemRuntime : IAsyncDisposable
{
    void EnsureHealthy();
    ValueTask<bool> CheckPreparationAsync(CancellationToken token);
    void ArmResponse();
    void ConfirmResponse(BmsInjectionExecutionResult confirmation);
    // Remains readable after DisposeAsync has drained the observer.
    BmsInjectionResponseSnapshot? CurrentResponse { get; }
    IReadOnlyList<BmsInjectionPreparationSnapshot> CurrentPreparation => [];
    ValueTask WaitAfterReplyAsync(BmsInjectionReply previous, TimeSpan interval, CancellationToken token);
    ValueTask<BmsInjectionExecutionResult> ExecuteAsync(PreparedBmsInjectionStep step, CancellationToken token);
    ValueTask<BmsInjectionResponseSnapshot?> WaitResponseAsync(CancellationToken token);
    void ArmResponses(Guid stepId) => ArmResponse();
    void ConfirmResponses(Guid stepId, BmsInjectionExecutionResult confirmation) => ConfirmResponse(confirmation);
    IReadOnlyList<BmsInjectionResponseSnapshot> CurrentResponses => CurrentResponse is { } current ? [current] : [];
    async ValueTask<IReadOnlyList<BmsInjectionResponseSnapshot>> WaitResponsesAsync(CancellationToken token) =>
        await WaitResponseAsync(token).ConfigureAwait(false) is { } current ? [current] : [];
}

// Internal orchestration only. The owner must acquire recording, identity guards and a channel lease
// before invoking it. There is deliberately no UI/device discovery or implicit recovery in this layer.
internal static class BmsInjectionSuiteSequencer
{
    internal static async Task<BmsInjectionSuiteExecution> RunAsync(IReadOnlyList<PreparedBmsInjectionTest> tests,
        Func<PreparedBmsInjectionTest, CancellationToken, ValueTask<IBmsInjectionItemRuntime>> createRuntime,
        Func<BmsInjectionItemExecution, ValueTask> saveResult,
        CancellationToken token = default, BmsInjectionSuiteProgressState? progress = null,
        BmsInjectionManualStart? manualStart = null)
    {
        ArgumentNullException.ThrowIfNull(tests);
        ArgumentNullException.ThrowIfNull(createRuntime);
        ArgumentNullException.ThrowIfNull(saveResult);
        var results = new List<BmsInjectionItemExecution>();
        // Detach the order before the first await; only a frozen preflight selection is permitted.
        var selected = tests.ToArray();
        if (manualStart is not null)
        {
            if (selected.Length != 1)
                throw new ArgumentException("INJECTION_MANUAL_START_REQUIRES_SINGLE_TEST", nameof(tests));
            if (!manualStart.TryConsume())
                throw new InvalidOperationException("INJECTION_MANUAL_START_ALREADY_USED");
        }
        progress?.Begin(selected.Select(test => test.Definition.Id).ToArray());
        try
        {
            foreach (var test in selected)
            {
                if (token.IsCancellationRequested) return new(BmsInjectionSuiteEnd.Canceled, results.AsReadOnly());
                var item = await ExecuteItem(test).ConfigureAwait(false);
                results.Add(item);
                progress?.ReportResponses(BmsInjectionRunStage.SavingItem, item.TestId, null, item.Steps, item.Responses, item.PreparationChecks);
                // User stop ends actions, not persistence of the evidence already acquired.
                try { await saveResult(item).ConfigureAwait(false); }
                catch (Exception)
                { return new(BmsInjectionSuiteEnd.PersistenceFailed, results.AsReadOnly(), "INJECTION_RESULT_PERSISTENCE_FAILED"); }
                progress?.Saved(item);
                if (item.End != BmsInjectionSuiteEnd.Completed) return new(item.End, results.AsReadOnly());
            }
            return new(token.IsCancellationRequested ? BmsInjectionSuiteEnd.Canceled : BmsInjectionSuiteEnd.Completed, results.AsReadOnly());
        }
        finally { manualStart?.Close(); progress?.SetStage(BmsInjectionRunStage.Finalizing); }

        async Task<BmsInjectionItemExecution> ExecuteItem(PreparedBmsInjectionTest test)
        {
            var steps = new List<BmsInjectionStepExecution>();
            IBmsInjectionItemRuntime? runtime = null;
            var responses = new Dictionary<Guid, BmsInjectionResponseSnapshot>();
            var expected = test.Definition.Responses.ToDictionary(response => response.Id);
            IReadOnlyList<BmsInjectionPreparationSnapshot> preparationChecks = [];
            var end = BmsInjectionSuiteEnd.Completed;
            var code = "INJECTION_ITEM_COMPLETED";
            try
            {
                Report(BmsInjectionRunStage.Preparing);
                runtime = await createRuntime(test, token).ConfigureAwait(false);
                foreach (var preparation in test.Preparation)
                    await ExecuteStep(preparation, true).ConfigureAwait(false);
                Checkpoint();
                Report(BmsInjectionRunStage.CheckingPreparation);
                if (!await runtime.CheckPreparationAsync(token).ConfigureAwait(false))
                    throw new SequenceEnd(BmsInjectionSuiteEnd.PreparationFailed, "INJECTION_PREPARATION_NOT_SATISFIED");
                Checkpoint();
                if (manualStart is not null)
                {
                    Report(BmsInjectionRunStage.WaitingForStart);
                    manualStart.MarkReady();
                    while (!manualStart.StartRequested.IsCompleted)
                    {
                        Checkpoint();
                        await Task.WhenAny(manualStart.StartRequested, Task.Delay(25, token)).ConfigureAwait(false);
                    }
                    Checkpoint();
                }
                BmsInjectionReply? previous = null;
                foreach (var step in test.Steps)
                {
                    Checkpoint();
                    if (previous is not null && step.DelayAfterPrevious > TimeSpan.Zero)
                    {
                        Report(BmsInjectionRunStage.Interval, step.Definition.Id);
                        await runtime.WaitAfterReplyAsync(previous, step.DelayAfterPrevious, token).ConfigureAwait(false);
                    }
                    Checkpoint();
                    var anchor = expected.Values.Any(response => response.TriggerStepId == step.Definition.Id);
                    if (anchor) runtime.ArmResponses(step.Definition.Id);
                    var execution = await ExecuteStep(step, false).ConfigureAwait(false);
                    previous = execution.Reply!;
                    if (anchor) runtime.ConfirmResponses(step.Definition.Id, execution);
                    Report(BmsInjectionRunStage.Injection, step.Definition.Id);
                    Checkpoint();
                }
                if (expected.Count > 0)
                {
                    Report(BmsInjectionRunStage.CheckingResponse);
                    MergeResponses(await runtime.WaitResponsesAsync(token).ConfigureAwait(false));
                    if (!HasCompleteResponse())
                        throw new SequenceEnd(BmsInjectionSuiteEnd.ObservationFailed,
                            ResponseError() ?? (end == BmsInjectionSuiteEnd.ObservationFailed ? code : "INJECTION_RESPONSE_INCOMPLETE"));
                }
                Checkpoint();
            }
            catch (SequenceEnd failure) { end = failure.End; code = failure.Code; }
            catch (BmsInjectionObservationException failure) { end = BmsInjectionSuiteEnd.ObservationFailed; code = failure.Code; }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            { end = BmsInjectionSuiteEnd.Canceled; code = "INJECTION_SUITE_STOPPED"; }
            catch (Exception)
            { end = BmsInjectionSuiteEnd.InternalError; code = "INJECTION_RUNTIME_FAILED"; }
            finally
            {
                manualStart?.Close();
                if (runtime is not null)
                {
                    ReadResponseSnapshot();
                    try
                    {
                        await runtime.DisposeAsync().ConfigureAwait(false);
                        if (end == BmsInjectionSuiteEnd.Completed) runtime.EnsureHealthy();
                    }
                    catch (BmsInjectionObservationException failure)
                    { end = BmsInjectionSuiteEnd.ObservationFailed; code = failure.Code; }
                    catch (Exception)
                    { end = BmsInjectionSuiteEnd.InternalError; code = "INJECTION_RUNTIME_CLEANUP_FAILED"; }
                    ReadResponseSnapshot();
                }
            }
            if (end == BmsInjectionSuiteEnd.Completed && token.IsCancellationRequested)
            {
                end = BmsInjectionSuiteEnd.Canceled;
                code = "INJECTION_SUITE_STOPPED";
            }
            if (end == BmsInjectionSuiteEnd.Completed && expected.Count > 0 && !HasCompleteResponse())
            {
                end = BmsInjectionSuiteEnd.ObservationFailed;
                code = ResponseError() ?? "INJECTION_RESPONSE_INCOMPLETE";
            }
            if (end != BmsInjectionSuiteEnd.Completed)
                foreach (var (id, snapshot) in responses.ToArray())
                    if (snapshot.State is BmsInjectionResponseState.AwaitingConfirmation or BmsInjectionResponseState.Pending)
                        responses[id] = snapshot with { State = BmsInjectionResponseState.Indeterminate, Code = code,
                            ContextError = snapshot.ContextError ?? code };
            return new(test.Definition.Id, end, code, steps.AsReadOnly())
            { PreparationChecks = preparationChecks, Responses = OrderedResponses() };

            IReadOnlyList<BmsInjectionResponseSnapshot> OrderedResponses() => Array.AsReadOnly(test.Definition.Responses
                .Where(check => responses.ContainsKey(check.Id)).Select(check => responses[check.Id]).ToArray());

            void Report(BmsInjectionRunStage stage, Guid? stepId = null)
            {
                if (progress is null) return;
                // Optional progress reads must never change execution/cleanup fault semantics.
                IReadOnlyList<BmsInjectionResponseSnapshot> snapshot = OrderedResponses();
                try { snapshot = runtime?.CurrentResponses ?? snapshot; }
                catch (Exception) { }
                progress.ReportResponses(stage, test.Definition.Id, stepId, steps, snapshot, runtime?.CurrentPreparation ?? preparationChecks);
            }

            string? ResponseError() => responses.Values.Select(response => response.ContextError).FirstOrDefault(error => error is not null);
            bool HasCompleteResponse() => responses.Count == expected.Count && responses.Values.All(response =>
                response.ContextError is null &&
                (response.State is BmsInjectionResponseState.Passed or BmsInjectionResponseState.Violation ||
                 response.State == BmsInjectionResponseState.Indeterminate && response.Code == "INJECTION_RESPONSE_COVERAGE_INCOMPLETE"));

            void ReadResponseSnapshot()
            {
                try
                {
                    MergeResponses(runtime!.CurrentResponses);
                    preparationChecks = runtime.CurrentPreparation;
                }
                catch (Exception)
                { end = BmsInjectionSuiteEnd.InternalError; code = "INJECTION_RESPONSE_SNAPSHOT_FAILED"; }
            }

            void MergeResponses(IReadOnlyList<BmsInjectionResponseSnapshot> snapshots)
            {
                var seen = new HashSet<Guid>();
                foreach (var latest in snapshots)
                {
                    var id = latest.ResponseId == Guid.Empty && expected.Count == 1 ? expected.Keys.Single() : latest.ResponseId;
                    if (!seen.Add(id) || !expected.TryGetValue(id, out var check) || latest.TestId != test.Definition.Id ||
                        latest.TriggerStepId != check.TriggerStepId)
                    { ResponseFault("INJECTION_RESPONSE_IDENTITY_CHANGED", id); continue; }
                    MergeResponse(latest with { ResponseId = id });
                }
            }

            void MergeResponse(BmsInjectionResponseSnapshot latest)
            {
                if (responses.TryGetValue(latest.ResponseId, out var previous) && previous.IsTerminal)
                {
                    // Only context may change after a fixed business conclusion, not its evidence.
                    if (previous with { ContextError = null, ContextEvidence = null } !=
                        latest with { ContextError = null, ContextEvidence = null })
                    { ResponseFault("INJECTION_RESPONSE_RESULT_CHANGED", latest.ResponseId); return; }
                    responses[latest.ResponseId] = previous with { ContextError = previous.ContextError ?? latest.ContextError,
                        ContextEvidence = previous.ContextEvidence ?? latest.ContextEvidence };
                }
                else responses[latest.ResponseId] = latest;
            }

            void ResponseFault(string error, Guid id)
            {
                if (responses.TryGetValue(id, out var response)) responses[id] = response with { ContextError = response.ContextError ?? error };
                if (end == BmsInjectionSuiteEnd.Completed)
                { end = BmsInjectionSuiteEnd.ObservationFailed; code = error; }
            }

            void Checkpoint()
            {
                token.ThrowIfCancellationRequested();
                runtime!.EnsureHealthy();
            }

            async ValueTask<BmsInjectionExecutionResult> ExecuteStep(PreparedBmsInjectionStep step, bool preparation)
            {
                Checkpoint();
                Report(preparation ? BmsInjectionRunStage.Preparation : BmsInjectionRunStage.Injection, step.Definition.Id);
                var execution = await runtime!.ExecuteAsync(step, token).ConfigureAwait(false);
                // Capture actual submission/reply evidence before cancellation can abort the next transition.
                steps.Add(new(step.Definition.Id, preparation, execution));
                Report(preparation ? BmsInjectionRunStage.Preparation : BmsInjectionRunStage.Injection, step.Definition.Id);
                var request = execution.Request;
                var reply = execution.Reply;
                if (!execution.Succeeded || request is null || reply?.Succeeded != true || execution.SubmissionTime is null ||
                    !request.Frame.Data.SequenceEqual(step.RequestTemplate.WithSequence(request.Sequence).Frame.Data) ||
                    !reply.Request.Frame.Data.SequenceEqual(request.Frame.Data))
                {
                    token.ThrowIfCancellationRequested();
                    runtime.EnsureHealthy();
                    throw new SequenceEnd(execution.Outcome == BmsInjectionOutcome.Canceled
                        ? BmsInjectionSuiteEnd.Canceled : BmsInjectionSuiteEnd.CommunicationFailed,
                        execution.Succeeded ? "INJECTION_CONFIRMATION_INVALID" :
                            "INJECTION_STEP_" + execution.Outcome.ToString().ToUpperInvariant());
                }
                // The successful boundary belongs to this step even if stop arrived concurrently.
                // The caller confirms its response before the next cancellation checkpoint.
                return execution;
            }
        }
    }

    private sealed class SequenceEnd(BmsInjectionSuiteEnd end, string code) : Exception(code)
    {
        internal BmsInjectionSuiteEnd End { get; } = end;
        internal string Code { get; } = code;
    }
}
