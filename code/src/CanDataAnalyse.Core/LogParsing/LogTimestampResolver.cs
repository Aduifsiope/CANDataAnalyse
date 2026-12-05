using System.Globalization;
using System.Text;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class LogTimestampResolver
{
    private const double MidnightRolloverThresholdSeconds = 12 * 60 * 60;
    private const double SecondsPerDay = 24 * 60 * 60;
    private const double SecondsOfDayDetectionMinimum = 6 * 60 * 60;
    private const double SecondsOfDayDetectionTolerance = 6 * 60 * 60;
    private static readonly string[] AscHeaderFormats =
    [
        "ddd MMM d hh:mm:ss tt yyyy",
        "ddd MMM d hh:mm:ss.FFFFFFF tt yyyy",
        "ddd MMM d HH:mm:ss yyyy",
        "ddd MMM d HH:mm:ss.FFFFFFF yyyy"
    ];
    private static readonly string[] AscHeaderWithoutWeekdayFormats =
    [
        "MMM d hh:mm:ss tt yyyy",
        "MMM d hh:mm:ss.FFFFFFF tt yyyy",
        "MMM d HH:mm:ss yyyy",
        "MMM d HH:mm:ss.FFFFFFF yyyy"
    ];
    private readonly CsvTimestampFormat? _csvFormat;
    private readonly double _fallbackBaseSeconds;
    private readonly AscAbsoluteTimestampNormalizer _ascTimestampNormalizer = new();
    private DateTime _timeOfDayDate;
    private double? _previousTimeOfDay;
    private double? _ascHeaderBaseSeconds;
    private DateTime? _ascHeaderLocalDateTime;
    private bool _ascUsesSecondsOfDay;

    private LogTimestampResolver(
        CsvTimestampFormat? csvFormat,
        DateTime localFileDate,
        double fallbackBaseSeconds)
    {
        _csvFormat = csvFormat;
        _timeOfDayDate = localFileDate.Date;
        _fallbackBaseSeconds = fallbackBaseSeconds;
    }

    public static LogTimestampResolver ForCsv(
        string filePath,
        CsvTemplate template,
        Encoding encoding)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(encoding);

        if (!File.Exists(filePath))
        {
            var now = DateTime.Now;
            return new LogTimestampResolver(
                template.TimestampFormat,
                now,
                ToUnixSeconds(new DateTimeOffset(now)));
        }

        var info = new FileInfo(filePath);
        var localWriteTime = info.LastWriteTime;
        var endSeconds = ToUnixSeconds(new DateTimeOffset(localWriteTime));
        var lastRelative = template.TimestampValueMode == CsvTimestampValueMode.Interval
            ? LogTimestampTailScanner.SumCsvRelativeIntervals(filePath, template, encoding)
            : template.TimestampFormat switch
        {
            CsvTimestampFormat.RelativeNumber =>
                LogTimestampTailScanner.FindLastCsvTimestamp(filePath, template, encoding),
            _ => null
        };
        return new LogTimestampResolver(
            template.TimestampFormat,
            localWriteTime,
            endSeconds - (lastRelative ?? 0));
    }

    public static LogTimestampResolver ForAsc(string filePath, Encoding encoding, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(encoding);

        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(filePath))
        {
            var now = DateTime.Now;
            return new LogTimestampResolver(
                csvFormat: null,
                now,
                ToUnixSeconds(new DateTimeOffset(now)));
        }

        var info = new FileInfo(filePath);
        var endSeconds = ToUnixSeconds(new DateTimeOffset(info.LastWriteTime));
        var resolver = new LogTimestampResolver(
            csvFormat: null,
            info.LastWriteTime,
            endSeconds);
        if (TrySetAscHeaderFromFile(filePath, encoding, resolver, cancellationToken))
        {
            return resolver;
        }

        var lastRelative = LogTimestampTailScanner.FindLastAscTimestamp(filePath, encoding, cancellationToken);
        return new LogTimestampResolver(
            csvFormat: null,
            info.LastWriteTime,
            endSeconds - (lastRelative ?? 0));
    }

    private static bool TrySetAscHeaderFromFile(
        string filePath,
        Encoding encoding,
        LogTimestampResolver resolver, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 4096,
            FileOptions.SequentialScan);
        using var reader = new StreamReader(
            stream,
            encoding,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 4096,
            leaveOpen: false);

        var hasHeader = false;
        var timestampsAreAbsolute = true;
        var sawStartOfMeasurement = false;
        var sawStandardEventDeclaration = false;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (resolver.TrySetAscHeader(line))
            {
                hasHeader = true;
                continue;
            }

            var trimmed = line.AsSpan().TrimStart();
            if (trimmed.StartsWith("base ", StringComparison.OrdinalIgnoreCase))
            {
                timestampsAreAbsolute = !trimmed.Contains(
                    "timestamps relative",
                    StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (trimmed.Contains(
                    "internal events logged",
                    StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith(
                    "Begin Triggerblock",
                    StringComparison.OrdinalIgnoreCase))
            {
                sawStandardEventDeclaration = true;
                continue;
            }

            var separator = trimmed.IndexOfAny(' ', '\t');
            var firstToken = separator < 0 ? trimmed : trimmed[..separator];
            if (double.TryParse(
                    firstToken,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var firstTimestamp) &&
                double.IsFinite(firstTimestamp))
            {
                sawStartOfMeasurement = trimmed.Contains(
                    "Start of measurement",
                    StringComparison.OrdinalIgnoreCase);
                if (hasHeader &&
                    timestampsAreAbsolute &&
                    !sawStartOfMeasurement &&
                    !sawStandardEventDeclaration)
                {
                    resolver.TryUseSecondsOfDayBase(firstTimestamp);
                }

                return hasHeader;
            }
        }

        return hasHeader;
    }

    private void TryUseSecondsOfDayBase(double firstTimestamp)
    {
        if (_ascHeaderLocalDateTime is null ||
            firstTimestamp < SecondsOfDayDetectionMinimum ||
            firstTimestamp >= SecondsPerDay)
        {
            return;
        }

        var headerSeconds = _ascHeaderLocalDateTime.Value.TimeOfDay.TotalSeconds;
        var directDistance = Math.Abs(firstTimestamp - headerSeconds);
        var circularDistance = Math.Min(
            directDistance,
            SecondsPerDay - directDistance);
        if (circularDistance > SecondsOfDayDetectionTolerance)
        {
            return;
        }

        var date = _ascHeaderLocalDateTime.Value.Date;
        if (firstTimestamp < headerSeconds && directDistance > SecondsPerDay / 2)
        {
            date = date.AddDays(1);
        }

        _ascUsesSecondsOfDay = true;
        _timeOfDayDate = date;
        _ascHeaderBaseSeconds = ToUnixSeconds(ToLocalOffset(date));
    }

    public double ResolveCsv(double parsedSeconds)
    {
        return _csvFormat switch
        {
            CsvTimestampFormat.UnixTimestamp or CsvTimestampFormat.DateTimeText => parsedSeconds,
            CsvTimestampFormat.RelativeNumber => _fallbackBaseSeconds + parsedSeconds,
            CsvTimestampFormat.TimeOfDayText or
                CsvTimestampFormat.TimeOfDayIgnoreTrailingSegment => ResolveTimeOfDay(parsedSeconds),
            _ => _fallbackBaseSeconds + parsedSeconds
        };
    }

    public long CorrectedAscTimestamps => _ascTimestampNormalizer.CorrectionCount;

    public double ResolveAsc(double seconds, bool timestampsAreRelative = false)
    {
        if (!timestampsAreRelative && _ascUsesSecondsOfDay)
            return ResolveTimeOfDay(seconds);
        return (_ascHeaderBaseSeconds ?? _fallbackBaseSeconds) +
            (timestampsAreRelative ? seconds : _ascTimestampNormalizer.Normalize(seconds));
    }

    public bool TrySetAscHeader(string line)
    {
        var text = line.Trim();
        if (!text.StartsWith("date ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        text = text[5..].Trim();
        if (!TryParseAscHeaderDate(text, out var value))
        {
            return false;
        }

        _ascHeaderLocalDateTime = value;
        if (!_ascUsesSecondsOfDay)
        {
            _ascHeaderBaseSeconds = ToUnixSeconds(ToLocalOffset(value));
        }

        return true;
    }

    private static bool TryParseAscHeaderDate(string text, out DateTime value)
    {
        if (DateTime.TryParseExact(
                text,
                AscHeaderFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out value))
        {
            return true;
        }

        var firstSeparator = text.IndexOf(' ');
        return firstSeparator > 0 &&
               DateTime.TryParseExact(
                   text[(firstSeparator + 1)..],
                   AscHeaderWithoutWeekdayFormats,
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.AllowWhiteSpaces,
                   out value);
    }

    public static double ToUnixSeconds(DateTimeOffset value) =>
        (value.ToUniversalTime() - DateTimeOffset.UnixEpoch).TotalSeconds;

    public static DateTimeOffset ToLocalOffset(DateTime value)
    {
        var unspecified = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, TimeZoneInfo.Local.GetUtcOffset(unspecified));
    }

    private double ResolveTimeOfDay(double seconds)
    {
        if (_previousTimeOfDay is not null &&
            _previousTimeOfDay.Value - seconds > MidnightRolloverThresholdSeconds)
        {
            _timeOfDayDate = _timeOfDayDate.AddDays(1);
        }

        _previousTimeOfDay = seconds;
        return ToUnixSeconds(ToLocalOffset(_timeOfDayDate.AddSeconds(seconds)));
    }
}
