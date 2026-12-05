using System.Windows;
using System.Windows.Media;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    internal BmsInjectionExecutionView? InjectionExecution { get; private set; }
    internal BmsInjectionExecutionView? InjectionHistory { get; private set; }
    private bool injectionStopRequested;
    private BmsInjectionExecutionView? SelectedInjectionReportView => WorkspaceTabs.SelectedItem == InjectionHistoryTab ? InjectionHistory :
        WorkspaceTabs.SelectedItem == InjectionExecutionTab ? InjectionExecution : null;
    private async void CancelInjection_Click(object sender, RoutedEventArgs e) => await Command(() =>
    {
        new BmsInjectionCancellationWindow(Workspace) { Owner = HostWindow }.ShowDialog();
        return Task.CompletedTask;
    });
    private BmsInjectionExecutionView CreateInjectionExecutionView()
    {
        var view = new BmsInjectionExecutionView();
        view.SelectionChanged += () => UpdateInjectionCommands(!busy && !Workspace.IsBusy);
        view.RunRequested += async id => await Command(() => ConfigureInjectionRunAsync(true, id));
        return view;
    }

    private async Task ConfigureInjectionRunAsync(bool selectedOnly, Guid? requestedTestId = null)
    {
        if (selectedOnly && WorkspaceTabs.SelectedItem != InjectionExecutionTab) return;
        onlineError = null;
        if (!CommitEditors() || !EnsureInputsReady()) return;
        var selected = requestedTestId ?? InjectionExecution?.SelectedTestId;
        if (selectedOnly && selected is null) throw new InvalidOperationException("INJECTION_SELECTION_INVALID");
        var issues = await Workspace.ValidateAsync(selectedOnly ? new[] { selected!.Value } : null);
        if (issues.Count > 0)
        {
            ShowIssues(issues); WorkspaceTabs.SelectedItem = RulesTab;
            IssueList.SelectedIndex = 0;
            ProgressText.Text = ProtocolIssueText.Format(issues[0]); ProgressText.Foreground = Brushes.Firebrick;
            return;
        }
        if (Workspace.Document.IsDirty && MessageBox.Show(HostWindow, ProtocolTestUi.Text("Test.SaveBeforeRun"), ProtocolTestUi.Text("Test.Title"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        if (Workspace.Document.IsDirty && !await SaveCurrentCaseAsync()) return;
        var configuration = new BmsInjectionRunConfigurationWindow(Workspace, selectedOnly ? new[] { selected!.Value } : null) { Owner = HostWindow };
        if (configuration.ShowDialog() == true && configuration.Request is { } request) await RunInjectionTestsAsync(request);
    }

    internal async Task<StoredBmsInjectionRun> RunInjectionTestsAsync(BmsInjectionRunRequest request)
    {
        if (!CommitEditors()) throw new InvalidOperationException("TEST_EDITOR_NUMBER_INVALID");
        if (busy && Workspace.IsBusy) throw new InvalidOperationException("TEST_ALREADY_RUNNING");
        var previousText = ProgressText.Text; var previousBrush = ProgressText.Foreground;
        var previousValue = RunProgressBar.Value; var previousIndeterminate = RunProgressBar.IsIndeterminate;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); runFinished = finished;
        busy = true; injectionStopRequested = false; onlineError = null; resultCommandStatus = null;
        InjectionExecution ??= CreateInjectionExecutionView(); InjectionExecutionHost.Content = InjectionExecution;
        InjectionExecution.SetDefinition(Workspace.Document.Definition, request.ChannelIndex); WorkspaceTabs.SelectedItem = InjectionExecutionTab;
        UpdateAvailability();
        try
        {
            var running = Workspace.RunInjectionAsync(request); UpdateAvailability();
            var saved = await running;
            RefreshInjectionProgress();
            InjectionExecution.Refresh(Workspace.InjectionProgress?.Latest, saved);
            InjectionHistory ??= new(); InjectionHistoryHost.Content = InjectionHistory;
            InjectionHistory.SetDefinition(Workspace.InjectionDefinition!); InjectionHistory.Refresh(Workspace.InjectionProgress?.Latest, saved);
            ProgressText.Text = InjectionExecution.VerdictText;
            ProgressText.Foreground = saved.IsFinalized && saved.Execution.End == BmsInjectionSuiteEnd.Completed &&
                saved.Execution.Tests.All(test => test.BusinessState == BmsInjectionResponseState.Passed)
                ? Brushes.Black : Brushes.Firebrick;
            return saved;
        }
        catch
        {
            if (Workspace.LastInjectionRun is { } old && Workspace.InjectionDefinition is { } definition)
            {
                InjectionExecution.SetDefinition(definition); InjectionExecution.Refresh(null, old);
                ProgressText.Text = previousText; ProgressText.Foreground = previousBrush;
                RunProgressBar.Value = previousValue; RunProgressBar.IsIndeterminate = previousIndeterminate;
            }
            throw;
        }
        finally
        {
            busy = false; RunProgressBar.IsIndeterminate = false; UpdateAvailability(); UpdateFileState(); RefreshInputLabels(); finished.TrySetResult();
        }
    }

    internal async Task OpenInjectionResultsAsync(string directory)
    {
        await Workspace.OpenInjectionResultsAsync(directory);
        InjectionHistory ??= new(); InjectionHistoryHost.Content = InjectionHistory;
        InjectionHistory.SetDefinition(Workspace.OpenedInjectionDefinition!); InjectionHistory.Refresh(null, Workspace.OpenedInjectionRun);
        InjectionHistoryTab.Visibility = Visibility.Visible; WorkspaceTabs.SelectedItem = InjectionHistoryTab;
        UpdateAvailability();
    }

    private void ForgetDeletedInjectionResult(string directory)
    {
        Workspace.ForgetInjectionResult(directory);
        if (InjectionExecution is { } execution && BmsInjectionResultLibrary.IsSameDirectory(execution.ResultDirectory, directory))
        {
            execution.SetDefinition(Workspace.Document.Definition);
            ProgressText.Text = execution.VerdictText;
            RunProgressBar.Value = 0;
        }
        if (InjectionHistory is { } history && BmsInjectionResultLibrary.IsSameDirectory(history.ResultDirectory, directory))
        {
            if (WorkspaceTabs.SelectedItem == InjectionHistoryTab) WorkspaceTabs.SelectedItem = InjectionExecutionTab;
            InjectionHistoryTab.Visibility = Visibility.Collapsed;
            InjectionHistoryHost.Content = null;
            InjectionHistory = null;
        }
        UpdateAvailability();
    }

    private void RefreshInjectionProgress()
    {
        var progress = Workspace.InjectionProgress?.Latest;
        if (Workspace.CurrentInjectionPresentation is { } presentation) InjectionExecution?.SetPresentation(presentation);
        InjectionExecution?.Refresh(progress, null);
        ProgressText.Text = progress is null ? ProtocolTestUi.Text("Injection.Stage.Preparing") :
            ProtocolTestUi.Format("Injection.Run.Progress", ProtocolTestUi.Text("Injection.Stage." + progress.Stage), progress.CompletedTests, progress.TotalTests);
        RunProgressBar.IsIndeterminate = progress is null || progress.TotalTests == 0;
        if (progress is { TotalTests: > 0 }) RunProgressBar.Value = 100d * progress.CompletedTests / progress.TotalTests;
        StopCaseButton.IsEnabled = !injectionStopRequested;
        UpdateInjectionCommands(!busy && !Workspace.IsBusy);
    }

    private void UpdateInjectionCommands(bool enabled)
    {
        var canSelect = enabled && Workspace.OnlineWorkspace is not null && WorkspaceTabs.SelectedItem == InjectionExecutionTab;
        InjectionExecution?.SetRunAvailability(canSelect);
        CancelInjectionButton.IsEnabled = enabled && Workspace.OnlineWorkspace is not null;
    }
}
