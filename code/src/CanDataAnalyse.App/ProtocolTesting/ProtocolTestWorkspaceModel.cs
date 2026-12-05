using System.IO;
using System.Security.Cryptography;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record ProtocolSignalChoice(TestSignalReference Reference, CanMessageDefinition Message, CanSignalDefinition Signal)
{
    public bool IsEnum => Signal.ValueDescriptions.Count > 0;
    public bool IsAvailable => true;
    public string DisplayIdentity => ProtocolSignalIdentityText.Signal(Reference);
    public override string ToString() => $"0x{Reference.MessageId:X} / {Reference.MessageName} / {Reference.SignalName}";
}

internal sealed partial class ProtocolTestWorkspaceModel(IProtocolResultFileFactory? resultFiles = null, ProtocolTestDocument? document = null,
    IProgress<ProtocolRunProgress>? runObserver = null, OnlineCanWorkspaceService? onlineWorkspace = null,
    TimeProvider? onlineTime = null) : IAsyncDisposable
{
    private readonly OnlineProtocolTestCoordinator? onlineCoordinator = onlineWorkspace is null ? null : new(onlineWorkspace, onlineTime, resultFiles);
    public OnlineCanWorkspaceService? OnlineWorkspace => onlineWorkspace;
    public OnlineProtocolTestRun? OnlineRun { get; private set; }
    public Task<bool> OnlineStarted { get; private set; } = Task.FromResult(false);
    public bool IsOnlineOperation => Volatile.Read(ref activeOperation) == 3;
    public ProtocolTestDocument Document { get; } = document ?? new();
    public CanDatabase? Database { get; private set; }
    public string? DbcPath { get; private set; }
    public string? DbcHash { get; private set; }
    public string? LogPath { get; private set; }
    public CsvTemplate? CsvTemplate { get; private set; }
    public IReadOnlyList<ProtocolSignalChoice> Signals { get; private set; } = [];
    public IReadOnlyList<DbcParseDiagnostic> DbcDiagnostics { get; private set; } = [];
    public ProtocolRunProgressState Progress { get; private set; } = new();
    public StoredProtocolRun? LastRun { get; private set; }
    public ProtocolRunResultReader? Results { get; private set; }
    public bool IsRunning => Volatile.Read(ref activeOperation) is 1 or 3 or 4 or 6;
    public bool IsBusy => Volatile.Read(ref activeOperation) != 0;
    public bool IsLoadingResults { get; private set; }
    public bool ResultsLoadCanceled { get; private set; }
    private int activeOperation;
    private readonly object operationGate = new();
    private int disposed;
    private CancellationTokenSource? cancellation;
    private CancellationTokenSource? resultLoadingCancellation;
    private int cancelResultsRequested;
    private Task<StoredProtocolRun>? runTask;
    private TaskCompletionSource? operationFinished;

    public void ResetInputs()
    {
        CheckEditable();
        Database = null; DbcPath = DbcHash = LogPath = null; CsvTemplate = null; Signals = []; DbcDiagnostics = [];
        BoundDbcError = null;
    }

    public async Task<bool> LoadDbcAsync(string path, bool confirmChangedBinding = false)
    {
        CheckEditable();
        var definition = Document.Definition;
        var loaded = await Task.Run(async () =>
        {
            await using var guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(guard)).ToLowerInvariant();
            var parsed = new CustomDbcParser().ParseFile(path);
            return (hash, parsed);
        });
        CheckEditable();
        if (!ReferenceEquals(definition, Document.Definition)) throw new InvalidOperationException("TEST_DOCUMENT_CHANGED");
        if (Document.Definition.Dbc is { } binding && !string.Equals(binding.Sha256, loaded.hash, StringComparison.OrdinalIgnoreCase) && !confirmChangedBinding) return false;
        Database = loaded.parsed.Database;
        DbcDiagnostics = loaded.parsed.Diagnostics;
        DbcPath = Path.GetFullPath(path); DbcHash = loaded.hash;
        BoundDbcError = null;
        Signals = Array.AsReadOnly(Database.Messages.SelectMany(m => m.Signals.Select(s => new ProtocolSignalChoice(
            new(m.Id, m.Format, m.ProtocolRule.RequiredProtocol, m.Name, s.Name, s.Unit), m, s))).ToArray());
        if (!string.Equals(Document.Definition.Dbc?.Sha256, DbcHash, StringComparison.OrdinalIgnoreCase))
            Document.Edit(Document.Definition with { Dbc = new(Path.GetFileName(path), DbcHash) });
        return true;
    }

    public void SetInput(string path, CsvTemplate? template = null)
    {
        CheckEditable();
        LogPath = Path.GetFullPath(path);
        CsvTemplate = template;
    }
    public IReadOnlyList<TestCaseIssue> Validate()
        => Validate(Document.Definition, Database, DbcHash, DbcDiagnostics);

    public Task<IReadOnlyList<TestCaseIssue>> ValidateAsync(IReadOnlyCollection<Guid>? selectedInjectionTestIds = null)
    {
        var definition = Document.Definition; var database = Database; var hash = DbcHash; var diagnostics = DbcDiagnostics;
        var selected = selectedInjectionTestIds?.ToArray();
        return Task.Run(() => Validate(definition, database, hash, diagnostics, selected));
    }

    private static IReadOnlyList<TestCaseIssue> Validate(TestCaseDefinition definition, CanDatabase? database, string? hash,
        IReadOnlyList<DbcParseDiagnostic> diagnostics, IReadOnlyCollection<Guid>? selectedInjectionTestIds = null)
    {
        if (database is null || hash is null) return [new("DBC_REQUIRED", null, "Dbc")];
        var issues = definition.FormatVersion == TestCaseDefinition.InjectionFormatVersion
            ? BmsInjectionSuitePreflight.Prepare(definition, database, hash, selectedTestIds: selectedInjectionTestIds).Issues.ToList()
            : ProtocolRunConfigurationValidator.Validate(definition, database, hash).ToList();
        if (diagnostics.Any(d => d.Severity == DbcDiagnosticSeverity.Error)) issues.Add(new("DBC_PARSE_INVALID", null, "Dbc"));
        return issues.AsReadOnly();
    }

    public async Task<StoredProtocolRun> RunAsync(string resultDirectory, IReadOnlyDictionary<string, TestOperand>? overrides = null)
    {
        var finished = BeginOperation(1);
        ProtocolRunResultReader? opened = null;
        try
        {
            if (Document.IsDirty || Document.FilePath is null) throw new InvalidOperationException("TEST_SAVE_REQUIRED");
            if (DbcPath is null || LogPath is null) throw new InvalidOperationException("TEST_INPUT_REQUIRED");
            if (Path.GetExtension(LogPath).Equals(".csv", StringComparison.OrdinalIgnoreCase) && CsvTemplate is null)
                throw new InvalidOperationException("CSV_TEMPLATE_REQUIRED");
            cancellation = new();
            if (disposed != 0) cancellation.Cancel();
            var token = cancellation.Token;
            // Document revisions own immutable collections. Freeze caller-owned inputs before yielding.
            var definition = Document.Definition; var dbcPath = DbcPath; var database = Database; var hash = DbcHash; var diagnostics = DbcDiagnostics;
            var sourceCase = Document.SourceCase;
            var input = OfflineProtocolTestService.FreezeInput(new(LogPath, CsvTemplate));
            var frozenOverrides = overrides?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            Interlocked.Exchange(ref cancelResultsRequested, 0);
            Progress = new();
            var issues = await Task.Run(() => Validate(definition, database, hash, diagnostics), token);
            token.ThrowIfCancellationRequested();
            if (issues.Count != 0) throw new ProtocolTestConfigurationException(issues);
            var progress = runObserver is null ? (IProgress<ProtocolRunProgress>)Progress : new ObservedProgress(Progress, runObserver);
            runTask = Task.Run(() => new OfflineProtocolTestService().RunToStoreAsync(definition, dbcPath,
                input, resultDirectory, token, frozenOverrides, fileFactory: resultFiles, progress: progress, sourceCase: sourceCase), token);
            var saved = await runTask;
            var loadCanceled = false;
            if (disposed == 0)
            {
                // Loading is separate from the completed run and needs a fresh cancellation lifetime.
                resultLoadingCancellation = new(); IsLoadingResults = true;
                if (disposed != 0 || Volatile.Read(ref cancelResultsRequested) != 0) resultLoadingCancellation.Cancel();
                try { opened = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath, resultLoadingCancellation.Token); }
                catch (OperationCanceledException) when (resultLoadingCancellation.IsCancellationRequested) { loadCanceled = true; }
                finally { IsLoadingResults = false; }
            }
            // A failed startup must not retire the previous verified result or its view.
            if (Results is not null) await Results.DisposeAsync();
            Results = opened; opened = null; LastRun = saved; ResultsLoadCanceled = loadCanceled;
            return saved;
        }
        finally
        {
            try { if (opened is not null) await opened.DisposeAsync(); }
            finally
            {
                resultLoadingCancellation?.Dispose(); resultLoadingCancellation = null; IsLoadingResults = false;
                cancellation?.Dispose(); cancellation = null; runTask = null; Interlocked.Exchange(ref activeOperation, 0); finished.TrySetResult();
            }
        }
    }

    public void Cancel()
    {
        // Completion may be reported just before the continuation starts loading results.
        if (IsLoadingResults || Progress.Latest?.Stage == ProtocolRunStage.Finished || IsOnlineOperation && OnlineRun?.Completion.IsCompleted == true)
            Interlocked.Exchange(ref cancelResultsRequested, 1);
        TryCancel(cancellation); TryCancel(resultLoadingCancellation); OnlineRun?.RequestStop();
    }

    public async Task<StoredProtocolRun> RunOnlineAsync(OnlineProtocolTestRequest request)
    {
        var finished = BeginOperation(3);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        OnlineStarted = started.Task; OnlineRun = null;
        ProtocolRunResultReader? opened = null;
        try
        {
            if (onlineCoordinator is null) throw new InvalidOperationException("ONLINE_SOURCE_UNAVAILABLE");
            if (Document.IsDirty || Document.FilePath is null) throw new InvalidOperationException("TEST_SAVE_REQUIRED");
            if (DbcPath is null) throw new InvalidOperationException("DBC_REQUIRED");
            cancellation = new();
            if (disposed != 0) cancellation.Cancel();
            Progress = new(); Interlocked.Exchange(ref cancelResultsRequested, 0);
            OnlineRun = await onlineCoordinator.StartAsync(request with
            { Definition = Document.Definition, DbcPath = DbcPath, SourceCase = Document.SourceCase }, cancellation.Token);
            if (cancellation.IsCancellationRequested) OnlineRun.RequestStop();
            started.TrySetResult(true);
            var saved = await OnlineRun.Completion;
            var loadCanceled = false;
            if (disposed == 0)
            {
                resultLoadingCancellation = new(); IsLoadingResults = true;
                if (disposed != 0 || Volatile.Read(ref cancelResultsRequested) != 0) resultLoadingCancellation.Cancel();
                try { opened = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath, resultLoadingCancellation.Token); }
                catch (OperationCanceledException) when (resultLoadingCancellation.IsCancellationRequested) { loadCanceled = true; }
                finally { IsLoadingResults = false; }
            }
            if (Results is not null) await Results.DisposeAsync();
            Results = opened; opened = null; LastRun = saved; ResultsLoadCanceled = loadCanceled;
            return saved;
        }
        finally
        {
            try { if (opened is not null) await opened.DisposeAsync(); }
            finally
            {
                started.TrySetResult(false);
                resultLoadingCancellation?.Dispose(); resultLoadingCancellation = null; IsLoadingResults = false;
                cancellation?.Dispose(); cancellation = null; Interlocked.Exchange(ref activeOperation, 0); finished.TrySetResult();
            }
        }
    }
    private static void TryCancel(CancellationTokenSource? source)
    {
        try { source?.Cancel(); }
        catch (ObjectDisposedException) { /* A concurrent completion already released the cancellation source. */ }
    }
    public async Task OpenResultsAsync(string directory)
    {
        var finished = BeginOperation(2);
        using var source = new CancellationTokenSource(); resultLoadingCancellation = source; IsLoadingResults = true;
        if (disposed != 0) source.Cancel();
        ProtocolRunResultReader? opened = null;
        try
        {
            opened = await ProtocolRunResultReader.OpenAsync(directory, source.Token);
            source.Token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed != 0, this);
            if (Results is not null) await Results.DisposeAsync();
            Results = opened;
            opened = null;
            LastRun = null;
            ResultsLoadCanceled = false;
        }
        finally
        {
            if (opened is not null) await opened.DisposeAsync();
            resultLoadingCancellation = null; IsLoadingResults = false;
            Interlocked.Exchange(ref activeOperation, 0); finished.TrySetResult();
        }
    }
    private Task? disposalTask;
    private bool coordinatorDisposed, resultsDisposed;
    public ValueTask DisposeAsync()
    {
        lock (operationGate)
        {
            disposed = 1;
            if (disposalTask is null || disposalTask.IsFaulted || disposalTask.IsCanceled)
            {
                var pending = operationFinished?.Task;
                disposalTask = Task.Run(() => DisposeCoreAsync(pending));
            }
            return new(disposalTask);
        }
    }
    private async Task DisposeCoreAsync(Task? pending)
    {
        Cancel();
        if (pending is not null) await pending.ConfigureAwait(false);
        if (!coordinatorDisposed && onlineCoordinator is not null) await onlineCoordinator.DisposeAsync().ConfigureAwait(false);
        coordinatorDisposed = true;
        if (!resultsDisposed && Results is not null) await Results.DisposeAsync().ConfigureAwait(false);
        resultsDisposed = true;
    }
    private TaskCompletionSource BeginOperation(int kind)
    {
        lock (operationGate)
        {
            ObjectDisposedException.ThrowIf(disposed != 0, this);
            if (IsBusy) throw new InvalidOperationException("TEST_ALREADY_RUNNING");
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            operationFinished = finished; Volatile.Write(ref activeOperation, kind); return finished;
        }
    }
    private void CheckEditable()
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        if (IsBusy) throw new InvalidOperationException("TEST_ALREADY_RUNNING");
    }
    private sealed class ObservedProgress(ProtocolRunProgressState state, IProgress<ProtocolRunProgress> observer) : IProgress<ProtocolRunProgress>
    {
        public void Report(ProtocolRunProgress value) { state.Report(value); observer.Report(value); }
    }
}
