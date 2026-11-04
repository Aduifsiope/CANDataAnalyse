using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class ProtocolTestExecutionTests
{
    private const string DbcHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Test]
    public async Task StreamingExecutionUsesPhysicalValuesAndHasNoFinalVerdictWhileRunning()
    {
        var results = new List<ProtocolAssertionResult>();
        var execution = new ProtocolTestExecution(Definition(), Database(), DbcHash,
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        await execution.AcceptAsync(Event(1, 0m, 0, 5));
        await execution.AcceptAsync(Event(2, 0.01m, 1, 5));
        Assert.Multiple(() =>
        {
            Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(13m));
            Assert.That(execution.GetSnapshot().State, Is.EqualTo(ProtocolExecutionState.Running));
            Assert.That(execution.GetSnapshot().FinalSummary, Is.Null);
            Assert.That(execution.GetSnapshot().Rules.Single().Passed, Is.EqualTo(1));
        });
        var summary = await execution.FinishAsync(ProtocolRunEndReason.Completed);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(execution.GetSnapshot().FinalSummary, Is.SameAs(summary));
    }

    [Test]
    public async Task SelectionParametersAndDatabaseAreFrozenBeforeInputArrives()
    {
        var original = Definition();
        var first = original.Rules[0] with { Target = original.Rules[0].Target with { Value = TestOperand.Reference("Voltage") } };
        var other = first with { Id = Guid.NewGuid(), Name = "Not selected" };
        var ruleArray = new[] { first, other };
        var parameterArray = new[] { new TestParameterDefinition { Name = "Voltage", Type = TestParameterType.Number,
            Unit = "V", DefaultValue = TestOperand.Numeric(99) } };
        var overrides = new Dictionary<string, TestOperand> { ["Voltage"] = TestOperand.Numeric(13) };
        var definition = original with { Rules = ruleArray, Parameters = parameterArray };
        var database = Database();
        var results = new List<ProtocolAssertionResult>();
        var execution = new ProtocolTestExecution(definition, database, DbcHash,
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; },
            parameterOverrides: overrides, selectedRuleIds: [first.Id]);
        ruleArray[0] = first with { Enabled = false };
        parameterArray[0] = parameterArray[0] with { DefaultValue = TestOperand.Numeric(999) };
        overrides["Voltage"] = TestOperand.Numeric(999);
        ((CanSignalDefinition[])database.Messages[0].Signals)[1] = Signal("ChangedB", 8, 99, 99, "V");
        await execution.AcceptAsync(Event(1, 0m, 0, 5));
        await execution.AcceptAsync(Event(2, 0.01m, 1, 5));
        var summary = await execution.FinishAsync(ProtocolRunEndReason.Completed);
        Assert.Multiple(() =>
        {
            Assert.That(summary.Rules.Select(rule => rule.RuleId), Is.EqualTo(new[] { first.Id }));
            Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
            Assert.That(summary.Parameters.Single().Value.Number, Is.EqualTo(13));
            Assert.That(summary.Parameters.Single().Source, Is.EqualTo(ProtocolRunParameterSource.Override));
            Assert.That(execution.Definition.Rules.Single(rule => rule.Id == other.Id).Enabled, Is.False);
            Assert.That(execution.Definition.Parameters.Single().DefaultValue.Number, Is.EqualTo(99));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CancellationDuringTerminalDeliveryRetainsTheDecisionAndCanFinalizeStorage(bool debounce)
    {
        var root = Path.Combine(Path.GetTempPath(), "stream-delivery-" + Guid.NewGuid().ToString("N"));
        using var cancel = new CancellationTokenSource();
        var definition = Definition();
        var rule = definition.Rules[0] with { HoldMilliseconds = TestOperand.Numeric(debounce ? 20 : 0) };
        definition = definition with { Rules = [rule] };
        var runId = Guid.NewGuid();
        try
        {
            ProtocolRunSummary summary;
            await using (var writer = await ProtocolRunResultWriter.CreateAsync(root, runId, definition))
            {
                var interrupt = true;
                var execution = new ProtocolTestExecution(definition, Database(), DbcHash, async (result, token) =>
                {
                    if (interrupt) { interrupt = false; cancel.Cancel(); token.ThrowIfCancellationRequested(); }
                    await writer.AppendAssertionAsync(result, token);
                }, writer.AppendAuditAsync, runId: runId);
                await execution.AcceptAsync(Event(1, 0m, 0, 5));
                if (debounce) await execution.AcceptAsync(Event(2, 0.01m, 1, 5));
                Assert.ThrowsAsync<OperationCanceledException>(async () => await execution.AcceptAsync(
                    Event(debounce ? 3 : 2, debounce ? 0.03m : 0.01m, 1, 5), cancel.Token));
                summary = await execution.FinishAsync(ProtocolRunEndReason.Canceled);
                await writer.CompleteAsync(summary);
                Assert.That(await execution.FinishAsync(ProtocolRunEndReason.Completed), Is.SameAs(summary));
            }
            await using var reopened = await ProtocolRunResultReader.OpenAsync(root);
            var result = (await reopened.ReadAssertionsPageAsync(0, 10)).Entries.Single();
            Assert.That(result.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
            Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1));
            Assert.That(summary.Rules.Single().Passed, Is.EqualTo(1));
            Assert.That(reopened.IsFinalized, Is.True);
            Assert.That((await reopened.ReadAuditsPageAsync(0, 10)).Entries, Is.Empty);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestCase(ProtocolRunEndReason.Canceled, ProtocolAssertionVerdict.Canceled)]
    [TestCase(ProtocolRunEndReason.InputRejected, ProtocolAssertionVerdict.Indeterminate)]
    [TestCase(ProtocolRunEndReason.Completed, ProtocolAssertionVerdict.Indeterminate)]
    public async Task PendingResponseUsesTheActualEndReasonWithoutAdvancingBusinessTime(
        ProtocolRunEndReason reason, ProtocolAssertionVerdict expected)
    {
        var definition = Definition();
        definition = definition with { Rules = [definition.Rules[0] with { AssertionMode = TestAssertionMode.TimedResponse,
            ResponseMilliseconds = TestOperand.Numeric(100), ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue,
            RetriggerPolicy = TestRetriggerPolicy.Independent }] };
        var results = new List<ProtocolAssertionResult>();
        var execution = new ProtocolTestExecution(definition, Database(), DbcHash,
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        await execution.AcceptAsync(Event(1, 0m, 0, 0));
        await execution.AcceptAsync(Event(2, 0.01m, 1, 0));
        Assert.That(execution.GetSnapshot().Rules.Single().PendingCount, Is.EqualTo(1));
        Assert.That(execution.GetSnapshot().FinalSummary, Is.Null);
        var summary = await execution.FinishAsync(reason);
        Assert.That(summary.EndReason, Is.EqualTo(reason));
        Assert.That(results.Single().Verdict, Is.EqualTo(expected));
        Assert.That(results.Single().ObservationSeconds, Is.EqualTo(0.01m));
        Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(0.11m));
    }

    [TestCase("time", "SOURCE_TIME_REGRESSION")]
    [TestCase("sequence", "SOURCE_SEQUENCE_INVALID")]
    [TestCase("missing", "SOURCE_TIME_MISSING")]
    [TestCase("issue", "SYNTHETIC_INPUT_GAP")]
    [TestCase("null-frame", "SOURCE_RECORD_INVALID")]
    [TestCase("wrong-kind", "SOURCE_RECORD_INVALID")]
    public async Task InvalidInputEndsExecutionWithoutOverwritingAnEarlierViolation(string error, string code)
    {
        var results = new List<ProtocolAssertionResult>();
        var execution = new ProtocolTestExecution(Definition(), Database(), DbcHash,
            (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
        await execution.AcceptAsync(Event(1, 0m, 0, 0));
        await execution.AcceptAsync(Event(2, 0.01m, 1, 0));
        var invalid = error switch
        {
            "time" => Event(3, 0.009m, 1, 5),
            "sequence" => Event(2, 0.02m, 1, 5),
            "missing" => Event(3, 0.02m, 1, 5) with { TimestampSeconds = null },
            "null-frame" => Event(3, 0.02m, 1, 5) with { Frame = null },
            "wrong-kind" => Event(3, 0.02m, 1, 5) with { Kind = IncrementalLogLineParseKind.RemoteFrame },
            _ => Event(3, 0.02m, 1, 5) with { IssueCode = code }
        };
        Assert.That(Assert.ThrowsAsync<ProtocolInputException>(async () => await execution.AcceptAsync(invalid))!.Code, Is.EqualTo(code));
        Assert.That(execution.GetSnapshot().State, Is.EqualTo(ProtocolExecutionState.Interrupted));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await execution.AcceptAsync(Event(4, 0.03m, 1, 5)));
        var summary = await execution.FinishAsync(ProtocolRunEndReason.Completed);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
        Assert.That(summary.InputIssues.Single().Code, Is.EqualTo(code));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
    }

    [Test]
    public async Task SlowResultConsumerDoesNotBlockSnapshotReads()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var execution = new ProtocolTestExecution(Definition(), Database(), DbcHash, async (_, _) =>
        { entered.TrySetResult(); await release.Task; });
        await execution.AcceptAsync(Event(1, 0m, 0, 5));
        var pending = execution.AcceptAsync(Event(2, 0.01m, 1, 5)).AsTask();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var read = Task.Run(execution.GetSnapshot);
            Assert.That((await read.WaitAsync(TimeSpan.FromSeconds(1))).FinalSummary, Is.Null);
        }
        finally { release.TrySetResult(); await pending; }
        Assert.That((await execution.FinishAsync(ProtocolRunEndReason.Completed)).Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
    }

    [Test]
    public async Task ExternalInputInterruptionCannotLeaveAnOverallPassAfterEarlierSuccessfulChecks()
    {
        var execution = new ProtocolTestExecution(Definition(), Database(), DbcHash, (_, _) => ValueTask.CompletedTask);
        await execution.AcceptAsync(Event(1, 0m, 0, 5));
        await execution.AcceptAsync(Event(2, 0.01m, 1, 5));
        var summary = await execution.FinishAsync(ProtocolRunEndReason.InputRejected);
        Assert.That(summary.Rules.Single().Passed, Is.EqualTo(1));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(summary.InputIssueCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ExactExternalFailureReasonAndEvidenceArePreserved()
    {
        var execution = new ProtocolTestExecution(Definition(), Database(), DbcHash, (_, _) => ValueTask.CompletedTask);
        var source = new ProtocolEvidenceSource("recording.part0001.asc", 42, 0, 0);
        var result = await execution.FinishAsync(ProtocolRunEndReason.InputRejected,
            interruption: new("ONLINE_DEVICE_DISCONNECTED", source));
        Assert.That(result.InputIssues.Single(), Is.EqualTo(new ProtocolInputIssue("ONLINE_DEVICE_DISCONNECTED", source)));
        Assert.That(execution.GetSnapshot().FailureCode, Is.EqualTo("ONLINE_DEVICE_DISCONNECTED"));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await execution.AcceptAsync(Event(1, 0m, 0, 5)));
    }

    [Test]
    public async Task AControlFlowCancellationDoesNotMislabelADeviceFailureAsUserStop()
    {
        using var cancellation = new CancellationTokenSource();
        var interrupt = true;
        var results = new List<ProtocolAssertionResult>();
        var execution = new ProtocolTestExecution(Definition(), Database(), DbcHash, (result, token) =>
        {
            if (interrupt) { interrupt = false; cancellation.Cancel(); token.ThrowIfCancellationRequested(); }
            results.Add(result); return ValueTask.CompletedTask;
        });
        await execution.AcceptAsync(Event(1, 0m, 0, 5));
        Assert.ThrowsAsync<OperationCanceledException>(async () => await execution.AcceptAsync(Event(2, 0.01m, 1, 5), cancellation.Token));
        var summary = await execution.FinishAsync(ProtocolRunEndReason.InputRejected,
            interruption: new("ONLINE_DEVICE_DISCONNECTED", null));
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
        Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
    }

    [TestCase("empty")]
    [TestCase("duplicate")]
    [TestCase("missing")]
    [TestCase("disabled")]
    public void InvalidRuleSelectionsAreRejectedBeforeExecutionStarts(string kind)
    {
        var definition = Definition(); var id = definition.Rules[0].Id;
        if (kind == "disabled") definition = definition with { Rules = [definition.Rules[0] with { Enabled = false }] };
        IReadOnlyCollection<Guid> selected = kind switch
        { "empty" => [], "duplicate" => [id, id], "missing" => [Guid.NewGuid()], _ => [id] };
        var error = Assert.Throws<ProtocolTestConfigurationException>(() => new ProtocolTestExecution(
            definition, Database(), DbcHash, (_, _) => ValueTask.CompletedTask, selectedRuleIds: selected));
        Assert.That(error!.Issues.Single().Code, Is.EqualTo("RULE_SELECTION_INVALID"));
    }

    [Test]
    public async Task RecoverableConsumerFailureRetainsTheDecisionButCannotClaimAnOverallPass()
    {
        var root = Path.Combine(Path.GetTempPath(), "stream-output-" + Guid.NewGuid().ToString("N"));
        var definition = Definition(); var runId = Guid.NewGuid();
        try
        {
            await using (var writer = await ProtocolRunResultWriter.CreateAsync(root, runId, definition))
            {
                var fail = true;
                var execution = new ProtocolTestExecution(definition, Database(), DbcHash, async (result, token) =>
                {
                    if (fail) { fail = false; throw new IOException("Synthetic result consumer interruption."); }
                    await writer.AppendAssertionAsync(result, token);
                }, runId: runId);
                await execution.AcceptAsync(Event(1, 0m, 0, 5));
                Assert.ThrowsAsync<IOException>(async () => await execution.AcceptAsync(Event(2, 0.01m, 1, 5)));
                var summary = await execution.FinishAsync(ProtocolRunEndReason.Completed);
                Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
                Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Indeterminate));
                Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1));
                Assert.That(summary.Rules.Single().Passed, Is.EqualTo(1));
                await writer.CompleteAsync(summary);
            }
            await using var reader = await ProtocolRunResultReader.OpenAsync(root);
            Assert.That(reader.AssertionCount, Is.EqualTo(1));
            Assert.That(reader.Summary!.InputIssues.Single().Code, Is.EqualTo("RESULT_CONSUMER_FAILED"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Test]
    public async Task LegacyEvidenceWithoutOnlineMetadataStillReadsButMandatoryFieldsRemainRequired()
    {
        var root = Path.Combine(Path.GetTempPath(), "legacy-stream-" + Guid.NewGuid().ToString("N"));
        try
        {
            var definition = Definition(); var id = Guid.NewGuid();
            await using (var writer = await ProtocolRunResultWriter.CreateAsync(root, id, definition))
            {
                var execution = new ProtocolTestExecution(definition, Database(), DbcHash, writer.AppendAssertionAsync, runId: id);
                await execution.AcceptAsync(Event(1, 0m, 0, 5));
                await execution.AcceptAsync(Event(2, 0.01m, 1, 5));
                await writer.CompleteAsync(await execution.FinishAsync(ProtocolRunEndReason.Completed));
            }
            var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(root, "assertions.jsonl")))!;
            void RemoveOnline(System.Text.Json.Nodes.JsonNode? node)
            {
                if (node is System.Text.Json.Nodes.JsonObject obj)
                {
                    obj.Remove("Online");
                    foreach (var child in obj.ToArray()) RemoveOnline(child.Value);
                }
                else if (node is System.Text.Json.Nodes.JsonArray array) foreach (var child in array) RemoveOnline(child);
            }
            RemoveOnline(json);
            async Task SaveLegacyRecord()
            {
                var payload = System.Text.Encoding.UTF8.GetBytes(json.ToJsonString() + "\n");
                var index = await File.ReadAllBytesAsync(Path.Combine(root, "assertions.index"));
                Assert.That(index.Length, Is.EqualTo(72), "This legacy fixture contains one V1 index entry.");
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(index.AsSpan(16), payload.Length);
                System.Security.Cryptography.SHA256.HashData(payload).CopyTo(index, 40);
                await File.WriteAllBytesAsync(Path.Combine(root, "assertions.jsonl"), payload);
                await File.WriteAllBytesAsync(Path.Combine(root, "assertions.index"), index);
                var completionPath = Path.Combine(root, "completion.json");
                var completion = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(completionPath))!;
                completion["AssertionsHash"] = TestCaseSerializer.ContentHash(payload);
                completion["AssertionIndexHash"] = TestCaseSerializer.ContentHash(index);
                await File.WriteAllTextAsync(completionPath, completion.ToJsonString());
            }
            await SaveLegacyRecord();
            await using (var reader = await ProtocolRunResultReader.OpenAsync(root))
            {
                var restored = (await reader.ReadAssertionsPageAsync(0, 10)).Entries.Single();
                Assert.That(reader.IsFinalized, Is.True);
                Assert.That(restored.TriggerSource.Online, Is.Null);
                Assert.That(restored.Target!.Source.FirstLine, Is.EqualTo(2));
            }
            json["TriggerSource"]!.AsObject().Remove("FirstLine");
            await SaveLegacyRecord();
            Assert.ThrowsAsync<InvalidDataException>(async () => { await using var _ = await ProtocolRunResultReader.OpenAsync(root); });
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    internal static TestCaseDefinition Definition() => new()
    {
        Name = "Streaming execution", Dbc = new("stream.dbc", DbcHash),
        Rules = [new() { Name = "A entry checks physical B", Trigger = new()
        { Signal = new(0x100, CanFrameFormat.Standard, null, "Control", "A", ""), Value = TestOperand.Numeric(1) },
            Target = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Control", "B", "V"), Value = TestOperand.Numeric(13) } }]
    };

    internal static CanDatabase Database() => new([new CanMessageDefinition(0x100, CanFrameFormat.Standard,
        "Control", 2, "ECU", [Signal("A", 0, 1, 0, ""), Signal("B", 8, 2, 3, "V")])]);

    private static CanSignalDefinition Signal(string name, int bit, double factor, double offset, string unit) =>
        new(name, bit, 8, SignalByteOrder.Intel, false, factor, offset, null, null, unit, [], []);

    internal static LogRecordEvent Event(long number, decimal seconds, byte a, byte b) =>
        new(new("stream.asc", number, number, number, ""), IncrementalLogLineParseKind.DataFrame,
            CanFrame.CreateDataFrame((double)seconds, 0x100, CanFrameFormat.Standard, [a, b]), seconds, null, null);
}
