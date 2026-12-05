using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using Microsoft.Win32;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl : UserControl, IAsyncDisposable
{
    internal ProtocolTestWorkspaceModel Workspace { get; }
    internal ProtocolRuleEditor? CurrentRuleEditor { get; private set; }
    private ProtocolParameterEditor? parameterEditor;
    private Guid? selectedRule;
    private int selectedParameter = -1;
    private bool loading = true, busy, invalidEdits, closeApproved, closeRequested;
    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer recoveryTimer;
    private readonly LocalizationSubscription localization;
    private TaskCompletionSource? runFinished;
    private TaskCompletionSource? commandFinished;
    private string? resultCommandStatus;
    private readonly Dictionary<DataGridColumn, string> columnHeaderKeys = [];
    private IReadOnlyList<TestCaseIssue>? validationIssues;
    private readonly ProtocolCaseLibrary caseLibrary;
    public bool IsClosed { get; private set; }

    public InjectionTestWorkspaceControl() : this(new(onlineWorkspace: (Application.Current as App)?.OnlineCanIfInitialized)) { }
    internal InjectionTestWorkspaceControl(ProtocolTestWorkspaceModel workspace, ProtocolCaseLibrary? caseLibrary = null)
    {
        Workspace = workspace;
        if (IsBlankUntitledCase(Workspace.Document.Definition)) Workspace.Document.New(CreateInjectionDefinition());
        RequireInjectionDocument(Workspace.Document.Definition);
        this.caseLibrary = caseLibrary ?? new();
        InitializeComponent();
        WorkspaceTabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != WorkspaceTabs) return;
            SyncWorkspaceNavigation();
            UpdateAvailability();
        };
        CaseNameBox.FontSize = VersionBox.FontSize = TextPresentation.BodySize;
        CaseNameBox.FontWeight = VersionBox.FontWeight = FontWeights.Normal;
        EvidenceText.SizeChanged += (_, _) => SizeEvidenceColumns();
        SizeChanged += (_, _) => SummaryGrid.MaxHeight = Math.Clamp(60 + (ActualHeight - 650) * .6, 60, 150);
        ProtocolTestUi.WrapIssues(IssueList);
        if (TryFindResource("RoundedButtonStyle") is Style sharedButtonStyle && Resources[typeof(Button)] is Style localButtonStyle)
        {
            var commandStyle = new Style(typeof(Button), sharedButtonStyle);
            foreach (var setter in localButtonStyle.Setters.OfType<Setter>()) commandStyle.Setters.Add(new Setter(setter.Property, setter.Value));
            Resources[typeof(Button)] = commandStyle;
            if (Resources["CompactCommandButton"] is Style localCompactStyle)
            {
                var compactStyle = new Style(typeof(Button), commandStyle);
                foreach (var setter in localCompactStyle.Setters.OfType<Setter>()) compactStyle.Setters.Add(new Setter(setter.Property, setter.Value));
                Resources["CompactCommandButton"] = compactStyle;
            }
        }
        ProtocolTestUi.AttachFallback(this);
        RegisterColumnHeaders();
        localization = new(() =>
        {
            if (InjectionEditor is not null && !invalidEdits) RefreshInjectionEditor();
            InjectionExecution?.RefreshLanguage(); InjectionHistory?.RefreshLanguage();
            CurrentRuleEditor?.RefreshLanguage();
            if (parameterEditor is not null) ProtocolTestUi.RefreshChoices(parameterEditor);
            RefreshRows(); RefreshInputLabels(); RefreshResultLabels(); UpdateFileState(); RefreshProgress();
            RefreshColumnHeaders();
            if (!Workspace.IsBusy && resultCommandStatus is not null) ProgressText.Text = ProtocolTestUi.Text(resultCommandStatus);
            var wasLoading = loading; loading = true;
            try
            {
                foreach (var box in new[] { ResultRuleBox, ResultKindBox, ResultStateBox })
                {
                    var selected = box.SelectedItem; box.Items.Refresh(); box.SelectedItem = null; box.SelectedItem = selected;
                }
            }
            finally { loading = wasLoading; }
            InstanceGrid.Items.Refresh();
            SummaryGrid.Items.Refresh();
            IssueList.Items.Refresh();
            var sourceIndex = SourceBox.SelectedIndex; RefreshEvidence();
            if (sourceIndex >= 0 && sourceIndex < SourceBox.Items.Count) SourceBox.SelectedIndex = sourceIndex;
        });
        timer = new(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => RefreshProgress(), Dispatcher);
        timer.Stop();
        recoveryTimer = new(RecoveryInterval, DispatcherPriority.Background, async (_, _) => await CaptureRecoveryAsync(), Dispatcher);
        recoveryTimer.Start();
        IsVisibleChanged += (_, _) => SetWorkspaceVisible(IsVisible && Window.GetWindow(this)?.WindowState != WindowState.Minimized);
        loading = false;
        RefreshDefinition(); RefreshResultLabels(); WorkspaceTabs.SelectedItem = InjectionExecutionTab; SyncWorkspaceNavigation(); UpdateAvailability();
    }

    private void WorkspaceNavigation_Click(object sender, RoutedEventArgs e)
    {
        if (sender == ExecutionNavigationButton) WorkspaceTabs.SelectedItem = InjectionExecutionTab;
        else if (sender == DesignNavigationButton) WorkspaceTabs.SelectedItem = RulesTab;
        else if (sender == HistoryNavigationButton) WorkspaceTabs.SelectedItem = InjectionHistoryTab;
    }

    private void SyncWorkspaceNavigation()
    {
        ExecutionNavigationButton.IsChecked = WorkspaceTabs.SelectedItem == InjectionExecutionTab;
        DesignNavigationButton.IsChecked = WorkspaceTabs.SelectedItem == RulesTab;
        HistoryNavigationButton.IsChecked = WorkspaceTabs.SelectedItem == InjectionHistoryTab;
        HistoryNavigationButton.Visibility = InjectionHistoryTab.Visibility;
    }

    internal void SetDefinition(TestCaseDefinition definition)
    {
        RequireInjectionDocument(definition);
        Workspace.ResetInputs(); Workspace.Document.New(definition);
        caseRecoveryFields.Clear();
        selectedRule = null; selectedParameter = -1; invalidEdits = false; RefreshDefinition(resetExecution: true);
    }
    internal async Task<bool> LoadDbcAsync(string path, bool confirmChangedBinding = false)
    {
        if (!CommitEditors()) throw new InvalidOperationException("TEST_EDITOR_NUMBER_INVALID");
        var previousHash = Workspace.Document.Definition.Dbc?.Sha256;
        var loaded = await Workspace.LoadDbcAsync(path, confirmChangedBinding);
        if (loaded)
        {
            RefreshDefinition(); RefreshInputLabels();
            if (previousHash is not null && previousHash != Workspace.DbcHash) ShowIssues(await Workspace.ValidateAsync());
        }
        return loaded;
    }
    internal void SetInput(string path, CsvTemplate? template = null) { Workspace.SetInput(path, template); RefreshInputLabels(); }
    internal async Task SaveDocumentAsync(string? path = null)
    {
        if (!await SaveCurrentCaseAsync(path)) throw new InvalidOperationException("TEST_EDITOR_NUMBER_INVALID");
    }
    private async Task<bool> SaveCurrentCaseAsync(string? path = null)
    {
        if (!CommitEditors()) return false;
        var existing = path ?? Workspace.Document.FilePath;
        await Workspace.SaveCaseAsync(existing ?? caseLibrary.NewSavePath(Workspace.Document.Definition), createOnly: existing is null);
        RefreshInputLabels(); UpdateFileState();
        return true;
    }
    internal async Task<StoredProtocolRun> RunTestsAsync(string resultDirectory, IReadOnlyDictionary<string, TestOperand>? overrides = null)
    {
        resultCommandStatus = null;
        if (!CommitEditors()) throw new InvalidOperationException("TEST_EDITOR_NUMBER_INVALID");
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); runFinished = finished;
        var keepPreviousView = Workspace.Results is not null || Workspace.LastRun is not null;
        var previousProgress = RunProgressBar.Value; var previousIndeterminate = RunProgressBar.IsIndeterminate;
        var newRunCompleted = false;
        pageCancellation?.Cancel();
        if (!keepPreviousView) { ClearDisplayedResults(); ResultSummaryText.Text = ProtocolTestUi.Text("Test.Running"); }
        busy = true; UpdateAvailability();
        try
        {
            var running = Workspace.RunAsync(resultDirectory, overrides);
            UpdateAvailability();
            var saved = await running;
            newRunCompleted = true; ClearDisplayedResults();
            await RefreshResultsAsync();
            WorkspaceTabs.SelectedItem = ResultsTab;
            if (Workspace.ResultsLoadCanceled)
            {
                ResultSummaryText.Text = ProtocolTestUi.Text("Test.ResultLoadingCanceled");
                ResultSummaryText.ToolTip = saved.DirectoryPath; ProgressText.Text = ResultSummaryText.Text;
            }
            else ProgressText.Text = ProtocolTestUi.Text("Test.End." + saved.Summary.EndReason);
            return saved;
        }
        catch (OperationCanceledException)
        {
            ProgressText.Text = ProtocolTestUi.Text("Test.End.Canceled");
            if (!keepPreviousView) ResultSummaryText.Text = ProtocolTestUi.Text("Test.StartupCanceled");
            throw;
        }
        finally
        {
            busy = false; finished.TrySetResult(); UpdateAvailability(); UpdateFileState();
            if (keepPreviousView && !newRunCompleted)
            { RunProgressBar.IsIndeterminate = previousIndeterminate; RunProgressBar.Value = previousProgress; }
            else if (Workspace.Results is null)
            {
                RunProgressBar.IsIndeterminate = false; RunProgressBar.Value = 0;
                if (ResultSummaryText.Text == ProtocolTestUi.Text("Test.Running")) ResultSummaryText.Text = ProtocolTestUi.Text("Test.NoResults");
            }
        }
    }

    private void ClearDisplayedResults()
    {
        pageCancellation?.Cancel(); ResetPageOffsets(); DisplayedAssertions = []; InstanceGrid.ItemsSource = null; SummaryGrid.ItemsSource = null;
        SourceBox.ItemsSource = null; EvidenceText.Document.Blocks.Clear(); EvidencePageControls.Visibility = Visibility.Collapsed;
        RunVerdictText.Visibility = Visibility.Collapsed; RunVerdictBanner.Background = System.Windows.Media.Brushes.White;
    }

    private bool CommitEditors(bool report = true, bool includeCaseSettings = true)
    {
        if (loading) return true;
        if (includeCaseSettings && caseRecoveryFields.Count > 0)
        { if (report) ProgressText.Text = ProtocolTestUi.Text("Test.SettingsNeedCorrection"); invalidEdits = true; return false; }
        var definition = Workspace.Document.Definition;
        if (CurrentRuleEditor is not null)
        {
            if (!CurrentRuleEditor.TryRead(out var rule)) return Invalid();
            definition = definition with { Rules = Array.AsReadOnly(definition.Rules.Select(r => r.Id == rule.Id ? rule : r).ToArray()) };
        }
        if (parameterEditor is not null && selectedParameter >= 0 && selectedParameter < definition.Parameters.Count)
        {
            if (!parameterEditor.TryRead(out var parameter)) return Invalid();
            definition = definition with { Parameters = Array.AsReadOnly(definition.Parameters.Select((p, i) => i == selectedParameter ? parameter : p).ToArray()) };
        }
        if (!ReadInjectionEditors(definition, out definition)) return Invalid();
        if (!BmsInjectionSuiteSettingsWindow.TryReadPolicy(AvailabilityDeviationBox.Text, AvailabilityConsecutiveBox.Text,
                out var availability, out var availabilityError))
        {
            AvailabilityErrorText.Text = availabilityError;
            return Invalid();
        }
        AvailabilityErrorText.Text = "";
        definition = definition with { InjectionSuite = definition.InjectionSuite! with { DataAvailability = availability } };
        definition = definition with { Name = CaseNameBox.Text, UserVersion = VersionBox.Text };
        Workspace.Document.Edit(definition); invalidEdits = false; validationIssues = null;
        InjectionExecution?.RefreshDraft(Workspace.Document.Definition);
        foreach (var row in RuleGrid.Items.OfType<RuleRow>()) row.Refresh();
        foreach (var row in ParameterGrid.Items.OfType<ParameterRow>()) row.Refresh();
        UpdateFileState(); return true;
        bool Invalid()
        {
            invalidEdits = true; UpdateFileState();
            if (report) ProgressText.Text = ProtocolTestUi.Text("Test.InvalidNumber");
            return false;
        }
    }
    private void Editor_Changed(object? sender, EventArgs e) => CommitEditors(false);
    private void Metadata_Changed(object sender, TextChangedEventArgs e)
    {
        SuiteNameSummaryText.Text = CaseNameBox.Text;
        VersionSummaryText.Text = string.IsNullOrWhiteSpace(VersionBox.Text) ? string.Empty : "V" + VersionBox.Text;
        if (!loading) CommitEditors(false);
    }

    private void RefreshDefinition(bool resetExecution = false)
    {
        validationIssues = null; IssueList.ItemsSource = null; IssueList.Visibility = Visibility.Collapsed;
        loading = true;
        CaseNameBox.Text = Workspace.Document.Definition.Name; VersionBox.Text = Workspace.Document.Definition.UserVersion;
        SuiteNameSummaryText.Text = Workspace.Document.Definition.Name;
        VersionSummaryText.Text = string.IsNullOrWhiteSpace(Workspace.Document.Definition.UserVersion)
            ? string.Empty : "V" + Workspace.Document.Definition.UserVersion;
        AvailabilityDeviationBox.Text = ProtocolTestUi.Numeric(Workspace.Document.Definition.InjectionSuite!.DataAvailability.AllowedPeriodDeviationPercent);
        AvailabilityConsecutiveBox.Text = Workspace.Document.Definition.InjectionSuite.DataAvailability.ConsecutiveExceededIntervals.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AvailabilityErrorText.Text = "";
        RefreshRows(); BuildRuleEditor(); BuildParameterEditor(); RefreshInjectionEditor(resetExecution);
        loading = false; RefreshInputLabels(); UpdateFileState(); UpdateAvailability();
    }
    private void RefreshRows()
    {
        var wasLoading = loading; loading = true;
        RuleGrid.ItemsSource = Workspace.Document.Definition.Rules.Select(r => new RuleRow(this, r.Id)).ToArray();
        RuleGrid.SelectedItem = RuleGrid.Items.OfType<RuleRow>().FirstOrDefault(r => r.Id == selectedRule) ?? RuleGrid.Items.OfType<RuleRow>().FirstOrDefault();
        selectedRule = (RuleGrid.SelectedItem as RuleRow)?.Id;
        ParameterGrid.ItemsSource = Workspace.Document.Definition.Parameters.Select((_, i) => new ParameterRow(this, i)).ToArray();
        ParameterGrid.SelectedIndex = Workspace.Document.Definition.Parameters.Count == 0 ? -1 : Math.Clamp(selectedParameter, 0, Workspace.Document.Definition.Parameters.Count - 1);
        selectedParameter = ParameterGrid.SelectedIndex;
        loading = wasLoading;
    }
    private void BuildRuleEditor()
    {
        var rule = Workspace.Document.Definition.Rules.FirstOrDefault(r => r.Id == selectedRule);
        CurrentRuleEditor = rule is null ? null : new(rule, Workspace.Signals, Workspace.Document.Definition.Parameters);
        if (CurrentRuleEditor is not null) CurrentRuleEditor.Edited += Editor_Changed;
        RuleEditorHost.Content = CurrentRuleEditor;
    }
    private void BuildParameterEditor()
    {
        parameterEditor = selectedParameter < 0 || selectedParameter >= Workspace.Document.Definition.Parameters.Count ? null :
            new(Workspace.Document.Definition.Parameters[selectedParameter], Workspace.Signals);
        if (parameterEditor is not null) parameterEditor.Edited += Editor_Changed;
        ParameterEditorHost.Content = parameterEditor;
    }
    private void RuleSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        if (!CommitEditors())
        {
            loading = true; RuleGrid.SelectedItem = RuleGrid.Items.OfType<RuleRow>().FirstOrDefault(r => r.Id == selectedRule); loading = false; return;
        }
        selectedRule = (RuleGrid.SelectedItem as RuleRow)?.Id; BuildRuleEditor();
    }
    private void ParameterSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        if (!CommitEditors()) { loading = true; ParameterGrid.SelectedIndex = selectedParameter; loading = false; return; }
        selectedParameter = ParameterGrid.SelectedIndex; BuildParameterEditor(); BuildRuleEditor();
    }
    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        if (!CommitEditors()) return;
        var definition = Workspace.Document.Definition;
        var rule = new TestRuleDefinition { Name = ProtocolTestUi.Format("Test.NewRuleName", definition.Rules.Count + 1) };
        Workspace.Document.Edit(definition with { Rules = Array.AsReadOnly(definition.Rules.Append(rule).ToArray()) });
        selectedRule = rule.Id; RefreshDefinition();
    }
    private void CopyRule_Click(object sender, RoutedEventArgs e)
    {
        if (!CommitEditors() || Workspace.Document.Definition.Rules.FirstOrDefault(r => r.Id == selectedRule) is not { } original) return;
        var copy = TestCaseIdentity.CopyRule(original);
        Workspace.Document.Edit(Workspace.Document.Definition with { Rules = Array.AsReadOnly(Workspace.Document.Definition.Rules.Append(copy).ToArray()) });
        selectedRule = copy.Id; RefreshDefinition();
    }
    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (!CommitEditors() || selectedRule is null) return;
        Workspace.Document.Edit(Workspace.Document.Definition with { Rules = Array.AsReadOnly(Workspace.Document.Definition.Rules.Where(r => r.Id != selectedRule).ToArray()) });
        selectedRule = null; CurrentRuleEditor = null; RefreshDefinition();
    }
    private void MoveRuleUp_Click(object sender, RoutedEventArgs e) => MoveRule(-1);
    private void MoveRuleDown_Click(object sender, RoutedEventArgs e) => MoveRule(1);
    private void MoveRule(int direction)
    {
        if (!CommitEditors()) return;
        var rules = Workspace.Document.Definition.Rules.ToArray(); var index = Array.FindIndex(rules, r => r.Id == selectedRule);
        if (index < 0 || index + direction < 0 || index + direction >= rules.Length) return;
        (rules[index], rules[index + direction]) = (rules[index + direction], rules[index]);
        Workspace.Document.Edit(Workspace.Document.Definition with { Rules = Array.AsReadOnly(rules) }); RefreshDefinition();
    }
    private void AddParameter_Click(object sender, RoutedEventArgs e)
    {
        if (!CommitEditors()) return;
        var parameters = Workspace.Document.Definition.Parameters;
        var names = parameters.Select(p => p.Name).Concat(Workspace.Document.Definition.InjectionSuite?.Parameters.Select(p => p.Name) ?? []).ToHashSet(StringComparer.Ordinal);
        var number = parameters.Count + 1;
        while (names.Contains("parameter" + number)) number++;
        Workspace.Document.Edit(Workspace.Document.Definition with { Parameters = Array.AsReadOnly(parameters.Append(new TestParameterDefinition
            { Name = "parameter" + number, DefaultValue = TestOperand.Numeric(0) }).ToArray()) });
        selectedParameter = parameters.Count; RefreshDefinition();
    }
    private void DeleteParameter_Click(object sender, RoutedEventArgs e)
    {
        if (!CommitEditors() || selectedParameter < 0) return;
        Workspace.Document.Edit(Workspace.Document.Definition with { Parameters = Array.AsReadOnly(Workspace.Document.Definition.Parameters.Where((_, i) => i != selectedParameter).ToArray()) });
        selectedParameter = -1; parameterEditor = null; RefreshDefinition();
    }
    private async void New_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    { if (await ConfirmReplacementAsync()) { SetDefinition(CreateInjectionDefinition()); WorkspaceTabs.SelectedItem = InjectionExecutionTab; } });
    private async void CopyCase_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        if (!CommitEditors() || !await ConfirmReplacementAsync()) return;
        Workspace.Document.New(TestCaseIdentity.CopyAsIndependent(Workspace.Document.Definition)); caseRecoveryFields.Clear(); RefreshDefinition(resetExecution: true);
    });
    private async void Open_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        var dialog = new ProtocolCaseLibraryWindow(caseLibrary, injectionOnly: true) { Owner = HostWindow };
        if (dialog.ShowDialog() != true || dialog.SelectedPath is not { } path) return;
        RequireInjectionDocument(await new TestCaseFileStore().LoadAsync(path));
        if (!await ConfirmReplacementAsync()) return;
        await OpenCaseFileAsync(path);
    });
    internal async Task OpenCaseFileAsync(string path)
    {
        if (Workspace.IsBusy) throw new InvalidOperationException("TEST_ALREADY_RUNNING");
        // Prevent replacement between validation and the document's identity-preserving load.
        await using var guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        RequireInjectionDocument(await new TestCaseFileStore().LoadAsync(path));
        await Workspace.Document.LoadAsync(path); caseRecoveryFields.Clear();
        await Workspace.LoadBoundDbcAsync();
        selectedRule = null; selectedParameter = -1; CurrentRuleEditor = null; parameterEditor = null; invalidEdits = false; RefreshDefinition(resetExecution: true);
    }
    private async void Save_Click(object sender, RoutedEventArgs e) => await Command(() => SaveCurrentCaseAsync());
    private async void Dbc_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        var path = ChooseFile("Test.DbcFilter"); if (path is null) return;
        await LoadDbcWithConfirmationAsync(path);
    });
    private async Task<bool> LoadDbcWithConfirmationAsync(string path)
    {
        if (await LoadDbcAsync(path)) return true;
        return MessageBox.Show(HostWindow, ProtocolTestUi.Text("Test.ConfirmDbc"), ProtocolTestUi.Text("Test.Title"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes && await LoadDbcAsync(path, true);
    }
    private async void Log_Click(object sender, RoutedEventArgs e) => await Command(() =>
    { var path = ChooseFile("Test.LogFilter"); if (path is not null) SetInput(path); return Task.CompletedTask; });
    private async void Template_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        var path = ChooseFile("Test.TemplateFilter"); if (path is null) return;
        var template = await Task.Run(() => new CsvTemplateSerializer().Load(path));
        if (Workspace.LogPath is null) throw new InvalidOperationException("TEST_INPUT_REQUIRED");
        SetInput(Workspace.LogPath, template);
    });
    private async void Validate_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        if (!CommitEditors())
        {
            var errors = BusinessParameterDraftErrors();
            if (selectedParameter >= 0 && errors.Count > 0)
            {
                WorkspaceTabs.SelectedItem = RulesTab;
                DesignTabs.SelectedItem = ParametersTab;
                ShowIssues(errors.Keys.Select(field => new TestCaseIssue("PARAMETER_DRAFT_NUMBER_INVALID", null,
                    $"Parameters[{selectedParameter}]{field}")).ToArray());
                IssueList.SelectedIndex = 0;
            }
            return;
        }
        var issues = await Workspace.ValidateAsync(); ShowIssues(issues);
        ProgressText.Text = ProtocolTestUi.Format("Test.ValidationCount", issues.Count);
    });
    private async void Run_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        RequireInjectionDocument(Workspace.Document.Definition);
        await ConfigureInjectionRunAsync(false);
    });
    private void Stop_Click(object sender, RoutedEventArgs e)
    { if (Workspace.IsOnlineOperation) onlineStopRequested = true; if (Workspace.IsInjectionOperation) injectionStopRequested = true;
        pageCancellation?.Cancel(); Workspace.Cancel(); StopCaseButton.IsEnabled = false; }
    private async void OpenResults_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        var dialog = new BmsInjectionResultLibraryWindow(new(), ForgetDeletedInjectionResult) { Owner = HostWindow };
        if (dialog.ShowDialog() == true && dialog.SelectedPath is { } directory)
            await LoadResultsAsync(directory);
    });
    internal Task OpenResultsAsync(string directory) => Command(() => LoadResultsAsync(directory));
    private async Task LoadResultsAsync(string directory)
    {
        if (File.Exists(Path.Combine(directory, BmsInjectionResultLibrary.ManifestFile))) { await OpenInjectionResultsAsync(directory); return; }
        throw new InvalidDataException(ProtocolTestUi.Text("Injection.LegacyUnsupported"));
    }

    private void ShowIssues(IReadOnlyList<TestCaseIssue> issues)
    {
        validationIssues = issues;
        IssueList.ItemsSource = issues.Select(issue => new ProtocolIssueRow(issue)).ToArray();
        IssueList.Visibility = issues.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var row in RuleGrid.Items.OfType<RuleRow>()) row.Refresh();
    }
    private void IssueSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IssueList.SelectedItem is not ProtocolIssueRow row) return;
        var path = row.Issue.FieldPath;
        if (ProtocolTestUi.FieldIndex(path, "InjectionSuite.Parameters", out var injectionParameter))
        {
            WorkspaceTabs.SelectedItem = RulesTab;
            DesignTabs.SelectedItem = InjectionParametersTab;
            LocateParameterField(InjectionParametersTab, NativeInjectionParameters, injectionParameter, path);
        }
        else if (path.StartsWith("InjectionSuite", StringComparison.Ordinal) && InjectionEditor is not null)
        {
            WorkspaceTabs.SelectedItem = RulesTab;
            DesignTabs.SelectedItem = InjectionAuthoringTab;
            var tests = Workspace.Document.Definition.InjectionSuite?.Tests ?? [];
            var id = row.Issue.RuleId;
            if (id is null && ProtocolTestUi.FieldIndex(path, "InjectionSuite.Tests", out var testIndex) && testIndex < tests.Count)
                id = tests[testIndex].Id;
            if (id is { } testId && InjectionEditor.SelectTest(testId))
            {
                var section = AuthoringSectionForIssue(path);
                NativeAuthoring?.Refresh();
                NativeAuthoring?.ShowStage(section);
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (!IsClosed && ReferenceEquals(IssueList.SelectedItem, row))
                        EditAuthoringSection(testId, section, path);
                }, DispatcherPriority.ContextIdle);
            }
        }
        else if (row.Issue.RuleId is { } id)
        {
            WorkspaceTabs.SelectedItem = RulesTab;
            DesignTabs.SelectedItem = ObservationRulesTab;
            RuleGrid.SelectedItem = RuleGrid.Items.OfType<RuleRow>().FirstOrDefault(r => r.Id == id);
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!IsClosed && ReferenceEquals(IssueList.SelectedItem, row) && CurrentRuleEditor?.RuleId == id) CurrentRuleEditor.FocusIssue(row.Issue.FieldPath);
            }, DispatcherPriority.Loaded);
        }
        else if (ProtocolTestUi.FieldIndex(row.Issue.FieldPath, "Parameters", out var index) && index < ParameterGrid.Items.Count)
        {
            WorkspaceTabs.SelectedItem = RulesTab;
            DesignTabs.SelectedItem = ParametersTab;
            LocateParameterField(ParametersTab, NativeBusinessParameters, index, path);
        }
        else
        {
            FrameworkElement? target = row.Issue.FieldPath switch
            {
                "Name" => CaseNameBox,
                "UserVersion" => VersionBox,
                var dbcPath when dbcPath.StartsWith("Dbc", StringComparison.Ordinal) => SelectDbcButton,
                _ => null
            };
            if (target is not null) _ = Dispatcher.InvokeAsync(() =>
            {
                if (!IsClosed && ReferenceEquals(IssueList.SelectedItem, row)) { target.BringIntoView(); target.Focus(); }
            }, DispatcherPriority.Loaded);
        }
        ProgressText.Text = row.ToString();
    }
    private async Task Command(Func<Task> operation, bool markBusy = true)
    {
        if (busy || Workspace.IsBusy) return;
        ProgressText.Foreground = System.Windows.Media.Brushes.Black;
        resultCommandStatus = null;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); commandFinished = finished;
        if (markBusy) { busy = true; UpdateAvailability(); }
        try { await operation(); }
        catch (ProtocolTestConfigurationException exception) { ShowIssues(exception.Issues); WorkspaceTabs.SelectedItem = RulesTab; }
        catch (OperationCanceledException) { ProgressText.Text = ProtocolTestUi.Text("Test.End.Canceled"); }
        catch (Exception exception)
        { ProgressText.Text = ProtocolTestUi.Format("Test.CommandFailed", exception.Message); ProgressText.Foreground = System.Windows.Media.Brushes.Firebrick; }
        finally { if (markBusy) busy = false; UpdateAvailability(); UpdateFileState(); finished.TrySetResult(); }
    }
    private string? ChooseFile(string filter)
    {
        var dialog = new OpenFileDialog { Filter = ProtocolTestUi.Text(filter) };
        return dialog.ShowDialog(HostWindow) == true ? dialog.FileName : null;
    }
    private async Task<bool> ConfirmReplacementAsync()
    {
        var definition = Workspace.Document.Definition;
        if (!invalidEdits && caseRecoveryFields.Count == 0 && IsBlankUntitledCase(definition)) return true;
        if (!Workspace.Document.IsDirty && !invalidEdits) return true;
        var answer = MessageBox.Show(HostWindow, ProtocolTestUi.Text("Test.UnsavedPrompt"), ProtocolTestUi.Text("Test.Title"),
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.No) { await Workspace.Document.DiscardRecoveryAsync(); return true; }
        if (answer != MessageBoxResult.Yes) return false;
        var saved = await SaveCurrentCaseAsync();
        if (!saved && invalidEdits) CloseFailure = ProgressText.Text;
        return saved;
    }
    public async Task<bool> RequestCloseAsync()
    {
        if (!await PrepareForCloseAsync()) return false;
        await DisposeWorkspaceAsync();
        return true;
    }

    internal string? CloseFailure { get; private set; }
    internal async Task<bool> PrepareForCloseAsync(Action<string>? reportStatus = null)
    {
        if (IsClosed || closeApproved) return true;
        if (closeRequested) return false;
        closeRequested = true;
        CloseFailure = null;
        try
        {
            // Unwind WPF Closing before prompts or another Close, even when cleanup completes synchronously.
            await Dispatcher.Yield(DispatcherPriority.Normal);
            if (Workspace.IsLoadingResults && (!Workspace.IsRunning || Workspace.IsOnlineOperation && Workspace.OnlineRun?.Completion.IsCompleted == true))
            {
                Workspace.Cancel(); if (commandFinished is not null) await commandFinished.Task;
            }
            else if (Workspace.IsRunning)
            {
                if (MessageBox.Show(HostWindow, ProtocolTestUi.Text("Test.StopBeforeClose"), ProtocolTestUi.Text("Test.Title"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
                reportStatus?.Invoke("正在停止测试，等待当前 SDK 调用和结果保存完成；不会自动清除注入。");
                Workspace.Cancel(); if (runFinished is not null) await runFinished.Task;
            }
            else if (busy)
            {
                CloseFailure = ProgressText.Text = ProtocolTestUi.Text("Test.OperationPending");
                return false;
            }
            if (!await ConfirmReplacementAsync()) return false;
            return true;
        }
        catch (Exception exception)
        {
            CloseFailure = exception.Message;
            ProgressText.Text = ProtocolTestUi.Format("Test.CommandFailed", exception.Message);
            ProgressText.Foreground = System.Windows.Media.Brushes.Firebrick;
            return false;
        }
        finally { closeRequested = false; }
    }
    private void UpdateAvailability()
    {
        var enabled = !busy && !Workspace.IsBusy;
        foreach (var button in new[] { NewCaseButton, OpenCaseButton, SaveCaseButton, CaseSettingsButton, VersionsButton, ValidateCaseButton, RunCaseButton, OpenResultButton }) button.IsEnabled = enabled;
        SuitePropertiesButton.IsEnabled = enabled;
        MetadataPanel.IsEnabled = RuleCommands.IsEnabled = ParameterCommands.IsEnabled = RuleEditorHost.IsEnabled = ParameterEditorHost.IsEnabled = enabled;
        RuleGrid.IsEnabled = ParameterGrid.IsEnabled = enabled;
        UpgradeInjectionButton.IsEnabled = enabled;
        NativeInjectionAuthoringHost.IsEnabled = NativeInjectionParametersHost.IsEnabled = NativeBusinessParametersHost.IsEnabled = enabled;
        if (Workspace.Document.Definition.FormatVersion == TestCaseDefinition.InjectionFormatVersion)
        { RunCaseButton.IsEnabled = enabled && Workspace.OnlineWorkspace is not null; RunCaseButton.ToolTip = null; }
        else RunCaseButton.ToolTip = null;
        UpdateInjectionCommands(enabled);
        var live = liveOnlineView && Workspace.OnlineRun is not null;
        ExportReportsButton.IsEnabled = enabled && (IsInjectionDocument(Workspace.Document.Definition)
            ? SelectedInjectionReportView?.HasFinalizedResult == true
            : !live && Workspace.Results?.IsFinalized == true);
        ResultRuleBox.IsEnabled = ResultKindBox.IsEnabled = ResultStateBox.IsEnabled = InstanceGrid.IsEnabled = enabled && Workspace.Results is not null || live;
        SourceBox.IsEnabled = enabled && Workspace.Results is not null && !live;
        SummaryGrid.IsEnabled = enabled && Workspace.Results is not null || live;
        ViewSourceButton.IsEnabled = enabled && SourceBox.SelectedItem is SourceChoice;
        ReviewEvidenceButton.IsEnabled = enabled && InstanceGrid.SelectedItem is InstanceRow &&
            (Workspace.Results?.Summary ?? Workspace.LastRun?.Summary) is not null;
        EvidencePageControls.IsEnabled = enabled && Workspace.Results is not null;
        var canPage = !pageLoading && (enabled && Workspace.Results is not null || live);
        PreviousPageButton.IsEnabled = canPage && pageIndex > 0;
        NextPageButton.IsEnabled = canPage && pageCount > 0 && pageOffset + pageCount < pageTotal;
        StopCaseButton.IsEnabled = Workspace.IsBusy && (!Workspace.IsOnlineOperation || !onlineStopRequested || Workspace.IsLoadingResults) &&
            (!Workspace.IsInjectionOperation || !injectionStopRequested);
        StopCaseButton.SetResourceReference(ContentControl.ContentProperty, Workspace.IsLoadingResults ? "Test.CancelResultLoading" : "Test.Stop");
    }
    private void RefreshColumnHeaders()
    {
        // DataGridColumn does not reliably invalidate realized headers on resource changes.
        foreach (var (column, key) in columnHeaderKeys) column.Header = ProtocolTestUi.Text(key);
    }
    private void RegisterColumnHeaders()
    {
        Register(RuleGrid, ["Test.Enabled", "Test.RuleName", "Test.Trigger", "Test.Target", "Test.AssertionMode", "Test.Timing", "Test.Validation"]);
        Register(ParameterGrid, ["Test.ParameterName", "Test.ParameterType", "Test.DefaultValue", "Test.Unit", "Test.Description"]);
        Register(SummaryGrid, ["Test.RuleName", "Test.Verdict", "Test.Count.Triggers", "Test.Count.Passed", "Test.Count.Violations", "Test.Count.Indeterminate", "Test.Count.NotApplicable", "Test.Count.Canceled", "Test.Count.Ignored", "Test.Count.Replaced", "Test.Count.Pending"]);
        Register(InstanceGrid, ["Test.RuleName", "Test.Instance", "Test.Verdict", "Test.TriggerSeconds", "Test.ObservationSeconds", "Test.Reason"]);
        RefreshColumnHeaders();
        void Register(DataGrid grid, string[] keys)
        {
            if (grid.Columns.Count != keys.Length) throw new InvalidOperationException("TEST_COLUMN_HEADER_MAPPING_INVALID");
            for (var i = 0; i < keys.Length; i++) columnHeaderKeys.Add(grid.Columns[i], keys[i]);
        }
    }

    private void LocateParameterField(TabItem expectedTab, NativeParameterTable? table, int row, string path)
    {
        var end = path.IndexOf(']') + 1;
        var field = end < path.Length && path[end] == '.' ? path[(end + 1)..].Split('.')[0] : "Name";
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!IsClosed && DesignTabs.SelectedItem == expectedTab) table?.FocusField(row, field);
        }, DispatcherPriority.ContextIdle);
    }
    private void RefreshInputLabels()
    {
        foreach (var control in new FrameworkElement[] { SelectLogButton, LogText, SelectTemplateButton, TemplateText })
            control.Visibility = OnlineMode ? Visibility.Collapsed : Visibility.Visible;
        OnlineSourceText.Visibility = OnlineMode ? Visibility.Visible : Visibility.Collapsed;
        RunCaseButton.SetResourceReference(ContentControl.ContentProperty, OnlineMode ? "Test.Online.Start" : "Test.Run");
        if (Workspace.Document.Definition.FormatVersion == TestCaseDefinition.InjectionFormatVersion)
            RunCaseButton.SetResourceReference(ContentControl.ContentProperty, "Injection.Run.Suite");
        DbcText.Text = Workspace.DbcPath is null ? Workspace.Document.Definition.Dbc is { } binding
            ? ProtocolTestUi.Format("Test.Input.UnloadedDbc", binding.FileName) : ProtocolTestUi.Text("Test.NotSelected") : Path.GetFileName(Workspace.DbcPath);
        DbcText.ToolTip = Workspace.DbcPath;
        DbcSummaryText.Text = DbcText.Text;
        DbcSummaryText.ToolTip = DbcText.ToolTip;
        if (Workspace.Document.Definition.Dbc is not null)
            SelectDbcButton.SetResourceReference(ContentControl.ContentProperty, Workspace.Database is null ? "Case.Dbc.Locate" : "Case.Dbc.Change");
        else SelectDbcButton.SetResourceReference(ContentControl.ContentProperty, "Test.SelectDbc");
        LogText.Text = Workspace.LogPath is null ? ProtocolTestUi.Text("Test.NotSelected") : Path.GetFileName(Workspace.LogPath); LogText.ToolTip = Workspace.LogPath;
        TemplateText.Text = Workspace.CsvTemplate?.Name ?? ProtocolTestUi.Text("Test.NotSelected");
        var notices = new List<string>();
        if (Workspace.Database is null) notices.Add(ProtocolTestUi.Text("Test.Input.DbcRequired"));
        if (Workspace.BoundDbcError is { } dbcError) notices.Add(ProtocolTestUi.Text(dbcError));
        else if (Workspace.Document.Definition.Dbc is { } selected && !string.Equals(selected.Sha256, Workspace.DbcHash, StringComparison.OrdinalIgnoreCase))
            notices.Add(ProtocolTestUi.Text("Test.Input.DbcMismatch"));
        if (OnlineMode)
        {
            var session = Workspace.OnlineWorkspace?.ActiveSession;
            var snapshot = session?.GetSnapshot();
            var available = snapshot?.DeviceState == Devices.Session.CanDeviceSessionState.Open &&
                snapshot.Channels.Any(channel => channel.State == Devices.Session.CanChannelState.Running);
            OnlineSourceText.Text = liveOnlineView && Workspace.OnlineRun is { } run
                ? ProtocolTestUi.Format("Test.Online.SourceIdentity", run.DeviceName, run.ChannelIndex + 1)
                : available ? session!.Device.DisplayName : ProtocolTestUi.Text("Test.Online.NoSource");
            if (!available) notices.Add(ProtocolTestUi.Text("Test.Online.SourceRequired"));
        }
        else if (Workspace.LogPath is null) notices.Add(ProtocolTestUi.Text("Test.Input.LogRequired"));
        else if (Path.GetExtension(Workspace.LogPath).Equals(".csv", StringComparison.OrdinalIgnoreCase) && Workspace.CsvTemplate is null)
            notices.Add(ProtocolTestUi.Text("Test.Input.TemplateRequired"));
        if (OnlineMode && onlineError is not null) notices.Add(onlineError);
        InputNoticeText.Text = string.Join("\n", notices);
        InputNoticeText.ToolTip = InputNoticeText.Text;
        InputNotice.Visibility = notices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    private bool EnsureInputsReady()
    {
        RefreshInputLabels();
        if (InputNotice.Visibility != Visibility.Visible) return true;
        ProgressText.Text = InputNoticeText.Text;
        if (Workspace.Database is null || !string.Equals(Workspace.Document.Definition.Dbc?.Sha256, Workspace.DbcHash, StringComparison.OrdinalIgnoreCase))
        {
            SuitePropertiesButton.IsChecked = true;
            _ = Dispatcher.InvokeAsync(() => SelectDbcButton.Focus(), DispatcherPriority.ContextIdle);
        }
        else if (OnlineMode) OpenOnlineDevicesButton.Focus();
        else if (Workspace.LogPath is null) SelectLogButton.Focus();
        else SelectTemplateButton.Focus();
        return false;
    }
    private void UpdateFileState()
    {
        FileStatusText.Text = ProtocolTestUi.Format("Test.FileState", Workspace.Document.FilePath ?? ProtocolTestUi.Text("Test.New"),
            Workspace.Document.IsDirty || invalidEdits || caseRecoveryFields.Count > 0 || activeCaseSettings?.HasChanges == true ? ProtocolTestUi.Text("Test.Unsaved") : ProtocolTestUi.Text("Test.Saved"));
        FileStatusText.ToolTip = FileStatusText.Text;
        if (Workspace.Document.LastRecoveryUtc is { } draft)
            FileStatusText.Text += " / " + ProtocolTestUi.Format("Test.DraftSaved", draft.LocalDateTime.ToString("T"));
        if (Workspace.Document.StorageWarning is { } warning)
            ProgressText.Text = ProtocolTestUi.Format("Test.SaveMaintenanceWarning", warning);
    }
    private void RefreshProgress()
    {
        if (Workspace.IsManualInjectionOperation) return;
        if (Workspace.IsInjectionOperation) { RefreshInjectionProgress(); return; }
        if (Workspace.IsOnlineOperation) { RefreshOnlineProgress(); return; }
        if (OnlineMode && !busy) RefreshInputLabels();
        if (Workspace.IsLoadingResults && !Workspace.IsRunning)
        {
            ProgressText.Text = ProtocolTestUi.Text("Test.LoadingResults"); RunProgressBar.IsIndeterminate = true;
            StopCaseButton.IsEnabled = true; StopCaseButton.SetResourceReference(ContentControl.ContentProperty, "Test.CancelResultLoading");
            return;
        }
        if (!Workspace.IsRunning || Workspace.Progress.Latest is not { } progress) return;
        ProgressText.Text = ProtocolTestUi.Format("Test.Progress", Workspace.IsLoadingResults ? ProtocolTestUi.Text("Test.LoadingResults") : ProtocolTestUi.Text("Test.Stage." + progress.Stage),
            progress.ProcessedRecords, progress.AssertionCount, progress.TriggerAuditCount);
        RunProgressBar.IsIndeterminate = progress.Percent is null; RunProgressBar.Value = progress.Percent ?? 0;
        StopCaseButton.IsEnabled = true;
        StopCaseButton.SetResourceReference(ContentControl.ContentProperty, Workspace.IsLoadingResults ? "Test.CancelResultLoading" : "Test.Stop");
    }

    private sealed class RuleRow(InjectionTestWorkspaceControl owner, Guid id) : INotifyPropertyChanged
    {
        public Guid Id => id;
        private TestRuleDefinition Rule => owner.Workspace.Document.Definition.Rules.First(r => r.Id == id);
        public string Name => Rule.Name; public bool Enabled => Rule.Enabled;
        public string Trigger => SignalText(Rule.Trigger.Signal); public string Target => SignalText(Rule.Target.Signal);
        public string Mode => ProtocolTestUi.Text("Test.Assertion." + Rule.AssertionMode);
        public string Timing => ProtocolTestUi.Format("Test.HoldSummary", OperandText(Rule.HoldMilliseconds)) +
            (Rule.ResponseMilliseconds is { } response ? " / " + ProtocolTestUi.Format("Test.ResponseSummary", OperandText(response)) :
             Rule.ContinuousMilliseconds is { } continuous ? " / " + ProtocolTestUi.Format("Test.ContinuousSummary", OperandText(continuous)) : "");
        public string Validation => owner.validationIssues is null ? ProtocolTestUi.Text("Test.NotValidated") :
            owner.validationIssues.Count(i => i.RuleId == id || i.RuleId is null) is var count && count > 0
                ? ProtocolTestUi.Format("Test.IssueCount", count) : ProtocolTestUi.Text("Test.DefinitionValid");
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new(null));
    }
    private sealed class ParameterRow(InjectionTestWorkspaceControl owner, int index) : INotifyPropertyChanged
    {
        private TestParameterDefinition Parameter => owner.Workspace.Document.Definition.Parameters[index];
        public string Name => Parameter.Name; public string Type => ProtocolTestUi.Text("Test.ParameterType." + Parameter.Type);
        public string DefaultValue => OperandText(Parameter.DefaultValue); public string Unit => Parameter.Unit; public string Description => Parameter.Description;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new(null));
    }
    private static string SignalText(TestSignalReference? signal) => signal is null ? "--" : $"0x{signal.MessageId:X} / {signal.MessageName} / {signal.SignalName}";
    private static string OperandText(TestOperand? operand) => operand?.Parameter is { } name ? "$" + name :
        operand?.Enumeration is { } value ? $"{value.Name} ({value.RawValue})" : ProtocolTestUi.Numeric(operand?.Number);
}
