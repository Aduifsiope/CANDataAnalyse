using System.Globalization;
using System.Text;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.LogParsing;

internal static class LogTimestampTailScanner
{
    private const int MaximumTailBytes = 4 * 1024 * 1024;

    public static double? FindLastCsvTimestamp(
        string filePath,
        CsvTemplate template,
        Encoding encoding)
    {
        foreach (var line in ReadTailLines(filePath, encoding))
        {
            try
            {
                var parsed = CsvFrameRowParser.Parse(line, template);
                if (parsed.Kind == CanFrameKind.Data)
                {
                    return parsed.TimestampSeconds;
                }
            }
            catch (CsvRowParseException)
            {
            }
            catch (FormatException)
            {
            }
        }

        return null;
    }

    public static double? FindLastAscTimestamp(string filePath, Encoding encoding)
    {
        foreach (var line in ReadTailLines(filePath, encoding))
        {
            if (new AscIncrementalLogLineParser().ParseLine(line).Frame is null)
            {
                continue;
            }

            var firstSeparator = line.AsSpan().IndexOfAny(' ', '\t');
            var token = firstSeparator < 0
                ? line.AsSpan().Trim()
                : line.AsSpan(0, firstSeparator).Trim();
            if (double.TryParse(
                    token,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var value) &&
                double.IsFinite(value))
            {
                return value;
            }
        }

        return null;
    }

    private static IEnumerable<string> ReadTailLines(string filePath, Encoding encoding)
    {
        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        var count = (int)Math.Min(stream.Length, MaximumTailBytes);
        stream.Position = stream.Length - count;
        var bytes = new byte[count];
        stream.ReadExactly(bytes);

        var tolerant = (Encoding)encoding.Clone();
        tolerant.DecoderFallback = DecoderFallback.ReplacementFallback;
        var text = tolerant.GetString(bytes);
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (var index = lines.Length - 1; index >= 0; index--)
        {
            if (!string.IsNullOrWhiteSpace(lines[index]))
            {
                yield return lines[index];
            }
        }
    }
}
