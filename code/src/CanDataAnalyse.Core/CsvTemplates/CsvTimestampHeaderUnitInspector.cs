using System.Text;
using System.Text.RegularExpressions;

namespace CanDataAnalyse.Core.CsvTemplates;

public sealed record CsvTimestampHeaderUnitDetection(
    CsvTimeUnit Unit,
    string HeaderText);

public sealed class CsvTimestampUnitMismatchException : Exception
{
    public CsvTimestampUnitMismatchException(
        string headerText,
        CsvTimeUnit headerUnit,
        CsvTimeUnit templateUnit)
        : base(
            $"时间戳列表头“{headerText}”表示{UnitName(headerUnit)}，" +
            $"但模板选择了{UnitName(templateUnit)}。请修改时间单位。")
    {
        HeaderText = headerText;
        HeaderUnit = headerUnit;
        TemplateUnit = templateUnit;
    }

    public string HeaderText { get; }

    public CsvTimeUnit HeaderUnit { get; }

    public CsvTimeUnit TemplateUnit { get; }

    private static string UnitName(CsvTimeUnit unit) => unit switch
    {
        CsvTimeUnit.Milliseconds => "毫秒",
        CsvTimeUnit.Microseconds => "微秒",
        _ => "秒"
    };
}

public static partial class CsvTimestampHeaderUnitInspector
{
    public static CsvTimestampHeaderUnitDetection? Detect(
        IReadOnlyList<string> lines,
        CsvTemplate template)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(template);
        if (template.HeaderRowCount == 0 ||
            template.TimestampFormat is not
                (CsvTimestampFormat.RelativeNumber or CsvTimestampFormat.UnixTimestamp))
        {
            return null;
        }

        return Detect(
            lines,
            template.Delimiter[0],
            template.HeaderRowCount,
            template.Columns.Timestamp);
    }

    public static CsvTimestampHeaderUnitDetection? DetectFile(
        string filePath,
        char delimiter,
        int headerRowCount,
        int timestampColumn,
        Encoding encoding,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentOutOfRangeException.ThrowIfNegative(headerRowCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(timestampColumn, 1);
        ArgumentNullException.ThrowIfNull(encoding);
        if (headerRowCount == 0)
        {
            return null;
        }

        var lines = ReadHeaderLines(
            filePath,
            headerRowCount,
            encoding,
            cancellationToken);
        return Detect(lines, delimiter, headerRowCount, timestampColumn);
    }

    private static CsvTimestampHeaderUnitDetection? Detect(
        IReadOnlyList<string> lines,
        char delimiter,
        int headerRowCount,
        int timestampColumn)
    {
        foreach (var line in lines.Take(headerRowCount).Reverse())
        {
            if (!CsvRecordReader.TryParse(
                    line,
                    delimiter,
                    out var fields,
                    out _) ||
                timestampColumn > fields.Count)
            {
                continue;
            }

            var headerText = fields[timestampColumn - 1].Trim();
            if (TryDetectUnit(headerText, out var unit))
            {
                return new CsvTimestampHeaderUnitDetection(unit, headerText);
            }
        }

        return null;
    }

    public static CsvTimestampHeaderUnitDetection? DetectFile(
        string filePath,
        CsvTemplate template,
        Encoding encoding,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(encoding);
        if (template.HeaderRowCount == 0)
        {
            return null;
        }

        var lines = ReadHeaderLines(
            filePath,
            template.HeaderRowCount,
            encoding,
            cancellationToken);
        return Detect(lines, template);
    }

    private static IReadOnlyList<string> ReadHeaderLines(
        string filePath,
        int headerRowCount,
        Encoding encoding,
        CancellationToken cancellationToken)
    {
        var lines = new List<string>(headerRowCount);
        using var reader = CsvTemplateFileReader.Open(filePath, encoding);
        for (var index = 0; index < headerRowCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.ReadLine() is not { } line)
            {
                break;
            }

            lines.Add(line);
        }

        return lines;
    }

    public static CsvTimestampUnitMismatchException? FindMismatch(
        IReadOnlyList<string> lines,
        CsvTemplate template)
    {
        var detection = Detect(lines, template);
        return detection is not null && detection.Unit != template.TimeUnit
            ? new CsvTimestampUnitMismatchException(
                detection.HeaderText,
                detection.Unit,
                template.TimeUnit)
            : null;
    }

    public static void EnsureFileCompatible(
        string filePath,
        CsvTemplate template,
        Encoding encoding,
        CancellationToken cancellationToken = default)
    {
        var detection = DetectFile(
            filePath,
            template,
            encoding,
            cancellationToken);
        if (detection is not null && detection.Unit != template.TimeUnit)
        {
            throw new CsvTimestampUnitMismatchException(
                detection.HeaderText,
                detection.Unit,
                template.TimeUnit);
        }
    }

    private static bool TryDetectUnit(string headerText, out CsvTimeUnit unit)
    {
        var normalized = HeaderSeparatorRegex().Replace(
            headerText.Trim().ToLowerInvariant(),
            " ");
        if (headerText.Contains("微秒", StringComparison.Ordinal) ||
            MicrosecondsRegex().IsMatch(normalized))
        {
            unit = CsvTimeUnit.Microseconds;
            return true;
        }

        if (headerText.Contains("毫秒", StringComparison.Ordinal) ||
            MillisecondsRegex().IsMatch(normalized))
        {
            unit = CsvTimeUnit.Milliseconds;
            return true;
        }

        if (headerText.Contains('秒') || SecondsRegex().IsMatch(normalized))
        {
            unit = CsvTimeUnit.Seconds;
            return true;
        }

        unit = default;
        return false;
    }

    [GeneratedRegex(@"[\(\)\[\]\{\}_/\-]", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderSeparatorRegex();

    [GeneratedRegex(@"(?:\bus\b|\busec\b|\bmicroseconds?\b|[μµ]s)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MicrosecondsRegex();

    [GeneratedRegex(@"(?:\bms\b|\bmsec\b|\bmilliseconds?\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MillisecondsRegex();

    [GeneratedRegex(@"(?:\bs\b|\bsec\b|\bseconds?\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecondsRegex();
}
