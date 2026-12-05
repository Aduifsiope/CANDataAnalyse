using System.ComponentModel;
using System.Windows;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Online;

// Temporary standalone host for migration comparisons; production navigation uses the shell page.
public partial class OnlineCanConsoleWindow : Window
{
    internal OnlineCanWorkspaceControl WorkspaceControl { get; }
    private bool _allowApplicationClose;

    internal OnlineCanConsoleWindow(OnlineCanWorkspaceService workspace)
    {
        InitializeComponent(); Content = WorkspaceControl = new(workspace);
        Closing += Window_Closing;
        IsVisibleChanged += (_, _) => WorkspaceControl.SetWorkspaceVisible(IsVisible);
        Closed += (_, _) => WorkspaceControl.Dispose();
    }

    public new object FindName(string name) => (base.FindName(name) ?? WorkspaceControl.FindName(name))!;
    public void SetDatabase(CanDatabase? database) => WorkspaceControl.SetDatabase(database);
    public void AllowApplicationClose() => _allowApplicationClose = true;
    internal string? RecordingDirectory => WorkspaceControl.RecordingDirectory;
    internal OnlineHistorySettingsWindow CreateConsoleSettings() => WorkspaceControl.CreateConsoleSettings();
    internal void ApplyConsoleSettings(OnlineHistorySettingsWindow dialog) => WorkspaceControl.ApplyConsoleSettings(dialog);
    internal void ApplyStreamCapacity(int capacity) => WorkspaceControl.ApplyStreamCapacity(capacity);

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowApplicationClose || Application.Current is not App { IsExiting: false }) return;
        e.Cancel = true; Hide();
        if (Owner is { IsVisible: true, WindowState: not WindowState.Minimized } owner) owner.Activate();
    }
}
