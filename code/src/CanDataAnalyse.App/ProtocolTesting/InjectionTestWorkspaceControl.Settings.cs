using System.Windows;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    private ProtocolCaseSettingsWindow? activeCaseSettings;
    private readonly Dictionary<string, string> caseRecoveryFields = new(StringComparer.Ordinal);
    private bool IsBlankUntitledCase(TestCaseDefinition definition) => Workspace.Document.FilePath is null &&
        definition.Name.Length == 0 && definition.Description.Length == 0 && definition.UserVersion == "1.0" &&
        definition.EvidenceBeforeMilliseconds == 0 && definition.EvidenceAfterMilliseconds == 0 &&
        definition.Rules.Count == 0 && definition.Parameters.Count == 0 && definition.Dbc is null &&
        (definition.InjectionSuite is null || definition.InjectionSuite.Tests.Count == 0 && definition.InjectionSuite.Parameters.Count == 0 &&
            definition.InjectionSuite.DataAvailability == new TestInjectionDataAvailability());
    internal ProtocolCaseSettingsWindow CreateCaseSettingsEditor()
    {
        if (!CommitEditors(includeCaseSettings: false)) throw new InvalidOperationException("TEST_EDITOR_NUMBER_INVALID");
        return new(Workspace.Document.Definition, caseRecoveryFields);
    }
    internal bool ApplyCaseSettings(ProtocolCaseSettingsWindow editor)
    {
        if (!editor.TryRead(out var definition)) return false;
        Workspace.Document.Edit(definition); caseRecoveryFields.Clear(); invalidEdits = false; RefreshDefinition(); return true;
    }
    private async void Settings_Click(object sender, RoutedEventArgs e) => await Command(() => EditCaseSettingsAsync());
    private async Task EditCaseSettingsAsync(string? focus = null)
    {
        var editor = CreateCaseSettingsEditor(); editor.Owner = HostWindow; activeCaseSettings = editor;
        editor.Edited += (_, _) => UpdateFileState(); UpdateFileState();
        if (focus is not null) editor.ContentRendered += (_, _) => editor.FocusIssue(focus);
        try { if (editor.ShowDialog() == true) ApplyCaseSettings(editor); }
        finally
        {
            activeCaseSettings = null;
            var snapshot = ReadRecoverySnapshot(out var fields);
            if (fields.Count == 0 && (!Workspace.Document.IsDirty || IsBlankUntitledCase(snapshot))) await Workspace.Document.DiscardRecoveryAsync();
            else await Workspace.Document.WriteRecoveryAsync(editorSnapshot: snapshot, recoveryFields: fields);
            UpdateFileState();
        }
    }
}
