using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Recording;

public sealed record OnlineAscV1TimestampCapability(
    bool ReceiveTimestampAvailable,
    bool SendConfirmationTimestampAvailable,
    ulong TickDurationNumerator,
    ulong TickDurationDenominator,
    int CounterBitWidth,
    ulong? CounterModulus,
    CanDeviceTimestampScope Scope,
    CanDeviceTimestampResetBehavior ResetBehavior)
{
    public static OnlineAscV1TimestampCapability From(CanDeviceTimestampCapability capability) =>
        new(capability.ReceiveTimestampAvailable, capability.SendConfirmationTimestampAvailable,
            capability.TickDurationNumerator, capability.TickDurationDenominator,
            capability.CounterBitWidth, capability.CounterModulus, capability.Scope,
            capability.ResetBehavior);
}

public enum OnlineRecordingOwnerKind
{
    Manual,
    ProtocolTest,
}

public sealed record OnlineAscV1Header(
    Guid RecordingId,
    Guid SessionId,
    string AdapterType,
    string DeviceInstanceId,
    int PartIndex,
    OnlineAscV1TimestampCapability TimestampCapability,
    OnlineRecordingOwnerKind OwnerKind = OnlineRecordingOwnerKind.Manual,
    Guid? OwnerTestRunId = null);

public sealed record OnlineAscV1End(
    long FrameCount,
    long LastSessionSequence,
    bool Complete,
    string? Diagnostic = null,
    bool Continues = false);

public static class OnlineAscV1Codec
{
    private const string HeaderPrefix = "// CANDataAnalyse:1 header ";
    private const string FramePrefix = "// CANDataAnalyse:1 frame ";
    private const string EndPrefix = "// CANDataAnalyse:1 end ";
    private const string HeaderOptions = "base hex timestamps absolute";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static void WriteHeader(TextWriter writer, OnlineAscV1Header header)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ValidateHeader(header);
        writer.WriteLine(HeaderPrefix + JsonSerializer.Serialize(header, JsonOptions));
        writer.WriteLine(HeaderOptions);
    }

    public static void WriteFrame(TextWriter writer, OnlineAscV1Header header, OnlineCanFrame frame)
    {
        WriteFrameMetadata(writer, header, frame);
        if (HasStandardAscLine(frame)) writer.WriteLine(FormatStandardAscLine(frame));
    }

    public static void WriteFrameMetadata(TextWriter writer, OnlineAscV1Header header, OnlineCanFrame frame)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(frame);
        ValidateHeader(header);
        if (frame.SessionId != header.SessionId ||
            frame.AdapterType != header.AdapterType ||
            frame.DeviceInstanceId != header.DeviceInstanceId ||
            frame.SessionSequence <= 0 ||
            frame.DeviceRelativeTimeSeconds is { } seconds && !double.IsFinite(seconds) ||
            frame.DeviceRelativeTimeSeconds is { } timestamp &&
            frame.Frame.TimestampSeconds != timestamp ||
            frame.DeviceRelativeTimeSeconds is null &&
            !double.IsNaN(frame.Frame.TimestampSeconds))
        {
            throw new InvalidDataException("Frame does not match the ASC recording header or has invalid time metadata.");
        }

        var row = OnlineAscV1Frame.From(frame);
        writer.WriteLine(FramePrefix + JsonSerializer.Serialize(row, JsonOptions));
    }

    public static void WriteEnd(TextWriter writer, OnlineAscV1End end)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (end.FrameCount < 0 || end.LastSessionSequence < 0 ||
            end.FrameCount == 0 && end.LastSessionSequence != 0 ||
            end.FrameCount > 0 && end.LastSessionSequence < end.FrameCount ||
            !end.Complete && string.IsNullOrWhiteSpace(end.Diagnostic))
        {
            throw new ArgumentException("Invalid ASC recording end marker.", nameof(end));
        }
        writer.WriteLine(EndPrefix + JsonSerializer.Serialize(end, JsonOptions));
    }

    public static OnlineAscV1Header ReadHeader(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var line = reader.ReadLine();
        if (line is null || !line.StartsWith(HeaderPrefix, StringComparison.Ordinal))
            throw new InvalidDataException("Missing or unsupported CANDataAnalyse ASC recording version.");

        var header = Deserialize<OnlineAscV1Header>(line[HeaderPrefix.Length..]);
        ValidateHeader(header);
        if (reader.ReadLine() != HeaderOptions)
            throw new InvalidDataException("Invalid CANDataAnalyse ASC base/timestamp declaration.");
        return header;
    }

    public static IEnumerable<OnlineCanFrame> ReadFrames(
        TextReader reader,
        OnlineAscV1Header header,
        Action<OnlineAscV1End>? endObserved = null) =>
        ReadFramesCore(reader, header, expectStandardLines: true, endObserved);

    public static IEnumerable<OnlineCanFrame> ReadMetadataFrames(
        TextReader reader,
        OnlineAscV1Header header,
        Action<OnlineAscV1End>? endObserved = null,
        Action<string>? frameRecordObserved = null, bool allowUnsealed = false, bool allowIncompleteEnd = false) =>
        ReadFramesCore(reader, header, expectStandardLines: false, endObserved, frameRecordObserved, allowUnsealed, allowIncompleteEnd);

    private static IEnumerable<OnlineCanFrame> ReadFramesCore(
        TextReader reader,
        OnlineAscV1Header header,
        bool expectStandardLines,
        Action<OnlineAscV1End>? endObserved,
        Action<string>? frameRecordObserved = null, bool allowUnsealed = false, bool allowIncompleteEnd = false)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ValidateHeader(header);
        var parser = new AscIncrementalLogLineParser();
        parser.ParseLine(HeaderOptions);
        long previousSequence = 0;
        long frameCount = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.StartsWith(EndPrefix, StringComparison.Ordinal))
            {
                var end = Deserialize<OnlineAscV1End>(line[EndPrefix.Length..]);
                if (end.FrameCount != frameCount ||
                    end.LastSessionSequence != previousSequence ||
                    reader.ReadLine() is not null || !end.Complete && !allowIncompleteEnd)
                {
                    throw new InvalidDataException(
                        end.Diagnostic ?? "ASC recording end marker reports incomplete or inconsistent data.");
                }
                endObserved?.Invoke(end);
                yield break;
            }
            if (!line.StartsWith(FramePrefix, StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected or unsupported ASC recording line.");

            var row = Deserialize<OnlineAscV1Frame>(line[FramePrefix.Length..]);
            OnlineCanFrame frame;
            try
            {
                frame = row.ToFrame(header);
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
            {
                throw new InvalidDataException("Invalid ASC recording frame metadata.", exception);
            }
            if (frame.SessionSequence <= previousSequence)
                throw new InvalidDataException("ASC recording frame sequence is not strictly increasing.");
            if (frameCount > 0 && frame.SessionSequence != previousSequence + 1)
                throw new InvalidDataException("ASC recording has a missing session sequence within this volume.");
            previousSequence = frame.SessionSequence;
            frameCount++;

            if (expectStandardLines && HasStandardAscLine(frame))
            {
                var standardLine = reader.ReadLine();
                if (standardLine is null || standardLine != FormatStandardAscLine(frame))
                    throw new InvalidDataException("ASC frame line does not match its lossless metadata.");
                var parsed = parser.ParseLine(standardLine);
                if (frame.Frame.Kind == CanFrameKind.Remote
                    ? parsed.Kind != IncrementalLogLineParseKind.RemoteFrame
                    : parsed.Kind != IncrementalLogLineParseKind.DataFrame)
                {
                    throw new InvalidDataException("ASC frame line is not accepted by the existing ASC parser.");
                }
            }

            frameRecordObserved?.Invoke(line);
            yield return frame;
        }

        if (!allowUnsealed) throw new InvalidDataException("ASC recording is missing its end marker.");
    }

    private static T Deserialize<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions) ??
                throw new InvalidDataException("Empty ASC recording metadata.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Malformed ASC recording metadata.", exception);
        }
    }

    private static void ValidateHeader(OnlineAscV1Header? header)
    {
        if (header is null || header.RecordingId == Guid.Empty || header.SessionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(header.AdapterType) ||
            string.IsNullOrWhiteSpace(header.DeviceInstanceId) || header.PartIndex < 1 ||
            header.TimestampCapability is null || !Enum.IsDefined(header.OwnerKind) ||
            (header.OwnerKind == OnlineRecordingOwnerKind.Manual
                ? header.OwnerTestRunId is not null
                : header.OwnerTestRunId is null || header.OwnerTestRunId == Guid.Empty))
        {
            throw new InvalidDataException("Invalid CANDataAnalyse ASC recording header.");
        }

        var capability = header.TimestampCapability;
        if (!Enum.IsDefined(capability.Scope) || !Enum.IsDefined(capability.ResetBehavior) ||
            capability.TickDurationDenominator == 0 ||
            (capability.ReceiveTimestampAvailable || capability.SendConfirmationTimestampAvailable) &&
            (capability.TickDurationNumerator == 0 || capability.CounterBitWidth is < 1 or > 64))
        {
            throw new InvalidDataException("Invalid ASC recording timestamp capability.");
        }
    }

    internal static bool HasStandardAscLine(OnlineCanFrame frame) =>
        frame.DeviceRelativeTimeSeconds is not null &&
        frame.Direction is CanFrameDirection.Receive or CanFrameDirection.Transmit;

    internal static string FormatStandardAscLine(OnlineCanFrame frame, string? ascSeconds = null, bool alignColumns = false)
    {
        var can = frame.Frame;
        var time = ascSeconds ?? frame.DeviceRelativeTimeSeconds!.Value
            .ToString("R", CultureInfo.InvariantCulture);
        var channel = (frame.ChannelIndex + 1).ToString(CultureInfo.InvariantCulture);
        var direction = frame.Direction == CanFrameDirection.Receive ? "Rx" : "Tx";
        var id = can.Id.ToString(can.Format == CanFrameFormat.Standard ? "X3" : "X8",
            CultureInfo.InvariantCulture) + (can.Format == CanFrameFormat.Extended ? "x" : "");
          if (alignColumns)
          {
              time = time.PadLeft(16);
              channel = channel.PadRight(3);
              id = id.PadRight(9);
          }
          if (can.Protocol == CanProtocolType.ClassicCan && can.Kind == CanFrameKind.Remote)
            return $"{time} {channel} {id} {direction} r {can.DlcCode}";

        var payload = string.Join(' ', can.Data.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
        if (can.Protocol == CanProtocolType.CanFd)
            return $"{time} CANFD {channel} {direction} {id} {(can.BitRateSwitch ? 1 : 0)} {(can.ErrorStateIndicator ? 1 : 0)} {can.DlcCode} {can.DataLength}" +
                (payload.Length == 0 ? "" : " " + payload);

        return $"{time} {channel} {id} {direction} d {can.DataLength}" +
            (payload.Length == 0 ? "" : " " + payload);
    }

    private sealed record OnlineAscV1Frame(
        long SessionSequence,
        long AdapterBatchSequence,
        int BatchIndex,
        int ChannelIndex,
        CanFrameDirection Direction,
        DateTimeOffset HostTimestamp,
        long HostMonotonicTicks,
        ulong? DeviceTimestampRaw,
        string? DeviceTimeDomainId,
        long DeviceTimeEpoch,
        double? DeviceRelativeTimeSeconds,
        double? DeviceTimestampResolutionSeconds,
        ulong? DeviceTimeZeroRaw,
        long DeviceTimeWrapCount,
        uint Id,
        CanFrameFormat Format,
        CanFrameKind Kind,
        CanProtocolType Protocol,
        int DlcCode,
        string DataHex,
        bool BitRateSwitch,
        bool ErrorStateIndicator)
    {
        public static OnlineAscV1Frame From(OnlineCanFrame frame) => new(
            frame.SessionSequence, frame.AdapterBatchSequence, frame.BatchIndex,
            frame.ChannelIndex, frame.Direction, frame.HostTimestamp, frame.HostMonotonicTicks,
            frame.DeviceTimestampRaw, frame.DeviceTimeDomainId, frame.DeviceTimeEpoch,
            frame.DeviceRelativeTimeSeconds, frame.DeviceTimestampResolutionSeconds,
            frame.DeviceTimeZeroRaw, frame.DeviceTimeWrapCount,
            frame.Frame.Id, frame.Frame.Format, frame.Frame.Kind, frame.Frame.Protocol,
            frame.Frame.DlcCode, Convert.ToHexString(frame.Frame.Data.ToArray()),
            frame.Frame.BitRateSwitch, frame.Frame.ErrorStateIndicator);

        public OnlineCanFrame ToFrame(OnlineAscV1Header header)
        {
            if (SessionSequence <= 0 || ChannelIndex < 0 || BatchIndex < 0 ||
                DeviceTimeEpoch < 0 || DeviceTimeWrapCount < 0 ||
                !Enum.IsDefined(Direction) || !Enum.IsDefined(Format) ||
                !Enum.IsDefined(Kind) || !Enum.IsDefined(Protocol) ||
                DeviceRelativeTimeSeconds is { } seconds && !double.IsFinite(seconds) ||
                DeviceTimestampResolutionSeconds is { } resolution &&
                (!double.IsFinite(resolution) || resolution <= 0))
            {
                throw new InvalidDataException("Invalid ASC recording frame identity or time metadata.");
            }

            var data = Convert.FromHexString(DataHex);
            var time = DeviceRelativeTimeSeconds ?? double.NaN;
            var coreFrame = (Protocol, Kind) switch
            {
                (CanProtocolType.ClassicCan, CanFrameKind.Remote) =>
                    CanFrame.CreateClassicRemoteFrame(time, Id, Format, DlcCode,
                        ChannelIndex, Direction),
                (CanProtocolType.ClassicCan, CanFrameKind.Data) =>
                    CanFrame.CreateClassicDataFrame(time, Id, Format, data,
                        ChannelIndex, Direction),
                (CanProtocolType.CanFd, CanFrameKind.Data) =>
                    CanFrame.CreateCanFdDataFrame(time, Id, Format, DlcCode, data,
                        ChannelIndex, Direction, BitRateSwitch, ErrorStateIndicator),
                _ => throw new InvalidDataException("Unsupported ASC recording frame protocol/kind."),
            };
            if (coreFrame.DlcCode != DlcCode ||
                coreFrame.BitRateSwitch != BitRateSwitch ||
                coreFrame.ErrorStateIndicator != ErrorStateIndicator ||
                coreFrame.DataLength != data.Length)
            {
                throw new InvalidDataException("ASC recording frame metadata is inconsistent.");
            }

            return new OnlineCanFrame(header.SessionId, header.AdapterType,
                header.DeviceInstanceId, ChannelIndex, Direction, HostTimestamp,
                HostMonotonicTicks, DeviceTimestampRaw, DeviceTimeDomainId,
                DeviceTimeEpoch, DeviceRelativeTimeSeconds,
                DeviceTimestampResolutionSeconds, AdapterBatchSequence, BatchIndex,
                SessionSequence, coreFrame, DeviceTimeZeroRaw, DeviceTimeWrapCount);
        }
    }
}
