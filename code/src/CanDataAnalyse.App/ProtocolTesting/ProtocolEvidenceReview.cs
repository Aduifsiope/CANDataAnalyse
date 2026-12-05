using System.IO;
using System.Text.Json;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Core.SignalDecoding;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Capabilities;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record ProtocolEvidenceReviewRequest(string ResultDirectory, TestCaseDefinition Definition, ProtocolRunSummary Summary,
    ProtocolAssertionResult? Assertion, ProtocolTriggerAudit? Audit = null)
{
    public string? DbcPath { get; init; }
    public string? InputDirectory { get; init; }
    public CsvTemplate? CsvTemplate { get; init; }
    public decimal? BeforeMilliseconds { get; init; }
    public decimal? AfterMilliseconds { get; init; }
    public int MaximumFrames { get; init; } = 100_000;
    public int MaximumSamples { get; init; } = 1_000_000;
    public IReadOnlyList<ProtocolEvidenceDisplayWindow>? DisplayWindows { get; init; }
}
internal sealed record ProtocolEvidenceDisplayWindow(decimal Start, decimal End);

internal sealed record ProtocolEvidenceFrame(decimal? Seconds, CanFrame Frame, ProtocolEvidenceSource Source, string RawRecord);
internal sealed record ProtocolEvidenceSample(decimal Seconds, double Value, long? RawValue, ProtocolEvidenceSource Source);
internal sealed record ProtocolEvidenceSignal(TestSignalReference Reference, IReadOnlyList<ProtocolEvidenceSample> Samples,
    ChartSeriesSource? Chart)
{
    public bool HasDecodeFailure { get; init; }
}
internal sealed record ProtocolEvidenceReview(decimal CoreStart, decimal CoreEnd, decimal RequestedStart, decimal RequestedEnd,
    decimal? AvailableStart, decimal? AvailableEnd, bool LeadingTruncated, bool TrailingTruncated,
    IReadOnlyList<ProtocolEvidenceFrame> Frames, IReadOnlyList<ProtocolEvidenceSignal> Signals,
    IReadOnlyList<ProtocolEvidenceSource> Locations, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<ProtocolEvidenceDisplayWindow>? DisplayWindows { get; init; }
}

internal static class ProtocolEvidenceReviewer
{
    public static Task<ProtocolEvidenceReview> LoadAsync(ProtocolEvidenceReviewRequest request, CancellationToken token = default)
    {
        var frozen = request with { Definition = TestCaseSnapshot.Detach(request.Definition),
            DisplayWindows = request.DisplayWindows?.ToArray(),
            Summary = request.Summary with { InputFiles = request.Summary.InputFiles.ToArray() },
            Assertion = request.Assertion is { } assertion ? assertion with { Preconditions = Array.AsReadOnly(assertion.Preconditions.ToArray()) } : null };
        return Task.Run(() => LoadCoreAsync(frozen, token), token);
    }

    private static async Task<ProtocolEvidenceReview> LoadCoreAsync(ProtocolEvidenceReviewRequest request, CancellationToken token)
    {
        var assertion = request.Assertion; var audit = request.Audit;
        if ((assertion is null) == (audit is null) || (assertion?.RunId ?? audit!.RunId) != request.Summary.RunId ||
            request.MaximumFrames < 1 || request.MaximumSamples < 1) throw new InvalidDataException("REVIEW_SELECTION_INVALID");
        if (request.DisplayWindows is { } windows && (windows.Count is 0 or > 3 || windows.Any(window => window.End < window.Start)))
            throw new InvalidDataException("REVIEW_RANGE_INVALID");
        if (TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(request.Definition)) != request.Summary.CaseContentHash)
            throw new InvalidDataException("REVIEW_CASE_HASH_MISMATCH");
        var id = assertion?.RuleId ?? audit!.RuleId;
        var rule = request.Definition.Rules.SingleOrDefault(rule => rule.Id == id) ?? throw new InvalidDataException("REVIEW_RULE_MISSING");
        var samples = assertion is null ? [] : assertion.Preconditions.OfType<ProtocolSampleEvidence>().Concat(new[]
            { assertion.Target, assertion.InitialTarget, assertion.InitialTrigger, assertion.FinalTrigger, assertion.TransitionBaseline }
                .OfType<ProtocolSampleEvidence>()).ToArray();
        var sourceGroups = samples.Select(sample => sample.Source).Concat(new[] { assertion?.TriggerSource, assertion?.CompletionSource,
            assertion?.EvidenceGapSource, audit?.TriggerSource, audit?.EndSource }.OfType<ProtocolEvidenceSource>()).GroupBy(SourceKey).ToArray();
        if (sourceGroups.Any(group => group.Select(source => source.Online).Distinct().Count() > 1 ||
            group.Select(source => source.Recording).Distinct().Count() > 1)) throw new InvalidDataException("REVIEW_FRAME_IDENTITY_MISMATCH");
        var sources = sourceGroups.Select(group => group.First()).ToArray();
        var expectedTimes = samples.Select(sample => (sample.Source, Seconds: sample.SampleSeconds))
            .Concat(assertion is not null ? [(assertion.TriggerSource, assertion.TriggerSeconds)] : [(audit!.TriggerSource, audit.TriggerSeconds)])
            .GroupBy(item => SourceKey(item.Source)).ToDictionary(group => group.Key, group => group.Select(item => item.Seconds).Distinct().ToArray());
        var positional = sources.Where(source => source.Online is null).GroupBy(SourceKey).ToDictionary(group => group.Key, group => group.ToArray());
        var onlineSources = sources.Where(source => source.Online is not null).GroupBy(source => source.Online!.SessionSequence)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var coreStart = assertion?.TriggerSeconds ?? audit!.TriggerSeconds;
        var coreEnd = assertion is null ? audit!.EndSeconds : assertion.AssertionMode switch
        {
            TestAssertionMode.ImmediateState => assertion.TriggerSeconds,
            // A response may still arrive after an earlier gap; that gap is not the decision endpoint.
            TestAssertionMode.TimedResponse => assertion.ObservationSeconds ??
                (assertion.ReasonCode is "RESPONSE_TIMEOUT" or "RESPONSE_EVIDENCE_GAP" ? assertion.DeadlineSeconds : null) ?? coreStart,
            _ => assertion.EvidenceGapSeconds ?? assertion.ObservationSeconds ?? coreStart
        };
        coreEnd = Math.Max(coreStart, coreEnd);
        var before = request.BeforeMilliseconds ?? request.Summary.Online?.EvidenceBeforeMilliseconds ?? (decimal)request.Definition.EvidenceBeforeMilliseconds;
        var after = request.AfterMilliseconds ?? request.Summary.Online?.EvidenceAfterMilliseconds ?? (decimal)request.Definition.EvidenceAfterMilliseconds;
        if (before < 0 || after < 0) throw new InvalidDataException("REVIEW_RANGE_INVALID");
        decimal start, end;
        try
        {
            start = Math.Min(coreStart - before / 1000, samples.Select(sample => sample.SampleSeconds).DefaultIfEmpty(coreStart).Min());
            end = Math.Max(coreEnd + after / 1000, samples.Select(sample => sample.SampleSeconds)
                .Concat(new[] { assertion?.HoldConfirmationSeconds }.OfType<decimal>()).DefaultIfEmpty(coreEnd).Max());
        }
        catch (OverflowException) { throw new InvalidDataException("REVIEW_RANGE_INVALID"); }
        var dbcPath = request.DbcPath ?? Path.Combine(request.ResultDirectory, request.Summary.Online?.DbcSnapshotFile ?? "dbc.snapshot.dbc");
        await using var dbcFile = await ProtocolEvidenceFile.OpenAsync(new(dbcPath, request.Summary.DbcContentHash), dbcPath, token).ConfigureAwait(false);
        var parsed = new CustomDbcParser().ParseFile(dbcPath);
        if (parsed.Diagnostics.Any(d => d.Severity == DbcDiagnosticSeverity.Error)) throw new InvalidDataException("REVIEW_DBC_INVALID");
        var references = new[] { rule.Trigger.Signal, rule.Target.Signal }.Concat(rule.Preconditions.Select(condition => condition.Signal))
            .OfType<TestSignalReference>().Distinct().ToArray();
        var bindings = references.Select(reference => new SignalBinding(reference, parsed.Database)).ToArray();
        var files = new Dictionary<string, ProtocolEvidenceFile>(StringComparer.OrdinalIgnoreCase);
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        var frames = new List<ProtocolEvidenceFrame>(); var locations = new Dictionary<string, ProtocolEvidenceSource>();
        var decode = new CanSignalDecoder();
        decimal? first = null, last = null;
        var sampleCount = 0;
        var recordingReference = sources.Select(source => source.Online).FirstOrDefault(value => value is not null);
        var savedRecording = sources.Select(source => source.Recording).FirstOrDefault(value => value is not null);

        void Locate(ProtocolEvidenceSource original, ProtocolEvidenceSource physical, decimal seconds)
        {
            var key = SourceKey(original);
            if (expectedTimes.TryGetValue(key, out var times) && (times.Length != 1 || times[0] != seconds))
                throw new InvalidDataException("REVIEW_FRAME_IDENTITY_MISMATCH");
            locations[key] = physical;
        }

        void Observe(CanFrame frame, decimal seconds, ProtocolEvidenceSource source, string raw)
        {
            token.ThrowIfCancellationRequested();
            if (last is { } previous && seconds < previous) throw new InvalidDataException("REVIEW_TIME_REGRESSION");
            first ??= seconds; last = seconds;
            if (positional.TryGetValue(SourceKey(source), out var originals))
                foreach (var original in originals)
                {
                    if (original.Recording is { } saved && source.Recording is { } actual &&
                        (saved with { MetadataPath = actual.MetadataPath } != actual ||
                         original.FirstLine != source.FirstLine || original.LastLine != source.LastLine))
                        throw new InvalidDataException("REVIEW_FRAME_IDENTITY_MISMATCH");
                    Locate(original, source, seconds);
                }
            if (seconds < start || seconds > end) return;
            if (request.DisplayWindows is { } display && !display.Any(window => seconds >= window.Start && seconds <= window.End)) return;
            if (frames.Count >= request.MaximumFrames) throw new InvalidDataException("REVIEW_RESOURCE_LIMIT");
            frames.Add(new(seconds, frame, source, raw.Length > 4096 ? raw[..4096] : raw));
            var relevant = bindings.Where(binding => binding.Reference.MessageId == frame.Id && binding.Reference.Format == frame.Format &&
                (binding.Reference.RequiredProtocol is null || binding.Reference.RequiredProtocol == frame.Protocol)).ToArray();
            foreach (var binding in relevant)
            {
                if (!binding.IsActive(frame, decode)) continue;
                var result = decode.Decode(frame, binding.Signal);
                if (!result.IsSupported || result.PhysicalValue is not { } value || !double.IsFinite(value))
                { binding.HasDecodeFailure = true; warnings.Add("REVIEW_DECODE_FAILED"); continue; }
                if (++sampleCount > request.MaximumSamples) throw new InvalidDataException("REVIEW_RESOURCE_LIMIT");
                binding.Samples.Add(new(seconds, value, result.RawValue, source));
            }
        }

        try
        {
            if (request.Summary.InputFiles.Count == 0) throw new InvalidDataException("REVIEW_INPUT_MANIFEST_MISSING");
            var manifestHash = request.Summary.Online is not null ? TestCaseSerializer.ContentHash(JsonSerializer.SerializeToUtf8Bytes(
                    request.Summary.InputFiles.Select(file => new { Name = Path.GetFileName(file.FilePath), file.ByteLength, file.ContentHash })))
                : request.Summary.InputFiles.Count == 1 ? request.Summary.InputFiles[0].ContentHash
                : TestCaseSerializer.ContentHash(JsonSerializer.SerializeToUtf8Bytes(request.Summary.InputFiles.Select(file =>
                    new { Name = Path.GetFileName(file.FilePath), file.ContentHash }).ToArray()));
            if (manifestHash != request.Summary.LogContentHash) throw new InvalidDataException("REVIEW_MANIFEST_HASH_MISMATCH");
            var actualPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var identity in request.Summary.InputFiles)
            {
                token.ThrowIfCancellationRequested();
                var path = request.InputDirectory is null ? identity.FilePath : Path.Combine(request.InputDirectory, Path.GetFileName(identity.FilePath));
                if (!actualPaths.Add(Path.GetFullPath(path))) throw new InvalidDataException("REVIEW_RELOCATION_AMBIGUOUS");
                files.Add(identity.FilePath, await ProtocolEvidenceFile.OpenAsync(identity, path, token).ConfigureAwait(false));
            }
            if (recordingReference is not null || savedRecording is not null || request.Summary.Online is not null)
            {
                OnlineAscV1Header? firstHeader = null;
                OnlineAscV1End? previousEnd = null;
                long lastSequence = 0;
                var volumes = request.Summary.InputFiles.Where(file => Path.GetExtension(file.FilePath).Equals(".asc", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (volumes.Length == 0 || volumes.Length * 2 != files.Count) throw new InvalidDataException("REVIEW_RECORDING_SET_INVALID");
                for (var index = 0; index < volumes.Length; index++)
                {
                    var path = volumes[index].FilePath;
                    if (!files.TryGetValue(OnlineAscStandardCodec.MetadataPath(path), out var metadata)) throw new InvalidDataException("REVIEW_RECORDING_SET_INVALID");
                    if (index > 0 && previousEnd?.Continues != true) throw new InvalidDataException("REVIEW_RECORDING_SET_INVALID");
                    using var ascReader = files[path].Reader(); using var metadataReader = metadata.Reader();
                    OnlineAscV1Header header = null!; OnlineAscV1End? currentEnd = null;
                    foreach (var record in OnlineAscStandardCodec.ReadRecords(ascReader, metadataReader, value =>
                    {
                        header = value;
                        if (value.PartIndex != index + 1 || firstHeader is not null && value != firstHeader with { PartIndex = index + 1 })
                            throw new InvalidDataException("REVIEW_RECORDING_SET_INVALID");
                        firstHeader ??= value;
                        var expectedId = request.Summary.Online?.RecordingId ?? recordingReference?.RecordingId ?? savedRecording!.RecordingId;
                        var expectedSession = request.Summary.Online?.SessionId ?? recordingReference?.SessionId ?? savedRecording!.SessionId;
                        if (value.RecordingId != expectedId || value.SessionId != expectedSession) throw new InvalidDataException("REVIEW_RECORDING_IDENTITY_MISMATCH");
                        if (request.Summary.Online is { OwnsRecording: true } &&
                            (value.OwnerKind != OnlineRecordingOwnerKind.ProtocolTest || value.OwnerTestRunId != request.Summary.RunId))
                            throw new InvalidDataException("REVIEW_RECORDING_IDENTITY_MISMATCH");
                    }, value => currentEnd = value, allowUnsealed: volumes[index].ByteLength is not null && index == volumes.Length - 1,
                        allowIncompleteEnd: true))
                    {
                        token.ThrowIfCancellationRequested(); var frame = record.Frame;
                        if (lastSequence > 0 && frame.SessionSequence != lastSequence + 1) throw new InvalidDataException("REVIEW_RECORDING_SEQUENCE_GAP");
                        lastSequence = frame.SessionSequence;
                        if (request.Summary.Online is { } online && (frame.ChannelIndex != online.ChannelIndex || frame.Direction != CanFrameDirection.Receive)) continue;
                        var domain = recordingReference?.TimeDomainId ?? savedRecording?.TimeDomainId;
                        var epoch = recordingReference?.Epoch ?? savedRecording?.Epoch;
                        if (domain is not null && (frame.DeviceTimeDomainId != domain || frame.DeviceTimeEpoch != epoch)) continue;
                        var zero = recordingReference?.ZeroRawTimestamp ?? savedRecording?.ZeroRawTimestamp;
                        if (domain is not null && frame.DeviceTimeZeroRaw != zero) throw new InvalidDataException("REVIEW_FRAME_IDENTITY_MISMATCH");
                        var seconds = OnlineCanDeviceTime.ExactSeconds(frame, header.TimestampCapability, "REVIEW");
                        var physical = PhysicalSource(record, header, files[path].Path, metadata.Path);
                        foreach (var source in onlineSources.GetValueOrDefault(frame.SessionSequence) ?? [])
                        {
                            var expected = source.Online!;
                            if (expected.SessionId != frame.SessionId || expected.RecordingId != header.RecordingId || expected.AdapterType != frame.AdapterType ||
                                expected.DeviceInstanceId != frame.DeviceInstanceId || expected.ChannelIndex != frame.ChannelIndex || expected.Direction != frame.Direction ||
                                expected.TimeDomainId != frame.DeviceTimeDomainId || expected.Epoch != frame.DeviceTimeEpoch || expected.RawTimestamp != frame.DeviceTimestampRaw ||
                                expected.ZeroRawTimestamp != frame.DeviceTimeZeroRaw || expected.WrapCount != frame.DeviceTimeWrapCount ||
                                expected.TickDurationNumerator != header.TimestampCapability.TickDurationNumerator || expected.TickDurationDenominator != header.TimestampCapability.TickDurationDenominator ||
                                expected.CounterBitWidth != header.TimestampCapability.CounterBitWidth || expected.CounterModulus != header.TimestampCapability.CounterModulus)
                                throw new InvalidDataException("REVIEW_FRAME_IDENTITY_MISMATCH");
                            Locate(source, physical, seconds);
                        }
                        Observe(frame.Frame, seconds, physical, record.AscRecord ?? record.MetadataRecord);
                    }
                    if (index < volumes.Length - 1 && currentEnd is null || index == volumes.Length - 1 && currentEnd?.Continues == true)
                        throw new InvalidDataException("REVIEW_RECORDING_SET_INVALID");
                    if (currentEnd?.Complete == false) warnings.Add("REVIEW_RECORDING_INCOMPLETE");
                    previousEnd = currentEnd;
                }
                var required = request.Summary.Online is { } stopped && stopped.StopInclusiveSequence > stopped.StartExclusiveSequence
                    ? stopped.StopInclusiveSequence : 0;
                if (request.Summary.Online?.EvidenceComplete == true && lastSequence < required)
                    throw new InvalidDataException("REVIEW_RECORDING_SEQUENCE_GAP");
                if (request.Summary.Online is { OwnsRecording: true, EvidenceComplete: true } && previousEnd is null)
                    throw new InvalidDataException("REVIEW_RECORDING_SET_INVALID");
                // Other bus activity is raw context only. Independent clocks must never enter signal decoding.
                if (request.Summary.Online is { } selection && frames.Count > 0)
                {
                    var bands = (request.DisplayWindows ?? [new(start, end)]).Select(window => frames
                        .Where(frame => frame.Seconds >= window.Start && frame.Seconds <= window.End)
                        .Select(frame => frame.Source.Recording!.SessionSequence).ToArray()).Where(values => values.Length > 0)
                        .Select(values => (First: values.Min(), Last: values.Max())).ToArray();
                    foreach (var volume in volumes)
                    {
                        var metadata = files[OnlineAscStandardCodec.MetadataPath(volume.FilePath)];
                        using var ascReader = files[volume.FilePath].Reader(); using var metadataReader = metadata.Reader();
                        OnlineAscV1Header header = null!;
                        foreach (var record in OnlineAscStandardCodec.ReadRecords(ascReader, metadataReader, value => header = value,
                            allowUnsealed: volume.ByteLength is not null, allowIncompleteEnd: true))
                        {
                            token.ThrowIfCancellationRequested(); var frame = record.Frame;
                            if (frame.ChannelIndex == selection.ChannelIndex && frame.Direction == CanFrameDirection.Receive) continue;
                            decimal? seconds = null;
                            if (header.TimestampCapability.Scope == CanDeviceTimestampScope.Device &&
                                frame.DeviceTimeDomainId == recordingReference?.TimeDomainId && frame.DeviceTimeEpoch == recordingReference?.Epoch &&
                                frame.DeviceTimeZeroRaw == recordingReference?.ZeroRawTimestamp && frame.DeviceTimestampRaw is not null)
                                seconds = OnlineCanDeviceTime.ExactSeconds(frame, header.TimestampCapability, "REVIEW");
                            if (seconds is { } aligned)
                            {
                                if (aligned < start || aligned > end || request.DisplayWindows is { } display && !display.Any(window => aligned >= window.Start && aligned <= window.End)) continue;
                                first = first is null ? aligned : Math.Min(first.Value, aligned); last = last is null ? aligned : Math.Max(last.Value, aligned);
                            }
                            else
                            {
                                if (!bands.Any(band => frame.SessionSequence >= band.First && frame.SessionSequence <= band.Last)) continue;
                                warnings.Add("REVIEW_CONTEXT_TIME_UNALIGNED");
                            }
                            if (frames.Count >= request.MaximumFrames) throw new InvalidDataException("REVIEW_RESOURCE_LIMIT");
                            frames.Add(new(seconds, frame.Frame, PhysicalSource(record, header, files[volume.FilePath].Path, metadata.Path), record.AscRecord ?? record.MetadataRecord));
                        }
                    }
                    frames.Sort((left, right) => left.Source.Recording!.SessionSequence.CompareTo(right.Source.Recording!.SessionSequence));
                }
            }
            else
            {
                if (files.Count != 1) throw new InvalidDataException("REVIEW_INPUT_MANIFEST_INVALID");
                var input = request.Summary.InputFiles.Single(); var actual = files[input.FilePath].Path;
                var template = request.CsvTemplate;
                if (request.Summary.CsvTemplateSnapshotHash is { } templateHash)
                {
                    if (template is null)
                    {
                        var bytes = await File.ReadAllBytesAsync(Path.Combine(request.ResultDirectory, "csv-template.snapshot.json"), token).ConfigureAwait(false);
                        if (TestCaseSerializer.ContentHash(bytes) != templateHash) throw new InvalidDataException("REVIEW_TEMPLATE_HASH_MISMATCH");
                        template = JsonSerializer.Deserialize<CsvTemplate>(bytes) ?? throw new InvalidDataException("REVIEW_TEMPLATE_INVALID");
                    }
                    if (TestCaseSerializer.ContentHash(JsonSerializer.SerializeToUtf8Bytes(template)) != templateHash)
                        throw new InvalidDataException("REVIEW_TEMPLATE_HASH_MISMATCH");
                }
                ILogEventParser parser = Path.GetExtension(actual).Equals(".csv", StringComparison.OrdinalIgnoreCase)
                    ? new CsvLogFrameParser() : new AscLogFrameParser();
                await parser.ParseEventsAsync(new(actual, template), (item, _) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (item.IssueCode is not null || item.Kind == IncrementalLogLineParseKind.ErrorLine) warnings.Add("REVIEW_SOURCE_ISSUES");
                    if (item.Frame is { } frame && item.TimestampSeconds is { } seconds)
                        Observe(frame, seconds, new(actual, item.Source.RecordNumber, item.Source.FirstLine, item.Source.LastLine), item.Source.RawRecord);
                    return ValueTask.CompletedTask;
                }, cancellationToken: token).ConfigureAwait(false);
            }
            foreach (var file in files.Values) await file.VerifyAsync(token).ConfigureAwait(false);
            await dbcFile.VerifyAsync(token).ConfigureAwait(false);
            if (sources.Any(source => !locations.ContainsKey(SourceKey(source)))) throw new InvalidDataException("REVIEW_SOURCE_LOCATION_MISSING");
            if (request.Summary.Online?.EvidenceComplete == false) warnings.Add("REVIEW_RECORDING_INCOMPLETE");
            if (request.Summary.InputIssueCount > 0) warnings.Add("REVIEW_SOURCE_ISSUES");
            if (bindings.Any(binding => binding.Samples.Count == 0)) warnings.Add("REVIEW_SIGNAL_NO_SAMPLES");
            if (request.DisplayWindows is not null) warnings.Add("REVIEW_FOCUSED_SEGMENTS");
            return new(coreStart, coreEnd, start, end, first, last, first is null || first > start, last is null || last < end,
                frames.AsReadOnly(), bindings.Select((binding, index) => binding.Finish(index)).ToArray(),
                sources.Select(source => locations[SourceKey(source)]).ToArray(), warnings.ToArray()) { DisplayWindows = request.DisplayWindows };
        }
        finally { foreach (var file in files.Values) await file.DisposeAsync().ConfigureAwait(false); }
    }

    private static string SourceKey(ProtocolEvidenceSource source) => source.Online is { } online
        ? $"online:{online.RecordingId}:{online.SessionId}:{online.SessionSequence}"
        : source.Recording is { } recording ? $"recording:{recording.RecordingId}:{recording.SessionSequence}"
        : $"{Path.GetFileName(source.FilePath)}:{source.RecordNumber}:{source.FirstLine}:{source.LastLine}";
    private static ProtocolEvidenceSource PhysicalSource(OnlineAscStandardRecord record, OnlineAscV1Header header, string ascPath, string metadataPath)
    {
        var frame = record.Frame;
        return new(record.AscLineNumber is null ? metadataPath : ascPath, frame.SessionSequence,
            record.AscLineNumber ?? record.MetadataLineNumber, record.AscLineNumber ?? record.MetadataLineNumber)
        {
            Recording = new(header.RecordingId, header.SessionId, header.AdapterType, header.DeviceInstanceId, header.PartIndex,
                frame.SessionSequence, metadataPath, record.MetadataLineNumber, frame.DeviceTimeDomainId, frame.DeviceTimeEpoch,
                frame.DeviceTimestampRaw, frame.DeviceTimeZeroRaw, frame.DeviceTimeWrapCount, header.TimestampCapability.TickDurationNumerator,
                header.TimestampCapability.TickDurationDenominator, frame.DeviceTimestampResolutionSeconds, frame.ChannelIndex, frame.Direction,
                frame.AdapterBatchSequence, frame.BatchIndex) { CounterBitWidth = header.TimestampCapability.CounterBitWidth,
                    CounterModulus = header.TimestampCapability.CounterModulus, TimestampScope = header.TimestampCapability.Scope.ToString() }
        };
    }
    private sealed class SignalBinding
    {
        public TestSignalReference Reference { get; }
        public CanMessageDefinition Message { get; }
        public CanSignalDefinition Signal { get; }
        public List<ProtocolEvidenceSample> Samples { get; } = [];
        public bool HasDecodeFailure { get; set; }
        public SignalBinding(TestSignalReference reference, CanDatabase database)
        {
            Reference = reference;
            Message = database.Messages.SingleOrDefault(message =>
                message.Id == reference.MessageId && message.Format == reference.Format) ??
                throw new InvalidDataException("REVIEW_SIGNAL_MISSING");
            Signal = Message.Signals.SingleOrDefault(signal => signal.Name == reference.SignalName) ??
                throw new InvalidDataException("REVIEW_SIGNAL_MISSING");
        }
        public bool IsActive(CanFrame frame, ISignalDecoder decoder) =>
            CanSignalMultiplexingEvaluator.IsActive(frame, Message, Signal, decoder);
        public ProtocolEvidenceSignal Finish(int index)
        {
            string[] colors = ["#7047EB", "#E66011", "#087E8B", "#589C00", "#B33771", "#2468A0"];
            var selected = new SelectedSignal(Reference.MessageId, Reference.Format, Reference.MessageName, Reference.SignalName,
                Reference.Unit, colors[index % colors.Length], true);
            return new(Reference, Samples.AsReadOnly(), Samples.Count == 0 || HasDecodeFailure ? null : new ChartSeriesSource(new SignalTimeSeries(selected,
                Samples.Select(sample => (double)sample.Seconds), Samples.Select(sample => sample.Value), Samples.Select(sample => sample.RawValue)), Signal.ValueDescriptions)) { HasDecodeFailure = HasDecodeFailure };
        }
    }
}
