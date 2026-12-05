using System.Windows;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.ProtocolTesting;

// Temporary comparison host. Production navigation embeds the same control in MainWindow.
public partial class ProtocolTestWindow : Window
{
    internal InjectionTestWorkspaceControl WorkspaceControl { get; }
    internal ProtocolTestWorkspaceModel Workspace => WorkspaceControl.Workspace;
    internal ProtocolRuleEditor? CurrentRuleEditor => WorkspaceControl.CurrentRuleEditor;
    internal BmsInjectionSuiteEditor? InjectionEditor => WorkspaceControl.InjectionEditor;
    internal BmsInjectionParameterDeclarationsEditor? InjectionParametersEditor => WorkspaceControl.InjectionParametersEditor;
    internal BmsInjectionExecutionView? InjectionExecution => WorkspaceControl.InjectionExecution;
    internal BmsInjectionExecutionView? InjectionHistory => WorkspaceControl.InjectionHistory;
    internal IReadOnlyList<ProtocolAssertionResult> DisplayedAssertions => WorkspaceControl.DisplayedAssertions;
    internal bool OnlineMode => WorkspaceControl.OnlineMode;
    public bool IsClosed => WorkspaceControl.IsClosed;
    internal static TimeSpan RecoveryInterval => InjectionTestWorkspaceControl.RecoveryInterval;
    internal static bool IsInjectionDocument(TestCaseDefinition definition) => InjectionTestWorkspaceControl.IsInjectionDocument(definition);

    public ProtocolTestWindow() : this(new(onlineWorkspace: (Application.Current as App)?.OnlineCanIfInitialized)) { }
    internal ProtocolTestWindow(ProtocolTestWorkspaceModel workspace, ProtocolCaseLibrary? caseLibrary = null)
    {
        InitializeComponent(); Content = WorkspaceControl = new(workspace, caseLibrary);
        IsVisibleChanged += (_, _) => WorkspaceControl.SetWorkspaceVisible(IsVisible && WindowState != WindowState.Minimized);
        StateChanged += (_, _) => WorkspaceControl.SetWorkspaceVisible(IsVisible && WindowState != WindowState.Minimized);
        Closing += async (_, e) =>
        {
            if (IsClosed) return;
            e.Cancel = true;
            await RequestCloseAsync();
        };
        Closed += async (_, _) => await WorkspaceControl.DisposeAsync();
    }

    public new object FindName(string name) => (base.FindName(name) ?? WorkspaceControl.FindName(name))!;
    internal void ConfigureNavigation(Window main, Action<Core.Domain.CanDatabase?> showDevices) => WorkspaceControl.ConfigureNavigation(main, showDevices);
    public async Task<bool> RequestCloseAsync()
    {
        if (!await WorkspaceControl.RequestCloseAsync()) return false;
        if (IsLoaded) Close();
        if (Owner is { IsVisible: true, WindowState: not WindowState.Minimized } owner) owner.Activate();
        return true;
    }
    internal Task DisposeForTestsAsync() => WorkspaceControl.DisposeForTestsAsync();
    internal void SetDefinition(TestCaseDefinition value) => WorkspaceControl.SetDefinition(value);
    internal Task<bool> LoadDbcAsync(string path, bool confirmChangedBinding = false) => WorkspaceControl.LoadDbcAsync(path, confirmChangedBinding);
    internal void SetInput(string path, CsvTemplate? template = null) => WorkspaceControl.SetInput(path, template);
    internal Task SaveDocumentAsync(string? path = null) => WorkspaceControl.SaveDocumentAsync(path);
    internal Task<StoredProtocolRun> RunTestsAsync(string directory, IReadOnlyDictionary<string, TestOperand>? overrides = null) => WorkspaceControl.RunTestsAsync(directory, overrides);
    internal Task<StoredProtocolRun> RunOnlineTestsAsync(OnlineProtocolTestRequest request) => WorkspaceControl.RunOnlineTestsAsync(request);
    internal Task<StoredBmsInjectionRun> RunInjectionTestsAsync(BmsInjectionRunRequest request) => WorkspaceControl.RunInjectionTestsAsync(request);
    internal Task OpenInjectionResultsAsync(string directory) => WorkspaceControl.OpenInjectionResultsAsync(directory);
    internal Task OpenResultsAsync(string directory) => WorkspaceControl.OpenResultsAsync(directory);
    internal Task OpenCaseFileAsync(string path) => WorkspaceControl.OpenCaseFileAsync(path);
    internal bool CanAcceptInputFiles(IEnumerable<string> paths) => WorkspaceControl.CanAcceptInputFiles(paths);
    internal Task ImportDroppedFilesAsync(IEnumerable<string> paths) => WorkspaceControl.ImportDroppedFilesAsync(paths);
    internal Task CaptureRecoveryAsync() => WorkspaceControl.CaptureRecoveryAsync();
    internal Task RestoreRevisionAsync(TestCaseRevision revision, bool recovery) => WorkspaceControl.RestoreRevisionAsync(revision, recovery);
    internal Task ShowRecoveryAsync() => WorkspaceControl.ShowRecoveryAsync();
    internal ProtocolCaseSettingsWindow CreateCaseSettingsEditor() => WorkspaceControl.CreateCaseSettingsEditor();
    internal bool ApplyCaseSettings(ProtocolCaseSettingsWindow editor) => WorkspaceControl.ApplyCaseSettings(editor);
    internal Task<ProtocolEvidenceReviewWindow?> OpenReviewAsync(ProtocolEvidenceSource? focus = null) => WorkspaceControl.OpenReviewAsync(focus);
}
