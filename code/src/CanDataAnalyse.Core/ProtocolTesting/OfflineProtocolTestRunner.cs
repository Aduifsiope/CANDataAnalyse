using System.Security.Cryptography;
using System.Text.Json;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.ProtocolTesting;

public sealed class OfflineProtocolTestRunner
{
    public Task<ProtocolRunSummary> RunAsync(TestCaseDefinition definition, string dbcPath, LogParseRequest input,
        Func<ProtocolAssertionResult, CancellationToken, ValueTask> assertionConsumer,
        CancellationToken cancellationToken = default,
        Func<ProtocolTriggerAudit, CancellationToken, ValueTask>? triggerAuditConsumer = null,
        IReadOnlyDictionary<string, TestOperand>? parameterOverrides = null,
        IProtocolRecordingInput? recordingInput = null,
        Guid? requestedRunId = null,
        IProgress<ProtocolRunProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(dbcPath);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(assertionConsumer);
        var bytes = TestCaseSerializer.Serialize(definition);
        var runId = requestedRunId ?? Guid.NewGuid();
        if (runId == Guid.Empty) throw new ArgumentException("A protocol run requires an identity.", nameof(requestedRunId));
        var snapshot = TestCaseSerializer.Deserialize(bytes);
        var frozen = ProtocolRunParameters.Freeze(snapshot, parameterOverrides);
        var request = input with { CsvTemplate = input.CsvTemplate is { } template
            ? JsonSerializer.Deserialize<CsvTemplates.CsvTemplate>(JsonSerializer.SerializeToUtf8Bytes(template with
            { FrameTextMappings = template.EffectiveFrameTextMappings })) : null };
        var inputPaths = recordingInput?.EvidenceFilePaths.Select(Path.GetFullPath).ToArray()
            ?? [Path.GetFullPath(request.FilePath)];
        return Task.Run(async () =>
        {
            var reporter = new ProtocolRunProgressReporter(runId, progress);
            reporter.Stage(ProtocolRunStage.PreparingInput);
            try { return Finish(await RunCoreAsync(frozen.Definition, bytes, frozen.Parameters, dbcPath, request,
                recordingInput, inputPaths, assertionConsumer, triggerAuditConsumer, runId, reporter, cancellationToken).ConfigureAwait(false)); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            { return Finish(Empty(ProtocolRunEndReason.Canceled, "", ProtocolRunVerdict.NoEffectiveVerdict)); }
            catch (ProtocolInputException exception)
            { return Finish(Empty(exception.InputChanged ? ProtocolRunEndReason.InputChanged : ProtocolRunEndReason.InputRejected,
                exception.Code, ProtocolRunVerdict.Indeterminate, exception.EvidenceSource)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            { return Finish(Empty(ProtocolRunEndReason.InputRejected, "SOURCE_READ_FAILED", ProtocolRunVerdict.Indeterminate)); }
            catch (Exception) { reporter.Finish(null, "RUN_START_FAILED"); throw; }

            ProtocolRunSummary Finish(ProtocolRunSummary summary) { reporter.Finish(summary); return summary; }

            ProtocolRunSummary Empty(ProtocolRunEndReason end, string code, ProtocolRunVerdict verdict, ProtocolEvidenceSource? source = null) => new(end, verdict,
                Array.AsReadOnly(snapshot.Rules.Where(r => r.Enabled).Select(r => new ProtocolRuleRunSummary(r.Id,
                    end == ProtocolRunEndReason.Canceled ? ProtocolRuleState.Canceled : ProtocolRuleState.Indeterminate, 0, 0, 0, 0, 0)).ToArray()),
                code.Length == 0 ? [] : [new(code, source)], code.Length == 0 ? 0 : 1,
                TestCaseSerializer.ContentHash(bytes), "", "", null, runId) { Parameters = frozen.Parameters };
        });
    }

    private static async Task<ProtocolRunSummary> RunCoreAsync(TestCaseDefinition definition, byte[] caseBytes,
        IReadOnlyList<ProtocolRunParameter> runParameters,
        string dbcPath, LogParseRequest input, IProtocolRecordingInput? recordingInput, IReadOnlyList<string> inputPaths,
        Func<ProtocolAssertionResult, CancellationToken, ValueTask> consumer,
        Func<ProtocolTriggerAudit, CancellationToken, ValueTask>? auditConsumer, Guid runId,
        ProtocolRunProgressReporter reporter, CancellationToken token)
    {
        await using var dbcGuard = new FileStream(dbcPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (inputPaths.Count == 0 || inputPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != inputPaths.Count ||
            !inputPaths.Contains(Path.GetFullPath(input.FilePath), StringComparer.OrdinalIgnoreCase))
            throw new ProtocolInputException("INPUT_FILE_SET_INVALID");
        await using var inputSet = await ProtocolInputFileSet.OpenAsync(inputPaths, token).ConfigureAwait(false);
        var caseHash = TestCaseSerializer.ContentHash(caseBytes);
        var dbcHash = await HashAsync(dbcPath, token).ConfigureAwait(false);
        var parsedDbc = new CustomDbcParser().ParseFile(dbcPath);
        var configurationIssues = ProtocolRunConfigurationValidator.ValidateFrozen(TestCaseSerializer.Deserialize(caseBytes),
            definition, runParameters, parsedDbc.Database, dbcHash, auditConsumer is not null).ToList();
        if (parsedDbc.Diagnostics.Any(d => d.Severity == DbcDiagnosticSeverity.Error))
            configurationIssues.Add(new("DBC_PARSE_INVALID", null, "Dbc"));
        if (configurationIssues.Count > 0) throw new ProtocolTestConfigurationException(
            Array.AsReadOnly(configurationIssues.Distinct().ToArray()));
        if (dbcHash != await HashAsync(dbcPath, token).ConfigureAwait(false))
            throw new InvalidDataException("DBC_CHANGED_DURING_LOAD");

        ILogEventParser parser = (ILogEventParser?)recordingInput ?? (Path.GetExtension(input.FilePath).ToLowerInvariant() switch
        {
            ".asc" => new AscLogFrameParser(),
            ".csv" when input.CsvTemplate is not null => new CsvLogFrameParser(),
            _ => throw new InvalidDataException("TEST_INPUT_FORMAT_UNSUPPORTED")
        });
        var logHash = inputSet.ContentHash;
        var templateHash = input.CsvTemplate is null ? null : TestCaseSerializer.ContentHash(JsonSerializer.SerializeToUtf8Bytes(input.CsvTemplate));
        var issues = new List<ProtocolInputIssue>();
        long issueCount = 0;
        void Issue(string code, LogRecordSource? source)
            => IssuePosition(code, source is null ? null : ProtocolReplayEngine.Position(source));
        void IssuePosition(string code, ProtocolEvidenceSource? source)
        {
            issueCount++;
            if (issues.Count < 32) issues.Add(new(code, source));
        }
        ProtocolRunSummary Summary(ProtocolRunEndReason end, IReadOnlyList<ProtocolRuleRunSummary> rules)
        {
            if (rules.Count == 0) rules = Array.AsReadOnly(definition.Rules.Where(r => r.Enabled).Select(r =>
                new ProtocolRuleRunSummary(r.Id, end == ProtocolRunEndReason.Canceled ? ProtocolRuleState.Canceled : ProtocolRuleState.Indeterminate,
                    0, 0, 0, 0, 0)).ToArray());
            if (end is ProtocolRunEndReason.OutputFailed or ProtocolRunEndReason.InputRejected or ProtocolRunEndReason.InputChanged or ProtocolRunEndReason.ResourceLimit)
                rules = Array.AsReadOnly(rules.Select(r => r.State == ProtocolRuleState.NotTriggered || r.PendingCount > 0
                    ? r with { State = ProtocolRuleState.Indeterminate } : r).ToArray());
            var verdict = end == ProtocolRunEndReason.InputChanged ? ProtocolRunVerdict.Indeterminate :
                rules.Any(r => r.Violations > 0) ? ProtocolRunVerdict.Fail :
                issueCount > 0 || rules.Any(r => r.Indeterminate > 0 || r.State == ProtocolRuleState.Indeterminate) ? ProtocolRunVerdict.Indeterminate :
                !rules.Any(r => r.Passed > 0) ? ProtocolRunVerdict.NoEffectiveVerdict :
                end != ProtocolRunEndReason.Completed || rules.Any(r => r.State != ProtocolRuleState.Completed || r.CanceledCount > 0) ? ProtocolRunVerdict.Partial : ProtocolRunVerdict.Pass;
            return new(end, verdict, rules, issues.AsReadOnly(), issueCount, caseHash, dbcHash, logHash, templateHash, runId)
                { Parameters = runParameters, InputFiles = inputSet.Files };
        }

        if (recordingInput is null && await NeedsRecordingAdapterAsync(input.FilePath, token).ConfigureAwait(false))
        {
            Issue("RECORDING_SET_ADAPTER_REQUIRED", null);
            return Summary(ProtocolRunEndReason.InputRejected, []);
        }
        decimal? previous = null;
        ProtocolReplayEngine? engine = null;
        async Task<ProtocolRunSummary> CloseAsync(ProtocolRunEndReason end)
        {
            if (engine is null) return Summary(end, []);
            try { await engine.FinishAsync(end, CancellationToken.None).ConfigureAwait(false); }
            catch (ResultConsumerException)
            {
                Issue("RESULT_CONSUMER_FAILED", null);
                end = ProtocolRunEndReason.OutputFailed;
            }
            return Summary(end, engine.Summaries(end == ProtocolRunEndReason.Canceled));
        }
        try
        {
            reporter.Stage(ProtocolRunStage.VerifyingInput);
            var verified = await parser.ParseEventsAsync(input, (item, _) =>
            {
                reporter.Record();
                if (item.IssueCode is { } code) Issue(code, item.Source);
                if (item.Kind == IncrementalLogLineParseKind.ErrorLine) Issue("SOURCE_RECORD_INVALID", item.Source);
                if (item.Kind is IncrementalLogLineParseKind.DataFrame or IncrementalLogLineParseKind.RemoteFrame or IncrementalLogLineParseKind.ErrorFrame &&
                    item.TimestampSeconds is null && item.IssueCode is null)
                    Issue("SOURCE_TIME_MISSING", item.Source);
                if (item.TimestampSeconds is { } now)
                {
                    if (now > TimeSpan.MaxValue.Ticks / (decimal)TimeSpan.TicksPerSecond || now < TimeSpan.MinValue.Ticks / (decimal)TimeSpan.TicksPerSecond)
                        Issue("SOURCE_TIME_RANGE_UNSUPPORTED", item.Source);
                    if (previous is { } prior && now < prior) Issue("SOURCE_TIME_REGRESSION", item.Source);
                    previous = now;
                }
                return ValueTask.CompletedTask;
            }, reporter.LogProgress, token).ConfigureAwait(false);
            if (verified.Status == LogParseStatus.Canceled) return Summary(ProtocolRunEndReason.Canceled, []);
            if (issueCount > 0) return Summary(ProtocolRunEndReason.InputRejected, []);
            if (!await inputSet.IsUnchangedAsync(token).ConfigureAwait(false) ||
                dbcHash != await HashAsync(dbcPath, token).ConfigureAwait(false))
            {
                Issue("FROZEN_INPUT_CHANGED", null);
                return Summary(ProtocolRunEndReason.InputChanged, []);
            }
            engine = new(definition, parsedDbc.Database, async (result, cancellation) =>
            {
                try { await consumer(result, cancellation).ConfigureAwait(false); reporter.Assertion(); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                catch (Exception exception) { throw new ResultConsumerException(exception); }
            }, runId, auditConsumer is null ? null : async (audit, cancellation) =>
            {
                try { await auditConsumer(audit, cancellation).ConfigureAwait(false); reporter.Audit(); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                catch (Exception exception) { throw new ResultConsumerException(exception); }
            });
            reporter.Stage(ProtocolRunStage.Replaying);
            var completed = await parser.ParseEventsAsync(input, async (item, cancellation) =>
            {
                await engine.AcceptAsync(item, cancellation).ConfigureAwait(false);
                reporter.Record();
            }, reporter.LogProgress, token).ConfigureAwait(false);
            if (completed.Status == LogParseStatus.Canceled)
                return await CloseAsync(ProtocolRunEndReason.Canceled).ConfigureAwait(false);
            reporter.Stage(ProtocolRunStage.Finalizing);
            await engine.FinishAsync(ProtocolRunEndReason.Completed, token).ConfigureAwait(false);
            if (!await inputSet.IsUnchangedAsync(token).ConfigureAwait(false) ||
                dbcHash != await HashAsync(dbcPath, token).ConfigureAwait(false))
            {
                Issue("FROZEN_INPUT_CHANGED", null);
                return Summary(ProtocolRunEndReason.InputChanged, engine.Summaries(false));
            }
            return Summary(ProtocolRunEndReason.Completed, engine.Summaries(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { return await CloseAsync(ProtocolRunEndReason.Canceled).ConfigureAwait(false); }
        catch (ResultConsumerException)
        {
            Issue("RESULT_CONSUMER_FAILED", null);
            return Summary(ProtocolRunEndReason.OutputFailed, engine?.Summaries(false) ?? []);
        }
        catch (ProtocolReplayException exception)
        {
            IssuePosition(exception.Code, exception.EvidenceSource);
            return await CloseAsync(exception.EndReason).ConfigureAwait(false);
        }
        catch (ProtocolInputException exception)
        {
            IssuePosition(exception.Code, exception.EvidenceSource);
            return await CloseAsync(exception.InputChanged ? ProtocolRunEndReason.InputChanged : ProtocolRunEndReason.InputRejected).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            Issue("SOURCE_READ_FAILED", null);
            return await CloseAsync(ProtocolRunEndReason.InputRejected).ConfigureAwait(false);
        }
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).ToLowerInvariant();
    }

    private static async Task<bool> NeedsRecordingAdapterAsync(string path, CancellationToken token)
    {
        if (File.Exists(path + ".meta.jsonl")) return true;
        if (!Path.GetExtension(path).Equals(".asc", StringComparison.OrdinalIgnoreCase)) return false;
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.EndsWith(".standard", StringComparison.OrdinalIgnoreCase)) return true;
        var marker = name.LastIndexOf(".part", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0 && name.Length == marker + 9 && int.TryParse(name.AsSpan(marker + 5),
            System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var part) && part > 0)
            return true;
        using var reader = File.OpenText(path);
        return (await reader.ReadLineAsync(token).ConfigureAwait(false))?.StartsWith("// CANDataAnalyse:", StringComparison.Ordinal) == true;
    }

    private sealed class ResultConsumerException(Exception inner) : Exception("Result consumer failed.", inner);
}
