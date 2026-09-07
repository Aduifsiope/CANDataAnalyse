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
        var signalValueDescriptions = new List<SignalValueDescriptions>();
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

            if (line == "BO_" || (line.StartsWith("BO_", StringComparison.Ordinal) &&
                line.Length > 3 && char.IsWhiteSpace(line[3])))
            {
                currentMessage = null;
                diagnostics.Add(new DbcParseDiagnostic(
                    DbcDiagnosticSeverity.Error, "DBC_MESSAGE_UNSUPPORTED",
                    "Invalid message declaration; message context was cleared.", index + 1));
                continue;
            }

            var signalMatch = SignalRegex().Match(line);
            if (signalMatch.Success)
            {
                if (currentMessage is null)
                {
                    diagnostics.Add(new DbcParseDiagnostic(
                        DbcDiagnosticSeverity.Error,
                        "DBC_SIGNAL_WITHOUT_MESSAGE",
                        $"Signal '{signalMatch.Groups["name"].Value}' is not inside a message definition.",
                        index + 1));
                    continue;
                }

                var multiplexMarker = signalMatch.Groups["multiplex"].Value;
                if (!string.IsNullOrWhiteSpace(multiplexMarker))
                {
                    diagnostics.Add(new DbcParseDiagnostic(
                        DbcDiagnosticSeverity.Warning,
                        "DBC_MULTIPLEXED_SIGNAL",
                        $"Multiplexed signal '{signalMatch.Groups["name"].Value}' is unsupported and was skipped.",
                        index + 1));
                    continue;
                }

                currentMessage.Signals.Add(CreateSignal(signalMatch, valueTables));
                continue;
            }

            if (line.Length > 3 &&
                line.StartsWith("SG_", StringComparison.Ordinal) &&
                char.IsWhiteSpace(line[3]))
            {
                diagnostics.Add(new DbcParseDiagnostic(
                    DbcDiagnosticSeverity.Error,
                    "DBC_SIGNAL_UNSUPPORTED",
                    "Signal declaration uses an unsupported or invalid format and was skipped.",
                    index + 1));
                continue;
            }

            var signalValueMatch = SignalValueRegex().Match(line);
            if (signalValueMatch.Success)
            {
                signalValueDescriptions.Add(new SignalValueDescriptions(
                    ParseUnsigned(signalValueMatch.Groups["id"].Value),
                    signalValueMatch.Groups["signal"].Value,
                    ParseValueDescriptions(signalValueMatch.Groups["body"].Value),
                    index + 1));
            }
        }

        foreach (var assignment in signalValueDescriptions)
        {
            var message = messages.FirstOrDefault(item => item.Id == assignment.MessageId);
            if (message is null ||
                !message.TrySetValueDescriptions(assignment.SignalName, assignment.Descriptions))
            {
                diagnostics.Add(new DbcParseDiagnostic(
                    DbcDiagnosticSeverity.Warning,
                    "DBC_VALUE_DESCRIPTION_TARGET_NOT_FOUND",
                    $"Value descriptions for signal '{assignment.SignalName}' could not be assigned.",
                    assignment.LineNumber));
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

    [GeneratedRegex(@"^VAL_\s+(?<id>\d+)\s+(?<signal>\w+)\s+(?<body>.+)\s*;$")]
    private static partial Regex SignalValueRegex();

    [GeneratedRegex(@"^SG_\s+(?<name>\w+)(?:\s+(?<multiplex>M|m\d+M?|m\d+))?\s*:\s*(?<startBit>\d+)\|(?<length>\d+)@(?<byteOrder>[01])(?<sign>[+-])\s+\((?<factor>[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?),(?<offset>[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?)\)\s+\[(?<minimum>[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?)\|(?<maximum>[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?)\]\s+""(?<unit>[^""]*)""\s+(?<receivers>.*)$")]
    private static partial Regex SignalRegex();

    private sealed record SignalValueDescriptions(
        uint MessageId,
        string SignalName,
        IReadOnlyList<CanValueDescription> Descriptions,
        int LineNumber);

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

        public bool TrySetValueDescriptions(
            string signalName,
            IReadOnlyList<CanValueDescription> descriptions)
        {
            var index = Signals.FindIndex(signal =>
                string.Equals(signal.Name, signalName, StringComparison.Ordinal));
            if (index < 0)
            {
                return false;
            }

            var signal = Signals[index];
            var replacementRawValues = descriptions
                .Select(description => description.RawValue)
                .ToHashSet();
            var mergedDescriptions = signal.ValueDescriptions
                .Where(description => !replacementRawValues.Contains(description.RawValue))
                .Concat(descriptions)
                .OrderBy(description => description.RawValue)
                .ToArray();
            Signals[index] = new CanSignalDefinition(
                signal.Name,
                signal.StartBit,
                signal.Length,
                signal.ByteOrder,
                signal.IsSigned,
                signal.Factor,
                signal.Offset,
                signal.Minimum,
                signal.Maximum,
                signal.Unit,
                signal.Receivers,
                mergedDescriptions);
            return true;
        }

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
