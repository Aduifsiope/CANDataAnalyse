using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolIssueText
{
    public static string Description(string code)
    {
        if (code == "PARAMETER_DRAFT_NUMBER_INVALID") return "请输入有效数值。";
        var key = "Test.Error." + code;
        var text = ProtocolTestUi.Text(key);
        return text == key ? ProtocolTestUi.Text("Test.ConfigurationProblem") : text;
    }
    public static string Format(TestCaseIssue issue)
    {
        var text = issue.UnitMismatch is { } units
            ? ProtocolTestUi.Format("Test.Error.ParameterUnitDetails", units.ParameterName, DisplayUnit(units.ActualUnit),
                units.AlternativeUnit is { } alternative
                    ? ProtocolTestUi.Format("Test.Error.ParameterUnitEither", DisplayUnit(units.ExpectedUnit), DisplayUnit(alternative))
                    : DisplayUnit(units.ExpectedUnit))
            : Description(issue.Code);
        return $"{issue.FieldPath}: {text} ({issue.Code})";

        static string DisplayUnit(string unit) => string.IsNullOrWhiteSpace(unit) ? ProtocolTestUi.Text("Test.Error.ParameterUnitEmpty") : unit;
    }
    public static string Reason(string code)
    {
        var text = ReasonDescription(code);
        return text == code ? code : $"{text} ({code})";
    }
    public static string ReasonDescription(string code)
    {
        var text = ProtocolTestUi.Text("Test.Reason." + code);
        return text == "Test.Reason." + code ? code : text;
    }
}

internal sealed record ProtocolIssueRow(TestCaseIssue Issue)
{
    public override string ToString() => ProtocolIssueText.Format(Issue);
}
