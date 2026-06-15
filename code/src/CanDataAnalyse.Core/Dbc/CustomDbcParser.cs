using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public sealed partial class CustomDbcParser : IDbcParser
{
    public DbcParseResult ParseFile(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return new DbcParseResult(
                new CanDatabase(Array.Empty<CanMessageDefinition>()),
                new[] { new DbcParseDiagnostic(DbcDiagnosticSeverity.Error, "DBC_FILE_NOT_FOUND", $"DBC file was not found: {filePath}", null) });
        }

        try
        {
            var lines = ReadAllLinesWithFallback(filePath);
            return ParseLines(lines);
        }
        catch (Exception ex)
        {
            return new DbcParseResult(
                new CanDatabase(Array.Empty<CanMessageDefinition>()),
                new[] { new DbcParseDiagnostic(DbcDiagnosticSeverity.Error, "DBC_PARSE_FAILED", ex.Message, null) });
        }
    }

    private static DbcParseResult ParseLines(IReadOnlyList<string> lines)
    {
        var valueTables = new Dictionary<string, IReadOnlyList<CanValueDescription>>(StringComparer.Ordinal);
        var diagnostics = new List<DbcParseDiagnostic>();
        var messages = new List<MutableMessage>();
        MutableMessage? currentMessage = null;

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index].Trim();

            if (line.Length == 0)
            {
                continue;
            }

            var valueTableMatch = ValueTableRegex().Match(line);
            if (valueTableMatch.Success)
            {
                valueTables[valueTableMatch.Groups["name"].Value] = ParseValueDescriptions(valueTableMatch.Groups["body"].Value);
                continue;
            }

            var messageMatch = MessageRegex().Match(line);
            if (messageMatch.Success)
            {
                currentMessage = new MutableMessage(
                    ParseUnsigned(messageMatch.Groups["id"].Value),
                    messageMatch.Groups["name"].Value,
                    ParseInt(messageMatch.Groups["dlc"].Value),
                    messageMatch.Groups["transmitter"].Value);
                messages.Add(currentMessage);
                continue;
            }

            var signalMatch = SignalRegex().Match(line);
            if (signalMatch.Success && currentMessage is not null)
            {
                var multiplexMarker = signalMatch.Groups["multiplex"].Value;
                if (!string.IsNullOrWhiteSpace(multiplexMarker))
                {
                    diagnostics.Add(new DbcParseDiagnostic(
                        DbcDiagnosticSeverity.Warning,
                        "DBC_MULTIPLEXED_SIGNAL",
                        $"Multiplexed signal '{signalMatch.Groups["name"].Value}' is not decoded specially in milestone 2.",
                        index + 1));
                }

                currentMessage.Signals.Add(CreateSignal(signalMatch, valueTables));
            }
        }

        var database = new CanDatabase(messages.Select(x => x.ToDefinition()));
        return new DbcParseResult(database, diagnostics);
    }

    private static string[] ReadAllLinesWithFallback(string filePath)
    {
        var utf8 = File.ReadAllText(filePath, new UTF8Encoding(false, false));
        if (!utf8.Contains('\uFFFD'))
        {
            return SplitLines(utf8);
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(936).GetString(File.ReadAllBytes(filePath));
        return SplitLines(gbk);
    }

    private static string[] SplitLines(string content)
    {
        return content.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
    }

    private static CanSignalDefinition CreateSignal(Match signalMatch, IReadOnlyDictionary<string, IReadOnlyList<CanValueDescription>> valueTables)
    {
        var name = signalMatch.Groups["name"].Value;
        var byteOrder = signalMatch.Groups["byteOrder"].Value == "1" ? SignalByteOrder.Intel : SignalByteOrder.Motorola;
        var isSigned = signalMatch.Groups["sign"].Value == "-";
        var receivers = signalMatch.Groups["receivers"].Value
            .Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var valueDescriptions = valueTables.TryGetValue(name, out var table)
            ? table
            : Array.Empty<CanValueDescription>();

        return new CanSignalDefinition(
            Name: name,
            StartBit: ParseInt(signalMatch.Groups["startBit"].Value),
            Length: ParseInt(signalMatch.Groups["length"].Value),
            ByteOrder: byteOrder,
            IsSigned: isSigned,
            Factor: ParseDouble(signalMatch.Groups["factor"].Value),
            Offset: ParseDouble(signalMatch.Groups["offset"].Value),
            Minimum: ParseDouble(signalMatch.Groups["minimum"].Value),
            Maximum: ParseDouble(signalMatch.Groups["maximum"].Value),
            Unit: signalMatch.Groups["unit"].Value,
            Receivers: receivers,
            ValueDescriptions: valueDescriptions);
    }

    private static IReadOnlyList<CanValueDescription> ParseValueDescriptions(string body)
    {
        return ValueDescriptionRegex().Matches(body)
            .Select(match => new CanValueDescription(ParseLong(match.Groups["raw"].Value), match.Groups["text"].Value))
            .ToArray();
    }

    private static uint ParseUnsigned(string value)
    {
        return uint.Parse(value, CultureInfo.InvariantCulture);
    }

    private static long ParseLong(string value)
    {
        return long.Parse(value, CultureInfo.InvariantCulture);
    }

    private static int ParseInt(string value)
    {
        return int.Parse(value, CultureInfo.InvariantCulture);
    }

    private static double ParseDouble(string value)
    {
        return double.Parse(value, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^VAL_TABLE_\s+(?<name>\w+)\s+(?<body>.+)\s*;$")]
    private static partial Regex ValueTableRegex();

    [GeneratedRegex(@"(?<raw>-?\d+)\s+""(?<text>[^""]*)""")]
    private static partial Regex ValueDescriptionRegex();

    [GeneratedRegex(@"^BO_\s+(?<id>\d+)\s+(?<name>[^:]+):\s+(?<dlc>\d+)\s+(?<transmitter>\S+)")]
    private static partial Regex MessageRegex();

    [GeneratedRegex(@"^SG_\s+(?<name>\w+)(?:\s+(?<multiplex>M|m\d+M?|m\d+))?\s*:\s*(?<startBit>\d+)\|(?<length>\d+)@(?<byteOrder>[01])(?<sign>[+-])\s+\((?<factor>[-+]?\d+(?:\.\d+)?),(?<offset>[-+]?\d+(?:\.\d+)?)\)\s+\[(?<minimum>[-+]?\d+(?:\.\d+)?)\|(?<maximum>[-+]?\d+(?:\.\d+)?)\]\s+""(?<unit>[^""]*)""\s+(?<receivers>.*)$")]
    private static partial Regex SignalRegex();

    private sealed class MutableMessage
    {
        private const uint ExtendedFrameFlag = 0x80000000;
        private const uint CanIdMask = 0x1FFFFFFF;

        public MutableMessage(uint id, string name, int dlc, string transmitter)
        {
            Id = id;
            Name = name;
            Dlc = dlc;
            Transmitter = transmitter;
        }

        public uint Id { get; }

        public string Name { get; }

        public int Dlc { get; }

        public string Transmitter { get; }

        public List<CanSignalDefinition> Signals { get; } = new();

        public CanMessageDefinition ToDefinition()
        {
            if (Name == "VECTOR__INDEPENDENT_SIG_MSG")
            {
                return new CanMessageDefinition(
                    Id,
                    CanFrameFormat.Extended,
                    Name,
                    Dlc,
                    Transmitter,
                    Signals);
            }

            var isVectorExtended = (Id & ExtendedFrameFlag) != 0;
            var normalizedId = isVectorExtended ? Id & CanIdMask : Id;
            var format = isVectorExtended || normalizedId > 0x7FF
                ? CanFrameFormat.Extended
                : CanFrameFormat.Standard;
            return new CanMessageDefinition(
                normalizedId,
                format,
                Name,
                Dlc,
                Transmitter,
                Signals);
        }
    }
}
