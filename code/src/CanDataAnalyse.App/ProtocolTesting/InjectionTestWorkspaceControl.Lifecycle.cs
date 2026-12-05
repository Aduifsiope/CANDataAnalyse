using System.Windows;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    private bool workspaceVisible;
    private Task? disposal;
    private Window HostWindow => Window.GetWindow(this) ?? throw new InvalidOperationException("注入测试页面尚未连接到主窗口。");

    internal void SetWorkspaceVisible(bool visible)
    {
        if (IsClosed || workspaceVisible == visible) return;
        workspaceVisible = visible;
        if (!visible) { timer.Stop(); return; }
        RefreshProgress(); UpdateAvailability(); UpdateFileState();
        timer.Start();
    }

    internal Task DisposeForTestsAsync() => DisposeWorkspaceAsync();
    public ValueTask DisposeAsync() => new(DisposeWorkspaceAsync());
    private Task DisposeWorkspaceAsync()
    {
        if (disposal is null || disposal.IsFaulted || disposal.IsCanceled) disposal = DisposeWorkspaceCoreAsync();
        return disposal;
    }

    private async Task DisposeWorkspaceCoreAsync()
    {
        timer.Stop(); recoveryTimer.Stop(); recoveryCancellation.Cancel(); localization.Dispose(); pageCancellation?.Cancel();
        try { await recoveryTask; } catch (Exception) { /* Recovery persistence failures are already reported by CaptureRecoveryAsync. */ }
        if (Window.GetWindow(this) is { } host)
        {
            foreach (var review in host.OwnedWindows.OfType<ProtocolEvidenceReviewWindow>().ToArray()) await review.DisposeAsync();
            foreach (var report in host.OwnedWindows.OfType<ProtocolReportExportWindow>().ToArray()) await report.DisposeAsync();
            foreach (var report in host.OwnedWindows.OfType<BmsInjectionReportExportWindow>().ToArray()) await report.DisposeAsync();
        }
        helpWindow?.Close();
        await Workspace.DisposeAsync();
        closeApproved = true; IsClosed = true;
    }
}
