using System.Globalization;
using System.IO;
using System.Xml.Linq;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolReportText
{
    private readonly IReadOnlyDictionary<string, string> strings;
    public AppLanguage Language { get; }
    public string CultureName => Language.ToCultureName();
    public ProtocolReportText(AppLanguage language)
    {
        if (!Enum.IsDefined(language)) throw new ArgumentOutOfRangeException(nameof(language));
        Language = language;
        using var stream = typeof(ProtocolReportText).Assembly.GetManifestResourceStream($"ReportStrings.Strings.{CultureName}.xml")
            ?? throw new InvalidDataException("REPORT_LANGUAGE_MISSING");
        strings = XDocument.Load(stream).Root!.Elements().Where(element => element.Name.LocalName == "String")
            .ToDictionary(element => element.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))!.Value,
                element => element.Value, StringComparer.Ordinal);
    }
    public string T(string key) => strings.TryGetValue(key, out var value) ? value : throw new InvalidDataException("REPORT_TEXT_MISSING: " + key);
    public string F(string key, params object?[] values) => string.Format(CultureInfo.InvariantCulture, T(key), values);
    public string Reason(string code) => strings.GetValueOrDefault("Test.Reason." + code, code);
    public string Value(object? value) => value switch
    {
        null => "--", decimal number => number.ToString("G29", CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture), DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
        bool boolean => T(boolean ? "Report.Yes" : "Report.No"), _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "--"
    };
    public string Condition(TestSignalCondition condition, ProtocolRunSummary summary, TestCaseDefinition definition)
    {
        string Operand(TestOperand? operand) => Resolve(operand, summary, definition) switch
        {
            { Number: { } number } => Value(number), { Enumeration: { } enumeration } => $"{enumeration.Name} ({enumeration.RawValue})", _ => "--"
        };
        var expected = condition.Comparison is TestComparison.Inside or TestComparison.Outside
            ? $"[{Operand(condition.Value)}, {Operand(condition.UpperValue)}]" : Operand(condition.Value);
        var result = $"{Signal(condition.Signal)} {T("Test.Compare." + condition.Comparison)} {expected} {condition.Signal?.Unit}".Trim();
        if (condition.Comparison is TestComparison.Equal or TestComparison.NotEqual && Resolve(condition.Tolerance, summary, definition)?.Number is > 0 and var tolerance)
            result += $" / {T("Test.Tolerance")}: {Value(tolerance)}";
        return result;
    }
    public static TestOperand? Resolve(TestOperand? operand, ProtocolRunSummary summary, TestCaseDefinition definition) => operand?.Parameter is { } name
        ? summary.Parameters.FirstOrDefault(parameter => parameter.Name == name)?.Value ?? definition.Parameters.FirstOrDefault(parameter => parameter.Name == name)?.DefaultValue : operand;
    public string Actual(ProtocolSampleEvidence? sample, TestSignalCondition condition, ProtocolRunSummary summary, TestCaseDefinition definition) =>
        Resolve(condition.Value, summary, definition)?.Enumeration is not null
            ? sample?.EnumRawValue is { } raw ? $"{sample.EnumName} ({raw})" : "--" : Value(sample?.NumericValue);
    public static string Signal(TestSignalReference? signal) => signal is null ? "--" : $"0x{signal.MessageId:X} / {signal.MessageName} / {signal.SignalName}";
    public static string Source(ProtocolEvidenceSource? source) => source is null ? "--" : source.Online is { } online
        ? $"{Path.GetFileName(source.FilePath)} / seq {online.SessionSequence} / {online.RecordingId} / CAN{online.ChannelIndex + 1} / Rx"
        : $"{Path.GetFileName(source.FilePath)} : {source.FirstLine}-{source.LastLine}" +
          (source.Recording is { } recording ? $" / part {recording.PartIndex} / seq {recording.SessionSequence} / {Path.GetFileName(recording.MetadataPath)}:{recording.MetadataLine}" : "");
    public static IReadOnlyList<(string Role, ProtocolSampleEvidence Sample)> Samples(ProtocolAssertionResult row)
    {
        var result = new List<(string, ProtocolSampleEvidence)>();
        if (row.Target is { } target) result.Add(("Test.Target", target));
        if (row.InitialTarget is { } initialTarget) result.Add(("Test.InitialTarget", initialTarget));
        if (row.InitialTrigger is { } initialTrigger) result.Add(("Test.InitialTrigger", initialTrigger));
        if (row.FinalTrigger is { } finalTrigger) result.Add(("Test.FinalTrigger", finalTrigger));
        if (row.TransitionBaseline is { } baseline) result.Add(("Test.TransitionBaseline", baseline));
        for (var i = 0; i < row.Preconditions.Count; i++) if (row.Preconditions[i] is { } condition) result.Add(("Test.Preconditions", condition));
        return result;
    }
    public static IEnumerable<(string Role, ProtocolEvidenceSource Source)> Sources(ProtocolAssertionResult row) =>
        new[] { ("Test.Trigger", row.TriggerSource), ("Test.Completion", row.CompletionSource), ("Test.EvidenceGap", row.EvidenceGapSource) }
            .Where(item => item.Item2 is not null).Select(item => (item.Item1, item.Item2!))
            .Concat(Samples(row).Select(item => (item.Role, item.Sample.Source)));
}
