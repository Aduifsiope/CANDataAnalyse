using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Recording;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class OfflineProtocolTestService(Func<string, IReadOnlyList<string>?>? locateRecordingSet = null)
{
    public Task<ProtocolRunSummary> RunAsync(TestCaseDefinition definition, string dbcPath, LogParseRequest input,
        Func<ProtocolAssertionResult, CancellationToken, ValueTask> assertionConsumer,
        CancellationToken cancellationToken = default,
        Func<ProtocolTriggerAudit, CancellationToken, ValueTask>? triggerAuditConsumer = null,
        IReadOnlyDictionary<string, TestOperand>? parameterOverrides = null,
        Guid? requestedRunId = null, IProgress<ProtocolRunProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(assertionConsumer);
        var snapshot = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(definition));
        var overrides = parameterOverrides?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var request = FreezeInput(input);
        return Task.Run(async () =>
        {
            IReadOnlyList<string>? volumes;
            try { volumes = (locateRecordingSet ?? OnlineAscRecordingSetLocator.Locate)(request.FilePath); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { volumes = null; }
            return await new OfflineProtocolTestRunner().RunAsync(snapshot, dbcPath, request, assertionConsumer,
                cancellationToken, triggerAuditConsumer, overrides,
                volumes is null ? null : new RecordedProtocolTestInput(request.FilePath, volumes), requestedRunId, progress).ConfigureAwait(false);
        });
    }

    public async Task<StoredProtocolRun> RunToStoreAsync(TestCaseDefinition definition, string dbcPath, LogParseRequest input,
        string resultDirectory, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, TestOperand>? parameterOverrides = null, IProtocolResultFileFactory? fileFactory = null,
        IProgress<ProtocolRunProgress>? progress = null, ProtocolCaseSource? sourceCase = null)
    {
        var snapshot = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(definition));
        var overrides = parameterOverrides?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var request = FreezeInput(input);
        var runId = Guid.NewGuid();
        var startedAt = DateTimeOffset.Now;
        var relay = new StoredRunProgress(runId, progress);
        ProtocolRunResultWriter? writer = null;
        ProtocolRunSummary? summary = null;
        var finalized = false;
        string? failureCode = null;
        await using var sourceGuard = await OpenSourceCaseAsync(sourceCase, cancellationToken).ConfigureAwait(false);
        await using var dbcGuard = new FileStream(dbcPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            relay.Begin();
            writer = await ProtocolRunResultWriter.CreateAsync(resultDirectory, runId, snapshot,
                cancellationToken, fileFactory, sourceCase).ConfigureAwait(false);
            await using (var copy = new FileStream(Path.Combine(writer.DirectoryPath, "dbc.snapshot.dbc"), FileMode.CreateNew,
                FileAccess.Write, FileShare.Read, 65536, FileOptions.Asynchronous))
            {
                await dbcGuard.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
                await copy.FlushAsync(cancellationToken).ConfigureAwait(false); copy.Flush(true);
            }
            if (request.CsvTemplate is { } template)
            {
                await using var copy = new FileStream(Path.Combine(writer.DirectoryPath, "csv-template.snapshot.json"), FileMode.CreateNew,
                    FileAccess.Write, FileShare.Read, 65536, FileOptions.Asynchronous);
                await copy.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(template), cancellationToken).ConfigureAwait(false);
                await copy.FlushAsync(cancellationToken).ConfigureAwait(false); copy.Flush(true);
            }
            summary = (await RunAsync(snapshot, dbcPath, request, writer.AppendAssertionAsync, cancellationToken,
                writer.AppendAuditAsync, overrides, runId, relay).ConfigureAwait(false)) with
            { SourceCase = sourceCase, Timing = new(startedAt, DateTimeOffset.Now, DateTimeOffset.Now), Environment = CaptureEnvironment() };
            try
            {
                await writer.CompleteAsync(summary, CancellationToken.None).ConfigureAwait(false);
                finalized = true;
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            { summary = StorageFailed(summary); failureCode = "RESULT_STORAGE_FAILED"; }
        }
        catch
        {
            relay.Finish(null, "RUN_START_FAILED");
            throw;
        }
        finally
        {
            if (writer is not null)
            {
                try { await writer.DisposeAsync().ConfigureAwait(false); }
                catch (Exception exception) when (summary is not null && IsStorageFailure(exception))
                { summary = StorageFailed(summary); failureCode = "RESULT_STORAGE_FAILED"; finalized = false; }
            }
        }
        relay.Finish(summary, failureCode);
        return new(writer!.DirectoryPath, summary!, finalized, writer.AssertionCount, writer.AuditCount, failureCode);
    }

    internal static async Task<FileStream?> OpenSourceCaseAsync(ProtocolCaseSource? source, CancellationToken token)
    {
        if (source is null) return null;
        var stream = new FileStream(source.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        try
        {
            if (Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).ToLowerInvariant() != source.ContentHash)
                throw new InvalidDataException("TEST_SOURCE_CASE_CHANGED");
            return stream;
        }
        catch { await stream.DisposeAsync().ConfigureAwait(false); throw; }
    }

    internal static ProtocolRunEnvironment CaptureEnvironment() => new(typeof(OfflineProtocolTestService).Assembly.GetName().Version?.ToString() ?? "--",
        System.Environment.OSVersion.ToString(), System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString());

    internal static LogParseRequest FreezeInput(LogParseRequest input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input with { CsvTemplate = input.CsvTemplate is { } template
            ? JsonSerializer.Deserialize<Core.CsvTemplates.CsvTemplate>(JsonSerializer.SerializeToUtf8Bytes(template with
                { FrameTextMappings = template.EffectiveFrameTextMappings })) : null };
    }
    private static bool IsStorageFailure(Exception exception) => exception is IOException or UnauthorizedAccessException or InvalidDataException;
    private static ProtocolRunSummary StorageFailed(ProtocolRunSummary summary) => summary with
    {
        EndReason = ProtocolRunEndReason.OutputFailed,
        Verdict = summary.EndReason == ProtocolRunEndReason.InputChanged ? ProtocolRunVerdict.Indeterminate :
            summary.Rules.Any(r => r.Violations > 0) ? ProtocolRunVerdict.Fail : ProtocolRunVerdict.Indeterminate,
        InputIssues = Array.AsReadOnly(summary.InputIssues.Append(new ProtocolInputIssue("RESULT_STORAGE_FAILED", null)).ToArray()),
        InputIssueCount = summary.InputIssueCount + 1
    };

    private sealed class StoredRunProgress(Guid runId, IProgress<ProtocolRunProgress>? observer) : IProgress<ProtocolRunProgress>
    {
        private ProtocolRunProgress current = new(runId, ProtocolRunStage.PreparingInput, null, 0, 0, 0, 0, 0);
        private bool observerFailed;
        public void Begin() => Publish();
        public void Report(ProtocolRunProgress value)
        {
            current = value.Stage == ProtocolRunStage.Finished
                ? value with { Stage = ProtocolRunStage.Finalizing, Percent = null, EndReason = null } : value;
            Publish();
        }
        public void Finish(ProtocolRunSummary? summary, string? failureCode)
        {
            current = current with { Stage = ProtocolRunStage.Finished, EndReason = summary?.EndReason,
                FailureCode = failureCode, Percent = summary?.EndReason == ProtocolRunEndReason.Completed ? 100 : null };
            Publish();
        }
        private void Publish()
        {
            try { observer?.Report(current with { ObserverFailed = current.ObserverFailed || observerFailed }); }
            catch (Exception) { observerFailed = true; }
        }
    }
}
