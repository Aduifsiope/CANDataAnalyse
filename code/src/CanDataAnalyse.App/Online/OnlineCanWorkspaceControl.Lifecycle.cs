using System.Windows;

namespace CanDataAnalyse.App.Online;

public partial class OnlineCanWorkspaceControl
{
    internal void SetWorkspaceVisible(bool visible)
    {
        if (_disposed || _workspaceVisible == visible) return;
        _workspaceVisible = visible;
        _displayRefresh.SetEnabled(visible);
        if (!visible) { _refreshTimer.Stop(); return; }
        _refreshTimer.Start(); RefreshState(); SubmitDisplayQuery();
        if (IsLoaded) _ = EnsureDevicesListedAsync();
    }

    private async Task EnsureDevicesListedAsync()
    {
        if (_disposed || _hasEnumerated) return;
        _hasEnumerated = true;
        await RefreshDevicesAsync();
    }

    private void Workspace_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        SetWorkspaceVisible(IsVisible && Window.GetWindow(this)?.WindowState != WindowState.Minimized);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _refreshTimer.Stop(); _displayRefresh.Dispose();
        if (_displayPump is not null) _displayPump.PageAvailable -= DisplayPump_PageAvailable;
        _workspace.StateChanged -= Workspace_StateChanged;
    }
}
