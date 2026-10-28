using System.IO;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class StoredProtocolRunTests
{
    private string directory = null!;

    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "stored-protocol-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [Test]
    public async Task SyntheticFramesAreStoredAndCanBeReopenedWithoutChangingTheirVerdicts()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1.0 1 100 Rx d 1 01\n" +
            "1.01 1 100 Rx d 1 00\n1.015 1 101 Rx d 1 00\n1.02 1 100 Rx d 1 01");
        var saved = await new OfflineProtocolTestService().RunToStoreAsync(input.Definition, input.DbcPath,
            new(input.LogPath), Path.Combine(directory, "result"));
        Assert.That(saved.IsFinalized, Is.True);
        Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
        await using var reopened = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
        Assert.That(reopened.IsFinalized, Is.True);
        Assert.That(reopened.Summary!.RunId, Is.EqualTo(saved.Summary.RunId));
        Assert.That(reopened.Definition.Id, Is.EqualTo(input.Definition.Id));
        var first = await reopened.ReadAssertionsPageAsync(0, 1);
        var second = await reopened.ReadAssertionsPageAsync(1, 1);
        Assert.That(first.TotalCount, Is.EqualTo(2));
        Assert.That(first.Entries.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
        Assert.That(first.Entries.Single().TriggerSeconds, Is.EqualTo(1m));
        Assert.That(first.Entries.Single().TriggerSource.FirstLine, Is.EqualTo(6));
        Assert.That(second.Entries.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        Assert.That(second.Entries.Single().TriggerSeconds, Is.EqualTo(1.02m));
        Assert.That(second.Entries.Single().Target!.Source.FirstLine, Is.EqualTo(8));
        Assert.That((await reopened.ReadAssertionsPageAsync(2, 1)).Entries, Is.Empty);
        Assert.That(reopened.Summary.CaseContentHash, Is.EqualTo(TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(input.Definition))));
    }

    [Test]
    public async Task SavedProgressFinishesOnlyAfterTheRunCanBeReopened()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var output = Path.Combine(directory, "result");
        var progress = new SavedProgress(output);
        var saved = await new OfflineProtocolTestService().RunToStoreAsync(input.Definition, input.DbcPath,
            new(input.LogPath), output, progress: progress);
        Assert.That(progress.ReopenFailure, Is.Null);
        Assert.That(progress.Values.Count(p => p.Stage == ProtocolRunStage.Finished), Is.EqualTo(1));
        Assert.That(progress.Values.Last().AssertionCount, Is.EqualTo(1));
        Assert.That(progress.Values.Last().EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
        Assert.That(progress.Values.All(p => p.RunId == saved.Summary.RunId), Is.True);
    }

    [TestCase(TestAssertionMode.TimedResponse, 20)]
    [TestCase(TestAssertionMode.ImmediateState, 20)]
    [TestCase(TestAssertionMode.ImmediateState, 0)]
    [TestCase(TestAssertionMode.ContinuousHold, 0)]
    public async Task CancellationDuringTerminalWriteStillProducesACompleteReusableRun(TestAssertionMode mode, double debounce)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 01\n1.02 CAN 1 Status: active");
        var rule = input.Definition.Rules.Single() with { AssertionMode = mode, HoldMilliseconds = TestOperand.Numeric(debounce),
            ResponseMilliseconds = mode == TestAssertionMode.TimedResponse ? TestOperand.Numeric(50) : null,
            ResponseSatisfaction = mode == TestAssertionMode.TimedResponse ? TestResponseSatisfaction.ReceiveExpectedValue : null,
            RetriggerPolicy = mode == TestAssertionMode.TimedResponse ? TestRetriggerPolicy.Independent : null,
            ContinuousMilliseconds = mode == TestAssertionMode.ContinuousHold ? TestOperand.Numeric(20) : null };
        using var cancellation = new CancellationTokenSource();
        var saved = await new OfflineProtocolTestService().RunToStoreAsync(input.Definition with { Rules = [rule] }, input.DbcPath,
            new(input.LogPath), Path.Combine(directory, "result"), cancellation.Token, fileFactory: new CancelOnceFiles(cancellation.Cancel));
        Assert.That(saved.IsFinalized, Is.True);
        Assert.That(saved.StorageErrorCode, Is.Null);
        Assert.That(saved.RetainedAssertionCount, Is.EqualTo(1));
        Assert.That(saved.RetainedAuditCount, Is.Zero);
        Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(saved.Summary.Rules.Single().TriggerCount, Is.EqualTo(1));
        Assert.That(saved.Summary.Rules.Single().PendingCount, Is.Zero);
        await using var reopened = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
        Assert.That(reopened.IsFinalized, Is.True);
        var row = (await reopened.ReadAssertionsPageAsync(0, 10)).Entries.Single();
        Assert.That(row.Verdict, Is.EqualTo(mode == TestAssertionMode.TimedResponse ? ProtocolAssertionVerdict.Pass : ProtocolAssertionVerdict.Violation));
        Assert.That(row.HoldConfirmationSeconds, Is.EqualTo(1m + (decimal)debounce / 1000));
    }

    [TestCase("not-triggered", 0, 0, ProtocolRunVerdict.NoEffectiveVerdict)]
    [TestCase("short-pulse", 0, 1, ProtocolRunVerdict.NoEffectiveVerdict)]
    [TestCase("eof-waiting", 1, 0, ProtocolRunVerdict.Indeterminate)]
    [TestCase("ignore-overlap", 1, 1, ProtocolRunVerdict.Pass)]
    [TestCase("restart", 2, 0, ProtocolRunVerdict.Pass)]
    [TestCase("invalid-source", 0, 0, ProtocolRunVerdict.Indeterminate)]
    public async Task IndependentSyntheticOutcomesSurviveStorage(string scenario, int assertions, int audits, ProtocolRunVerdict verdict)
    {
        var frames = scenario switch
        {
            "not-triggered" => "1 1 100 Rx d 1 00",
            "short-pulse" => "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.019 1 100 Rx d 1 00\n1.021 1 200 Rx d 1 00",
            "eof-waiting" => "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.05 1 200 Rx d 1 00",
            "invalid-source" => "1 1 100 Rx d 2 01",
            _ => "0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00\n1.02 1 100 Rx d 1 01\n1.03 1 101 Rx d 1 01"
        };
        var input = await CreateInput(frames);
        var rule = input.Definition.Rules[0];
        if (scenario == "short-pulse") rule = rule with { HoldMilliseconds = TestOperand.Numeric(20) };
        if (scenario is "ignore-overlap" or "restart" or "eof-waiting") rule = rule with
        {
            AssertionMode = TestAssertionMode.TimedResponse, ResponseMilliseconds = TestOperand.Numeric(100),
            ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue,
            RetriggerPolicy = scenario == "ignore-overlap" ? TestRetriggerPolicy.IgnoreOverlap :
                scenario == "restart" ? TestRetriggerPolicy.Restart : TestRetriggerPolicy.Independent
        };
        var saved = await new OfflineProtocolTestService().RunToStoreAsync(input.Definition with { Rules = [rule] }, input.DbcPath,
            new(input.LogPath), Path.Combine(directory, "result"));
        Assert.That(saved.IsFinalized, Is.True);
        Assert.That(saved.Summary.Verdict, Is.EqualTo(verdict));
        await using var reopened = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
        var page = await reopened.ReadAssertionsPageAsync(0, 100);
        var auditPage = await reopened.ReadAuditsPageAsync(0, 100);
        Assert.That(page.TotalCount, Is.EqualTo(assertions));
        Assert.That(auditPage.TotalCount, Is.EqualTo(audits));
        Assert.That(reopened.Summary!.Rules.Single(), Is.EqualTo(saved.Summary.Rules.Single()));
        if (scenario == "short-pulse") Assert.That(auditPage.Entries.Single().Kind, Is.EqualTo(ProtocolTriggerAuditKind.ShortPulse));
        if (scenario == "ignore-overlap") Assert.That(auditPage.Entries.Single().Kind, Is.EqualTo(ProtocolTriggerAuditKind.OverlapIgnored));
        if (scenario == "restart") Assert.That(page.Entries.Select(p => p.Verdict), Is.EqualTo(new[] { ProtocolAssertionVerdict.Replaced, ProtocolAssertionVerdict.Pass }));
        if (scenario == "eof-waiting") Assert.That(page.Entries.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Indeterminate));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CancelAtFinalizationRetainsExactlyOneCanceledInstanceOrCandidate(bool triggerHolding)
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 00\n1 1 100 Rx d 1 01\n1.01 1 200 Rx d 1 00");
        var definition = input.Definition with { Rules = [input.Definition.Rules[0] with
        {
            AssertionMode = TestAssertionMode.TimedResponse, ResponseMilliseconds = TestOperand.Numeric(100),
            ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue, RetriggerPolicy = TestRetriggerPolicy.Independent,
            HoldMilliseconds = TestOperand.Numeric(triggerHolding ? 20 : 0)
        }] };
        using var cancellation = new CancellationTokenSource();
        var saved = await new OfflineProtocolTestService().RunToStoreAsync(definition, input.DbcPath, new(input.LogPath),
            Path.Combine(directory, "result"), cancellation.Token, progress: new ActionProgress(value =>
            { if (value.Stage == ProtocolRunStage.Finalizing) cancellation.Cancel(); }));
        Assert.That(saved.IsFinalized, Is.True);
        Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(saved.Summary.Rules.Single().CanceledCount, Is.EqualTo(1));
        await using var reopened = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
        Assert.That(reopened.AssertionCount, Is.EqualTo(triggerHolding ? 0 : 1));
        Assert.That(reopened.AuditCount, Is.EqualTo(triggerHolding ? 1 : 0));
        if (triggerHolding) Assert.That((await reopened.ReadAuditsPageAsync(0, 1)).Entries.Single().Kind, Is.EqualTo(ProtocolTriggerAuditKind.HoldCanceled));
        else Assert.That((await reopened.ReadAssertionsPageAsync(0, 1)).Entries.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Canceled));
    }

    [Test]
    public async Task FailingResultDiskDoesNotInventACanViolationOrACompletedRun()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var progress = new ProtocolRunProgressState();
        var saved = await new OfflineProtocolTestService().RunToStoreAsync(input.Definition, input.DbcPath, new(input.LogPath),
            Path.Combine(directory, "result"), fileFactory: new FaultFiles(), progress: progress);
        Assert.That(saved.IsFinalized, Is.False);
        Assert.That(saved.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(saved.Summary.Rules.Single().Violations, Is.Zero);
        Assert.That(saved.RetainedAssertionCount, Is.Zero);
        Assert.That(progress.Latest!.EndReason, Is.EqualTo(ProtocolRunEndReason.OutputFailed));
        Assert.That(progress.Latest.AssertionCount, Is.Zero);
        await using var reopened = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
        Assert.That(reopened.IsFinalized, Is.False);
        Assert.That(reopened.Summary, Is.Null);
        Assert.That(reopened.AssertionCount, Is.Zero);
    }

    [Test]
    public async Task CsvTemplateIsFrozenBeforeResultFilesAreCreated()
    {
        var input = await CreateInput("");
        var csv = Path.Combine(directory, "input.csv");
        await File.WriteAllTextAsync(csv, "0.99,100,1,00,data\n0.995,101,1,01,data\n1,100,1,01,data");
        var aliases = new List<string> { "data" };
        var template = new CsvTemplate("Synthetic", CsvFileEncoding.Utf8, ",", 0,
            new(1, 2, 3, 4, FrameKind: 5), CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes,
            FrameTextMappings: CsvFrameTextMappings.Default with { DataFrameAliases = aliases });
        var saved = await new OfflineProtocolTestService().RunToStoreAsync(input.Definition, input.DbcPath, new(csv, template),
            Path.Combine(directory, "result"), fileFactory: new MutatingFiles(() => aliases[0] = "other"));
        Assert.That(aliases[0], Is.EqualTo("other"));
        Assert.That(saved.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(saved.RetainedAssertionCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ReopenedRunKeepsOverridesWithoutChangingTheStoredDefinitionDefaults()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var definition = input.Definition with
        {
            Parameters = [new() { Name = "expected", Type = TestParameterType.Number, DefaultValue = TestOperand.Numeric(0) }],
            Rules = [input.Definition.Rules[0] with { Target = input.Definition.Rules[0].Target with { Value = TestOperand.Reference("expected") } }]
        };
        var saved = await new OfflineProtocolTestService().RunToStoreAsync(definition, input.DbcPath, new(input.LogPath),
            Path.Combine(directory, "result"), parameterOverrides: new Dictionary<string, TestOperand> { ["expected"] = TestOperand.Numeric(1) });
        await using var reopened = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
        Assert.That(reopened.Summary!.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(reopened.Definition.Parameters.Single().DefaultValue.Number, Is.EqualTo(0));
        Assert.That(reopened.Summary.Parameters.Single().Value.Number, Is.EqualTo(1));
        Assert.That(reopened.Summary.Parameters.Single().Source, Is.EqualTo(ProtocolRunParameterSource.Override));
        Assert.That(reopened.Summary.CaseContentHash, Is.EqualTo(TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(definition))));
    }

    private sealed class ActionProgress(Action<ProtocolRunProgress> report) : IProgress<ProtocolRunProgress>
    { public void Report(ProtocolRunProgress value) => report(value); }
    private sealed class MutatingFiles(Action mutate) : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path)
        {
            mutate();
            return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        }
    }
    private sealed class FaultFiles : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path) => path.EndsWith("assertions.jsonl", StringComparison.Ordinal)
            ? new FaultStream(path) : new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
    }
    private sealed class FaultStream(string path) : FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read)
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new IOException("Synthetic result disk failure"));
    }

    private sealed class CancelOnceFiles(Action cancel) : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path) => path.EndsWith("assertions.jsonl", StringComparison.Ordinal)
            ? new CancelOnceStream(path, cancel) : new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
    }
    private sealed class CancelOnceStream(string path, Action cancel) : FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read)
    {
        private bool interrupted;
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            if (!interrupted)
            {
                interrupted = true;
                await base.WriteAsync(buffer[..(buffer.Length / 2)], CancellationToken.None);
                cancel(); token.ThrowIfCancellationRequested();
            }
            await base.WriteAsync(buffer, token);
        }
    }

    private sealed class SavedProgress(string path) : IProgress<ProtocolRunProgress>
    {
        public List<ProtocolRunProgress> Values { get; } = [];
        public Exception? ReopenFailure { get; private set; }
        public void Report(ProtocolRunProgress value)
        {
            Values.Add(value);
            if (value.Stage != ProtocolRunStage.Finished) return;
            try
            {
                var reader = ProtocolRunResultReader.OpenAsync(path).GetAwaiter().GetResult();
                reader.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            catch (Exception exception) { ReopenFailure = exception; }
        }
    }

    private async Task<(TestCaseDefinition Definition, string DbcPath, string LogPath)> CreateInput(string frames)
    {
        var dbcPath = Path.Combine(directory, "boundary.dbc");
        await File.WriteAllTextAsync(dbcPath, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var logPath = Path.Combine(directory, "boundary.asc");
        await File.WriteAllTextAsync(logPath, "date Tue Oct 13 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" + frames);
        return (new()
        {
            Name = "Independent stored run",
            Dbc = new("boundary.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbcPath))),
            Rules = [new()
            {
                Name = "Synthetic immediate assertion",
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) }
            }]
        }, dbcPath, logPath);
    }
}
