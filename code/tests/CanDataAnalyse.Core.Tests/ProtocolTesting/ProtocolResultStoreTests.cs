using System.IO;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class ProtocolResultStoreTests
{
    private string directory = null!;

    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "protocol-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }
    [TearDown]
    public void TearDown() => Directory.Delete(directory, true);

    [Test]
    public async Task LegacyResultsWithoutSourceIdentityRemainReadable()
    {
        var input = await CreateInput(1); var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "legacy-source");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition))
        { await writer.AppendAssertionAsync(rows[0]); await writer.CompleteAsync(summary); }
        var headerPath = Path.Combine(path, "run.json"); var completionPath = Path.Combine(path, "completion.json");
        var header = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(headerPath))!; header.AsObject().Remove("SourceCase");
        var completion = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(completionPath))!;
        completion["Summary"]!.AsObject().Remove("SourceCase");
        completion["Summary"]!.AsObject().Remove("Online");
        completion["Summary"]!.AsObject().Remove("Timing");
        completion["Summary"]!.AsObject().Remove("Environment");
        completion["Summary"]!.AsObject().Remove("Coverage");
        foreach (var file in completion["Summary"]!["InputFiles"]!.AsArray()) file!.AsObject().Remove("ByteLength");
        await File.WriteAllTextAsync(headerPath, header.ToJsonString()); await File.WriteAllTextAsync(completionPath, completion.ToJsonString());
        await using var reader = await ProtocolRunResultReader.OpenAsync(path);
        Assert.That(reader.DirectoryPath, Is.EqualTo(Path.GetFullPath(path)));
        Assert.That(reader.IsFinalized, Is.True); Assert.That(reader.SourceCase, Is.Null); Assert.That(reader.Summary!.SourceCase, Is.Null);
        Assert.That(reader.Summary.CaseContentHash, Is.EqualTo(summary.CaseContentHash));
        Assert.That(reader.Summary.Online, Is.Null);
        Assert.That(reader.Summary.Timing, Is.Null); Assert.That(reader.Summary.Environment, Is.Null);
        Assert.That(reader.Summary.Coverage, Is.Null);
        Assert.That(reader.Summary.InputFiles.All(file => file.ByteLength is null), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SourceIdentitySurvivesPartialAndFinalizedStores(bool finalized)
    {
        var input = await CreateInput(1); var (summary, rows) = await Collect(input);
        var source = new ProtocolCaseSource(Path.Combine(directory, "original.cantest.json"), new string('a', 64));
        var path = Path.Combine(directory, "source-identity");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition, sourceCase: source))
        { await writer.AppendAssertionAsync(rows[0]); if (finalized) await writer.CompleteAsync(summary with { SourceCase = source }); }
        await using var reader = await ProtocolRunResultReader.OpenAsync(path);
        Assert.That(reader.SourceCase, Is.EqualTo(source));
        Assert.That(reader.CaseContentHash, Is.EqualTo(summary.CaseContentHash));
        if (finalized) Assert.That(reader.Summary!.SourceCase, Is.EqualTo(source));
        else Assert.That(reader.Summary, Is.Null);
    }

    [Test]
    public async Task HeaderAndCompletionCannotDisagreeAboutTheOriginalCaseIdentity()
    {
        var input = await CreateInput(1); var (summary, rows) = await Collect(input);
        var source = new ProtocolCaseSource(Path.Combine(directory, "original.cantest.json"), new string('a', 64));
        var path = Path.Combine(directory, "mismatched-source");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition, sourceCase: source))
        { await writer.AppendAssertionAsync(rows[0]); await writer.CompleteAsync(summary with { SourceCase = source }); }
        var headerPath = Path.Combine(path, "run.json");
        var header = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(headerPath))!;
        header["SourceCase"]!["ContentHash"] = new string('b', 64); await File.WriteAllTextAsync(headerPath, header.ToJsonString());
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => { await using var _ = await ProtocolRunResultReader.OpenAsync(path); });
        Assert.That(error!.Message, Is.EqualTo("RESULT_SUMMARY_IDENTITY_MISMATCH"));
    }

    [Test]
    public async Task UnfinishedStoreOnlyExposesItsVerifiedPrefixAndNeverATestSummary()
    {
        var input = await CreateInput(2);
        var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "partial");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition))
        { await writer.AppendAssertionAsync(rows[0]); }
        await File.AppendAllTextAsync(Path.Combine(path, "assertions.jsonl"), "{broken tail");
        await using var reader = await ProtocolRunResultReader.OpenAsync(path);
        Assert.That(reader.IsFinalized, Is.False);
        Assert.That(reader.Summary, Is.Null);
        Assert.That(reader.HasIncompleteTail, Is.True);
        var page = await reader.ReadAssertionsPageAsync(0, 10);
        Assert.That(page.TotalCount, Is.EqualTo(1));
        Assert.That(page.Entries.Single().TriggerSeconds, Is.EqualTo(1m));
        Assert.That(page.Entries.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ClosingOneReaderDoesNotPreventOtherReadersFromReopeningTheSameDirectory(bool finalized)
    {
        var input = await CreateInput(1); var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "shared-readers");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition))
        {
            await writer.AppendAssertionAsync(rows[0]);
            if (finalized) await writer.CompleteAsync(summary);
        }
        await using (var original = await ProtocolRunResultReader.OpenAsync(path))
        {
            await using (var temporary = await ProtocolRunResultReader.OpenAsync(path))
            { Assert.That(temporary.RunId, Is.EqualTo(summary.RunId)); }
            await using var reopened = await ProtocolRunResultReader.OpenAsync(path);
            Assert.That(reopened.IsFinalized, Is.EqualTo(finalized));
            Assert.That(System.Text.Json.JsonSerializer.Serialize((await reopened.ReadAssertionsPageAsync(0, 1)).Entries.Single()), Is.EqualTo(System.Text.Json.JsonSerializer.Serialize(rows[0])));
            Assert.That(System.Text.Json.JsonSerializer.Serialize((await original.ReadAssertionsPageAsync(0, 1)).Entries.Single()), Is.EqualTo(System.Text.Json.JsonSerializer.Serialize(rows[0])));
            foreach (var file in Directory.EnumerateFiles(path))
                Assert.Throws<IOException>(() => { using var exclusive = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); });
        }
        foreach (var file in Directory.EnumerateFiles(path))
        { using var exclusive = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
    }

    [TestCase("assertions.jsonl")]
    [TestCase("assertions.index")]
    [TestCase("case.snapshot.json")]
    public async Task FinalizedFileCorruptionIsRejectedRatherThanRecoveredAsSuccess(string file)
    {
        var input = await CreateInput(1);
        var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "corrupt");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition))
        {
            await writer.AppendAssertionAsync(rows[0]);
            await writer.CompleteAsync(summary);
        }
        await File.AppendAllTextAsync(Path.Combine(path, file), " ");
        Assert.ThrowsAsync<InvalidDataException>(async () => { await using var unexpected = await ProtocolRunResultReader.OpenAsync(path); });
    }

    [TestCase(-1L, 1)]
    [TestCase(0L, 0)]
    [TestCase(0L, 501)]
    public async Task PageBoundsAreCheckedBeforeReading(long offset, int size)
    {
        var input = await CreateInput(1);
        var (summary, _) = await Collect(input);
        await using var writer = await ProtocolRunResultWriter.CreateAsync(Path.Combine(directory, "bounds"), summary.RunId, input.Definition);
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await writer.ReadAssertionsPageAsync(offset, size));
    }

    [Test]
    public async Task SummaryCountsCannotClaimAnUnwrittenAssertion()
    {
        var input = await CreateInput(2);
        var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "counts");
        await using var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition);
        await writer.AppendAssertionAsync(rows[0]);
        Assert.ThrowsAsync<InvalidDataException>(async () => await writer.CompleteAsync(summary));
        Assert.That(File.Exists(Path.Combine(path, "completion.json")), Is.False);
    }

    [Test]
    public async Task WritesToAnExistingResultDirectoryCannotReplaceUserFiles()
    {
        var input = await CreateInput(1);
        var path = Path.Combine(directory, "existing");
        Directory.CreateDirectory(path);
        var file = Path.Combine(path, "keep.txt");
        await File.WriteAllTextAsync(file, "user content");
        Assert.ThrowsAsync<IOException>(async () => await ProtocolRunResultWriter.CreateAsync(path, Guid.NewGuid(), input.Definition));
        Assert.That(await File.ReadAllTextAsync(file), Is.EqualTo("user content"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AForeignRunOrRuleCannotBeMixedIntoTheResult(bool wrongRule)
    {
        var input = await CreateInput(1);
        var (summary, rows) = await Collect(input);
        await using var writer = await ProtocolRunResultWriter.CreateAsync(Path.Combine(directory, "identity"), summary.RunId, input.Definition);
        var invalid = wrongRule ? rows[0] with { RuleId = Guid.NewGuid() } : rows[0] with { RunId = Guid.NewGuid() };
        Assert.ThrowsAsync<InvalidDataException>(async () => await writer.AppendAssertionAsync(invalid));
        Assert.That(writer.AssertionCount, Is.Zero);
        await writer.AppendAssertionAsync(rows[0]);
        await writer.CompleteAsync(summary);
    }

    [Test]
    public async Task ReadPagesRemainAvailableWhileAnotherAppendIsWaitingOnDisk()
    {
        var input = await CreateInput(2);
        var (summary, rows) = await Collect(input);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new TestFiles(async (path, call, stream, bytes, token) =>
        {
            if (path.EndsWith("assertions.jsonl") && call == 2)
            { blocked.SetResult(); await release.Task.WaitAsync(token); }
            await stream.WriteAsync(bytes, token);
        });
        await using var writer = await ProtocolRunResultWriter.CreateAsync(Path.Combine(directory, "live"), summary.RunId, input.Definition, fileFactory: factory);
        await writer.AppendAssertionAsync(rows[0]);
        var append = writer.AppendAssertionAsync(rows[1]).AsTask();
        try
        {
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var page = await writer.ReadAssertionsPageAsync(0, 10).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.That(page.TotalCount, Is.EqualTo(1));
            Assert.That(page.Entries.Single().InstanceNumber, Is.EqualTo(1));
        }
        finally { release.TrySetResult(); }
        await append;
        await writer.CompleteAsync(summary);
    }

    [Test]
    public async Task APartiallyWrittenCanceledRowCanBeRetriedExactlyOnce()
    {
        var input = await CreateInput(2);
        var (summary, rows) = await Collect(input);
        using var cancellation = new CancellationTokenSource();
        var factory = new TestFiles(async (path, call, stream, bytes, token) =>
        {
            if (path.EndsWith("assertions.jsonl") && call == 2)
            {
                await stream.WriteAsync(bytes[..(bytes.Length / 2)], CancellationToken.None);
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            }
            await stream.WriteAsync(bytes, token);
        });
        await using var writer = await ProtocolRunResultWriter.CreateAsync(Path.Combine(directory, "retry"), summary.RunId, input.Definition, fileFactory: factory);
        await writer.AppendAssertionAsync(rows[0]);
        Assert.ThrowsAsync<OperationCanceledException>(async () => await writer.AppendAssertionAsync(rows[1], cancellation.Token));
        Assert.That(writer.AssertionCount, Is.EqualTo(1));
        await writer.AppendAssertionAsync(rows[1]);
        await writer.CompleteAsync(summary);
        Assert.That((await writer.ReadAssertionsPageAsync(0, 10)).Entries.Select(r => r.InstanceNumber), Is.EqualTo(new[] { 1L, 2L }));
    }

    [Test]
    public async Task AFailedIndexCommitDoesNotPublishThePreparedBodyOrAllowFurtherWrites()
    {
        var input = await CreateInput(1);
        var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "index-failure");
        var factory = new TestFiles(async (name, call, stream, bytes, token) =>
        {
            if (name.EndsWith("assertions.index") && call == 2)
            { await stream.WriteAsync(bytes[..8], token); throw new IOException("Synthetic index failure."); }
            await stream.WriteAsync(bytes, token);
        });
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition, fileFactory: factory))
        {
            Assert.ThrowsAsync<IOException>(async () => await writer.AppendAssertionAsync(rows[0]));
            Assert.That(writer.AssertionCount, Is.Zero);
            Assert.ThrowsAsync<IOException>(async () => await writer.AppendAssertionAsync(rows[0]));
        }
        await using var reader = await ProtocolRunResultReader.OpenAsync(path);
        Assert.That(reader.IsFinalized, Is.False);
        Assert.That(reader.AssertionCount, Is.Zero);
    }

    [Test]
    public async Task MissingVerdictInTheCompletionFileCannotDefaultToPass()
    {
        var input = await CreateInput(1);
        var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "missing-field");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition))
        { await writer.AppendAssertionAsync(rows[0]); await writer.CompleteAsync(summary); }
        var completion = Path.Combine(path, "completion.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(completion))!;
        json["Summary"]!.AsObject().Remove("Verdict");
        await File.WriteAllTextAsync(completion, json.ToJsonString());
        Assert.ThrowsAsync<InvalidDataException>(async () => { await using var unexpected = await ProtocolRunResultReader.OpenAsync(path); });
    }

    [Test]
    public async Task LargeRowsCannotMakeAPageExceedItsByteBudget()
    {
        var input = await CreateInput(2);
        var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "page-budget");
        await using var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition);
        foreach (var row in rows) await writer.AppendAssertionAsync(row with { ReasonCode = new string('R', 5 * 1024 * 1024) });
        var page = await writer.ReadAssertionsPageAsync(0, 500);
        Assert.That(page.TotalCount, Is.EqualTo(2));
        Assert.That(page.Entries, Has.Count.EqualTo(1));
        Assert.That(page.HasMore, Is.True);
        Assert.That((await writer.ReadAssertionsPageAsync(1, 500)).Entries.Single().InstanceNumber, Is.EqualTo(2));
        await writer.CompleteAsync(summary);
    }

    [Test]
    public async Task RuleFilteredPagesKeepIndependentInstancesAndTheirPreciseEvidence()
    {
        var input = await CreateInput(1025);
        input = (input.Definition with { Rules = [input.Definition.Rules[0], input.Definition.Rules[0] with
            { Id = Guid.NewGuid(), Name = "Second independent rule" }] }, input.Dbc, input.Log);
        var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "paged-rules");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition))
        {
            foreach (var row in rows) await writer.AppendAssertionAsync(row);
            await writer.CompleteAsync(summary);
        }
        await using var reader = await ProtocolRunResultReader.OpenAsync(path);
        Assert.That(reader.AssertionCount, Is.EqualTo(2050));
        foreach (var rule in input.Definition.Rules)
        {
            var page = await reader.ReadAssertionsPageAsync(500, 500, rule.Id);
            Assert.That(page.TotalCount, Is.EqualTo(1025));
            Assert.That(page.Entries, Has.Count.EqualTo(500));
            Assert.That(page.Entries.All(r => r.RuleId == rule.Id), Is.True);
            Assert.That(page.Entries.First().InstanceNumber, Is.EqualTo(501));
            Assert.That(page.Entries.First().TriggerSeconds, Is.EqualTo(16m));
            Assert.That(page.Entries.First().TriggerSource.FirstLine, Is.EqualTo(1506));
            var tail = await reader.ReadAssertionsPageAsync(1000, 500, rule.Id);
            Assert.That(tail.Entries, Has.Count.EqualTo(25));
            Assert.That(tail.HasMore, Is.False);
            Assert.That(tail.Entries.Last().InstanceNumber, Is.EqualTo(1025));
        }
        Assert.That((await reader.ReadAssertionsPageAsync(0, 500, Guid.NewGuid())).TotalCount, Is.Zero);
    }

    [Test]
    public async Task CompletionWaitsForAnAlreadyAcceptedAppendBeforeCheckingStatistics()
    {
        var input = await CreateInput(1);
        var (summary, rows) = await Collect(input);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new TestFiles(async (path, _, stream, bytes, token) =>
        {
            if (path.EndsWith("assertions.jsonl")) { blocked.TrySetResult(); await release.Task.WaitAsync(token); }
            await stream.WriteAsync(bytes, token);
        });
        await using var writer = await ProtocolRunResultWriter.CreateAsync(Path.Combine(directory, "completion-race"), summary.RunId, input.Definition, fileFactory: factory);
        var append = writer.AppendAssertionAsync(rows[0]).AsTask();
        Task? complete = null;
        try
        {
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            complete = writer.CompleteAsync(summary);
            Assert.That(complete.IsCompleted, Is.False);
        }
        finally { release.TrySetResult(); }
        await append;
        await complete!;
        Assert.That(writer.AssertionCount, Is.EqualTo(1));
    }

    [Test]
    public async Task AnActiveWriterCannotBeOpenedAsACompletedStoreButMultipleClosedReadersAreAllowed()
    {
        var input = await CreateInput(1);
        var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "ownership");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition))
        {
            await writer.AppendAssertionAsync(rows[0]);
            await writer.CompleteAsync(summary);
            Assert.ThrowsAsync<IOException>(async () => { await using var unexpected = await ProtocolRunResultReader.OpenAsync(path); });
        }
        await using var first = await ProtocolRunResultReader.OpenAsync(path);
        await using var second = await ProtocolRunResultReader.OpenAsync(path);
        Assert.That(first.Summary!.RunId, Is.EqualTo(second.Summary!.RunId));
        Assert.That((await second.ReadAssertionsPageAsync(0, 1)).Entries.Single().TriggerSeconds, Is.EqualTo(1m));
    }

    [Test]
    public async Task NegativeStatisticsCannotBeCommittedEvenWhenTheArithmeticBalances()
    {
        var input = await CreateInput(0);
        var (summary, _) = await Collect(input);
        summary = summary with { Rules = [summary.Rules[0] with { TriggerCount = -1, PendingCount = -1 }] };
        var path = Path.Combine(directory, "negative-summary");
        await using var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition);
        Assert.ThrowsAsync<InvalidDataException>(async () => await writer.CompleteAsync(summary));
        Assert.That(File.Exists(Path.Combine(path, "completion.json")), Is.False);
    }

    [TestCase("version")]
    [TestCase("null-rules")]
    [TestCase("unknown-field")]
    public async Task IncompatibleOrIncompleteCompletionMetadataCannotBeInterpretedAsSuccess(string variant)
    {
        var input = await CreateInput(1);
        var (summary, rows) = await Collect(input);
        var path = Path.Combine(directory, "metadata");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition))
        { await writer.AppendAssertionAsync(rows[0]); await writer.CompleteAsync(summary); }
        var file = Path.Combine(path, "completion.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        if (variant == "version") json["FormatVersion"] = 2;
        if (variant == "null-rules") json["Summary"]!["Rules"] = null;
        if (variant == "unknown-field") json["FutureMeaning"] = true;
        await File.WriteAllTextAsync(file, json.ToJsonString());
        Assert.ThrowsAsync<InvalidDataException>(async () => { await using var unexpected = await ProtocolRunResultReader.OpenAsync(path); });
    }

    [Test]
    public async Task OversizedRowIsRejectedBeforeAnyRecordIsCommitted()
    {
        var input = await CreateInput(1);
        var (summary, rows) = await Collect(input);
        await using var writer = await ProtocolRunResultWriter.CreateAsync(Path.Combine(directory, "oversized"), summary.RunId, input.Definition);
        Assert.ThrowsAsync<InvalidDataException>(async () => await writer.AppendAssertionAsync(rows[0] with { ReasonCode = new string('X', 8 * 1024 * 1024) }));
        Assert.That(writer.AssertionCount, Is.Zero);
        await writer.AppendAssertionAsync(rows[0]);
        await writer.CompleteAsync(summary);
        Assert.That((await writer.ReadAssertionsPageAsync(0, 1)).Entries.Single().TriggerSeconds, Is.EqualTo(1m));
    }

    [Test]
    public async Task FilteringByRealOutcomeDoesNotChangeTheStoredRunStatistics()
    {
        var input = await CreateInput(2);
        await File.WriteAllTextAsync(input.Log, (await File.ReadAllTextAsync(input.Log)).Replace("1.025 1 101 Rx d 1 01", "1.025 1 101 Rx d 1 00"));
        var (summary, rows) = await Collect(input);
        Assert.That(rows.Select(r => r.Verdict), Is.EqualTo(new[] { ProtocolAssertionVerdict.Pass, ProtocolAssertionVerdict.Violation }));
        var path = Path.Combine(directory, "outcome-filter");
        await using (var writer = await ProtocolRunResultWriter.CreateAsync(path, summary.RunId, input.Definition))
        { foreach (var row in rows) await writer.AppendAssertionAsync(row); await writer.CompleteAsync(summary); }
        await using var reader = await ProtocolRunResultReader.OpenAsync(path);
        var failures = await reader.ReadAssertionsPageAsync(0, 100, input.Definition.Rules[0].Id, verdict: ProtocolAssertionVerdict.Violation);
        Assert.That(failures.TotalCount, Is.EqualTo(1));
        Assert.That(failures.Entries.Single().InstanceNumber, Is.EqualTo(2));
        Assert.That(reader.Summary!.Rules.Single().TriggerCount, Is.EqualTo(2));
        Assert.That(reader.Summary.Rules.Single().Passed, Is.EqualTo(1));
        Assert.That(reader.Summary.Rules.Single().Violations, Is.EqualTo(1));
    }

    [Test]
    public async Task ActiveWriterFiltersCommittedViolationsBeforeTheRunHasFinished()
    {
        var input = await CreateInput(2);
        await File.WriteAllTextAsync(input.Log, (await File.ReadAllTextAsync(input.Log)).Replace("1.025 1 101 Rx d 1 01", "1.025 1 101 Rx d 1 00"));
        var (summary, rows) = await Collect(input);
        await using var writer = await ProtocolRunResultWriter.CreateAsync(Path.Combine(directory, "live-filter"), summary.RunId, input.Definition);
        foreach (var row in rows) await writer.AppendAssertionAsync(row);
        var page = await writer.ReadAssertionsPageAsync(0, 100, verdict: ProtocolAssertionVerdict.Violation);
        Assert.That(page.TotalCount, Is.EqualTo(1));
        Assert.That(page.Entries.Single().InstanceNumber, Is.EqualTo(2));
        Assert.That(File.Exists(Path.Combine(writer.DirectoryPath, "completion.json")), Is.False);
        await writer.CompleteAsync(summary);
    }

    private static async Task<(ProtocolRunSummary Summary, List<ProtocolAssertionResult> Rows)> Collect(
        (TestCaseDefinition Definition, string Dbc, string Log) input)
    {
        var rows = new List<ProtocolAssertionResult>();
        var summary = await new OfflineProtocolTestRunner().RunAsync(input.Definition, input.Dbc, new(input.Log),
            (result, _) => { rows.Add(result); return ValueTask.CompletedTask; });
        return (summary, rows);
    }

    private async Task<(TestCaseDefinition Definition, string Dbc, string Log)> CreateInput(int triggers)
    {
        var dbc = Path.Combine(directory, "boundary.dbc");
        await File.WriteAllTextAsync(dbc, """
            BO_ 256 Condition: 8 ECU
             SG_ A : 0|8@1+ (1,0) [0|255] "" ECU
            BO_ 257 Target: 8 ECU
             SG_ B : 0|8@1+ (1,0) [0|255] "" ECU
            """);
        var log = Path.Combine(directory, "boundary.asc");
        var text = new System.Text.StringBuilder("date Tue Oct 13 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n");
        for (var index = 0; index < triggers; index++)
        {
            var time = 1m + index * 0.03m;
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{time - 0.01m} 1 100 Rx d 1 00\n{time - 0.005m} 1 101 Rx d 1 01\n{time} 1 100 Rx d 1 01\n");
        }
        await File.WriteAllTextAsync(log, text.ToString());
        return (new()
        {
            Name = "Independent storage boundary", Dbc = new("boundary.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
            Rules = [new()
            {
                Name = "Synthetic immediate", Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Condition", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) }
            }]
        }, dbc, log);
    }

    private sealed class TestFiles(Func<string, int, Stream, ReadOnlyMemory<byte>, CancellationToken, ValueTask> write) : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path) => new WriteStream(path,
            new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.Asynchronous), write);
    }
    private sealed class WriteStream(string path, Stream inner,
        Func<string, int, Stream, ReadOnlyMemory<byte>, CancellationToken, ValueTask> write) : Stream
    {
        private int calls;
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken token) => inner.FlushAsync(token);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long length) => inner.SetLength(length);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) => write(path, ++calls, inner, buffer, token);
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override async ValueTask DisposeAsync() { await inner.DisposeAsync(); GC.SuppressFinalize(this); }
    }
}
