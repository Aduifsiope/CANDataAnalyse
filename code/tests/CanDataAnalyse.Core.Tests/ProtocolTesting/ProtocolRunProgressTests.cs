using System.Diagnostics;
using System.Globalization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class ProtocolRunProgressTests
{
    private string directory = null!;
    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "protocol-progress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }
    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [Test]
    public async Task SyntheticPassReportsOrderedStagesAndExactCommittedCounts()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var progress = new Observer();
        var id = Guid.NewGuid();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.Dbc, new(input.Log),
            (_, _) => ValueTask.CompletedTask, requestedRunId: id, progress: progress);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(progress.Values.Select(p => p.Stage).Distinct(), Is.EqualTo(new[]
        { ProtocolRunStage.PreparingInput, ProtocolRunStage.VerifyingInput, ProtocolRunStage.Replaying,
            ProtocolRunStage.Finalizing, ProtocolRunStage.Finished }));
        Assert.That(progress.Values.All(p => p.RunId == id), Is.True);
        var final = progress.Values.Last();
        Assert.That(final.ProcessedRecords, Is.EqualTo(6));
        Assert.That(final.AssertionCount, Is.EqualTo(1));
        Assert.That(final.TriggerAuditCount, Is.Zero);
        Assert.That(final.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
        Assert.That(final.Percent, Is.EqualTo(100));
        foreach (var stage in new[] { ProtocolRunStage.VerifyingInput, ProtocolRunStage.Replaying })
            Assert.That(progress.Values.Where(p => p.Stage == stage).Select(p => p.ProcessedRecords), Is.Ordered);
    }

    [Test]
    public async Task ThrowingProgressObserverCannotChangeSyntheticVerdict()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01");
        var observer = new Observer { Throw = true };
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.Dbc, new(input.Log),
            (_, _) => ValueTask.CompletedTask, progress: observer);
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
        Assert.That(observer.Values.Last().ObserverFailed, Is.True);
    }

    [Test]
    public async Task CancelAfterSyntheticResultReportsCanceledWithoutInventingMoreResults()
    {
        var input = await CreateInput("0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 1 01\n1 1 100 Rx d 1 01\n1.01 1 100 Rx d 1 00");
        using var cancellation = new CancellationTokenSource();
        var progress = new Observer();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.Dbc, new(input.Log),
            (_, _) => { cancellation.Cancel(); return ValueTask.CompletedTask; }, cancellation.Token, progress: progress);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(progress.Values.Last().EndReason, Is.EqualTo(ProtocolRunEndReason.Canceled));
        Assert.That(progress.Values.Last().AssertionCount, Is.EqualTo(1));
        Assert.That(progress.Values.Last().Percent, Is.Null);
    }

    [Test]
    public async Task MalformedSyntheticSourceFinishesRejectedWithoutReplayStage()
    {
        var input = await CreateInput("1 1 100 Rx d 2 01");
        var progress = new ProtocolRunProgressState();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.Dbc, new(input.Log),
            (_, _) => ValueTask.CompletedTask, progress: progress);
        Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.InputRejected));
        Assert.That(progress.Latest!.Stage, Is.EqualTo(ProtocolRunStage.Finished));
        Assert.That(progress.Latest.AssertionCount, Is.Zero);
        Assert.That(progress.Latest.Percent, Is.Null);
    }

    [Test]
    public async Task SyntheticHighRateFramesDoNotPublishPerFrameNotifications()
    {
        var frames = string.Join('\n', Enumerable.Range(0, 20000).Select(i =>
            $"{(i / 1000m).ToString(CultureInfo.InvariantCulture)} 1 100 Rx d 1 00"));
        var input = await CreateInput(frames);
        var progress = new Observer();
        var elapsed = Stopwatch.StartNew();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.Dbc, new(input.Log),
            (_, _) => ValueTask.CompletedTask, progress: progress);
        elapsed.Stop();
        Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.NoEffectiveVerdict));
        Assert.That(progress.Values.Count, Is.LessThanOrEqualTo((int)(elapsed.ElapsedMilliseconds / 100) + 12));
        Assert.That(progress.Values.Last().ProcessedRecords, Is.EqualTo(20003));
    }

    private async Task<(TestCaseDefinition Definition, string Dbc, string Log)> CreateInput(string frames)
    {
        var dbc = Path.Combine(directory, "progress.dbc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var log = Path.Combine(directory, "progress.asc");
        await File.WriteAllTextAsync(log, "date Tue Oct 13 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n" + frames);
        return (new()
        {
            Name = "Independent progress boundary",
            Dbc = new("progress.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
            Rules = [new()
            {
                Name = "Immediate",
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) }
            }]
        }, dbc, log);
    }
    private sealed class Observer : IProgress<ProtocolRunProgress>
    {
        public List<ProtocolRunProgress> Values { get; } = [];
        public bool Throw { get; init; }
        public void Report(ProtocolRunProgress value)
        {
            Values.Add(value);
            if (Throw) throw new InvalidOperationException("Synthetic observer failure");
        }
    }
}
