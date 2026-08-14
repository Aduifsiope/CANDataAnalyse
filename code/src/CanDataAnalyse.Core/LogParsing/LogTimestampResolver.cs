using System.Globalization;
using System.Text;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.Core.LogParsing;

public sealed class LogTimestampResolver
{
    private const double MidnightRolloverThresholdSeconds = 12 * 60 * 60;
    private readonly CsvTimestampFormat? _csvFormat;
    private readonly double _fallbackBaseSeconds;
    private DateTime _timeOfDayDate;
    private double? _previousTimeOfDay;
    private double? _ascHeaderBaseSeconds;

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
        var lastRelative = template.TimestampFormat == CsvTimestampFormat.RelativeNumber
            ? LogTimestampTailScanner.FindLastCsvTimestamp(filePath, template, encoding)
            : null;
        return new LogTimestampResolver(
            template.TimestampFormat,
            localWriteTime,
            endSeconds - (lastRelative ?? 0));
    }

    public static LogTimestampResolver ForAsc(string filePath, Encoding encoding)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(encoding);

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
        var lastRelative = LogTimestampTailScanner.FindLastAscTimestamp(filePath, encoding);
        return new LogTimestampResolver(
            csvFormat: null,
            info.LastWriteTime,
            endSeconds - (lastRelative ?? 0));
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

    public double ResolveAsc(double relativeSeconds) =>
        (_ascHeaderBaseSeconds ?? _fallbackBaseSeconds) + relativeSeconds;

    public bool TrySetAscHeader(string line)
    {
        var text = line.Trim();
        if (!text.StartsWith("date ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        text = text[5..].Trim();
        var formats = new[]
        {
            "ddd MMM d hh:mm:ss tt yyyy",
            "ddd MMM dd hh:mm:ss tt yyyy"
        };
        if (!DateTime.TryParseExact(
                text,
                formats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out var value))
        {
            return false;
        }

        _ascHeaderBaseSeconds = ToUnixSeconds(ToLocalOffset(value));
        return true;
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
