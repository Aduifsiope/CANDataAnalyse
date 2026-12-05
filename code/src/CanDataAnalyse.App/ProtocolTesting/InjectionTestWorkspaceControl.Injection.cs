using System.Windows;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    private static TestCaseDefinition CreateInjectionDefinition() => new()
    { FormatVersion = TestCaseDefinition.InjectionFormatVersion, InjectionSuite = new() };

    internal static bool IsInjectionDocument(TestCaseDefinition definition) =>
        definition.FormatVersion == TestCaseDefinition.InjectionFormatVersion && definition.InjectionSuite is not null && definition.Rules.Count == 0;

    private static void RequireInjectionDocument(TestCaseDefinition definition)
    {
        if (!IsInjectionDocument(definition)) throw new System.IO.InvalidDataException(ProtocolTestUi.Text("Injection.LegacyUnsupported"));
    }
    internal BmsInjectionSuiteEditor? InjectionEditor { get; private set; }
    internal BmsInjectionParameterDeclarationsEditor? InjectionParametersEditor { get; private set; }

    private bool ReadInjectionEditors(TestCaseDefinition source, out TestCaseDefinition result,
        IDictionary<string, string>? recovery = null)
    {
        result = source;
        if (InjectionEditor is null) return true;
        var valid = InjectionEditor.TryRead(out var suite, recovery);
        if (!valid && !InjectionEditor.TryRead(out suite, new Dictionary<string, string>(StringComparer.Ordinal))) return false;
        result = source with { InjectionSuite = suite };
        if (InjectionParametersEditor is not null)
        {
            InjectionParametersEditor.SetSource(result);
            if (!InjectionParametersEditor.TryRead(out result, recovery)) return false;
            if (recovery is null) InjectionEditor.UpdateParameterDeclarations(result);
        }
        return valid;
    }

    private void RefreshInjectionEditor(bool resetExecution = false)
    {
        var injection = Workspace.Document.Definition.FormatVersion == TestCaseDefinition.InjectionFormatVersion;
        OnlineModeButton.IsChecked = true;
        OfflineModeButton.Visibility = OnlineModeButton.Visibility = Visibility.Collapsed;
        CaseSettingsButton.Visibility = Visibility.Collapsed;
        ExportReportsButton.Visibility = injection ? Visibility.Visible : Visibility.Collapsed;
        InjectionAuthoringTab.Visibility = injection ? Visibility.Visible : Visibility.Collapsed;
        InjectionParametersTab.Visibility = injection ? Visibility.Visible : Visibility.Collapsed;
        InjectionExecutionTab.Visibility = InjectionHistoryTab.Visibility = injection ? Visibility.Visible : Visibility.Collapsed;
        CancelInjectionButton.Visibility = Visibility.Visible;
        ResultsTab.Visibility = Visibility.Collapsed;
        if (!injection && (WorkspaceTabs.SelectedItem is null || WorkspaceTabs.SelectedItem == InjectionExecutionTab || WorkspaceTabs.SelectedItem == InjectionHistoryTab))
            WorkspaceTabs.SelectedItem = RulesTab;
        if (injection && WorkspaceTabs.Items.Contains(ParametersTab))
        { WorkspaceTabs.Items.Remove(ParametersTab); DesignTabs.Items.Add(ParametersTab); }
        else if (!injection && DesignTabs.Items.Contains(ParametersTab))
        { DesignTabs.Items.Remove(ParametersTab); WorkspaceTabs.Items.Insert(WorkspaceTabs.Items.IndexOf(ResultsTab), ParametersTab); }
        ObservationRulesTab.Visibility = Visibility.Collapsed;
        UpgradeInjectionButton.Visibility = Visibility.Collapsed;
        var designTab = DesignTabs.SelectedItem;
        var preparationIndex = InjectionEditor?.PreparationEditor?.Table.SelectedIndex ?? -1;
        var stepIndex = InjectionEditor?.StepsEditor?.Table.SelectedIndex ?? -1;
        InjectionEditor = injection ? new(Workspace.Document.Definition, Workspace.Signals, InjectionEditor?.SelectedTestId) : null;
        if (InjectionEditor is not null)
        {
            if (preparationIndex >= 0 && InjectionEditor.PreparationEditor is { } preparation) preparation.Table.SelectedIndex = preparationIndex;
            if (stepIndex >= 0 && InjectionEditor.StepsEditor is { } steps) steps.Table.SelectedIndex = stepIndex;
            InjectionEditor.CanNavigate = () => CommitEditors();
            InjectionEditor.Edited += Editor_Changed;
        }
        InjectionParametersEditor = injection ? new(Workspace.Document.Definition, InjectionParametersEditor?.SelectedIndex ?? 0) : null;
        if (InjectionParametersEditor is not null)
        {
            InjectionParametersEditor.CanNavigate = () => CommitEditors();
            InjectionParametersEditor.Edited += Editor_Changed;
        }
        DesignTabs.SelectedItem = injection && (designTab == InjectionParametersTab || designTab == ParametersTab) ? designTab : injection ? InjectionAuthoringTab : ObservationRulesTab;
        RefreshNativeDesign(rebuild: true);
        if (injection)
        {
            InjectionExecution ??= CreateInjectionExecutionView(); InjectionHistory ??= new();
            InjectionExecutionHost.Content = InjectionExecution; InjectionHistoryHost.Content = InjectionHistory;
            if (!Workspace.IsInjectionOperation)
            {
                if (resetExecution) InjectionExecution.SetDefinition(Workspace.Document.Definition);
                else InjectionExecution.RefreshDraft(Workspace.Document.Definition);
            }
        }
    }

    private void UpgradeInjection_Click(object sender, RoutedEventArgs e)
    {
        // Retired command: old files must never reactivate standalone rule authoring.
    }
}
