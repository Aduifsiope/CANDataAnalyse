using System.IO;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed partial class ProtocolTestWorkspaceModel
{
    public string? BoundDbcError { get; private set; }

    internal async Task LoadBoundDbcAsync()
    {
        CheckEditable();
        ResetInputs();
        if (Document.Definition.Dbc is not { } binding || Document.FilePath is not { } casePath) return;
        var definition = Document.Definition;
        var found = await ProtocolCaseDbcAssets.LocateAsync(casePath, binding);
        CheckEditable();
        if (!ReferenceEquals(definition, Document.Definition) || Document.FilePath != casePath) return;
        BoundDbcError = found.Error;
        if (found.Path is not { } path) return;
        try
        {
            if (!await LoadDbcAsync(path)) BoundDbcError = "Case.Dbc.ContentChanged";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { BoundDbcError = "Case.Dbc.Unreadable"; }
    }

    internal async Task SaveCaseAsync(string path, string? newVersion = null, bool createOnly = false)
    {
        CheckEditable();
        var definition = Document.Definition;
        TestDbcBinding? prepared = null;
        if (definition.Dbc is { } binding)
        {
            var source = DbcPath;
            if (source is null && Document.FilePath is { } original)
                source = (await ProtocolCaseDbcAssets.LocateAsync(original, binding)).Path;
            if (source is not null) prepared = await ProtocolCaseDbcAssets.PrepareAsync(path, binding, source);
        }
        CheckEditable();
        if (!ReferenceEquals(Document.Definition, definition)) throw new InvalidOperationException("TEST_DOCUMENT_CHANGED");
        if (newVersion is null) await Document.SaveAsync(path, preparedDbc: prepared, createOnly: createOnly);
        else await Document.SaveNewVersionAsync(path, newVersion, preparedDbc: prepared, createOnly: createOnly);
        if (prepared is not null && Document.Definition.Dbc == prepared && Database is not null && DbcHash == prepared.Sha256)
            DbcPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, prepared.RelativePath!));
    }

    internal async Task CopyRevisionAsync(string destination, CanDataAnalyse.Core.ProtocolTesting.Storage.TestCaseRevision revision, bool createOnly = false)
    {
        var definition = revision.Definition;
        if (definition.Dbc is { } binding)
        {
            var source = revision.OriginalPath is { } original
                ? (await ProtocolCaseDbcAssets.LocateAsync(original, binding)).Path : null;
            if (source is null && string.Equals(DbcHash, binding.Sha256, StringComparison.OrdinalIgnoreCase)) source = DbcPath;
            if (source is null) throw new InvalidDataException("DBC_ASSET_REQUIRED");
            definition = definition with { Dbc = await ProtocolCaseDbcAssets.PrepareAsync(destination, binding, source) };
        }
        await Document.Revisions.SaveAsync(destination, definition, createOnly: createOnly);
    }
}
