using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class ProtocolTerminalDeliveryTests
{
    private string root = null!;
    [SetUp] public void SetUp() { root = Path.Combine(Path.GetTempPath(), "protocol-terminal-delivery-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TearDown] public void TearDown() => Directory.Delete(root, true);

    [Test]
    public async Task CancelingDebouncedResponseSubmissionRetainsThePassAndFinalizesTheStore()
    {
        var result = await RunInterruptedSubmission(TestAssertionMode.TimedResponse, 20,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 CAN 1 Status: active\n");
        Assert.That(result.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(result.Rows.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(result.Rows.Single().ObservationSeconds, Is.EqualTo(1.01m));
        Assert.That(result.Rows.Single().HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().Passed, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().PendingCount, Is.Zero);
        Assert.That(result.AuditCount, Is.Zero);
        Assert.That(result.Attempts, Is.EqualTo(2));
    }

    [TestCase(TestAssertionMode.ImmediateState)]
    [TestCase(TestAssertionMode.ContinuousHold)]
    public async Task CancelingZeroDebounceInitialViolationCannotSilentlyFinalizeAnEmptyStore(TestAssertionMode mode)
    {
        var result = await RunInterruptedSubmission(mode, 0,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.02 CAN 1 Status: active\n");
        Assert.That(result.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(result.Rows, Has.Count.EqualTo(1), "The initial violation must survive cancellation of its first submission.");
        Assert.That(result.Rows.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(result.Rows.Single().TriggerSeconds, Is.EqualTo(1m));
        Assert.That(result.Rows.Single().ObservationSeconds, Is.EqualTo(1m));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().Violations, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().PendingCount, Is.Zero);
        Assert.That(result.AuditCount, Is.Zero);
        Assert.That(result.Attempts, Is.EqualTo(2));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CancelingDebouncedImmediateSubmissionRetainsTheOriginalVerdict(bool bad)
    {
        var result = await RunInterruptedSubmission(TestAssertionMode.ImmediateState, 20,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 " + (bad ? "00" : "01") + "\n1 1 100 Rx d 1 01\n1.02 CAN 1 Status: active\n");
        Assert.That(result.Rows.Single().Verdict, Is.EqualTo(bad ? ProtocolAssertionVerdict.Violation : ProtocolAssertionVerdict.Pass));
        Assert.That(result.Rows.Single().Target!.SampleSeconds, Is.EqualTo(0.995m));
        Assert.That(result.Rows.Single().HoldConfirmationSeconds, Is.EqualTo(1.02m));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().PendingCount, Is.Zero);
        Assert.That(result.AuditCount, Is.Zero);
        Assert.That(result.Attempts, Is.EqualTo(2));
    }

    [TestCase(TestAssertionMode.ImmediateState, "01", ProtocolAssertionVerdict.Pass)]
    [TestCase(TestAssertionMode.ImmediateState, "", ProtocolAssertionVerdict.Indeterminate)]
    [TestCase(TestAssertionMode.ContinuousHold, "", ProtocolAssertionVerdict.Indeterminate)]
    public async Task ZeroDebounceAlsoRetainsPassAndUnknownTerminalResults(TestAssertionMode mode, string payload, ProtocolAssertionVerdict verdict)
    {
        var result = await RunInterruptedSubmission(mode, 0,
            "0.99 1 100 Rx d 1 00\n" + (payload.Length > 0 ? "0.995 1 101 Rx d 1 " + payload + "\n" : "") +
            "1 1 100 Rx d 1 01\n1.02 CAN 1 Status: active\n");
        Assert.That(result.Rows.Single().Verdict, Is.EqualTo(verdict));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().PendingCount, Is.Zero);
        Assert.That(result.AuditCount, Is.Zero);
        Assert.That(result.Attempts, Is.EqualTo(2));
    }

    [TestCase(TestAssertionMode.ImmediateState, 0)]
    [TestCase(TestAssertionMode.ImmediateState, 20)]
    [TestCase(TestAssertionMode.TimedResponse, 20)]
    [TestCase(TestAssertionMode.ContinuousHold, 0)]
    [TestCase(TestAssertionMode.ContinuousHold, 20)]
    [TestCase(TestAssertionMode.ContinuousConstraint, 0)]
    [TestCase(TestAssertionMode.ContinuousConstraint, 20)]
    public async Task CancelingAPartialAssertionWriteRollsBackThenRecoversExactlyOneResult(TestAssertionMode mode, double debounce)
    {
        var result = await RunInterruptedSubmission(mode, debounce,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 CAN 1 Status: active\n",
            SubmissionInterruption.PartialBody);
        Assert.That(result.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(result.Rows, Has.Count.EqualTo(1));
        Assert.That(result.Rows.Single().Verdict, Is.EqualTo(mode == TestAssertionMode.TimedResponse ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().PendingCount, Is.Zero);
        Assert.That(result.AuditCount, Is.Zero);
        Assert.That(result.Attempts, Is.EqualTo(2));
    }

    [TestCase(TestAssertionMode.ImmediateState, 0)]
    [TestCase(TestAssertionMode.ImmediateState, 20)]
    [TestCase(TestAssertionMode.TimedResponse, 20)]
    [TestCase(TestAssertionMode.ContinuousHold, 0)]
    [TestCase(TestAssertionMode.ContinuousHold, 20)]
    [TestCase(TestAssertionMode.ContinuousConstraint, 0)]
    [TestCase(TestAssertionMode.ContinuousConstraint, 20)]
    public async Task CancellationAtIndexCommitCannotDuplicateTheCommittedResult(TestAssertionMode mode, double debounce)
    {
        var result = await RunInterruptedSubmission(mode, debounce,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 CAN 1 Status: active\n",
            SubmissionInterruption.IndexCommit);
        Assert.That(result.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(result.Rows, Has.Count.EqualTo(1));
        Assert.That(result.Rows.Single().Verdict, Is.EqualTo(mode == TestAssertionMode.TimedResponse ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation));
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().PendingCount, Is.Zero);
        Assert.That(result.AuditCount, Is.Zero);
        Assert.That(result.Attempts, Is.EqualTo(1));
    }

    [TestCase(TestAssertionMode.ImmediateState, 0)]
    [TestCase(TestAssertionMode.ImmediateState, 20)]
    [TestCase(TestAssertionMode.TimedResponse, 20)]
    [TestCase(TestAssertionMode.ContinuousHold, 0)]
    [TestCase(TestAssertionMode.ContinuousHold, 20)]
    public async Task FailedSubmissionRemainsPendingWithoutInventingDeliveredResults(TestAssertionMode mode, double debounce)
    {
        var result = await RunInterruptedSubmission(mode, debounce,
            "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 CAN 1 Status: active\n",
            SubmissionInterruption.OutputFailure);
        Assert.That(result.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(result.Rows, Is.Empty);
        Assert.That(result.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(result.Summary.Rules.Single().Passed, Is.Zero);
        Assert.That(result.Summary.Rules.Single().Violations, Is.Zero);
        Assert.That(result.Summary.Rules.Single().PendingCount, Is.EqualTo(1));
        Assert.That(result.AuditCount, Is.Zero);
        Assert.That(result.Attempts, Is.EqualTo(1));
    }

    private async Task<(ProtocolRunSummary Summary, IReadOnlyList<ProtocolAssertionResult> Rows, long AuditCount, int Attempts)> RunInterruptedSubmission(
        TestAssertionMode mode, double debounce, string frames, SubmissionInterruption interruption = SubmissionInterruption.BeforeAppend)
    {
        var dbc = Path.Combine(root, "independent.dbc"); var asc = Path.Combine(root, "independent.asc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Condition: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 257 Target: 8 ECU\n SG_ B : 0|8@1+ (1,0) [0|255] \"\" ECU\n");
        await File.WriteAllTextAsync(asc, "base hex timestamps absolute\n" + frames);
        var definition = new TestCaseDefinition { Name = "Independent terminal delivery", Dbc = new("independent.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
            Rules = [new() { Name = "Canceled terminal submission", AssertionMode = mode, HoldMilliseconds = TestOperand.Numeric(debounce),
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) },
                ResponseMilliseconds = mode == TestAssertionMode.TimedResponse ? TestOperand.Numeric(50) : null,
                ResponseSatisfaction = mode == TestAssertionMode.TimedResponse ? TestResponseSatisfaction.ReceiveExpectedValue : null,
                RetriggerPolicy = mode == TestAssertionMode.TimedResponse ? TestRetriggerPolicy.Independent : null,
                ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(20) : null }] };
        using var cancellation = new CancellationTokenSource();
        var runId = Guid.NewGuid(); var path = Path.Combine(root, "result"); var attempts = 0;
        ProtocolRunSummary summary;
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, runId, definition,
            fileFactory: new InterruptedFiles(interruption, cancellation.Cancel)))
        {
            summary = await new OfflineProtocolTestRunner().RunAsync(definition, dbc, new(asc), async (row, token) =>
            {
                attempts++;
                if (interruption == SubmissionInterruption.OutputFailure) throw new IOException("Synthetic terminal submission failure");
                if (interruption == SubmissionInterruption.BeforeAppend && attempts == 1) { cancellation.Cancel(); token.ThrowIfCancellationRequested(); }
                await writer.AppendAssertionAsync(row, token);
            }, cancellation.Token, writer.AppendAuditAsync, requestedRunId: runId);
            await writer.CompleteAsync(summary);
        }
        await using var reader = await ProtocolRunResultReader.OpenAsync(path);
        Assert.That(reader.IsFinalized, Is.True);
        Assert.That(reader.Summary!.RunId, Is.EqualTo(runId));
        return (summary, (await reader.ReadAssertionsPageAsync(0, 10)).Entries, reader.AuditCount, attempts);
    }

    private enum SubmissionInterruption { BeforeAppend, PartialBody, IndexCommit, OutputFailure }
    private sealed class InterruptedFiles(SubmissionInterruption interruption, Action cancel) : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path) => new InterruptedStream(path, interruption, cancel);
    }
    private sealed class InterruptedStream(string path, SubmissionInterruption interruption, Action cancel)
        : FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.Asynchronous)
    {
        private int writes;
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            writes++;
            if (interruption == SubmissionInterruption.PartialBody && Name.EndsWith("assertions.jsonl") && writes == 1)
            {
                await base.WriteAsync(buffer[..(buffer.Length / 2)], CancellationToken.None);
                cancel(); token.ThrowIfCancellationRequested();
            }
            await base.WriteAsync(buffer, token);
            if (interruption == SubmissionInterruption.IndexCommit && Name.EndsWith("assertions.index") && writes == 2) cancel();
        }
    }
}
