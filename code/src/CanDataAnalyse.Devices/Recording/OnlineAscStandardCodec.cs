using System.Globalization;
using System.Text;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Recording;

public static class OnlineAscStandardCodec
{
    private const string BaseDeclaration = "base hex timestamps absolute";
    private const string InternalEventsDeclaration = "no internal events logged";
    private const string EndTriggerBlock = "End TriggerBlock";

    public static string MetadataPath(string ascPath) => ascPath + ".meta.jsonl";

    public static void WriteHeader(TextWriter writer, DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var date = recordedAt.LocalDateTime.ToString(
            "ddd MMM dd hh:mm:ss.fff tt yyyy", CultureInfo.InvariantCulture);
        writer.WriteLine("date " + date);
        writer.WriteLine(BaseDeclaration);
        writer.WriteLine(InternalEventsDeclaration);
        writer.WriteLine("Begin Triggerblock " + date);
    }

    public static void WriteFrame(
        TextWriter writer, OnlineCanFrame frame, OnlineAscStandardTimeline timeline)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(frame);
        if (OnlineAscV1Codec.HasStandardAscLine(frame))
            writer.WriteLine(OnlineAscV1Codec.FormatStandardAscLine(frame,
                timeline.Normalize(frame), alignColumns: true));
    }

    public static void WriteEnd(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteLine(EndTriggerBlock);
    }

    public static IEnumerable<OnlineCanFrame> ReadVolume(
        string ascPath,
        Action<OnlineAscV1Header>? headerObserved = null,
        Action<OnlineAscV1End>? endObserved = null)
    {
        foreach (var record in ReadRecords(ascPath, headerObserved, endObserved))
            yield return record.Frame;
    }

    public static IEnumerable<OnlineAscStandardRecord> ReadRecords(string ascPath,
        Action<OnlineAscV1Header>? headerObserved = null, Action<OnlineAscV1End>? endObserved = null)
    {
        using var ascReader = new StreamReader(ascPath, new UTF8Encoding(false, true));
        using var metadataReader = new StreamReader(MetadataPath(ascPath), new UTF8Encoding(false, true));
        foreach (var record in ReadRecords(ascReader, metadataReader, headerObserved, endObserved)) yield return record;
    }

    // Explicit prefix mode is used only with separately hash-verified, durable byte boundaries.
    public static IEnumerable<OnlineAscStandardRecord> ReadRecords(TextReader ascReader, TextReader metadataReader,
        Action<OnlineAscV1Header>? headerObserved = null, Action<OnlineAscV1End>? endObserved = null,
        bool allowUnsealed = false, bool allowIncompleteEnd = false)
    {
        var header = OnlineAscV1Codec.ReadHeader(metadataReader);
        headerObserved?.Invoke(header);
        ValidateHeader(ascReader);
        var timeline = new OnlineAscStandardTimeline(header.TimestampCapability);
        var ascLine = 4L;
        var metadataLine = 2L;
        string? metadataRecord = null;
        var ended = false;

        foreach (var frame in OnlineAscV1Codec.ReadMetadataFrames(metadataReader, header,
                     end => { ended = true; endObserved?.Invoke(end); },
                     observed => metadataRecord = observed, allowUnsealed, allowIncompleteEnd))
        {
            metadataLine++;
            string? line = null;
            long? frameLine = null;
            if (OnlineAscV1Codec.HasStandardAscLine(frame))
            {
                frameLine = ++ascLine;
                line = ascReader.ReadLine();
                var time = timeline.Normalize(frame);
                if (line != OnlineAscV1Codec.FormatStandardAscLine(frame, time, alignColumns: true) &&
                    line != OnlineAscV1Codec.FormatStandardAscLine(frame, time))
                    throw new InvalidDataException("ASC frame does not match its recording metadata.");
            }
            yield return new(frame, frameLine, line, metadataLine, metadataRecord!);
        }

        if (ended ? ascReader.ReadLine() != EndTriggerBlock || ascReader.ReadLine() is not null : ascReader.ReadLine() is not null)
            throw new InvalidDataException("ASC trigger block is missing or contains unexpected events.");
    }

    private static void ValidateHeader(TextReader reader)
    {
        var date = reader.ReadLine();
        if (date is null || !date.StartsWith("date ", StringComparison.Ordinal) ||
            reader.ReadLine() != BaseDeclaration ||
            reader.ReadLine() != InternalEventsDeclaration ||
            reader.ReadLine() != "Begin Triggerblock " + date[5..])
            throw new InvalidDataException("Invalid standard ASC header.");
    }
}

public sealed record OnlineAscStandardRecord(OnlineCanFrame Frame, long? AscLineNumber, string? AscRecord,
    long MetadataLineNumber, string MetadataRecord);

public sealed class OnlineAscStandardTimeline
{
    private readonly OnlineAscV1TimestampCapability _capability;
    private readonly decimal _counterModulus;
    private readonly Dictionary<(string Domain, long Epoch),
        (decimal Count, decimal Seconds, bool HasRaw)> _origins = new();

    public OnlineAscStandardTimeline(OnlineAscV1TimestampCapability capability)
    {
        _capability = capability ?? throw new ArgumentNullException(nameof(capability));
        _counterModulus = capability.CounterModulus is { } explicitModulus
            ? explicitModulus
            : CalculateModulus(capability.CounterBitWidth);
    }

    public string Normalize(OnlineCanFrame frame)
    {
        var seconds = frame.DeviceRelativeTimeSeconds ??
            throw new InvalidDataException("A standard ASC frame requires device time.");
        var domain = frame.DeviceTimeDomainId ?? $"channel:{frame.ChannelIndex}";
        var key = (domain, frame.DeviceTimeEpoch);
        try
        {
            var currentSeconds = (decimal)seconds;
            var currentCount = frame.DeviceTimestampRaw is { } raw
                ? raw + (decimal)frame.DeviceTimeWrapCount * _counterModulus
                : currentSeconds;
            if (!_origins.TryGetValue(key, out var origin))
            {
                _origins.Add(key, (currentCount, currentSeconds,
                    frame.DeviceTimestampRaw is not null));
                return "0";
            }

            var relative = frame.DeviceTimestampRaw is not null && origin.HasRaw &&
                _capability.TickDurationNumerator > 0 &&
                _capability.TickDurationDenominator > 0
                ? (currentCount - origin.Count) * _capability.TickDurationNumerator /
                  _capability.TickDurationDenominator
                : currentSeconds - origin.Seconds;
            if (relative < 0)
                throw new InvalidDataException("Device time moved before this ASC volume's first frame.");
            return relative.ToString(CultureInfo.InvariantCulture);
        }
        catch (OverflowException exception)
        {
            throw new InvalidDataException("Device timestamp is outside the standard ASC range.", exception);
        }
    }

    private static decimal CalculateModulus(int width)
    {
        if (width is < 1 or > 64) return 0;
        var modulus = 1m;
        for (var bit = 0; bit < width; bit++) modulus *= 2;
        return modulus;
    }
}
