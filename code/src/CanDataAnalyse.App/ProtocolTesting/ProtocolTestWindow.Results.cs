using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class ProtocolTestWindow
{
    private const int PageSize = 100;
    private long pageOffset, pageCount, pageTotal;
    private readonly List<long> pageOffsets = [0];
    private int pageIndex;
    private bool pageLoading;
    private CancellationTokenSource? pageCancellation;
    internal IReadOnlyList<ProtocolAssertionResult> DisplayedAssertions { get; private set; } = [];

    private async Task RefreshResultsAsync()
    {
        loading = true;
        var reader = Workspace.Results;
        ResultRuleBox.ItemsSource = new[] { new ResultRuleChoice(null, ProtocolTestUi.Text("Test.AllRules")) }.Concat(
            reader?.Definition.Rules.Where(r => r.Enabled).Select(r => new ResultRuleChoice(r.Id, r.Name)) ?? []).ToArray();
        ResultRuleBox.SelectedIndex = 0;
        ResultKindBox.ItemsSource = new[] { new ResultKindChoice(0), new ResultKindChoice(1) }; ResultKindBox.SelectedIndex = 0;
        RefreshStateChoices();
        ResetPageOffsets(); loading = false;
        RefreshResultLabels(); await RefreshPageAsync();
        RunProgressBar.IsIndeterminate = false;
        RunProgressBar.Value = (reader?.Summary ?? Workspace.LastRun?.Summary)?.EndReason == ProtocolRunEndReason.Completed ? 100 : 0;
    }
    private void RefreshResultLabels()
    {
        var reader = Workspace.Results;
        var summary = reader?.Summary ?? Workspace.LastRun?.Summary;
        RunVerdictText.Text = summary is null ? string.Empty : ProtocolTestUi.Format("Test.OverallVerdict", ProtocolTestUi.Text("Test.RunVerdict." + summary.Verdict));
        RunVerdictText.Foreground = SummaryBrush(summary?.Verdict);
        RunVerdictText.Visibility = summary is null ? Visibility.Collapsed : Visibility.Visible;
        RunVerdictBanner.Background = summary?.Verdict == ProtocolRunVerdict.Fail ? new SolidColorBrush(Color.FromRgb(255, 241, 241)) : Brushes.White;
        ResultSummaryText.Foreground = Brushes.Black;
        if (reader is null)
        {
            ResetPageOffsets();
            ResultSummaryText.Text = ProtocolTestUi.Text(Workspace.ResultsLoadCanceled ? "Test.ResultLoadingCanceled" : "Test.NoResults");
            ResultSummaryText.ToolTip = Workspace.ResultsLoadCanceled ? Workspace.LastRun?.DirectoryPath : null;
            if (Workspace.ResultsLoadCanceled) ProgressText.Text = ResultSummaryText.Text;
            return;
        }
        ResultSummaryText.ToolTip = null;
        PageText.Text = ProtocolTestUi.Format("Test.PageRange", pageCount == 0 ? 0 : pageOffset + 1, pageOffset + pageCount, pageTotal);
        ResultSummaryText.Text = summary is null ? ProtocolTestUi.Text("Test.Unfinalized") :
            ProtocolTestUi.Format("Test.ResultDetails", ProtocolTestUi.Text("Test.End." + summary.EndReason), summary.RunId);
        if (!reader.IsFinalized && summary is not null) ResultSummaryText.Text += "\n" + ProtocolTestUi.Text("Test.Unfinalized");
        if (summary?.InputIssues.Count > 0)
            ResultSummaryText.Text += "\n" + string.Join("; ", summary.InputIssues.Select(i => i.Code));
        ResultSummaryText.Foreground = !reader.IsFinalized ? System.Windows.Media.Brushes.Firebrick : System.Windows.Media.Brushes.Black;
        SummaryGrid.ItemsSource = summary?.Rules.Select(r => new SummaryRow(
            reader.Definition.Rules.FirstOrDefault(d => d.Id == r.RuleId)?.Name ?? r.RuleId.ToString(), r)).ToArray();
    }
    private async Task RefreshPageAsync(long? requestedOffset = null, int? requestedIndex = null)
    {
        pageCancellation?.Cancel(); pageCancellation?.Dispose();
        var cancellation = new CancellationTokenSource(); pageCancellation = cancellation;
        var reader = Workspace.Results;
        pageLoading = reader is not null;
        if (reader is null) { ResetPageOffsets(); return; }
        var ruleId = (ResultRuleBox.SelectedItem as ResultRuleChoice)?.Id;
        var offset = requestedOffset ?? pageOffset; var kind = ResultKindBox.SelectedIndex;
        var outcome = (ResultStateBox.SelectedItem as ResultStateChoice)?.Code;
        PreviousPageButton.IsEnabled = NextPageButton.IsEnabled = false;
        try
        {
            IReadOnlyList<InstanceRow> rows;
            IReadOnlyList<ProtocolAssertionResult> assertions = [];
            long total;
            if (kind == 1)
            {
                var page = await reader.ReadAuditsPageAsync(offset, PageSize, ruleId, cancellation.Token,
                    outcome is null ? null : (ProtocolTriggerAuditKind)outcome);
                rows = page.Entries.Select(r => new InstanceRow(null, r, RuleName(r.RuleId))).ToArray(); total = page.TotalCount;
            }
            else
            {
                var page = await reader.ReadAssertionsPageAsync(offset, PageSize, ruleId, cancellation.Token,
                    outcome is null ? null : (ProtocolAssertionVerdict)outcome);
                assertions = page.Entries;
                rows = page.Entries.Select(r => new InstanceRow(r, null, RuleName(r.RuleId))).ToArray(); total = page.TotalCount;
            }
            if (cancellation.IsCancellationRequested || IsClosed || !ReferenceEquals(Workspace.Results, reader)) return;
            pageOffset = offset;
            if (requestedIndex is { } index)
            {
                if (index == pageOffsets.Count) pageOffsets.Add(offset);
                pageIndex = index;
            }
            DisplayedAssertions = assertions; pageTotal = total;
            pageCount = rows.Count; InstanceGrid.ItemsSource = rows; InstanceGrid.SelectedIndex = rows.Count == 0 ? -1 : 0;
            PreviousPageButton.IsEnabled = pageIndex > 0;
            NextPageButton.IsEnabled = offset + pageCount < pageTotal;
            PageText.Text = ProtocolTestUi.Format("Test.PageRange", pageCount == 0 ? 0 : offset + 1, offset + pageCount, pageTotal);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) { if (!IsClosed) ProgressText.Text = ProtocolTestUi.Format("Test.CommandFailed", exception.Message); }
        finally { if (ReferenceEquals(pageCancellation, cancellation)) { pageLoading = false; if (!IsClosed) UpdateAvailability(); } }
        string RuleName(Guid id) => reader.Definition.Rules.FirstOrDefault(rule => rule.Id == id)?.Name ?? id.ToString();
    }
    private async void ResultFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        if (ReferenceEquals(sender, ResultKindBox))
        { loading = true; RefreshStateChoices(); loading = false; }
        ResetPageOffsets(); await RefreshPageAsync();
    }
    private void SummarySelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || busy || Workspace.IsBusy || SummaryGrid.SelectedItem is not SummaryRow row) return;
        var choice = ResultRuleBox.Items.OfType<ResultRuleChoice>().FirstOrDefault(item => item.Id == row.Summary.RuleId);
        if (choice is not null) ResultRuleBox.SelectedItem = choice;
    }
    private void RefreshStateChoices()
    {
        var states = ResultKindBox.SelectedIndex == 1
            ? Enum.GetValues<ProtocolTriggerAuditKind>().Select(v => new ResultStateChoice((int)v, "Test.AuditKind." + v))
            : Enum.GetValues<ProtocolAssertionVerdict>().Select(v => new ResultStateChoice((int)v, "Test.InstanceVerdict." + v));
        ResultStateBox.ItemsSource = new[] { new ResultStateChoice(null, "Test.AllStates") }.Concat(states).ToArray();
        ResultStateBox.SelectedIndex = 0;
    }
    private async void PreviousPage_Click(object sender, RoutedEventArgs e)
    { if (PreviousPageButton.IsEnabled && pageIndex > 0) await RefreshPageAsync(pageOffsets[pageIndex - 1], pageIndex - 1); }
    private async void NextPage_Click(object sender, RoutedEventArgs e)
    {
        if (!NextPageButton.IsEnabled || pageCount == 0) return;
        var next = pageIndex + 1;
        await RefreshPageAsync(next < pageOffsets.Count ? pageOffsets[next] : pageOffset + pageCount, next);
    }
    private void ResetPageOffsets()
    {
        pageOffset = pageCount = pageTotal = 0; pageIndex = 0; pageOffsets.Clear(); pageOffsets.Add(0);
        PageText.Text = string.Empty; PreviousPageButton.IsEnabled = NextPageButton.IsEnabled = false;
    }

    private void InstanceSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        RefreshEvidence();
    }
    private async void ViewSource_Click(object sender, RoutedEventArgs e)
    {
        if (SourceBox.SelectedItem is not SourceChoice choice) return;
        var window = new Window { Owner = this, Width = 950, Height = 600, MinWidth = 600, MinHeight = 350, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        window.SetResourceReference(TitleProperty, "Test.ViewSource"); ProtocolTestUi.AttachFallback(window);
        var text = new TextBox { IsReadOnly = true, FontFamily = new("Consolas"), FontSize = TextPresentation.BodySize,
            FontWeight = FontWeights.Normal, Foreground = TextPresentation.BodyBrush,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(10) };
        var status = new TextBlock { Text = ProtocolTestUi.Text("Test.SourceLoading"), Margin = new(10), TextWrapping = TextWrapping.Wrap };
        var body = new DockPanel(); DockPanel.SetDock(status, Dock.Top); body.Children.Add(status); body.Children.Add(text); window.Content = body;
        var cancellation = new CancellationTokenSource(); var closed = false; var loadFinished = false;
        window.Closed += (_, _) => { closed = true; cancellation.Cancel(); if (loadFinished) cancellation.Dispose(); }; window.Show();
        try
        {
            var expected = (Workspace.Results?.Summary ?? Workspace.LastRun?.Summary)?.InputFiles.FirstOrDefault(f =>
                string.Equals(f.FilePath, choice.Source.FilePath, StringComparison.OrdinalIgnoreCase))?.ContentHash;
            var excerpt = await ProtocolSourceExcerpt.LoadAsync(choice.Source, expected, cancellation.Token);
            if (closed) return;
            text.Text = excerpt.Text;
            status.Text = System.IO.Path.GetFileName(choice.Source.FilePath) + "\n" + ProtocolTestUi.Text(excerpt.HashMatches switch
                { true => "Test.SourceVerified", false => "Test.SourceChanged", null => "Test.SourceUnverified" });
            status.ToolTip = choice.Source.FilePath;
            if (excerpt.Truncated) status.Text += "\n" + ProtocolTestUi.Text("Test.SourceTruncated");
            if (excerpt.HashMatches != true) status.Foreground = System.Windows.Media.Brushes.Firebrick;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) { if (!closed) status.Text = ProtocolTestUi.Format("Test.CommandFailed", exception.Message); }
        finally { loadFinished = true; if (closed) cancellation.Dispose(); }
    }
    private sealed record ResultRuleChoice(Guid? Id, string Name) { public override string ToString() => Id is null ? ProtocolTestUi.Text("Test.AllRules") : Name; }
    private sealed record ResultKindChoice(int Kind) { public override string ToString() => ProtocolTestUi.Text(Kind == 0 ? "Test.Instances" : "Test.TriggerAudits"); }
    private sealed record ResultStateChoice(int? Code, string Key) { public override string ToString() => ProtocolTestUi.Text(Key); }
    private sealed record SummaryRow(string Name, ProtocolRuleRunSummary Summary)
    {
        public string Verdict => ProtocolTestUi.Text("Test.RuleVerdict." + Summary.Verdict);
        public Brush VerdictBrush => Summary.Verdict == ProtocolRuleVerdict.Fail ? Brushes.Firebrick :
            Summary.Verdict == ProtocolRuleVerdict.Pass ? Brushes.DarkGreen : Brushes.DarkGoldenrod;
    }
    private sealed record SourceChoice(string Name, ProtocolEvidenceSource Source)
    { public override string ToString() => $"{Name} : {ProtocolResultExplanation.SourceLabel(Source)}"; }
    private static Brush SummaryBrush(ProtocolRunVerdict? verdict) => verdict switch
    { ProtocolRunVerdict.Fail => Brushes.Firebrick, ProtocolRunVerdict.Pass => Brushes.DarkGreen, null => Brushes.Black, _ => Brushes.DarkGoldenrod };
    private sealed record InstanceRow(ProtocolAssertionResult? Assertion, ProtocolTriggerAudit? Audit, string RuleName)
    {
        public long Number => Assertion?.InstanceNumber ?? Audit!.CandidateNumber;
        public string InstanceLabel => "#" + Number;
        public Brush VerdictBrush => Assertion?.Verdict switch
        { ProtocolAssertionVerdict.Violation => Brushes.Firebrick, ProtocolAssertionVerdict.Pass => Brushes.DarkGreen, _ => Brushes.DarkGoldenrod };
        public string Verdict => ProtocolTestUi.Text(Assertion?.IsObservationLimited == true ? "Test.ObservationLimitedPass" :
            Assertion is not null ? "Test.InstanceVerdict." + Assertion.Verdict : "Test.AuditKind." + Audit!.Kind);
        public decimal Trigger => Assertion?.TriggerSeconds ?? Audit!.TriggerSeconds;
        public decimal? Observation => Assertion is not null ? Assertion.ObservationSeconds : Audit!.ObservationSeconds;
        public string Reason => ProtocolIssueText.Reason(Assertion?.ReasonCode ?? Audit!.ReasonCode);
    }
}
