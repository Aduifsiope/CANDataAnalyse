using System.Diagnostics;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.ProtocolTesting;

public enum ProtocolExecutionState { Running, Interrupted, Finished }

public sealed record ProtocolExecutionSnapshot(Guid RunId, ProtocolExecutionState State,
    long AcceptedRecords, decimal? ObservedSeconds, IReadOnlyList<ProtocolRuleRunSummary> Rules,
    ProtocolRunSummary? FinalSummary, string? FailureCode);

// A serialized event stream uses the same rule engine as offline replay; no wall clock advances business time.
public sealed class ProtocolTestExecution
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ProtocolReplayEngine engine;
    private readonly List<ProtocolInputIssue> issues = [];
    private readonly string caseHash;
    private readonly string dbcHash;
    private readonly Guid runId;
    private ProtocolExecutionSnapshot snapshot;
    private ProtocolRunSummary? finalSummary;
    private ProtocolRunEndReason? interruptedReason;
    private bool inputInterrupted;
    private string? failureCode;
    private long issueCount;
    private long acceptedRecords;
    private long lastRecord;
    private decimal? observedSeconds;
    private decimal? firstSeconds;
    private long nextSnapshot;

    public TestCaseDefinition Definition { get; }
    public IReadOnlyList<ProtocolRunParameter> Parameters { get; }
    public Guid RunId => runId;

    public ProtocolTestExecution(TestCaseDefinition definition, CanDatabase database, string dbcContentHash,
        Func<ProtocolAssertionResult, CancellationToken, ValueTask> assertionConsumer,
        Func<ProtocolTriggerAudit, CancellationToken, ValueTask>? auditConsumer = null,
        IReadOnlyDictionary<string, TestOperand>? parameterOverrides = null,
        IReadOnlyCollection<Guid>? selectedRuleIds = null, Guid? runId = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(assertionConsumer);
        this.runId = runId ?? Guid.NewGuid();
        if (this.runId == Guid.Empty) throw new ArgumentException("A test execution requires a run identity.", nameof(runId));
        var original = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(definition));
        if (selectedRuleIds is not null)
        {
            var selected = selectedRuleIds.ToHashSet();
            if (selected.Count == 0 || selected.Count != selectedRuleIds.Count ||
                selected.Any(id => !original.Rules.Any(rule => rule.Id == id && rule.Enabled)))
                throw new ProtocolTestConfigurationException([new("RULE_SELECTION_INVALID", null, "Rules")]);
            original = original with { Rules = Array.AsReadOnly(original.Rules.Select(rule => rule with
                { Enabled = rule.Enabled && selected.Contains(rule.Id) }).ToArray()) };
        }
        var frozen = ProtocolRunParameters.Freeze(original, parameterOverrides);
        var frozenDatabase = new CanDatabase(database.Messages.Select(message => new CanMessageDefinition(message.Id,
            message.Format, message.Name, message.Dlc, message.Transmitter, message.Signals.Select(signal =>
                new CanSignalDefinition(signal.Name, signal.StartBit, signal.Length, signal.ByteOrder, signal.IsSigned,
                    signal.Factor, signal.Offset, signal.Minimum, signal.Maximum, signal.Unit, signal.Receivers,
                    signal.ValueDescriptions, signal.ValueKind, signal.Multiplexing)), message.ProtocolRule, message.CycleTime)));
        var errors = ProtocolRunConfigurationValidator.ValidateFrozen(original, frozen.Definition, frozen.Parameters,
            frozenDatabase, dbcContentHash, auditConsumer is not null);
        if (errors.Count > 0) throw new ProtocolTestConfigurationException(errors);
        Definition = original;
        Parameters = frozen.Parameters;
        caseHash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(original));
        dbcHash = dbcContentHash;
        try
        {
            engine = new(frozen.Definition, frozenDatabase, async (result, token) =>
            {
                try { await assertionConsumer(result, token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) { throw new DeliveryException(error); }
            }, this.runId, auditConsumer is null ? null : async (audit, token) =>
            {
                try { await auditConsumer(audit, token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) { throw new DeliveryException(error); }
            });
        }
        catch (ProtocolReplayException error)
        { throw new ProtocolTestConfigurationException([new(error.Code, null, "Rules")]); }
        snapshot = new(this.runId, ProtocolExecutionState.Running, 0, null, engine.Summaries(false), null, null);
    }

    public ProtocolExecutionSnapshot GetSnapshot()
    {
        // UI reads never wait for result file I/O held by the serial execution gate.
        if (!gate.Wait(0)) return Volatile.Read(ref snapshot);
        try { PublishSnapshot(true); return snapshot; }
        finally { gate.Release(); }
    }

    public async ValueTask AcceptAsync(LogRecordEvent item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (finalSummary is not null || interruptedReason is not null || inputInterrupted)
                throw new InvalidOperationException("TEST_EXECUTION_NOT_RUNNING");
            try
            {
                ValidateInput(item);
                lastRecord = item.Source.RecordNumber;
                observedSeconds = item.TimestampSeconds ?? observedSeconds;
                firstSeconds ??= observedSeconds;
                await engine.AcceptAsync(item, cancellationToken).ConfigureAwait(false);
                acceptedRecords++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The coordinator supplies the actual stop cause; a canceled token is not a user verdict.
                inputInterrupted = true; throw;
            }
            catch (DeliveryException error)
            {
                Interrupt(ProtocolRunEndReason.OutputFailed, "RESULT_CONSUMER_FAILED", ProtocolReplayEngine.Position(item.Source));
                throw new IOException("RESULT_CONSUMER_FAILED", error.InnerException);
            }
            catch (ProtocolInputException error)
            { Interrupt(error.InputChanged ? ProtocolRunEndReason.InputChanged : ProtocolRunEndReason.InputRejected,
                error.Code, error.EvidenceSource); throw; }
            catch (ProtocolReplayException error)
            {
                Interrupt(error.EndReason, error.Code, error.EvidenceSource);
                throw new ProtocolInputException(error.Code, error.EvidenceSource, innerException: error);
            }
        }
        finally { PublishSnapshot(interruptedReason is not null || inputInterrupted); gate.Release(); }
    }

    public async ValueTask<ProtocolRunSummary> FinishAsync(ProtocolRunEndReason reason,
        CancellationToken cancellationToken = default, ProtocolInputIssue? interruption = null)
    {
        if (!Enum.IsDefined(reason)) throw new ArgumentOutOfRangeException(nameof(reason));
        if (interruption is not null && (string.IsNullOrWhiteSpace(interruption.Code) ||
            reason is ProtocolRunEndReason.Completed or ProtocolRunEndReason.Canceled))
            throw new ArgumentException("An input interruption requires an abnormal end reason and a stable code.", nameof(interruption));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (finalSummary is not null) return finalSummary;
            if (interruption is not null)
            {
                interruptedReason ??= reason;
                AddIssue(interruption.Code, interruption.Source);
            }
            else if (interruptedReason is null && reason is not (ProtocolRunEndReason.Completed or ProtocolRunEndReason.Canceled))
                Interrupt(reason, "RUN_INTERRUPTED", null);
            var end = interruptedReason ?? reason;
            // Once finalization starts, deliver retained terminal results before honoring any later stop request.
            try { await engine.FinishAsync(end, CancellationToken.None).ConfigureAwait(false); }
            catch (DeliveryException)
            { end = ProtocolRunEndReason.OutputFailed; Interrupt(end, "RESULT_CONSUMER_FAILED", null); }
            catch (ProtocolReplayException error)
            { end = error.EndReason; Interrupt(end, error.Code, error.EvidenceSource); }
            var rules = engine.Summaries(end == ProtocolRunEndReason.Canceled);
            if (end is ProtocolRunEndReason.InputRejected or ProtocolRunEndReason.InputChanged or
                ProtocolRunEndReason.OutputFailed or ProtocolRunEndReason.ResourceLimit)
                rules = Array.AsReadOnly(rules.Select(rule => rule.State == ProtocolRuleState.NotTriggered || rule.PendingCount > 0
                    ? rule with { State = ProtocolRuleState.Indeterminate } : rule).ToArray());
            finalSummary = new(end, ProtocolRunSummary.DetermineVerdict(end, rules, issueCount), rules,
                Array.AsReadOnly(issues.ToArray()), issueCount, caseHash, dbcHash, "", null, runId)
            { Parameters = Parameters, Coverage = firstSeconds is { } first && observedSeconds is { } last ? new(first, last) : null };
            PublishSnapshot(true);
            return finalSummary;
        }
        finally { gate.Release(); }
    }

    private void ValidateInput(LogRecordEvent item)
    {
        string? error = item.IssueCode;
        if (error is null && item.Kind == IncrementalLogLineParseKind.ErrorLine) error = "SOURCE_RECORD_INVALID";
        if (error is null && item.Source.RecordNumber <= lastRecord) error = "SOURCE_SEQUENCE_INVALID";
        if (error is null && (item.Kind == IncrementalLogLineParseKind.DataFrame && item.Frame?.Kind != CanFrameKind.Data ||
            item.Kind == IncrementalLogLineParseKind.RemoteFrame && item.Frame?.Kind != CanFrameKind.Remote)) error = "SOURCE_RECORD_INVALID";
        if (error is null && item.TimestampSeconds is null && item.Kind is IncrementalLogLineParseKind.DataFrame or
            IncrementalLogLineParseKind.RemoteFrame or IncrementalLogLineParseKind.ErrorFrame) error = "SOURCE_TIME_MISSING";
        if (error is null && item.TimestampSeconds is { } time)
        {
            if (time > TimeSpan.MaxValue.Ticks / (decimal)TimeSpan.TicksPerSecond ||
                time < TimeSpan.MinValue.Ticks / (decimal)TimeSpan.TicksPerSecond) error = "SOURCE_TIME_RANGE_UNSUPPORTED";
            else if (observedSeconds is { } previous && time < previous) error = "SOURCE_TIME_REGRESSION";
        }
        if (error is not null) throw new ProtocolInputException(error, ProtocolReplayEngine.Position(item.Source));
    }

    private void Interrupt(ProtocolRunEndReason reason, string code, ProtocolEvidenceSource? source)
    {
        interruptedReason = reason;
        AddIssue(code, source);
    }

    private void AddIssue(string code, ProtocolEvidenceSource? source)
    {
        failureCode = code; issueCount++;
        if (issues.Count < 32) issues.Add(new(code, source));
    }

    private void PublishSnapshot(bool force)
    {
        var now = Stopwatch.GetTimestamp();
        if (!force && now < nextSnapshot) return;
        nextSnapshot = now + Stopwatch.Frequency / 10;
        Volatile.Write(ref snapshot, new(runId, finalSummary is not null ? ProtocolExecutionState.Finished :
            interruptedReason is not null || inputInterrupted ? ProtocolExecutionState.Interrupted : ProtocolExecutionState.Running,
            acceptedRecords, observedSeconds, finalSummary?.Rules ?? engine.Summaries(false), finalSummary, failureCode));
    }

    private sealed class DeliveryException(Exception inner) : Exception("Result delivery failed.", inner);
}
