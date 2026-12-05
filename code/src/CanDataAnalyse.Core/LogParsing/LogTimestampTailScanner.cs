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

    public static double? SumCsvRelativeIntervals(
        string filePath,
        CsvTemplate template,
        Encoding encoding)
    {
        using var reader = CsvTemplateFileReader.Open(filePath, encoding);
        for (var index = 0; index < template.HeaderRowCount; index++)
        {
            if (reader.ReadLine() is null)
            {
                return null;
            }
        }

        var total = 0d;
        var parsedAny = false;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var parsed = CsvFrameRowParser.Parse(line, template);
                total += parsed.TimestampSeconds;
                parsedAny = true;
            }
            catch (CsvRowParseException)
            {
            }
            catch (FormatException)
            {
            }
        }

        return parsedAny ? total : null;
    }

    public static double? FindLastAscTimestamp(string filePath, Encoding encoding, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parser = new AscIncrementalLogLineParser(emitFrames: false);
        var normalizer = new AscAbsoluteTimestampNormalizer();
        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 64 * 1024,
            FileOptions.SequentialScan);
        using var reader = new StreamReader(
            stream,
            encoding,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 64 * 1024,
            leaveOpen: false);

        double? lastTimestamp = null;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            parser.ParseLine(line);
            if (parser.LastParsedDataTimestampSeconds is not null)
            {
                var timestamp = parser.LastParsedDataTimestampSeconds.Value;
                lastTimestamp = parser.TimestampsAreRelative
                    ? timestamp
                    : normalizer.Normalize(timestamp);
            }
        }

        return lastTimestamp;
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
