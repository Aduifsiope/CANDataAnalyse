using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolIssueText
{
    public static string Description(string code)
    {
        var key = "Test.Error." + code;
        var text = ProtocolTestUi.Text(key);
        return text == key ? ProtocolTestUi.Text("Test.ConfigurationProblem") : text;
    }
    public static string Format(TestCaseIssue issue) => $"{issue.FieldPath}: {Description(issue.Code)} ({issue.Code})";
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
