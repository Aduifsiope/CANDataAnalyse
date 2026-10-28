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
        IReadOnlyList<string>? vFrameFormatLabels = null;
        VFrameFormatDefault? vFrameFormatDefault = null;
        var vFrameFormatAssignments = new List<VFrameFormatAssignment>();
        var cycleTimeMetadata = new CycleTimeMetadata();
        MutableMessage? currentMessage = null;

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index].Trim();

            if (line.Length == 0)
            {
                continue;
            }

            if (cycleTimeMetadata.Read(line, index + 1, diagnostics))
                continue;

            var vFrameDefinitionMatch = VFrameFormatDefinitionRegex().Match(line);
            if (vFrameDefinitionMatch.Success)
            {
                vFrameFormatLabels = QuotedLabelRegex()
                    .Matches(vFrameDefinitionMatch.Groups["body"].Value)
                    .Select(match => match.Groups["label"].Value)
                    .ToArray();
                continue;
            }

            var vFrameDefaultMatch = VFrameFormatDefaultRegex().Match(line);
            if (vFrameDefaultMatch.Success)
            {
                vFrameFormatDefault = new VFrameFormatDefault(
                    vFrameDefaultMatch.Groups["label"].Success
                        ? vFrameDefaultMatch.Groups["label"].Value
                        : null,
                    vFrameDefaultMatch.Groups["index"].Success
                        ? ParseInt(vFrameDefaultMatch.Groups["index"].Value)
                        : null,
                    index + 1);
                continue;
            }

            var vFrameAssignmentMatch = VFrameFormatAssignmentRegex().Match(line);
            if (vFrameAssignmentMatch.Success)
            {
                vFrameFormatAssignments.Add(new VFrameFormatAssignment(
                    ParseUnsigned(vFrameAssignmentMatch.Groups["id"].Value),
                    ParseInt(vFrameAssignmentMatch.Groups["index"].Value),
                    index + 1));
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

                var signal = CreateSignal(signalMatch, valueTables);
                if (signal.Length is < 1 or > 64)
                {
                    diagnostics.Add(new DbcParseDiagnostic(
                        DbcDiagnosticSeverity.Warning,
                        "DBC_SIGNAL_LENGTH_UNSUPPORTED",
                        $"Signal '{signal.Name}' has unsupported length {signal.Length}; expected 1 to 64 bits. The signal was skipped.",
                        index + 1));
                    continue;
                }

                if (!currentMessage.IsIndependentSignalContainer &&
                    !IsSignalWithinPayload(signal, currentMessage.Dlc))
                {
                    diagnostics.Add(new DbcParseDiagnostic(
                        DbcDiagnosticSeverity.Warning,
                        "DBC_SIGNAL_OUT_OF_RANGE",
                        $"Signal '{signal.Name}' does not fit within the {currentMessage.Dlc}-byte payload of message '{currentMessage.Name}'. The signal was skipped.",
                        index + 1));
                    continue;
                }

                currentMessage.Signals.Add(signal);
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

        ApplyMessageProtocolRules(
            messages,
            vFrameFormatLabels,
            vFrameFormatDefault,
            vFrameFormatAssignments,
            diagnostics);

        cycleTimeMetadata.Apply(messages, diagnostics);

        var database = new CanDatabase(
            messages.Where(message => !message.IsExcluded).Select(message => message.ToDefinition()));
        return new DbcParseResult(database, diagnostics);
    }

    private static void ApplyMessageProtocolRules(
        IReadOnlyList<MutableMessage> messages,
        IReadOnlyList<string>? labels,
        VFrameFormatDefault? defaultValue,
        IReadOnlyList<VFrameFormatAssignment> assignments,
        ICollection<DbcParseDiagnostic> diagnostics)
    {
        var assignmentsByMessage = assignments
            .GroupBy(assignment => assignment.RawMessageId)
            .ToDictionary(group => group.Key, group => group.Last());
        var knownMessageIds = messages.Select(message => message.Id).ToHashSet();
        foreach (var assignment in assignments.Where(assignment =>
                     !knownMessageIds.Contains(assignment.RawMessageId)))
        {
            diagnostics.Add(new DbcParseDiagnostic(
                DbcDiagnosticSeverity.Warning,
                "DBC_VFRAMEFORMAT_TARGET_NOT_FOUND",
                $"VFrameFormat assignment references unknown message ID {assignment.RawMessageId}.",
                assignment.LineNumber));
        }

        foreach (var message in messages)
        {
            if (message.Dlc is < 0 or > 64)
            {
                message.IsExcluded = true;
                diagnostics.Add(new DbcParseDiagnostic(
                    DbcDiagnosticSeverity.Warning,
                    "DBC_MESSAGE_LENGTH_UNSUPPORTED",
                    $"Message '{message.Name}' has unsupported data length {message.Dlc}; expected 0 to 64 bytes.",
                    null));
                continue;
            }

            string? label = null;
            var source = CanMessageProtocolRuleSource.UnspecifiedCompatibility;
            var lineNumber = (int?)null;
            if (assignmentsByMessage.TryGetValue(message.Id, out var assignment))
            {
                lineNumber = assignment.LineNumber;
                source = CanMessageProtocolRuleSource.VFrameFormatAssignment;
                label = ResolveVFrameFormatLabel(labels, assignment.EnumIndex);
            }
            else if (defaultValue is not null)
            {
                lineNumber = defaultValue.LineNumber;
                source = CanMessageProtocolRuleSource.VFrameFormatDefault;
                label = defaultValue.Label ??
                    ResolveVFrameFormatLabel(labels, defaultValue.EnumIndex);
            }

            if (label is null)
            {
                if (lineNumber is not null)
                {
                    ExcludeForInvalidVFrameFormat(message, lineNumber, diagnostics);
                    continue;
                }

                message.ProtocolRule = CanMessageProtocolRule.InferFromPayloadLength(message.Dlc);
                continue;
            }

            if (!TryParseVFrameFormat(label, out var protocol, out var declaredFormat) ||
                declaredFormat != message.GetFrameFormat() ||
                (protocol == CanProtocolType.ClassicCan && message.Dlc > 8))
            {
                ExcludeForInvalidVFrameFormat(message, lineNumber, diagnostics);
                continue;
            }

            message.ProtocolRule = new CanMessageProtocolRule(protocol, source);
        }
    }

    private static string? ResolveVFrameFormatLabel(
        IReadOnlyList<string>? labels,
        int? enumIndex)
    {
        if (labels is null || enumIndex is null ||
            enumIndex.Value < 0 || enumIndex.Value >= labels.Count)
        {
            return null;
        }

        return labels[enumIndex.Value];
    }

    private static bool TryParseVFrameFormat(
        string label,
        out CanProtocolType protocol,
        out CanFrameFormat format)
    {
        switch (label.Trim())
        {
            case "StandardCAN":
                protocol = CanProtocolType.ClassicCan;
                format = CanFrameFormat.Standard;
                return true;
            case "ExtendedCAN":
                protocol = CanProtocolType.ClassicCan;
                format = CanFrameFormat.Extended;
                return true;
            case "StandardCAN_FD":
                protocol = CanProtocolType.CanFd;
                format = CanFrameFormat.Standard;
                return true;
            case "ExtendedCAN_FD":
                protocol = CanProtocolType.CanFd;
                format = CanFrameFormat.Extended;
                return true;
            default:
                protocol = default;
                format = default;
                return false;
        }
    }

    private static void ExcludeForInvalidVFrameFormat(
        MutableMessage message,
        int? lineNumber,
        ICollection<DbcParseDiagnostic> diagnostics)
    {
        message.IsExcluded = true;
        diagnostics.Add(new DbcParseDiagnostic(
            DbcDiagnosticSeverity.Warning,
            "DBC_VFRAMEFORMAT_INVALID",
            $"Message '{message.Name}' has an invalid or conflicting VFrameFormat declaration and was skipped.",
            lineNumber));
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

    private static bool IsSignalWithinPayload(
        CanSignalDefinition signal,
        int payloadLengthBytes)
    {
        if (payloadLengthBytes is < 0 or > 64 ||
            signal.StartBit < 0 ||
            signal.Length is < 1 or > 64)
        {
            return false;
        }

        var payloadBitCount = payloadLengthBytes * 8;
        if (signal.ByteOrder == SignalByteOrder.Intel)
        {
            return (long)signal.StartBit + signal.Length <= payloadBitCount;
        }

        var sourceBit = signal.StartBit;
        for (var bit = 0; bit < signal.Length; bit++)
        {
            if (sourceBit < 0 || sourceBit >= payloadBitCount)
            {
                return false;
            }

            var sourceBitIndex = sourceBit % 8;
            sourceBit = sourceBitIndex == 0 ? sourceBit + 15 : sourceBit - 1;
        }

        return true;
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

    [GeneratedRegex(@"^BA_DEF_\s+BO_\s+""VFrameFormat""\s+ENUM\s+(?<body>.+);$")]
    private static partial Regex VFrameFormatDefinitionRegex();

    [GeneratedRegex(@"^BA_DEF_DEF_\s+""VFrameFormat""\s+(?:""(?<label>[^""]+)""|(?<index>-?\d+))\s*;$")]
    private static partial Regex VFrameFormatDefaultRegex();

    [GeneratedRegex(@"^BA_\s+""VFrameFormat""\s+BO_\s+(?<id>\d+)\s+(?<index>-?\d+)\s*;$")]
    private static partial Regex VFrameFormatAssignmentRegex();

    [GeneratedRegex(@"""(?<label>[^""]*)""")]
    private static partial Regex QuotedLabelRegex();

    private sealed record SignalValueDescriptions(
        uint MessageId,
        string SignalName,
        IReadOnlyList<CanValueDescription> Descriptions,
        int LineNumber);

    private sealed record VFrameFormatAssignment(
        uint RawMessageId,
        int EnumIndex,
        int LineNumber);

    private sealed record VFrameFormatDefault(
        string? Label,
        int? EnumIndex,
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

        public CanMessageProtocolRule ProtocolRule { get; set; } = null!;

        public CanMessageCycleTime? CycleTime { get; set; }

        public bool IsExcluded { get; set; }

        public bool IsIndependentSignalContainer =>
            Name == "VECTOR__INDEPENDENT_SIG_MSG";

        public CanFrameFormat GetFrameFormat()
        {
            if (IsIndependentSignalContainer)
            {
                return CanFrameFormat.Extended;
            }

            var normalizedId = (Id & ExtendedFrameFlag) != 0
                ? Id & CanIdMask
                : Id;
            return (Id & ExtendedFrameFlag) != 0 || normalizedId > 0x7FF
                ? CanFrameFormat.Extended
                : CanFrameFormat.Standard;
        }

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
            if (IsIndependentSignalContainer)
            {
                return new CanMessageDefinition(
                    Id,
                    CanFrameFormat.Extended,
                    Name,
                    Dlc,
                    Transmitter,
                    Signals,
                    CycleTime: CycleTime);
            }

            var isVectorExtended = (Id & ExtendedFrameFlag) != 0;
            var normalizedId = isVectorExtended ? Id & CanIdMask : Id;
            var format = GetFrameFormat();
            return new CanMessageDefinition(
                normalizedId,
                format,
                Name,
                Dlc,
                Transmitter,
                Signals,
                ProtocolRule,
                CycleTime);
        }
    }
}
