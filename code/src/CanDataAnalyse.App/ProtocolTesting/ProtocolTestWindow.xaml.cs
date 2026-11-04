using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Interop;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Windowing;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using Microsoft.Win32;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class ProtocolTestWindow : Window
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

    public ProtocolTestWindow() : this(new(onlineWorkspace: (Application.Current as App)?.OnlineCanIfInitialized)) { }
    internal ProtocolTestWindow(ProtocolTestWorkspaceModel workspace, ProtocolCaseLibrary? caseLibrary = null)
    {
        Workspace = workspace;
        this.caseLibrary = caseLibrary ?? new();
        InitializeComponent();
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
        timer.Start();
        recoveryTimer = new(RecoveryInterval, DispatcherPriority.Background, async (_, _) => await CaptureRecoveryAsync(), Dispatcher);
        recoveryTimer.Start();
        ContentRendered += (_, _) =>
        {
            if (IsClosed || closeApproved || !IsLoaded) return;
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            var source = HwndSource.FromHwnd(handle);
            var work = WindowMonitorWorkArea.GetForWindow(handle,
                source?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity, SystemParameters.WorkArea);
            MinWidth = Math.Min(MinWidth, work.Width); MinHeight = Math.Min(MinHeight, work.Height);
            var bounds = WindowWorkAreaBounds.Clamp(new Rect(Left, Top, Width, Height), work);
            Left = bounds.Left; Top = bounds.Top; Width = bounds.Width; Height = bounds.Height;
        };
        Closed += async (_, _) =>
        {
            IsClosed = true; timer.Stop(); recoveryTimer.Stop(); recoveryCancellation.Cancel(); localization.Dispose(); pageCancellation?.Cancel();
            try { await recoveryTask; } catch (Exception) { /* CaptureRecoveryAsync already reports persistence failures. */ }
            await Workspace.DisposeAsync();
        };
        loading = false;
        RefreshDefinition(); RefreshResultLabels(); UpdateAvailability();
    }

    internal void SetDefinition(TestCaseDefinition definition)
    {
        Workspace.ResetInputs(); Workspace.Document.New(definition);
        caseRecoveryFields.Clear();
        selectedRule = null; selectedParameter = -1; invalidEdits = false; RefreshDefinition();
    }
    internal async Task<bool> LoadDbcAsync(string path, bool confirmChangedBinding = false)
    {
        if (!CommitEditors()) throw new InvalidOperationException("TEST_EDITOR_NUMBER_INVALID");
        var loaded = await Workspace.LoadDbcAsync(path, confirmChangedBinding);
        if (loaded) { RefreshDefinition(); RefreshInputLabels(); }
        return loaded;
    }
    internal void SetInput(string path, CsvTemplate? template = null) { Workspace.SetInput(path, template); RefreshInputLabels(); }
    internal async Task SaveDocumentAsync(string? path = null)
    {
        if (!CommitEditors()) throw new InvalidOperationException("TEST_EDITOR_NUMBER_INVALID");
        await Workspace.Document.SaveAsync(path ?? Workspace.Document.FilePath ?? caseLibrary.DefaultPath(Workspace.Document.Definition)); UpdateFileState();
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
        definition = definition with { Name = CaseNameBox.Text, UserVersion = VersionBox.Text };
        Workspace.Document.Edit(definition); invalidEdits = false; validationIssues = null;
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
    private void Metadata_Changed(object sender, TextChangedEventArgs e) { if (!loading) CommitEditors(false); }

    private void RefreshDefinition()
    {
        validationIssues = null; IssueList.ItemsSource = null; IssueList.Visibility = Visibility.Collapsed;
        loading = true;
        CaseNameBox.Text = Workspace.Document.Definition.Name; VersionBox.Text = Workspace.Document.Definition.UserVersion;
        RefreshRows(); BuildRuleEditor(); BuildParameterEditor();
        loading = false; RefreshInputLabels(); UpdateFileState();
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
        Workspace.Document.Edit(Workspace.Document.Definition with { Parameters = Array.AsReadOnly(parameters.Append(new TestParameterDefinition
            { Name = "parameter" + (parameters.Count + 1), DefaultValue = TestOperand.Numeric(0) }).ToArray()) });
        selectedParameter = parameters.Count; RefreshDefinition();
    }
    private void DeleteParameter_Click(object sender, RoutedEventArgs e)
    {
        if (!CommitEditors() || selectedParameter < 0) return;
        Workspace.Document.Edit(Workspace.Document.Definition with { Parameters = Array.AsReadOnly(Workspace.Document.Definition.Parameters.Where((_, i) => i != selectedParameter).ToArray()) });
        selectedParameter = -1; parameterEditor = null; RefreshDefinition();
    }
    private async void New_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    { if (await ConfirmReplacementAsync()) SetDefinition(new()); });
    private async void CopyCase_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        if (!CommitEditors() || !await ConfirmReplacementAsync()) return;
        Workspace.Document.New(TestCaseIdentity.CopyAsIndependent(Workspace.Document.Definition)); caseRecoveryFields.Clear(); RefreshDefinition();
    });
    private async void Open_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        var dialog = new ProtocolCaseLibraryWindow(caseLibrary) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedPath is not { } path || !await ConfirmReplacementAsync()) return;
        await OpenCaseFileAsync(path);
    });
    internal async Task OpenCaseFileAsync(string path)
    {
        if (Workspace.IsBusy) throw new InvalidOperationException("TEST_ALREADY_RUNNING");
        await Workspace.Document.LoadAsync(path); caseRecoveryFields.Clear();
        selectedRule = null; selectedParameter = -1; CurrentRuleEditor = null; parameterEditor = null; invalidEdits = false; RefreshDefinition();
    }
    private async void Save_Click(object sender, RoutedEventArgs e) => await Command(async () => { await SaveWithDialogAsync(); });
    private async Task<bool> SaveWithDialogAsync()
    {
        if (!CommitEditors()) return false;
        var path = Workspace.Document.FilePath;
        if (path is null)
        {
            var dialog = await CreateCaseSaveDialogAsync(Workspace.Document.Definition);
            if (dialog.ShowDialog(this) != true) return false; path = dialog.FileName;
        }
        await SaveDocumentAsync(path); return true;
    }
    internal async Task<SaveFileDialog> CreateCaseSaveDialogAsync(TestCaseDefinition definition)
    {
        await caseLibrary.EnsureDirectoryAsync();
        return new() { Filter = ProtocolTestUi.Text("Test.CaseFilter"), DefaultExt = ".cantest.json", AddExtension = true,
            InitialDirectory = caseLibrary.Root, FileName = Path.GetFileName(caseLibrary.DefaultPath(definition)) };
    }
    private async void Dbc_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        var path = ChooseFile("Test.DbcFilter"); if (path is null) return;
        await LoadDbcWithConfirmationAsync(path);
    });
    private async Task<bool> LoadDbcWithConfirmationAsync(string path)
    {
        if (await LoadDbcAsync(path)) return true;
        return MessageBox.Show(this, ProtocolTestUi.Text("Test.ConfirmDbc"), ProtocolTestUi.Text("Test.Title"),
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
        if (!CommitEditors()) return;
        var issues = await Workspace.ValidateAsync(); ShowIssues(issues);
        ProgressText.Text = ProtocolTestUi.Format("Test.ValidationCount", issues.Count);
    });
    private async void Run_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        onlineError = null;
        if (!EnsureInputsReady()) return;
        if (!CommitEditors()) return;
        if (Workspace.Document.IsDirty && MessageBox.Show(this, ProtocolTestUi.Text("Test.SaveBeforeRun"), ProtocolTestUi.Text("Test.Title"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        if (Workspace.Document.IsDirty && !await SaveWithDialogAsync()) return;
        if (!OnlineMode)
        {
            var issues = await Workspace.ValidateAsync(); if (issues.Count > 0) { ShowIssues(issues); WorkspaceTabs.SelectedItem = RulesTab; return; }
        }
        var parent = Path.GetDirectoryName(Workspace.Document.FilePath!)!;
        var configuration = new ProtocolRunConfigurationWindow(Workspace.Document.Definition, Workspace.Signals, Path.Combine(parent, "runs"), Workspace.Database!, Workspace.DbcHash!,
            OnlineMode ? new(Workspace.OnlineWorkspace!, Workspace.DbcPath!) : null) { Owner = this };
        if (configuration.ShowDialog() == true)
        {
            if (configuration.OnlineRequest is { } online) await RunOnlineTestsAsync(online);
            else await RunTestsAsync(configuration.ResultDirectory, configuration.Overrides);
        }
    });
    private void Stop_Click(object sender, RoutedEventArgs e)
    { if (Workspace.IsOnlineOperation) onlineStopRequested = true; pageCancellation?.Cancel(); Workspace.Cancel(); StopCaseButton.IsEnabled = false; }
    private async void OpenResults_Click(object sender, RoutedEventArgs e) => await Command(async () =>
    {
        var dialog = new OpenFolderDialog { Title = ProtocolTestUi.Text("Test.OpenResults") };
        if (dialog.ShowDialog(this) != true) return;
        await LoadResultsAsync(dialog.FolderName);
    });
    internal Task OpenResultsAsync(string directory) => Command(() => LoadResultsAsync(directory));
    private async Task LoadResultsAsync(string directory)
    {
        pageCancellation?.Cancel();
        var opening = Workspace.OpenResultsAsync(directory);
        UpdateAvailability(); RefreshProgress();
        try
        {
            await opening; await RefreshResultsAsync(); WorkspaceTabs.SelectedItem = ResultsTab;
            resultCommandStatus = "Test.ResultsOpened"; ProgressText.Text = ProtocolTestUi.Text(resultCommandStatus);
        }
        catch (OperationCanceledException)
        { resultCommandStatus = "Test.ManualResultLoadingCanceled"; ProgressText.Text = ProtocolTestUi.Text(resultCommandStatus); }
        finally { RunProgressBar.IsIndeterminate = false; }
    }

    private void ShowIssues(IReadOnlyList<TestCaseIssue> issues)
    {
        validationIssues = issues;
        IssueList.ItemsSource = issues.Select(issue => new ProtocolIssueRow(issue)).ToArray();
        IssueList.Visibility = issues.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var row in RuleGrid.Items.OfType<RuleRow>()) row.Refresh();
    }
    private async void IssueSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IssueList.SelectedItem is not ProtocolIssueRow row) return;
        if (row.Issue.RuleId is { } id)
        {
            WorkspaceTabs.SelectedItem = RulesTab;
            RuleGrid.SelectedItem = RuleGrid.Items.OfType<RuleRow>().FirstOrDefault(r => r.Id == id);
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!IsClosed && ReferenceEquals(IssueList.SelectedItem, row) && CurrentRuleEditor?.RuleId == id) CurrentRuleEditor.FocusIssue(row.Issue.FieldPath);
            }, DispatcherPriority.Loaded);
        }
        else if (ProtocolTestUi.FieldIndex(row.Issue.FieldPath, "Parameters", out var index) && index < ParameterGrid.Items.Count)
        {
            WorkspaceTabs.SelectedItem = ParametersTab; ParameterGrid.SelectedIndex = index;
            var end = row.Issue.FieldPath.IndexOf(']') + 1;
            var field = end < row.Issue.FieldPath.Length && row.Issue.FieldPath[end] == '.' ? row.Issue.FieldPath[(end + 1)..] : "";
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!IsClosed && ReferenceEquals(IssueList.SelectedItem, row) && ParameterGrid.SelectedIndex == index) parameterEditor?.FocusIssue(field, row.Issue.Code);
            }, DispatcherPriority.Loaded);
        }
        else if (row.Issue.FieldPath is "EvidenceBeforeMilliseconds" or "EvidenceAfterMilliseconds" || row.Issue.FieldPath.StartsWith("Dbc.RelativePath", StringComparison.Ordinal))
            await Command(() => EditCaseSettingsAsync(row.Issue.FieldPath));
        else if (row.Issue.FieldPath == "Name") CaseNameBox.Focus();
        else if (row.Issue.FieldPath == "UserVersion") VersionBox.Focus();
        else if (row.Issue.FieldPath.StartsWith("Dbc", StringComparison.Ordinal)) SelectDbcButton.Focus();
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
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
    private async Task<bool> ConfirmReplacementAsync()
    {
        var definition = Workspace.Document.Definition;
        if (!invalidEdits && caseRecoveryFields.Count == 0 && IsBlankUntitledCase(definition)) return true;
        if (!Workspace.Document.IsDirty && !invalidEdits) return true;
        var answer = MessageBox.Show(this, ProtocolTestUi.Text("Test.UnsavedPrompt"), ProtocolTestUi.Text("Test.Title"),
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.No) { await Workspace.Document.DiscardRecoveryAsync(); return true; }
        return answer == MessageBoxResult.Yes && await SaveWithDialogAsync();
    }
    public async Task<bool> RequestCloseAsync()
    {
        if (IsClosed || closeApproved) return true;
        if (closeRequested) return false;
        closeRequested = true;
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
                if (MessageBox.Show(this, ProtocolTestUi.Text("Test.StopBeforeClose"), ProtocolTestUi.Text("Test.Title"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
                Workspace.Cancel(); if (runFinished is not null) await runFinished.Task;
            }
            else if (busy) { ProgressText.Text = ProtocolTestUi.Text("Test.OperationPending"); return false; }
            if (!await ConfirmReplacementAsync()) return false;
            await DisposeWorkspaceAsync(); Close(); return true;
        }
        catch (Exception exception) { ProgressText.Text = ProtocolTestUi.Format("Test.CommandFailed", exception.Message); return false; }
        finally { closeRequested = false; }
    }
    private async void Window_Closing(object? sender, CancelEventArgs e)
    { if (!closeApproved) { e.Cancel = true; await RequestCloseAsync(); } }
    internal Task DisposeForTestsAsync() => DisposeWorkspaceAsync();
    private async Task DisposeWorkspaceAsync()
    {
        timer.Stop(); recoveryTimer.Stop(); recoveryCancellation.Cancel(); localization.Dispose(); pageCancellation?.Cancel();
        try { await recoveryTask; } catch (Exception) { /* CaptureRecoveryAsync already reports persistence failures. */ }
        foreach (var review in OwnedWindows.OfType<ProtocolEvidenceReviewWindow>().ToArray()) await review.DisposeAsync();
        foreach (var report in OwnedWindows.OfType<ProtocolReportExportWindow>().ToArray()) await report.DisposeAsync();
        await Workspace.DisposeAsync(); closeApproved = true;
    }
    private void UpdateAvailability()
    {
        var enabled = !busy && !Workspace.IsBusy;
        foreach (var button in new[] { NewCaseButton, OpenCaseButton, SaveCaseButton, CaseSettingsButton, VersionsButton, ValidateCaseButton, RunCaseButton, OpenResultButton }) button.IsEnabled = enabled;
        MetadataPanel.IsEnabled = RuleCommands.IsEnabled = ParameterCommands.IsEnabled = RuleEditorHost.IsEnabled = ParameterEditorHost.IsEnabled = enabled;
        RuleGrid.IsEnabled = ParameterGrid.IsEnabled = enabled;
        var live = liveOnlineView && Workspace.OnlineRun is not null;
        ExportReportsButton.IsEnabled = enabled && !live && Workspace.Results?.IsFinalized == true;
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
        StopCaseButton.IsEnabled = Workspace.IsBusy && (!Workspace.IsOnlineOperation || !onlineStopRequested || Workspace.IsLoadingResults);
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
    private void RefreshInputLabels()
    {
        foreach (var control in new FrameworkElement[] { SelectLogButton, LogText, SelectTemplateButton, TemplateText })
            control.Visibility = OnlineMode ? Visibility.Collapsed : Visibility.Visible;
        OnlineSourceText.Visibility = OnlineMode ? Visibility.Visible : Visibility.Collapsed;
        RunCaseButton.SetResourceReference(ContentControl.ContentProperty, OnlineMode ? "Test.Online.Start" : "Test.Run");
        DbcText.Text = Workspace.DbcPath is null ? Workspace.Document.Definition.Dbc is { } binding
            ? ProtocolTestUi.Format("Test.Input.UnloadedDbc", binding.FileName) : ProtocolTestUi.Text("Test.NotSelected") : Path.GetFileName(Workspace.DbcPath);
        DbcText.ToolTip = Workspace.DbcPath;
        LogText.Text = Workspace.LogPath is null ? ProtocolTestUi.Text("Test.NotSelected") : Path.GetFileName(Workspace.LogPath); LogText.ToolTip = Workspace.LogPath;
        TemplateText.Text = Workspace.CsvTemplate?.Name ?? ProtocolTestUi.Text("Test.NotSelected");
        var notices = new List<string>();
        if (Workspace.Database is null) notices.Add(ProtocolTestUi.Text("Test.Input.DbcRequired"));
        else if (Workspace.Document.Definition.Dbc is { } selected && selected.Sha256 != Workspace.DbcHash)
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
        InputNotice.Visibility = notices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    private bool EnsureInputsReady()
    {
        RefreshInputLabels();
        if (InputNotice.Visibility != Visibility.Visible) return true;
        ProgressText.Text = InputNoticeText.Text;
        if (Workspace.Database is null || Workspace.Document.Definition.Dbc?.Sha256 != Workspace.DbcHash) SelectDbcButton.Focus();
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

    private sealed class RuleRow(ProtocolTestWindow owner, Guid id) : INotifyPropertyChanged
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
    private sealed class ParameterRow(ProtocolTestWindow owner, int index) : INotifyPropertyChanged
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
