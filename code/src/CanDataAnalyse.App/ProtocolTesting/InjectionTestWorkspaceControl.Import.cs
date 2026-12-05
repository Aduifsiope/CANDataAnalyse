using System.IO;
using System.Windows;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    internal void HandleDragOver(DragEventArgs e) => Input_PreviewDragOver(this, e);
    internal void HandleDrop(DragEventArgs e) => Input_PreviewDrop(this, e);
    internal bool CanAcceptInputFiles(IEnumerable<string> paths) => !busy && !Workspace.IsBusy && TryPlanDrop(paths, out _, out _);

    private void Input_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] files && CanAcceptInputFiles(files) &&
            (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    private async void Input_PreviewDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) await ImportDroppedFilesAsync(files);
    }
    internal Task ImportDroppedFilesAsync(IEnumerable<string> paths) => Command(async () =>
    {
        if (!TryPlanDrop(paths, out var dbc, out var log)) throw new InvalidDataException(ProtocolTestUi.Text("Test.Drop.Invalid"));
        await Task.Run(() =>
        {
            foreach (var path in new[] { dbc, log }.OfType<string>())
            { using var readable = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); }
        });
        if (dbc is not null && !await LoadDbcWithConfirmationAsync(dbc)) return;
        if (log is not null) SetInput(log);
        ProgressText.Text = ProtocolTestUi.Text("Test.Drop.Imported");
    });

    private static bool TryPlanDrop(IEnumerable<string> paths, out string? dbc, out string? log)
    {
        dbc = log = null;
        try
        {
            foreach (var path in paths)
            {
                var full = Path.GetFullPath(path);
                switch (Path.GetExtension(full).ToLowerInvariant())
                {
                    case ".dbc": if (dbc is not null) return false; dbc = full; break;
                    default: return false;
                }
            }
            return dbc is not null || log is not null;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}
