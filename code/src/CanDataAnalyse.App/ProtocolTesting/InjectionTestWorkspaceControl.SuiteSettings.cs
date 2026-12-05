using System.Windows;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    internal BmsInjectionSuiteSettingsWindow CreateInjectionSuiteSettingsEditor()
    {
        if (!CommitEditors()) throw new InvalidOperationException("TEST_EDITOR_NUMBER_INVALID");
        return new(Workspace.Document.Definition.InjectionSuite!.DataAvailability);
    }

    internal bool ApplyInjectionSuiteSettings(BmsInjectionSuiteSettingsWindow editor)
    {
        if (!editor.TryRead(out var policy)) return false;
        var definition = Workspace.Document.Definition;
        Workspace.Document.Edit(definition with { InjectionSuite = definition.InjectionSuite! with { DataAvailability = policy } });
        RefreshDefinition(); return true;
    }

    private async void InjectionSuiteSettings_Click(object sender, RoutedEventArgs e) => await Command(() =>
    {
        var editor = CreateInjectionSuiteSettingsEditor(); editor.Owner = HostWindow;
        if (editor.ShowDialog() == true) ApplyInjectionSuiteSettings(editor);
        return Task.CompletedTask;
    });
}
