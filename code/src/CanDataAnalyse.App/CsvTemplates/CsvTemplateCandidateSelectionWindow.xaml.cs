using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CanDataAnalyse.App.Workspace;

namespace CanDataAnalyse.App.CsvTemplates;

public partial class CsvTemplateCandidateSelectionWindow : Window
{
    public CsvTemplateCandidateSelectionWindow(
        IReadOnlyList<CsvTemplateCandidateResult> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        InitializeComponent();
        CandidateList.ItemsSource = candidates
            .Select(candidate => new CandidateRow(candidate))
            .ToArray();
    }

    public CsvTemplateCandidateResult? SelectedCandidate { get; private set; }

    private void CandidateList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) =>
        ConfirmButton.IsEnabled = CandidateList.SelectedItem is CandidateRow;

    private void CandidateList_MouseDoubleClick(
        object sender,
        MouseButtonEventArgs e)
    {
        if (ConfirmButton.IsEnabled)
        {
            ConfirmSelection();
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) =>
        ConfirmSelection();

    private void ConfirmSelection()
    {
        if (CandidateList.SelectedItem is not CandidateRow row)
        {
            return;
        }

        SelectedCandidate = row.Candidate;
        DialogResult = true;
    }

    private sealed record CandidateRow(CsvTemplateCandidateResult Candidate)
    {
        public string TemplateName => Candidate.TemplateName;

        public string FileName => Path.GetFileName(Candidate.TemplatePath);

        public string SuccessRateText =>
            Candidate.Match?.SuccessRate.ToString("P1") ?? "-";

        public string SampleRowsText =>
            Candidate.Match?.CandidateRows.ToString("N0") ?? "-";
    }
}
