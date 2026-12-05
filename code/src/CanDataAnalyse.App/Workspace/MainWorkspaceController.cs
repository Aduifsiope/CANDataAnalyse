using System.IO;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Core.SignalDecoding;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Devices.Recording;

namespace CanDataAnalyse.App.Workspace;

public sealed class MainWorkspaceController
{
    private static readonly string[] Palette =
    [
        "#2563EB", "#DC2626", "#059669", "#9333EA",
        "#D97706", "#0891B2", "#DB2777", "#4F46E5",
        "#65A30D", "#EA580C", "#0F766E", "#7C3AED"
    ];

    private IReadOnlyList<SignalTreeMessageItem> _messages =
        Array.Empty<SignalTreeMessageItem>();
    private IReadOnlyList<SignalTreeMessageItem> _visibleMessages =
        Array.Empty<SignalTreeMessageItem>();
    private readonly IWorkspaceChartLoader _chartLoader;
    private string _searchText = string.Empty;
    private long _workspaceRevision;

    public MainWorkspaceController(IWorkspaceChartLoader? chartLoader = null)
    {
        _chartLoader = chartLoader ?? new WorkspaceChartLoader();
    }

    public string? DatabasePath { get; private set; }

    public CanDatabase? Database { get; private set; }

    public string? LogPath { get; private set; }

    public OnlineAscV1RecordingSetSummary? RecordingSetSummary { get; private set; }

    public string? CsvTemplatePath { get; private set; }

    public CsvTemplate? CsvTemplate { get; private set; }

    public CsvTemplateMatchResult CsvTemplateMatch { get; private set; } =
        CsvTemplateMatchResult.NotValidated;

    public CsvTemplateDiscoveryResult CsvTemplateDiscovery { get; private set; } =
        CsvTemplateDiscoveryResult.Idle;

    public bool IsCsvTemplateResolutionBusy =>
        CsvTemplateDiscovery.Status == CsvTemplateDiscoveryStatus.Searching;

    public bool RequiresCsvTemplateMatch =>
        LogPath is not null &&
        Path.GetExtension(LogPath).Equals(".csv", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<SignalTreeMessageItem> Messages => _messages;

    public IReadOnlyList<SignalTreeMessageItem> VisibleMessages => _visibleMessages;

    public bool ShowOnlySelectedSignals { get; private set; }

    public bool HideMissingMessages { get; private set; }

    public SignalTreeSortMode SignalSortMode { get; private set; } =
        SignalTreeSortMode.Id;

    public bool IsSignalPanelCollapsed { get; private set; }

    public IReadOnlyList<ChartSeriesSource> GeneratedSources { get; private set; } =
        Array.Empty<ChartSeriesSource>();

    public bool HasGeneratedResult { get; private set; }

    public long WorkspaceRevision => _workspaceRevision;

    public IReadOnlyList<SelectedSignal> SelectedSignals =>
        _messages
            .SelectMany(message => message.Signals)
            .Where(signal => signal.IsSelected)
            .Select(signal => signal.ToSelectedSignal())
            .ToArray();

    public WorkspaceOperationResult LoadDatabase(
        string filePath,
        DbcParseResult parseResult)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(parseResult);

        var error = parseResult.Diagnostics.FirstOrDefault(
            diagnostic => diagnostic.Severity == DbcDiagnosticSeverity.Error);
        if (error is not null || parseResult.Database.Messages.Count == 0)
        {
            return WorkspaceOperationResult.Failure(
                error?.Message ?? T("Workspace.NoMessages", "DBC 中没有可用报文。"));
        }

        var signalIndex = 0;
        _messages = parseResult.Database.Messages
            .Select(message =>
            {
                var signals = message.Signals.Select(signal =>
                    new SignalTreeSignalItem(
                        message,
                        signal,
                        Palette[signalIndex++ % Palette.Length]));
                return new SignalTreeMessageItem(message, signals);
            })
            .ToArray();
        RefreshVisibleMessages();
        DatabasePath = filePath;
        Database = parseResult.Database;
        AdvanceWorkspaceRevision();
        ClearCoverageState();
        RefreshVisibleMessages();
        ClearGeneratedResult();

        return WorkspaceOperationResult.Success(
            parseResult.Diagnostics.Count(
                diagnostic => diagnostic.Severity == DbcDiagnosticSeverity.Warning));
    }

    public void ApplySearch(string? searchText)
    {
        _searchText = searchText?.Trim() ?? string.Empty;
        RefreshVisibleMessages();
    }

    public void SetShowOnlySelectedSignals(bool showOnlySelectedSignals)
    {
        ShowOnlySelectedSignals = showOnlySelectedSignals;
        RefreshVisibleMessages();
    }

    public void SetHideMissingMessages(bool hideMissing)
    {
        HideMissingMessages = hideMissing;
        RefreshVisibleMessages();
    }

    public void SetSignalSortMode(SignalTreeSortMode sortMode)
    {
        if (sortMode is not SignalTreeSortMode.Id and
            not SignalTreeSortMode.Alphabetical)
        {
            throw new ArgumentOutOfRangeException(nameof(sortMode));
        }

        SignalSortMode = sortMode;
        RefreshVisibleMessages();
    }

    public void SetSignalPanelCollapsed(bool isCollapsed)
    {
        IsSignalPanelCollapsed = isCollapsed;
    }

    public void RefreshSignalVisibility()
    {
        RefreshVisibleMessages();
    }

    public void NotifySignalSelectionChanged()
    {
        AdvanceWorkspaceRevision();
        RefreshVisibleMessages();
    }

    private void RefreshVisibleMessages()
    {
        var term = _searchText;
        if (term.Length == 0)
        {
            foreach (var message in _messages)
            {
                var hasSelectedSignal = message.Signals.Any(signal => signal.IsSelected);
                var hiddenByMissing = HideMissingMessages && message.IsMissingInLatestLog;
                message.IsVisible = (!ShowOnlySelectedSignals || hasSelectedSignal) && !hiddenByMissing;
                message.IsSearchMatch = false;
                if (hasSelectedSignal || ShowOnlySelectedSignals)
                {
                    message.IsExpanded = hasSelectedSignal;
                }

                foreach (var signal in message.Signals)
                {
                    signal.IsVisible = !ShowOnlySelectedSignals || signal.IsSelected;
                    signal.IsSearchMatch = false;
                    signal.SearchOpacity = 1;
                }
            }

            _visibleMessages = SortVisibleMessages(
                _messages.Where(message => message.IsVisible));
            return;
        }

        foreach (var message in _messages)
        {
            var messageMatches = MatchesMessage(message.Definition, term);
            var hasSignalMatch = false;
            foreach (var signal in message.Signals)
            {
                var isCandidate = !ShowOnlySelectedSignals || signal.IsSelected;
                var signalMatches =
                    isCandidate &&
                    signal.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    isCandidate &&
                    signal.Unit.Contains(term, StringComparison.OrdinalIgnoreCase);
                hasSignalMatch |= signalMatches;
                signal.IsVisible = isCandidate;
                signal.IsSearchMatch = signalMatches;
                signal.SearchOpacity = messageMatches || signalMatches ? 1 : 0.42;
            }

            var hasCandidateSignal = message.Signals.Any(signal => signal.IsVisible);
            var hiddenByMissing = HideMissingMessages && message.IsMissingInLatestLog;
            message.IsVisible = hasCandidateSignal && (messageMatches || hasSignalMatch) && !hiddenByMissing;
            message.IsSearchMatch = messageMatches;
            message.IsExpanded = message.IsVisible;
        }

        _visibleMessages = SortVisibleMessages(
            _messages.Where(message => message.IsVisible));
    }

    private IReadOnlyList<SignalTreeMessageItem> SortVisibleMessages(
        IEnumerable<SignalTreeMessageItem> messages) =>
        SignalSortMode switch
        {
            SignalTreeSortMode.Id => messages
                .OrderBy(message => message.Definition.Id)
                .ThenBy(message => message.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            SignalTreeSortMode.Alphabetical => messages
                .OrderBy(message => message.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(message => message.Definition.Id)
                .ToArray(),
            _ => throw new InvalidOperationException("Unsupported signal tree sort mode.")
        };

    public void ClearSelection()
    {
        foreach (var signal in _messages.SelectMany(message => message.Signals))
        {
            signal.IsSelected = false;
        }

        AdvanceWorkspaceRevision();
        RefreshVisibleMessages();
    }

    public void SetLog(
        string filePath,
        CsvTemplate? csvTemplate,
        string? csvTemplatePath,
        OnlineAscV1RecordingSetSummary? recordingSetSummary = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        LogPath = filePath;
        RecordingSetSummary = recordingSetSummary;
        CsvTemplate = csvTemplate;
        CsvTemplatePath = csvTemplatePath;
        AdvanceWorkspaceRevision();
        ResetCsvTemplateMatch();
        CsvTemplateDiscovery = CsvTemplateDiscoveryResult.Idle;
        ClearCoverageState();
        RefreshVisibleMessages();
        ClearGeneratedResult();
    }

    public void BeginCsvTemplateDiscovery()
    {
        CsvTemplate = null;
        CsvTemplatePath = null;
        ResetCsvTemplateMatch();
        CsvTemplateDiscovery = new CsvTemplateDiscoveryResult(
            CsvTemplateDiscoveryStatus.Searching,
            null,
            Array.Empty<CsvTemplateCandidateResult>(),
            Array.Empty<CsvTemplateCandidateResult>());
        ClearCoverageState();
        RefreshVisibleMessages();
        ClearGeneratedResult();
    }

    public bool ApplyCsvTemplateDiscoveryResult(
        CsvTemplateDiscoveryResult result,
        long expectedWorkspaceRevision)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (expectedWorkspaceRevision != _workspaceRevision)
        {
            return false;
        }

        CsvTemplateDiscovery = result;
        if (result.Status == CsvTemplateDiscoveryStatus.Matched &&
            result.SelectedCandidate is
            {
                Template: not null,
                Match: { Status: CsvTemplateMatchStatus.Passed } match
            } selected)
        {
            CsvTemplate = selected.Template;
            CsvTemplatePath = selected.TemplatePath;
            CsvTemplateMatch = match;
            AdvanceWorkspaceRevision();
        }
        else
        {
            CsvTemplate = null;
            CsvTemplatePath = null;
            ResetCsvTemplateMatch();
        }

        ClearGeneratedResult();
        return true;
    }

    public void ApplyManualCsvTemplate(
        CsvTemplate template,
        string templatePath)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentException.ThrowIfNullOrWhiteSpace(templatePath);
        CsvTemplate = template;
        CsvTemplatePath = templatePath;
        CsvTemplateDiscovery = CsvTemplateDiscoveryResult.Idle;
        ResetCsvTemplateMatch();
        AdvanceWorkspaceRevision();
        ClearCoverageState();
        RefreshVisibleMessages();
        ClearGeneratedResult();
    }

    public void CancelCsvTemplateDiscovery()
    {
        CsvTemplateDiscovery = CsvTemplateDiscoveryResult.Canceled(
            CsvTemplateDiscovery.Candidates);
        CsvTemplate = null;
        CsvTemplatePath = null;
        ResetCsvTemplateMatch();
        ClearGeneratedResult();
    }

    public void UpdateCsvTemplateMatch(CsvTemplateMatchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        CsvTemplateMatch = result;
    }

    public void ResetCsvTemplateMatch()
    {
        CsvTemplateMatch = CsvTemplateMatchResult.NotValidated;
    }

    public void SetGeneratedSources(IEnumerable<ChartSeriesSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        GeneratedSources = Array.AsReadOnly(sources.ToArray());
        HasGeneratedResult = true;
    }

    public async Task<WorkspaceGenerationResult> GenerateAsync(
        IProgress<LogParseProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ValidateGenerationPrerequisites();
        var generationRevision = _workspaceRevision;

        var result = await _chartLoader.LoadAsync(
            Database!,
            new LogParseRequest(LogPath!, CsvTemplate),
            SelectedSignals,
            progress is null
                ? null
                : new Progress<LogParseProgress>(item => progress.Report(
                    item with
                    {
                        Stage = T(
                            "Workspace.ParseStage",
                            "解析日志并解码信号")
                    })),
            cancellationToken);

        var isStale = generationRevision != _workspaceRevision;
        var workspaceResult = new WorkspaceGenerationResult(
            result.Sources,
            result.ParseSummary,
            result.DecodingSummary,
            isStale);

        if (isStale)
        {
            return workspaceResult;
        }

        if (result.ParseSummary.Status == LogParseStatus.Canceled)
        {
            ClearGeneratedResult();
        }
        else
        {
            SetGeneratedSources(result.Sources);
        }

        ApplyLatestCoverage(workspaceResult);
        RefreshVisibleMessages();

        return workspaceResult;
    }

    public void ValidateFollowPrerequisites() => ValidateGenerationPrerequisites();

    public void ApplyLatestCoverage(WorkspaceGenerationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.ParseSummary.Status != LogParseStatus.Completed)
        {
            return;
        }

        var observedMessages = result.DecodingSummary.ObservedMessages.ToHashSet();
        var missingSignals = result.DecodingSummary.MissingSignals
            .Select(ChartSeriesKey.From)
            .ToHashSet();

        foreach (var message in _messages)
        {
            var messageKey = new ObservedMessageKey(
                message.Definition.Id,
                message.Definition.Format);
            var messageMissing = !observedMessages.Contains(messageKey);
            message.SetMissingInLatestLog(messageMissing);

            foreach (var signal in message.Signals)
            {
                signal.SetMissingInLatestLog(
                    messageMissing || missingSignals.Contains(signal.Key));
            }
        }

        RefreshVisibleMessages();
    }

    public void ClearCoverageState()
    {
        foreach (var message in _messages)
        {
            message.SetMissingInLatestLog(false);
            foreach (var signal in message.Signals)
            {
                signal.SetMissingInLatestLog(false);
            }
        }
    }

    public void ClearGeneratedResult()
    {
        GeneratedSources = Array.Empty<ChartSeriesSource>();
        HasGeneratedResult = false;
    }

    private void AdvanceWorkspaceRevision()
    {
        _workspaceRevision++;
    }

    private static bool MatchesMessage(
        CanMessageDefinition message,
        string term)
    {
        return message.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            message.Id.ToString().Equals(term, StringComparison.OrdinalIgnoreCase) ||
            $"0x{message.Id:X}".Equals(term, StringComparison.OrdinalIgnoreCase);
    }

    private void ValidateGenerationPrerequisites()
    {
        if (Database is null)
        {
            throw new InvalidOperationException(
                T("Workspace.RequireDbc", "请先打开有效的 DBC 文件。"));
        }

        if (LogPath is null)
        {
            throw new InvalidOperationException(
                T("Workspace.RequireLog", "请先选择 CAN 日志文件。"));
        }

        if (Path.GetExtension(LogPath).Equals(".csv", StringComparison.OrdinalIgnoreCase) &&
            CsvTemplate is null)
        {
            throw new InvalidOperationException(
                T("Workspace.RequireCsvTemplate", "CSV 日志必须选择有效模板。"));
        }

        if (RequiresCsvTemplateMatch &&
            CsvTemplateMatch.Status != CsvTemplateMatchStatus.Passed)
        {
            throw new InvalidOperationException(
                T(
                    "Workspace.CsvMatchRequired",
                    "CSV 模板匹配验证未通过，不能生成曲线。"));
        }

        if (SelectedSignals.Count == 0)
        {
            throw new InvalidOperationException(
                T("Workspace.RequireSignal", "请至少选择一个信号。"));
        }
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);
}
