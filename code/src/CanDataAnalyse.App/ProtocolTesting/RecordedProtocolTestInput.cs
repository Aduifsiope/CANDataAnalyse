using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class RecordedProtocolTestInput : IProtocolRecordingInput
{
    private readonly string selectedPath;
    private readonly IReadOnlyList<string> volumes;
    public IReadOnlyList<string> EvidenceFilePaths { get; }

    public RecordedProtocolTestInput(string selectedPath, IReadOnlyList<string> volumes)
    {
        this.selectedPath = Path.GetFullPath(selectedPath);
        this.volumes = Array.AsReadOnly(volumes.Select(Path.GetFullPath).ToArray());
        EvidenceFilePaths = Array.AsReadOnly(this.volumes.SelectMany(path => new[]
            { path, OnlineAscStandardCodec.MetadataPath(path) }).ToArray());
    }

    public async Task<LogParseSummary> ParseEventsAsync(LogParseRequest request,
        Func<LogRecordEvent, CancellationToken, ValueTask> eventConsumer,
        IProgress<LogParseProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        CheckInventory();
        var progressClock = Stopwatch.StartNew();
        long lastReport = -100;
        void Report(double percent, long records, bool force = false)
        {
            if (progress is null || !force && progressClock.ElapsedMilliseconds - lastReport < 100) return;
            lastReport = progressClock.ElapsedMilliseconds;
            progress.Report(new("Recording evidence", 0, 0, records, percent));
        }
        OnlineAscV1RecordingSetSummary verified;
        try
        {
            verified = OnlineAscV1RecordingSetReader.Verify(volumes, cancellationToken,
                new VerificationProgress(value => Report(50d * value.VerifiedVolumes / value.TotalVolumes,
                    value.VerifiedFrames, value.VerifiedVolumes == value.TotalVolumes)));
        }
        catch (InvalidDataException exception)
        {
            throw new ProtocolInputException("RECORDING_SET_INVALID", innerException: exception);
        }
        long recordNumber = 0, dataFrames = 0, remoteFrames = 0, fdFrames = 0;
        (string Domain, long Epoch, ulong Zero)? timeline = null;
        int? timelineChannel = null;
        foreach (var path in volumes)
        {
            OnlineAscV1Header? header = null;
            foreach (var record in OnlineAscStandardCodec.ReadRecords(path, observed => header = observed))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var frame = record.Frame;
                var source = new LogRecordSource(record.AscLineNumber is null ? OnlineAscStandardCodec.MetadataPath(path) : path,
                    ++recordNumber, record.AscLineNumber ?? record.MetadataLineNumber,
                    record.AscLineNumber ?? record.MetadataLineNumber, record.AscRecord ?? record.MetadataRecord)
                {
                    Recording = new(header!.RecordingId, header.SessionId, header.AdapterType, header.DeviceInstanceId,
                        header.PartIndex, frame.SessionSequence, OnlineAscStandardCodec.MetadataPath(path), record.MetadataLineNumber,
                        frame.DeviceTimeDomainId, frame.DeviceTimeEpoch, frame.DeviceTimestampRaw, frame.DeviceTimeZeroRaw,
                        frame.DeviceTimeWrapCount, header.TimestampCapability.TickDurationNumerator,
                        header.TimestampCapability.TickDurationDenominator, frame.DeviceTimestampResolutionSeconds,
                        frame.ChannelIndex, frame.Direction, frame.AdapterBatchSequence, frame.BatchIndex)
                    {
                        CounterBitWidth = header.TimestampCapability.CounterBitWidth,
                        CounterModulus = header.TimestampCapability.CounterModulus,
                        TimestampScope = header.TimestampCapability.Scope.ToString()
                    }
                };
                decimal seconds;
                try
                {
                    if (frame.DeviceRelativeTimeSeconds is null || frame.DeviceTimestampRaw is null || frame.DeviceTimeZeroRaw is null)
                        throw new ProtocolInputException("RECORDING_DEVICE_TIME_MISSING");
                    if (string.IsNullOrWhiteSpace(frame.DeviceTimeDomainId))
                        throw new ProtocolInputException("RECORDING_TIME_DOMAIN_MISSING");
                    var identity = (frame.DeviceTimeDomainId, frame.DeviceTimeEpoch, frame.DeviceTimeZeroRaw.Value);
                    if (timeline is { } established && (identity != established ||
                        header.TimestampCapability.Scope != CanDeviceTimestampScope.Device && frame.ChannelIndex != timelineChannel))
                        throw new ProtocolInputException("RECORDING_TIMELINE_CHANGED");
                    timeline ??= identity;
                    timelineChannel ??= frame.ChannelIndex;
                    seconds = ExactSeconds(frame, header!.TimestampCapability);
                }
                catch (ProtocolInputException exception)
                {
                    throw new ProtocolInputException(exception.Code,
                        new(source.FilePath, source.RecordNumber, source.FirstLine, source.LastLine) { Recording = source.Recording }, innerException: exception);
                }
                var kind = frame.Frame.Kind == CanFrameKind.Remote ? IncrementalLogLineParseKind.RemoteFrame : IncrementalLogLineParseKind.DataFrame;
                if (kind == IncrementalLogLineParseKind.RemoteFrame) remoteFrames++; else dataFrames++;
                if (frame.Frame.Protocol == CanProtocolType.CanFd) fdFrames++;
                await eventConsumer(new(source, kind, frame.Frame, seconds,
                    seconds.ToString(CultureInfo.InvariantCulture), null), cancellationToken).ConfigureAwait(false);
                Report(50 + 50d * recordNumber / Math.Max(1, verified.FrameCount), recordNumber);
            }
        }
        CheckInventory();
        Report(100, recordNumber, true);
        return new(LogParseStatus.Completed, recordNumber, dataFrames, 0, 0, remoteFrames, 0, 0, 0, false,
            dataFrames - fdFrames, fdFrames);
    }

    private sealed class VerificationProgress(Action<OnlineAscRecordingVerificationProgress> report)
        : IProgress<OnlineAscRecordingVerificationProgress>
    { public void Report(OnlineAscRecordingVerificationProgress value) => report(value); }

    private void CheckInventory()
    {
        var current = OnlineAscRecordingSetLocator.Locate(selectedPath);
        if (current is null || !current.SequenceEqual(volumes, StringComparer.OrdinalIgnoreCase))
            throw new ProtocolInputException("RECORDING_FILE_SET_CHANGED", inputChanged: true);
    }

    private static decimal ExactSeconds(Devices.Session.OnlineCanFrame frame, OnlineAscV1TimestampCapability capability)
    {
        if (capability.Scope == CanDeviceTimestampScope.None ||
            frame.Direction == CanFrameDirection.Receive && !capability.ReceiveTimestampAvailable ||
            frame.Direction == CanFrameDirection.Transmit && !capability.SendConfirmationTimestampAvailable ||
            !capability.ReceiveTimestampAvailable && !capability.SendConfirmationTimestampAvailable)
            throw new ProtocolInputException("RECORDING_TIME_SOURCE_UNAVAILABLE");
        var modulus = capability.CounterModulus is { } supplied ? new BigInteger(supplied) : BigInteger.One << capability.CounterBitWidth;
        var raw = frame.DeviceTimestampRaw!.Value;
        var zero = frame.DeviceTimeZeroRaw!.Value;
        if (modulus < 2 || modulus > BigInteger.One << capability.CounterBitWidth ||
            raw >= modulus || zero >= modulus || capability.TickDurationNumerator == 0 || capability.TickDurationDenominator == 0)
            throw new ProtocolInputException("RECORDING_TIME_METADATA_INVALID");
        var counts = raw + frame.DeviceTimeWrapCount * modulus - zero;
        if (counts < 0) throw new ProtocolInputException("RECORDING_TIME_METADATA_INVALID");
        var numerator = counts * capability.TickDurationNumerator;
        var denominator = new BigInteger(capability.TickDurationDenominator);
        var whole = BigInteger.DivRem(numerator, denominator, out var remainder);
        decimal seconds;
        try { seconds = (decimal)whole + (decimal)remainder / (decimal)denominator; }
        catch (OverflowException exception)
        { throw new ProtocolInputException("RECORDING_TIME_RANGE_UNSUPPORTED", innerException: exception); }
        var bits = decimal.GetBits(seconds);
        // Compare exact significands, not an epsilon around a rounded boundary.
        var unscaled = (BigInteger)(uint)bits[0] | (BigInteger)(uint)bits[1] << 32 | (BigInteger)(uint)bits[2] << 64;
        var scale = (bits[3] >> 16) & 0xFF;
        if (unscaled * denominator != numerator * BigInteger.Pow(10, scale))
            throw new ProtocolInputException("RECORDING_TIME_PRECISION_UNSUPPORTED");
        var resolution = (double)capability.TickDurationNumerator / capability.TickDurationDenominator;
        if (frame.DeviceRelativeTimeSeconds != (double)numerator / capability.TickDurationDenominator ||
            frame.DeviceTimestampResolutionSeconds != resolution)
            throw new ProtocolInputException("RECORDING_TIME_METADATA_INCONSISTENT");
        return seconds;
    }
}
