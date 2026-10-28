using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using Microsoft.Win32;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class ProtocolTestWindow
{
    private readonly CancellationTokenSource recoveryCancellation = new();
    private Task recoveryTask = Task.CompletedTask;
    internal static TimeSpan RecoveryInterval => TimeSpan.FromSeconds(30);

    internal async Task CaptureRecoveryAsync()
    {
        if ((busy && activeCaseSettings is null) || Workspace.IsRunning || closeRequested || closeApproved || IsClosed || !recoveryTask.IsCompleted) return;
        try
        {
            var snapshot = ReadRecoverySnapshot(out var fields);
            if (fields.Count == 0 && IsBlankUntitledCase(snapshot)) return;
            recoveryTask = Workspace.Document.WriteRecoveryAsync(recoveryCancellation.Token, snapshot, fields);
            await recoveryTask; UpdateFileState();
            if (fields.Count > 0) ProgressText.Text = ProtocolTestUi.Text("Test.DraftInvalidInput");
        }
        catch (OperationCanceledException) when (recoveryCancellation.IsCancellationRequested) { }
        catch (Exception exception) { ProgressText.Text = ProtocolTestUi.Format("Test.DraftFailed", exception.Message); }
    }

    internal async Task RestoreRevisionAsync(TestCaseRevision revision, bool recovery)
    {
        ValidateRecoveryFields(revision);
        Workspace.ResetInputs(); Workspace.Document.Restore(revision, recovery);
        selectedRule = null; selectedParameter = -1;
        foreach (var path in revision.RecoveryFields.Keys)
        {
            if (ProtocolTestUi.FieldIndex(path, "Rules", out var rule) && rule < revision.Definition.Rules.Count) selectedRule = revision.Definition.Rules[rule].Id;
            if (ProtocolTestUi.FieldIndex(path, "Parameters", out var parameter) && parameter < revision.Definition.Parameters.Count) selectedParameter = parameter;
        }
        caseRecoveryFields.Clear();
        foreach (var field in revision.RecoveryFields.Where(p => p.Key is "EvidenceBeforeMilliseconds" or "EvidenceAfterMilliseconds")) caseRecoveryFields.Add(field.Key, field.Value);
        invalidEdits = false; RefreshDefinition();
        loading = true;
        try
        {
            var rules = Workspace.Document.Definition.Rules;
            var index = Array.FindIndex(rules.ToArray(), r => r.Id == selectedRule);
            CurrentRuleEditor?.RestoreRecovery(revision.RecoveryFields, $"Rules[{index}]");
            parameterEditor?.RestoreRecovery(revision.RecoveryFields, $"Parameters[{selectedParameter}]");
        }
        finally { loading = false; }
        invalidEdits = revision.RecoveryFields.Count > 0;
        // Keep the selected recovery after another abnormal exit, without touching the formal file.
        var snapshot = ReadRecoverySnapshot(out var fields);
        await Workspace.Document.WriteRecoveryAsync(editorSnapshot: snapshot, recoveryFields: fields); UpdateFileState();
    }

    private static void ValidateRecoveryFields(TestCaseRevision revision)
    {
        if (revision.RecoveryFields.Count == 0) return;
        var restored = new Dictionary<string, string>(StringComparer.Ordinal);
        var settings = new ProtocolCaseSettingsWindow(revision.Definition, revision.RecoveryFields);
        try { settings.ReadRecovery(revision.Definition, restored); } finally { settings.Close(); }
        var rules = new HashSet<int>(); var parameters = new HashSet<int>();
        foreach (var path in revision.RecoveryFields.Keys)
        {
            if (path is "EvidenceBeforeMilliseconds" or "EvidenceAfterMilliseconds") continue;
            if (ProtocolTestUi.FieldIndex(path, "Rules", out var rule) && rule < revision.Definition.Rules.Count) rules.Add(rule);
            else if (ProtocolTestUi.FieldIndex(path, "Parameters", out var parameter) && parameter < revision.Definition.Parameters.Count) parameters.Add(parameter);
            else throw new InvalidDataException("TEST_RECOVERY_FIELDS_UNSUPPORTED");
        }
        foreach (var i in rules)
        {
            var editor = new ProtocolRuleEditor(revision.Definition.Rules[i], [], revision.Definition.Parameters);
            editor.RestoreRecovery(revision.RecoveryFields, $"Rules[{i}]");
            editor.TryRead(out _, restored, $"Rules[{i}]");
        }
        foreach (var i in parameters)
        {
            var editor = new ProtocolParameterEditor(revision.Definition.Parameters[i], []);
            editor.RestoreRecovery(revision.RecoveryFields, $"Parameters[{i}]");
            editor.TryRead(out _, restored, $"Parameters[{i}]");
        }
        if (restored.Count != revision.RecoveryFields.Count || restored.Any(p => !revision.RecoveryFields.TryGetValue(p.Key, out var text) || text != p.Value))
            throw new InvalidDataException("TEST_RECOVERY_FIELDS_UNSUPPORTED");
    }

    private Core.ProtocolTesting.TestCaseDefinition ReadRecoverySnapshot(out Dictionary<string, string> fields)
    {
        fields = new(StringComparer.Ordinal);
        var definition = Workspace.Document.Definition;
        if (CurrentRuleEditor is not null)
        {
            var index = Array.FindIndex(definition.Rules.ToArray(), r => r.Id == CurrentRuleEditor.RuleId);
            if (!CurrentRuleEditor.TryRead(out var rule, fields, $"Rules[{index}]")) throw new InvalidOperationException("TEST_DRAFT_INVALID");
            definition = definition with { Rules = Array.AsReadOnly(definition.Rules.Select(r => r.Id == rule.Id ? rule : r).ToArray()) };
        }
        if (parameterEditor is not null && selectedParameter >= 0)
        {
            if (!parameterEditor.TryRead(out var parameter, fields, $"Parameters[{selectedParameter}]")) throw new InvalidOperationException("TEST_DRAFT_INVALID");
            definition = definition with { Parameters = Array.AsReadOnly(definition.Parameters.Select((p, i) => i == selectedParameter ? parameter : p).ToArray()) };
        }
        definition = definition with { Name = CaseNameBox.Text, UserVersion = VersionBox.Text };
        foreach (var field in caseRecoveryFields) fields[field.Key] = field.Value;
        if (activeCaseSettings is not null)
        {
            fields.Remove("EvidenceBeforeMilliseconds"); fields.Remove("EvidenceAfterMilliseconds");
            definition = activeCaseSettings.ReadRecovery(definition, fields);
        }
        return definition;
    }

    private void Versions_Click(object sender, RoutedEventArgs e)
    {
        VersionsButton.ContextMenu.PlacementTarget = VersionsButton;
        VersionsButton.ContextMenu.Placement = PlacementMode.Bottom;
        VersionsButton.ContextMenu.IsOpen = true;
    }
    private async void NewVersion_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        if (!CommitEditors()) return;
        var version = new ProtocolNewVersionWindow(Workspace.Document.Definition) { Owner = this };
        if (version.ShowDialog() != true) return;
        var dialog = await CreateCaseSaveDialogAsync(Workspace.Document.Definition with { UserVersion = version.Version });
        if (dialog.ShowDialog(this) != true) return;
        await Workspace.Document.SaveNewVersionAsync(dialog.FileName, version.Version); RefreshDefinition();
    });
    private async void History_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        if (Workspace.Document.FilePath is not { } path) { ProgressText.Text = ProtocolTestUi.Text("Test.HistoryNeedsFile"); return; }
        var history = await Workspace.Document.Revisions.GetHistoryAsync(path);
        if (history.Count == 0) { ProgressText.Text = ProtocolTestUi.Text("Test.NoHistory"); return; }
        await ChooseRevisionAsync(history, false);
    });
    private async void Recovery_Click(object sender, RoutedEventArgs e) => await ShowRecoveryAsync();
    internal Task ShowRecoveryAsync() => Command(async () =>
    {
        var scan = await Workspace.Document.Revisions.GetRecoveryAsync();
        if (scan.Failures.Count > 0)
            MessageBox.Show(this, ProtocolTestUi.Format("Test.RecoveryUnreadable", string.Join(Environment.NewLine,
                scan.Failures.Select(f => $"{f.Path}: {f.Reason}"))), ProtocolTestUi.Text("Test.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
        if (scan.Drafts.Count == 0) { ProgressText.Text = ProtocolTestUi.Text("Test.NoRecovery"); return; }
        await ChooseRevisionAsync(scan.Drafts, true);
    });

    private async Task ChooseRevisionAsync(IReadOnlyList<TestCaseRevision> revisions, bool recovery)
    {
        var dialog = new ProtocolRevisionWindow(revisions, recovery) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedRevision is not { } selected) return;
        if (dialog.Action == ProtocolRevisionAction.Restore)
        {
            if (!await ConfirmReplacementAsync()) return;
            await RestoreRevisionAsync(selected, recovery);
        }
        else if (dialog.Action == ProtocolRevisionAction.Discard)
        {
            if (MessageBox.Show(this, ProtocolTestUi.Text("Test.ConfirmIgnoreDraft"), ProtocolTestUi.Text("Test.Title"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (Workspace.Document.OwnsRecovery(selected.Id)) await Workspace.Document.DiscardRecoveryAsync();
            else await Workspace.Document.Revisions.DeleteRecoveryAsync(selected.Id);
            ProgressText.Text = ProtocolTestUi.Text("Test.DraftIgnored");
        }
        else
        {
            if (selected.RecoveryFields.Count > 0) throw new InvalidOperationException(ProtocolTestUi.Text("Test.InvalidDraftCopy"));
            var save = await CreateCaseSaveDialogAsync(selected.Definition);
            if (save.ShowDialog(this) != true) return;
            if (selected.OriginalPath is not null && string.Equals(Path.GetFullPath(save.FileName), selected.OriginalPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(ProtocolTestUi.Text("Test.RevisionCopyNeedsNewPath"));
            await Workspace.Document.Revisions.SaveAsync(save.FileName, selected.Definition);
            ProgressText.Text = ProtocolTestUi.Format("Test.RevisionCopied", save.FileName);
        }
    }
}
