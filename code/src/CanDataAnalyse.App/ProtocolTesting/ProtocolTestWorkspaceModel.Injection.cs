using System.IO;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed partial class ProtocolTestWorkspaceModel
{
    public bool IsInjectionOperation => Volatile.Read(ref activeOperation) == 4;
    public BmsInjectionSuiteProgressState? InjectionProgress { get; private set; }
    public StoredBmsInjectionRun? LastInjectionRun { get; private set; }
    public TestCaseDefinition? InjectionDefinition { get; private set; }
    public StoredBmsInjectionRun? OpenedInjectionRun { get; private set; }
    public TestCaseDefinition? OpenedInjectionDefinition { get; private set; }
    private BmsInjectionRunPresentation? currentInjectionPresentation;
    internal BmsInjectionRunPresentation? CurrentInjectionPresentation => Volatile.Read(ref currentInjectionPresentation);

    internal void ForgetInjectionResult(string directory)
    {
        if (BmsInjectionResultLibrary.IsSameDirectory(LastInjectionRun?.DirectoryPath, directory))
        {
            LastInjectionRun = null;
            InjectionDefinition = null;
            InjectionProgress = null;
        }
        if (BmsInjectionResultLibrary.IsSameDirectory(OpenedInjectionRun?.DirectoryPath, directory))
        {
            OpenedInjectionRun = null;
            OpenedInjectionDefinition = null;
        }
    }

    public async Task<StoredBmsInjectionRun> RunInjectionAsync(BmsInjectionRunRequest request)
    {
        var finished = BeginOperation(4);
        try
        {
            if (OnlineWorkspace is null) throw new InvalidOperationException("ONLINE_SOURCE_UNAVAILABLE");
            if (Document.IsDirty || Document.FilePath is null) throw new InvalidOperationException("TEST_SAVE_REQUIRED");
            if (DbcPath is null) throw new InvalidOperationException("DBC_REQUIRED");
            var frozen = TestCaseSnapshot.Detach(Document.Definition);
            request = request with { Definition = frozen, DbcPath = DbcPath, SourceCase = Document.SourceCase,
                SelectedTestIds = request.SelectedTestIds?.ToArray(),
                InjectionOverrides = request.InjectionOverrides?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
                ParameterOverrides = request.ParameterOverrides?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal) };
            cancellation = new();
            if (disposed != 0) cancellation.Cancel();
            InjectionProgress = new();
            Volatile.Write(ref currentInjectionPresentation, null);
            var saved = await Task.Run(() => BmsInjectionOnlineRunService.RunAsync(OnlineWorkspace, request,
                cancellation.Token, resultFiles, InjectionProgress, prepared => Volatile.Write(ref currentInjectionPresentation, prepared)));
            LastInjectionRun = saved; InjectionDefinition = saved.Presentation!.Definition;
            return saved;
        }
        finally
        {
            cancellation?.Dispose(); cancellation = null;
            Volatile.Write(ref currentInjectionPresentation, null);
            Interlocked.Exchange(ref activeOperation, 0); finished.TrySetResult();
        }
    }

    public async Task OpenInjectionResultsAsync(string directory)
    {
        var finished = BeginOperation(5);
        using var source = new CancellationTokenSource(); resultLoadingCancellation = source; IsLoadingResults = true;
        if (disposed != 0) source.Cancel();
        try
        {
            var reopened = await Task.Run(() => BmsInjectionOnlineRunService.OpenAsync(directory, source.Token));
            source.Token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed != 0, this);
            var completion = reopened.Completion;
            var execution = new BmsInjectionSuiteExecution(completion?.End ?? BmsInjectionSuiteEnd.InternalError,
                reopened.Items.Select(item => item.Execution).ToArray(), completion?.ErrorCode ?? (completion is null ? "INJECTION_RESULT_UNFINALIZED" : null));
            OpenedInjectionRun = new(Path.GetFullPath(directory), completion?.RunId ?? reopened.Items.FirstOrDefault()?.RunId ?? Guid.Empty,
                execution, completion is not null, execution.ErrorCode) { ChannelIndex = reopened.ChannelIndex, Presentation = reopened.Presentation };
            OpenedInjectionDefinition = reopened.Presentation!.Definition;
        }
        finally
        {
            resultLoadingCancellation = null; IsLoadingResults = false;
            Interlocked.Exchange(ref activeOperation, 0); finished.TrySetResult();
        }
    }
}
