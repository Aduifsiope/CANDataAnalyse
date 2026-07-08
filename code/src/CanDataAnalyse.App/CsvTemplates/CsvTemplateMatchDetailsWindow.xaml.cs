using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.CsvTemplates;

public partial class CsvTemplateMatchDetailsWindow : Window
{
    public CsvTemplateMatchDetailsWindow(
        IReadOnlyList<CsvTemplateCandidateResult> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        InitializeComponent();
        CandidateDetailsList.ItemsSource = candidates
            .Select(candidate => new CandidateDetailsRow(candidate))
            .ToArray();
        if (CandidateDetailsList.Items.Count > 0)
        {
            CandidateDetailsList.SelectedIndex = 0;
        }
    }

    private void CandidateDetailsList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        IssueDetailsList.ItemsSource =
            CandidateDetailsList.SelectedItem is CandidateDetailsRow row
                ? row.Candidate.Match?.Issues
                    .Select(issue => new IssueDetailsRow(issue))
                    .ToArray() ??
                  Array.Empty<IssueDetailsRow>()
                : Array.Empty<IssueDetailsRow>();
    }

    private sealed record CandidateDetailsRow(
        CsvTemplateCandidateResult Candidate)
    {
        public string TemplateName => Candidate.TemplateName;

        public string FileName => Path.GetFileName(Candidate.TemplatePath);

        public string StructureText =>
            CsvTemplateCandidateText.FormatStructure(Candidate);

        public string SuccessRateText =>
            Candidate.Match is null
                ? "-"
                : Candidate.Match.SuccessRate.ToString("P1");

        public string SampleRowsText =>
            Candidate.Match is null
                ? "-"
                : Candidate.Match.CandidateRows.ToString("N0");

        public string FailureReasonText =>
            CsvTemplateCandidateText.FormatFailure(Candidate);
    }

    private sealed record IssueDetailsRow(CsvTemplateMatchIssue Issue)
    {
        public string FieldNameText =>
            CsvTemplateCandidateText.FormatFieldName(Issue.FieldName);

        public string RawValueText =>
            string.IsNullOrWhiteSpace(Issue.RawValue) ? "-" : Issue.RawValue;

        public string CountText => Issue.Count.ToString("N0");

        public string DescriptionText =>
            CsvTemplateCandidateText.FormatIssueDescription(Issue);
    }
}
