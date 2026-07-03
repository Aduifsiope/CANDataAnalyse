using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Workspace;

public sealed class CsvTemplateMatchService : IDisposable
{
    private readonly MainWorkspaceController _controller;
    private readonly Func<string, CsvTemplate, CancellationToken, CsvTemplateMatchResult> _validate;
    private CancellationTokenSource? _cancellation;
    private int _runId;

    public CsvTemplateMatchService(MainWorkspaceController controller)
        : this(
            controller,
            (path, template, token) =>
                new CsvTemplateMatchValidator().Validate(path, template, cancellationToken: token))
    {
    }

    public CsvTemplateMatchService(
        MainWorkspaceController controller,
        Func<string, CsvTemplate, CancellationToken, CsvTemplateMatchResult> validate)
    {
        _controller = controller;
        _validate = validate;
    }

    public event EventHandler<CsvTemplateMatchResult>? MatchChanged;

    public void StartIfNeeded()
    {
        CancelRunningOnly(invalidateCurrentRun: true);
        if (!_controller.RequiresCsvTemplateMatch ||
            _controller.LogPath is null ||
            _controller.CsvTemplate is null)
        {
            return;
        }

        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        var runId = Interlocked.Increment(ref _runId);
        var logPath = _controller.LogPath;
        var template = _controller.CsvTemplate;
        Update(CsvTemplateMatchResult.Validating);

        _ = Task.Run(() =>
        {
            try
            {
                var result = _validate(logPath, template, token);
                token.ThrowIfCancellationRequested();
                UpdateIfCurrent(runId, result);
            }
            catch (OperationCanceledException)
            {
                UpdateIfCurrent(runId, CsvTemplateMatchResult.Canceled);
            }
            catch (Exception exception)
            {
                UpdateIfCurrent(runId, CsvTemplateMatchResult.Failed(
                    0,
                    0,
                    0,
                    new[]
                    {
                        new CsvTemplateMatchIssue(
                            LocalizationRuntime.GetStringOrFallback(
                                "CsvMatch.Category",
                                "CSV 模板匹配"),
                            exception.Message,
                            1)
                    }));
            }
        }, CancellationToken.None);
    }

    public void Cancel()
    {
        if (_cancellation is null)
        {
            return;
        }

        Interlocked.Increment(ref _runId);
        _cancellation.Cancel();
        _cancellation.Dispose();
        _cancellation = null;
        Update(CsvTemplateMatchResult.Canceled);
    }

    public void Dispose()
    {
        CancelRunningOnly(invalidateCurrentRun: true);
    }

    private void CancelRunningOnly(bool invalidateCurrentRun)
    {
        if (invalidateCurrentRun)
        {
            Interlocked.Increment(ref _runId);
        }

        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;
    }

    private void Update(CsvTemplateMatchResult result)
    {
        _controller.UpdateCsvTemplateMatch(result);
        MatchChanged?.Invoke(this, result);
    }

    private void UpdateIfCurrent(int runId, CsvTemplateMatchResult result)
    {
        if (Volatile.Read(ref _runId) == runId)
        {
            Update(result);
        }
    }
}
