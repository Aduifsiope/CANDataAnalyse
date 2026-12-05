using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record BmsInjectionRunPresentation(TestCaseDefinition OriginalDefinition, TestCaseDefinition Definition,
    IReadOnlyList<Guid> SelectedTestIds)
{
    internal bool DataAvailabilityRecorded { get; init; }
    internal static BmsInjectionRunPresentation From(BmsInjectionSuitePlan plan) => new(plan.OriginalDefinition, plan.Definition,
        Array.AsReadOnly(plan.Tests.Select(test => test.Definition.Id).ToArray())) { DataAvailabilityRecorded = true };
}

internal sealed record StoredBmsInjectionRun(string DirectoryPath, Guid RunId, BmsInjectionSuiteExecution Execution,
    bool IsFinalized, string? ErrorCode)
{
    internal int? ChannelIndex { get; init; }
    internal BmsInjectionRunPresentation? Presentation { get; init; }
}

internal sealed record StoredBmsInjectionItem(Guid RunId, Guid ItemRunId, int Ordinal, BmsInjectionItemExecution Execution);
internal sealed record BmsInjectionCompletion(Guid RunId, BmsInjectionSuiteEnd End, string? ErrorCode,
    int ItemCount, string ItemsHash, string ExecutionSnapshotHash, bool EvidenceComplete,
    IReadOnlyList<ProtocolInputFileEvidence> EvidenceFiles);
internal sealed record ReopenedBmsInjectionRun(IReadOnlyList<StoredBmsInjectionItem> Items, BmsInjectionCompletion? Completion)
{
    internal int? ChannelIndex { get; init; }
    internal BmsInjectionRunPresentation? Presentation { get; init; }
}

internal static class BmsInjectionOnlineRunService
{
    public static async Task<StoredBmsInjectionRun> RunAsync(OnlineCanWorkspaceService workspace, BmsInjectionRunRequest request,
        CancellationToken token = default, IProtocolResultFileFactory? files = null,
        BmsInjectionSuiteProgressState? progress = null, Action<BmsInjectionRunPresentation>? prepared = null)
    {
        progress?.Begin(0);
        BmsInjectionRunResources resources;
        try { resources = await BmsInjectionRunResources.PrepareAsync(workspace, request, token, files).ConfigureAwait(false); }
        catch
        {
            progress?.SetStage(BmsInjectionRunStage.Finished);
            throw;
        }
        BmsInjectionSuiteExecution execution = new(BmsInjectionSuiteEnd.InternalError, [], "INJECTION_RUN_FAILED");
        string? failure = null;
        string? preparedCompletion = null;
        var startExclusive = resources.Session.LastAssignedSequence;
        var presentation = BmsInjectionRunPresentation.From(resources.Plan);
        try
        {
            prepared?.Invoke(presentation);
            var client = workspace.GetInjectionClient(resources.Session.SessionId, request.ChannelIndex);
            if (client is null) execution = new(BmsInjectionSuiteEnd.ObservationFailed, [], "INJECTION_SOURCE_CHANGED");
            else execution = await BmsInjectionSuiteRunner.RunAsync(resources.Plan, resources.Session, client,
                resources.HealthError, resources.SaveItemAsync, token, progress, request.ManualStart).ConfigureAwait(false);
            progress?.SetStage(BmsInjectionRunStage.Finalizing);
            failure = execution.End == BmsInjectionSuiteEnd.PersistenceFailed ? "INJECTION_RESULT_PERSISTENCE_FAILED" : null;
            bool complete = false;
            IReadOnlyList<ProtocolInputFileEvidence> evidence = [];
            try
            {
                // Freeze the required watermark before the barrier; later assigned frames may not be published yet.
                var stop = resources.Session.LastAssignedSequence;
                await resources.Session.FlushIngressAsync(CancellationToken.None).ConfigureAwait(false);
                (complete, evidence) = await resources.CaptureEvidenceAsync(stop > startExclusive ? stop : 0).ConfigureAwait(false);
                if (!complete) throw new IOException("INJECTION_EVIDENCE_INCOMPLETE");
            }
            catch (Exception)
            {
                failure ??= "INJECTION_EVIDENCE_CHECKPOINT_FAILED";
                if (execution.End == BmsInjectionSuiteEnd.Completed)
                    execution = execution with { End = BmsInjectionSuiteEnd.ObservationFailed, ErrorCode = failure };
            }
            if (execution.End != BmsInjectionSuiteEnd.PersistenceFailed)
                preparedCompletion = await resources.PrepareCompletionAsync(execution, complete, evidence, failure).ConfigureAwait(false);
        }
        catch (Exception) { failure ??= "INJECTION_RESULT_FINALIZATION_FAILED"; }
        finally
        {
            progress?.SetStage(BmsInjectionRunStage.Finalizing);
            try { await resources.DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { failure ??= "INJECTION_RESOURCE_CLEANUP_FAILED"; preparedCompletion = null; }
        }
        var finalized = false;
        if (preparedCompletion is not null)
        {
            try
            {
                File.Move(preparedCompletion, Path.Combine(resources.DirectoryPath, "injection-completion.json"));
                finalized = true;
            }
            catch (Exception) { failure ??= "INJECTION_RESULT_FINALIZATION_FAILED"; }
        }
        progress?.SetStage(BmsInjectionRunStage.Finished);
        return new(resources.DirectoryPath, resources.RunId, execution, finalized, failure ?? execution.ErrorCode)
            { ChannelIndex = request.ChannelIndex, Presentation = presentation };
    }

    public static async Task<ReopenedBmsInjectionRun> OpenAsync(string directory, CancellationToken token = default)
    {
        directory = Path.GetFullPath(directory);
        using var identity = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "injection-run.json"), token).ConfigureAwait(false));
        var id = identity.RootElement.GetProperty("RunId").GetGuid();
        var expected = identity.RootElement.GetProperty("TestIds").EnumerateArray().Select(value => value.GetGuid()).ToArray();
        var itemIds = identity.RootElement.GetProperty("ItemRunIds").EnumerateArray().Select(value => value.GetGuid()).ToArray();
        if (itemIds.Length != expected.Length || itemIds.Any(value => value == Guid.Empty) || itemIds.Distinct().Count() != itemIds.Length)
            throw new InvalidDataException("INJECTION_ITEM_IDENTITY_MISMATCH");
        var expectedHash = identity.RootElement.GetProperty("ExecutionSnapshotHash").GetString();
        var snapshot = await File.ReadAllBytesAsync(Path.Combine(directory, "case.snapshot.json"), token).ConfigureAwait(false);
        if (TestCaseSerializer.ContentHash(snapshot) != expectedHash) throw new InvalidDataException("INJECTION_SNAPSHOT_HASH_MISMATCH");
        var original = await VerifyCopyAsync("case.original.json", identity.RootElement.GetProperty("OriginalSnapshotHash").GetString(),
            "INJECTION_ORIGINAL_SNAPSHOT_HASH_MISMATCH", readDefinition: true).ConfigureAwait(false);
        if (identity.RootElement.TryGetProperty("SourceCase", out var source) && source.ValueKind != JsonValueKind.Null)
            await VerifyCopyAsync("case.source.json", source.GetProperty("ContentHash").GetString(),
                "INJECTION_SOURCE_HASH_MISMATCH").ConfigureAwait(false);
        using var snapshotJson = JsonDocument.Parse(snapshot);
        var legacy = snapshotJson.RootElement.GetProperty("FormatVersion").GetInt32() == 2;
        var definition = ReadVerifiedSnapshot(snapshot);
        var policyRecorded = snapshotJson.RootElement.TryGetProperty("InjectionSuite", out var suiteJson) &&
            suiteJson.ValueKind == JsonValueKind.Object && suiteJson.TryGetProperty("DataAvailability", out _);
        if (TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(Path.Combine(directory, "dbc.snapshot.dbc"), token).ConfigureAwait(false)) !=
            identity.RootElement.GetProperty("DbcHash").GetString()) throw new InvalidDataException("INJECTION_DBC_HASH_MISMATCH");
        var path = Path.Combine(directory, "injection-items.jsonl");
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.Asynchronous);
        if (input.Length > 64 * 1024 * 1024) throw new InvalidDataException("INJECTION_RESULT_RESOURCE_LIMIT");
        using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, token).ConfigureAwait(false);
        var bytes = buffer.ToArray();
        var completionPath = Path.Combine(directory, "injection-completion.json");
        var completion = File.Exists(completionPath) ? JsonSerializer.Deserialize<BmsInjectionCompletion>(
            await File.ReadAllBytesAsync(completionPath, token).ConfigureAwait(false), BmsInjectionResultJson.Options) : null;
        if (completion is not null && (completion.RunId != id || completion.ExecutionSnapshotHash != expectedHash ||
            completion.ItemsHash != TestCaseSerializer.ContentHash(bytes))) throw new InvalidDataException("INJECTION_RESULT_HASH_MISMATCH");
        var items = new List<StoredBmsInjectionItem>();
        var ids = new HashSet<Guid>();
        var from = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != '\n') continue;
            token.ThrowIfCancellationRequested();
            var item = ReadStoredItem(bytes.AsSpan(from, i - from), legacy, definition, expected.ElementAtOrDefault(items.Count))
                ?? throw new InvalidDataException("INJECTION_ITEM_INVALID");
            if (item.RunId != id || item.ItemRunId == Guid.Empty || !ids.Add(item.ItemRunId) || item.Ordinal != items.Count + 1 ||
                items.Count >= expected.Length || item.Execution.TestId != expected[items.Count] || item.ItemRunId != itemIds[items.Count])
                throw new InvalidDataException("INJECTION_ITEM_IDENTITY_MISMATCH");
            ValidateItem(item.Execution, definition, legacy);
            items.Add(item); from = i + 1;
        }
        if (completion is not null && (from != bytes.Length || completion.ItemCount != items.Count ||
            completion.End == BmsInjectionSuiteEnd.Completed && items.Count != expected.Length))
            throw new InvalidDataException("INJECTION_RESULT_COUNTS_MISMATCH");
        if (completion is { EvidenceComplete: true }) await ProtocolRecordingEvidence.VerifyAsync(completion.EvidenceFiles, token).ConfigureAwait(false);
        return new(items.AsReadOnly(), completion)
        {
            ChannelIndex = identity.RootElement.TryGetProperty("ChannelIndex", out var channel) ? channel.GetInt32() : null,
            Presentation = new(original!, definition, Array.AsReadOnly(expected)) { DataAvailabilityRecorded = policyRecorded }
        };

        async Task<TestCaseDefinition?> VerifyCopyAsync(string name, string? hash, string code, bool readDefinition = false)
        {
            try
            {
                await using var copy = new FileStream(Path.Combine(directory, name), FileMode.Open, FileAccess.Read,
                    FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(copy, token).ConfigureAwait(false)).ToLowerInvariant();
                if (actual != hash) throw new InvalidDataException(code);
                if (!readDefinition) return null;
                copy.Position = 0;
                using var contents = new MemoryStream(); await copy.CopyToAsync(contents, token).ConfigureAwait(false);
                return ReadVerifiedSnapshot(contents.ToArray());
            }
            catch (FileNotFoundException error) { throw new InvalidDataException(code, error); }
        }
    }

    private static TestCaseDefinition ReadVerifiedSnapshot(byte[] bytes)
    {
        using var json = JsonDocument.Parse(bytes);
        var decoded = TestCaseSerializer.Deserialize(json.RootElement.GetProperty("FormatVersion").GetInt32() == 2
            ? TestCaseSerializer.ConvertLegacyInjectionCase(bytes) : bytes);
        if (decoded.InjectionSuite is null || decoded.Rules.Count != 0)
            throw new InvalidDataException("INJECTION_FORMAT_REQUIRED");
        return decoded;
    }

    private static StoredBmsInjectionItem? ReadStoredItem(ReadOnlySpan<byte> bytes, bool legacy, TestCaseDefinition definition, Guid testId)
    {
        if (!legacy)
        {
            using var parsed = JsonDocument.Parse(bytes.ToArray());
            var storedExecution = parsed.RootElement.GetProperty("Execution");
            if (storedExecution.TryGetProperty("Response", out _) ||
                storedExecution.EnumerateObject().Count(property => property.NameEquals("Responses")) != 1)
                throw new InvalidDataException("INJECTION_ITEM_INVALID");
            return parsed.RootElement.Deserialize<StoredBmsInjectionItem>(BmsInjectionResultJson.Options);
        }
        if (JsonNode.Parse(bytes) is not JsonObject row || row["Execution"] is not JsonObject execution || execution.ContainsKey("Responses"))
            throw new InvalidDataException("INJECTION_ITEM_INVALID");
        var responses = new JsonArray();
        if (execution.Remove("Response", out var response) && response is not null)
        {
            if (response is not JsonObject old || old.ContainsKey("ResponseId") ||
                definition.InjectionSuite!.Tests.SingleOrDefault(test => test.Id == testId)?.Responses.SingleOrDefault() is not { } configured)
                throw new InvalidDataException("INJECTION_ITEM_IDENTITY_MISMATCH");
            old["ResponseId"] = configured.Id;
            responses.Add(old);
        }
        execution["Responses"] = responses;
        return row.Deserialize<StoredBmsInjectionItem>(BmsInjectionResultJson.Options);
    }

    private static void ValidateItem(BmsInjectionItemExecution item, TestCaseDefinition definition, bool legacy)
    {
        var test = definition.InjectionSuite?.Tests.SingleOrDefault(t => t.Id == item.TestId);
        if (test is null || !test.Enabled) throw new InvalidDataException("INJECTION_ITEM_IDENTITY_MISMATCH");
        var steps = test.Preparation.Select(step => (step.Id, Preparation: true))
            .Concat(test.Steps.Select(step => (step.Id, Preparation: false))).ToArray();
        if (item.Steps.Count > steps.Length || item.Steps.Where((step, i) =>
                step.StepId != steps[i].Id || step.IsPreparation != steps[i].Preparation).Any() || item.Responses is null ||
            item.Responses.Any(response => response is null) ||
            item.Responses.Select(response => response.ResponseId).Distinct().Count() != item.Responses.Count ||
            !item.Responses.Select(response => response.ResponseId)
                .SequenceEqual(test.Responses.Where(check => item.Responses.Any(response => response.ResponseId == check.Id)).Select(check => check.Id)) ||
            !legacy && item.End == BmsInjectionSuiteEnd.Completed && item.Responses.Count != test.Responses.Count)
            throw new InvalidDataException("INJECTION_ITEM_IDENTITY_MISMATCH");
        foreach (var response in item.Responses)
        {
            var check = test.Responses.SingleOrDefault(candidate => candidate.Id == response.ResponseId);
            if (check is null || response.TestId != item.TestId || response.TriggerStepId != check.TriggerStepId)
                throw new InvalidDataException("INJECTION_ITEM_IDENTITY_MISMATCH");
            if (legacy) continue;
            var execution = item.Steps.SingleOrDefault(step => step.StepId == check.TriggerStepId)?.Execution;
            var ack = execution?.Reply?.Evidence;
            if (response.ConfirmationEvidence is { } confirmation && (ack is null || !SameFrame(ack, confirmation)) ||
                (response.State is BmsInjectionResponseState.Passed or BmsInjectionResponseState.Violation) &&
                (response.ConfirmationEvidence is null || execution?.InjectionConfirmed != true) ||
                !IsTarget(response.Target) || !IsTarget(response.FirstInvalidTarget) ||
                (response.State == BmsInjectionResponseState.Passed || response.Code == "INJECTION_RESPONSE_TOO_EARLY") &&
                !MatchesTriggerAndCondition(response.Target))
                throw new InvalidDataException("INJECTION_RESPONSE_EVIDENCE_MISMATCH");

            bool IsTarget(BmsInjectionResponseSample? sample) => sample is null ||
                check.Target.Signal is { } signal && ack is not null && sample.Frame.Frame.Id == signal.MessageId &&
                sample.Frame.Frame.Format == signal.Format && sample.Frame.Frame.Kind == CanFrameKind.Data &&
                sample.Frame.Direction == CanFrameDirection.Receive && sample.Frame.SessionId == ack.SessionId &&
                sample.Frame.ChannelIndex == ack.ChannelIndex && sample.Frame.DeviceInstanceId == ack.DeviceInstanceId &&
                sample.Frame.DeviceTimeDomainId == ack.DeviceTimeDomainId && sample.Frame.DeviceTimeEpoch == ack.DeviceTimeEpoch;

            bool MatchesTriggerAndCondition(BmsInjectionResponseSample? sample)
            {
                if (sample is null || sample.InvalidReason is not null || execution?.SubmissionTime is not { } submitted ||
                    sample.Frame.HostCaptureSequence <= submitted.CaptureSequence || sample.Frame.HostMonotonicTicks < submitted.MonotonicTicks ||
                    sample.Seconds > response.DeadlineSeconds) return false;
                if (check.RequireContinuousHold)
                {
                    if (response.Code != "INJECTION_HOLD_COMPLETED" ||
                        response.ConfirmationSeconds is not { } start || response.DeadlineSeconds is not { } end ||
                        end <= start || response.ObservationSeconds != end || sample.Seconds < start ||
                        sample.Frame.SessionSequence <= ack!.SessionSequence ||
                        check.Target.DataValidity.Mode == TestDataValidityMode.Manual &&
                        (end - sample.Seconds) * 1000 > (decimal)sample.DataValidity.Milliseconds) return false;
                }
                else if (response.ObservationSeconds != sample.Seconds) return false;
                var condition = check.Target;
                TestOperand Resolve(TestOperand operand) => operand.Parameter is { } name
                    ? definition.Parameters.Single(parameter => parameter.Name == name).DefaultValue : operand;
                return TestConditionComparison.EvaluateValue(sample.NumericValue, sample.RawValue, condition.Comparison, Resolve(condition.Value),
                    Resolve(condition.Tolerance), condition.UpperValue is { } upper ? Resolve(upper) : null) == true;
            }
        }
    }

    private static bool SameFrame(Devices.Session.OnlineCanFrame first, Devices.Session.OnlineCanFrame second) =>
        first.SessionId == second.SessionId && first.SessionSequence == second.SessionSequence &&
        first.ChannelIndex == second.ChannelIndex && first.HostCaptureSequence == second.HostCaptureSequence &&
        first.DeviceTimestampRaw == second.DeviceTimestampRaw && first.Frame.Id == second.Frame.Id &&
        first.Frame.Format == second.Frame.Format && first.Frame.Data.SequenceEqual(second.Frame.Data);
}
