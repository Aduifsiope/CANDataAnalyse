using System.Windows;
using System.Windows.Media;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    private Window? mainWorkspace;
    private Action<CanDatabase?>? openOnlineDevices;

    internal void ConfigureNavigation(Window analysisWindow, Action<CanDatabase?> showConsole)
    {
        ArgumentNullException.ThrowIfNull(analysisWindow);
        ArgumentNullException.ThrowIfNull(showConsole);
        mainWorkspace = analysisWindow; openOnlineDevices = showConsole;
        MainWorkspaceButton.IsEnabled = OpenOnlineDevicesButton.IsEnabled = true;
    }

    private void MainWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (IsClosed || closeRequested || mainWorkspace is not { IsVisible: true } window) return;
        if (window is MainWindow workbench) { workbench.ShowAnalysisWorkspace(); return; }
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void OpenOnlineDevices_Click(object sender, RoutedEventArgs e)
    {
        if (IsClosed || closeRequested || openOnlineDevices is null) return;
        try { openOnlineDevices(Workspace.Database); }
        catch (Exception exception)
        {
            ProgressText.Text = ProtocolTestUi.Format("Test.CommandFailed", exception.Message);
            ProgressText.Foreground = Brushes.Firebrick;
        }
    }
}
