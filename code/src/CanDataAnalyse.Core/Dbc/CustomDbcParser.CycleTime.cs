using System.Globalization;
using System.Text.RegularExpressions;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Dbc;

public sealed partial class CustomDbcParser
{
    private sealed class CycleTimeMetadata
    {
        private readonly List<CycleValue> assignments = [];
        private CycleValue? defaultValue;
        private bool hasDefinition;
        private bool validDefinition;
        private bool integer;
        private double minimum;
        private double maximum;

        public bool Read(string line, int number, ICollection<DbcParseDiagnostic> diagnostics)
        {
            var definition = CycleDefinitionRegex().Match(line);
            if (definition.Success)
            {
                hasDefinition = true;
                var parts = definition.Groups["body"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                integer = parts.Length > 0 && parts[0] == "INT";
                validDefinition = parts.Length == 3 && (integer || parts[0] == "FLOAT") &&
                    TryNumber(parts[1], out minimum) && TryNumber(parts[2], out maximum) &&
                    maximum >= minimum &&
                    (!integer || (Math.Truncate(minimum) == minimum && Math.Truncate(maximum) == maximum));
                if (!validDefinition)
                    Warn(diagnostics, "DBC_CYCLE_TIME_DEFINITION_INVALID", "Invalid GenMsgCycleTime attribute definition.", number);
                return true;
            }

            var value = CycleDefaultRegex().Match(line);
            if (value.Success)
            {
                defaultValue = new CycleValue(null, value.Groups["value"].Value.Trim(), number);
                return true;
            }

            var assignment = CycleAssignmentRegex().Match(line);
            if (!assignment.Success)
            {
                var malformedAssignment = CycleAssignmentPrefixRegex().Match(line);
                if (malformedAssignment.Success && uint.TryParse(malformedAssignment.Groups["id"].Value,
                        NumberStyles.None, CultureInfo.InvariantCulture, out var malformedId))
                {
                    assignments.Add(new CycleValue(malformedId, string.Empty, number));
                    return true;
                }
                if (CycleDefinitionPrefixRegex().IsMatch(line))
                {
                    hasDefinition = true;
                    validDefinition = false;
                    Warn(diagnostics, "DBC_CYCLE_TIME_DEFINITION_INVALID", "Malformed GenMsgCycleTime declaration.", number);
                    return true;
                }
                if (CycleDefaultPrefixRegex().IsMatch(line))
                {
                    defaultValue = new CycleValue(null, string.Empty, number);
                    return true;
                }
                return false;
            }
            if (uint.TryParse(assignment.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                assignments.Add(new CycleValue(id, assignment.Groups["value"].Value.Trim(), number));
            else
                Warn(diagnostics, "DBC_CYCLE_TIME_INVALID", "Invalid message ID in GenMsgCycleTime assignment.", number);
            return true;
        }

        public void Apply(IReadOnlyList<MutableMessage> messages, ICollection<DbcParseDiagnostic> diagnostics)
        {
            var knownIds = messages.Select(m => m.Id).ToHashSet();
            var values = new Dictionary<uint, CanMessageCycleTime?>();
            foreach (var assignment in assignments)
            {
                var resolved = Resolve(assignment, CanMessageCycleSource.MessageAssignment, diagnostics);
                values[assignment.Id!.Value] = resolved;
                if (!knownIds.Contains(assignment.Id.Value))
                    Warn(diagnostics, "DBC_CYCLE_TIME_TARGET_NOT_FOUND", "GenMsgCycleTime references an unknown message.", assignment.Line);
            }
            var resolvedDefault = defaultValue is null ? null :
                Resolve(defaultValue, CanMessageCycleSource.AttributeDefault, diagnostics);
            foreach (var message in messages)
                message.CycleTime = values.TryGetValue(message.Id, out var explicitValue) ? explicitValue : resolvedDefault;
        }

        private CanMessageCycleTime? Resolve(CycleValue value, CanMessageCycleSource source,
            ICollection<DbcParseDiagnostic> diagnostics)
        {
            if (!TryNumber(value.Text, out var milliseconds) || milliseconds < 0 || milliseconds > TimeSpan.MaxValue.TotalMilliseconds ||
                (hasDefinition && (!validDefinition || milliseconds < minimum || milliseconds > maximum ||
                    (integer && Math.Truncate(milliseconds) != milliseconds))))
            {
                Warn(diagnostics, "DBC_CYCLE_TIME_INVALID", "Invalid GenMsgCycleTime value; no valid cycle is available.", value.Line);
                return null;
            }
            return milliseconds == 0 ? null : new CanMessageCycleTime(milliseconds, source, value.Line);
        }

        private static bool TryNumber(string text, out double value) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

        private static void Warn(ICollection<DbcParseDiagnostic> diagnostics, string code, string text, int line) =>
            diagnostics.Add(new DbcParseDiagnostic(DbcDiagnosticSeverity.Warning, code, text, line));

        private sealed record CycleValue(uint? Id, string Text, int Line);
    }

    [GeneratedRegex(@"^BA_DEF_\s+BO_\s+""GenMsgCycleTime""\s+(?<body>.*?)\s*;$")]
    private static partial Regex CycleDefinitionRegex();

    [GeneratedRegex(@"^BA_DEF_DEF_\s+""GenMsgCycleTime""\s+(?<value>.*?)\s*;$")]
    private static partial Regex CycleDefaultRegex();

    [GeneratedRegex(@"^BA_\s+""GenMsgCycleTime""\s+BO_\s+(?<id>\S+)\s+(?<value>.*?)\s*;$")]
    private static partial Regex CycleAssignmentRegex();

    [GeneratedRegex(@"^BA_\s+""GenMsgCycleTime""\s+BO_\s+(?<id>\d+)(?=\s|;|$)")]
    private static partial Regex CycleAssignmentPrefixRegex();

    [GeneratedRegex(@"^BA_DEF_\s+BO_\s+""GenMsgCycleTime""(?=\s|;|$)")]
    private static partial Regex CycleDefinitionPrefixRegex();

    [GeneratedRegex(@"^BA_DEF_DEF_\s+""GenMsgCycleTime""(?=\s|;|$)")]
    private static partial Regex CycleDefaultPrefixRegex();
}
