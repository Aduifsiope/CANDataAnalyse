using System.Windows;
using System.Windows.Input;
using CanDataAnalyse.App.ProtocolTesting;

namespace CanDataAnalyse.App.Workspace;

public partial class AnalysisWorkspaceControl
{
    private bool _closing;
    private CancellationTokenSource _closingCancellation = new();
    private TaskCompletionSource? _generationFinished;
    private readonly HashSet<TaskCompletionSource> _pendingImports = [];
    internal bool HasPendingGeneration => _generationCancellation is not null || _pendingImports.Count > 0;

    internal async Task PrepareForCloseAsync()
    {
        _closing = true;
        _closingCancellation.Cancel(); _generationCancellation?.Cancel(); _followStartupCancellation?.Cancel();
        _csvTemplateMatchService.Cancel(); _csvTemplateDiscoveryService.Cancel();
        var pending = _pendingImports.Select(operation => operation.Task).ToList();
        if (_generationFinished is not null) pending.Add(_generationFinished.Task);
        await Task.WhenAll(pending);
    }

    internal void RestoreAfterCanceledExit()
    {
        if (_disposed || !_closing) return;
        _closing = false;
        _closingCancellation.Dispose(); _closingCancellation = new();
    }
    internal void HandleShortcut(KeyEventArgs e) => AnalysisWorkspace_PreviewKeyDown(this, e);
    internal void HandleDragEnter(DragEventArgs e) => AnalysisWorkspace_PreviewDragEnter(this, e);
    internal void HandleDragOver(DragEventArgs e) => AnalysisWorkspace_PreviewDragOver(this, e);
    internal void HandleDragLeave(DragEventArgs e) => AnalysisWorkspace_PreviewDragLeave(this, e);
    internal void HandleDrop(DragEventArgs e) => AnalysisWorkspace_Drop(this, e);

    internal void SetWorkspaceVisible(bool visible)
    {
        if (_disposed || _workspaceVisible == visible) return;
        _workspaceVisible = visible;
        if (!visible) { _onlineChartTimer.Stop(); return; }
        _onlineChartTimer.Start();
        if (_onlineRebuildPending) { _onlineRebuildPending = false; RebuildOnlineChart(); }
        else OnlineChartTimer_Tick();
    }

    internal void ReportRecoveryError(string message) =>
        DragImportStatusText.Text = ProtocolTestUi.Format("Test.CommandFailed", message);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _closingCancellation.Cancel();
        if (_localization is not null) _localization.CultureChanged -= Localization_CultureChanged;
        _generationCancellation?.Cancel(); _followTimer?.Stop(); _followController?.Stop();
        _onlineCanStatusTimer?.Stop(); _onlineChartTimer.Stop();
        _onlineChartPump?.Model.EndDisplayTimeline(); _onlineChartPump = null;
        if (Application.Current is App { OnlineCanIfInitialized: { } onlineCan }) onlineCan.StateChanged -= OnlineCan_StateChanged;
        _csvTemplateMatchService.Dispose(); _csvTemplateDiscoveryService.Dispose();
    }
}
