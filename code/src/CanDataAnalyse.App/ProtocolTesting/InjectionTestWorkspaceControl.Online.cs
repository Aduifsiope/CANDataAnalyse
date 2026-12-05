using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    private bool liveOnlineView, onlineStopRequested;
    private string? onlineError;
    private readonly Dictionary<Guid, SummaryRow> liveSummaries = [];
    private long lastLiveAssertions = -1, lastLiveAudits = -1;
    private DataGridLength? savedReasonWidth;
    internal bool OnlineMode => OnlineModeButton?.IsChecked == true;

    private void RunMode_Changed(object sender, RoutedEventArgs e)
    { if (!loading) { onlineError = null; RefreshInputLabels(); UpdateAvailability(); } }

    internal async Task<StoredProtocolRun> RunOnlineTestsAsync(OnlineProtocolTestRequest request)
    {
        if (!CommitEditors()) throw new InvalidOperationException("TEST_EDITOR_NUMBER_INVALID");
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); runFinished = finished;
        var previousProgress = RunProgressBar.Value; var previousIndeterminate = RunProgressBar.IsIndeterminate;
        var committed = false;
        resultCommandStatus = null; onlineError = null; onlineStopRequested = false; busy = true; pageCancellation?.Cancel(); UpdateAvailability();
        ProgressText.Foreground = Brushes.Black; ProgressText.Text = ProtocolTestUi.Text("Test.Online.Preparing");
        try
        {
            var running = Workspace.RunOnlineAsync(request);
            UpdateAvailability();
            await Task.WhenAny(running, Workspace.OnlineStarted);
            if (await Workspace.OnlineStarted && Workspace.OnlineRun is { } run)
            {
                committed = liveOnlineView = true;
                RefreshInputLabels();
                SetLiveResultLayout(true);
                ClearDisplayedResults(); liveSummaries.Clear();
                foreach (var rule in run.Definition.Rules.Where(rule => rule.Enabled))
                {
                    var summary = run.GetSnapshot().Execution?.Rules.FirstOrDefault(s => s.RuleId == rule.Id)
                        ?? new(rule.Id, ProtocolRuleState.NotTriggered, 0, 0, 0, 0, 0);
                    liveSummaries.Add(rule.Id, new(rule.Name, summary, true));
                }
                SummaryGrid.ItemsSource = liveSummaries.Values.ToArray();
                InitializeResultFilters(run.Definition);
                lastLiveAssertions = lastLiveAudits = -1;
                WorkspaceTabs.SelectedItem = ResultsTab; UpdateAvailability(); RefreshOnlineProgress();
            }
            var saved = await running;
            liveOnlineView = false; SetLiveResultLayout(false); pageCancellation?.Cancel(); ClearDisplayedResults();
            await RefreshResultsAsync(); WorkspaceTabs.SelectedItem = ResultsTab;
            ProgressText.Text = OnlineEndText(saved.Summary.Online?.EndCode) + " (" + saved.Summary.Online?.EndCode + ")";
            ProgressText.Foreground = saved.IsFinalized && saved.Summary.EndReason is ProtocolRunEndReason.Completed or ProtocolRunEndReason.Canceled
                ? Brushes.Black : Brushes.Firebrick;
            if (ProgressText.Foreground == Brushes.Firebrick) onlineError = ProgressText.Text;
            if (Workspace.ResultsLoadCanceled) ProgressText.Text = ResultSummaryText.Text = ProtocolTestUi.Text("Test.ResultLoadingCanceled");
            return saved;
        }
        catch (Exception error)
        {
            if (error is not OperationCanceledException)
            { onlineError = ProtocolTestUi.Format("Test.CommandFailed", error.Message); RefreshInputLabels(); }
            if (committed)
            {
                liveOnlineView = false; RunVerdictText.Visibility = Visibility.Collapsed;
                ResultSummaryText.Text = ProtocolTestUi.Text("Test.Unfinalized"); ResultSummaryText.Foreground = Brushes.Firebrick;
            }
            throw;
        }
        finally
        {
            liveOnlineView = false; SetLiveResultLayout(false); busy = false; UpdateAvailability(); UpdateFileState(); RefreshInputLabels();
            if (!committed) { RunProgressBar.IsIndeterminate = previousIndeterminate; RunProgressBar.Value = previousProgress; }
            else RunProgressBar.IsIndeterminate = false;
            finished.TrySetResult();
        }
    }

    private void SetLiveResultLayout(bool live)
    {
        if (live && savedReasonWidth is null)
        { savedReasonWidth = InstanceGrid.Columns[^1].Width; InstanceGrid.Columns[^1].Width = new(1, DataGridLengthUnitType.Star); }
        else if (!live && savedReasonWidth is { } width)
        { InstanceGrid.Columns[^1].Width = width; savedReasonWidth = null; }
        Grid.SetColumnSpan(InstanceGrid, live ? 3 : 1);
        EvidencePanel.Visibility = EvidenceSplitter.Visibility = EvidenceSourceCommands.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshOnlineProgress()
    {
        var run = Workspace.OnlineRun;
        var snapshot = run?.GetSnapshot();
        if (snapshot is null)
        {
            ProgressText.Text = ProtocolTestUi.Text("Test.Online.Preparing"); RunProgressBar.IsIndeterminate = true;
            StopCaseButton.IsEnabled = !onlineStopRequested; return;
        }
        ProgressText.Text = ProtocolTestUi.Format("Test.Online.Progress", snapshot.Elapsed.ToString(snapshot.Elapsed.Days > 0 ? @"d\.hh\:mm\:ss" : @"hh\:mm\:ss"),
            snapshot.Execution?.AcceptedRecords ?? 0, snapshot.PendingFrames, snapshot.RejectedFrames);
        RunProgressBar.IsIndeterminate = true;
        StopCaseButton.IsEnabled = Workspace.IsLoadingResults || !onlineStopRequested && !run!.Completion.IsCompleted;
        StopCaseButton.SetResourceReference(ContentControl.ContentProperty, Workspace.IsLoadingResults ? "Test.CancelResultLoading" : "Test.Stop");
        if (!liveOnlineView) return;
        RunVerdictText.Visibility = Visibility.Collapsed;
        ResultSummaryText.Foreground = snapshot.RejectedFrames > 0 || snapshot.Execution?.FailureCode is not null ? Brushes.Firebrick : Brushes.Black;
        ResultSummaryText.Text = ProtocolTestUi.Format("Test.Online.LiveSummary", snapshot.RunId,
            snapshot.State is OnlineProtocolRunState.Stopping or OnlineProtocolRunState.Finished
                ? ProtocolTestUi.Text("Test.Online.Finalizing") : ProtocolTestUi.Text("Test.Online.Observing"));
        ResultSummaryText.ToolTip = null;
        foreach (var summary in snapshot.Execution?.Rules ?? [])
            if (liveSummaries.TryGetValue(summary.RuleId, out var row)) row.Update(summary);
        if (!pageLoading && !run!.Completion.IsCompleted &&
            (lastLiveAssertions != snapshot.AssertionCount || lastLiveAudits != snapshot.AuditCount))
        {
            lastLiveAssertions = snapshot.AssertionCount; lastLiveAudits = snapshot.AuditCount;
            _ = RefreshPageAsync();
        }
    }

    private static string OnlineEndText(string? code)
    {
        var key = "Test.Online.End." + code;
        var text = ProtocolTestUi.Text(key);
        return text == key ? ProtocolTestUi.Text("Test.End.InputRejected") : text;
    }
}
