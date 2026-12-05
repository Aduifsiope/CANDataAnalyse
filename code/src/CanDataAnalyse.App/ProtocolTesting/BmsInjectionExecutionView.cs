using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed partial class BmsInjectionExecutionView : UserControl
{
    private readonly ListBox cases = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, BorderThickness = new(0), Background = Brushes.White };
    private readonly DataGrid steps = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        EnableRowVirtualization = true, EnableColumnVirtualization = true, MinRowHeight = 48, ColumnHeaderHeight = 36,
        HeadersVisibility = DataGridHeadersVisibility.Column, BorderThickness = new(0), GridLinesVisibility = DataGridGridLinesVisibility.None,
        CanUserSortColumns = false, CanUserReorderColumns = false, CanUserResizeRows = false, CanUserResizeColumns = false,
        SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow };
    private readonly TextBlock verdict = Heading(20);
    private readonly TextBlock phase = Body();
    private readonly TextBlock selectedTitle = Heading(15);
    private readonly TextBlock selectedReason = Body();
    private readonly TextBlock response = Heading(15);
    private readonly StackPanel fields = new();
    private readonly TextBox detail = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 70, MaxHeight = 140, BorderThickness = new(0), FontFamily = new("Consolas") };
    private readonly Expander technical = new() { Margin = new(0, 8, 0, 0) };
    private readonly Button locate = ProtocolTestUi.Button("Injection.View.Locate", ButtonIcon.FollowLatest);
    private readonly Button folder = ProtocolTestUi.Button("Injection.View.ResultFolder", ButtonIcon.Folder);
    private readonly CheckBox caseVisibility = new() { IsChecked = true };
    private TestCaseDefinition definition = new();
    private BmsInjectionRunPresentation? presentation;
    private BmsInjectionSuiteProgressSnapshot? latest;
    private StoredBmsInjectionRun? saved;
    private Guid? displayedTest;
    private Guid? displayedResult;
    private (Guid?, Guid?, BmsInjectionRunStage)? followed;
    private bool selecting, rendering, followCurrent = true;
    private bool showDisabledCases = true;
    private string targetText = "";
    private HashSet<Guid> duplicateTestIds = [];
    private CaseRow[] allCaseRows = [];
    internal Guid? SelectedTestId => (cases.SelectedItem as CaseRow)?.Id;
    internal string VerdictText => verdict.Text;
    internal string ResponseText => response.Text;
    internal string TargetText => targetText;
    internal string PhaseText => phase.Text;
    internal string SelectedReasonText => selectedReason.Text;
    internal string TechnicalText => detail.Text;
    internal string SelectedStepKind => (steps.SelectedItem as StepRow)?.Kind.ToString() ?? string.Empty;
    internal string? ResultDirectory => saved?.DirectoryPath;
    internal bool HasFinalizedResult => saved?.IsFinalized == true;
    internal Brush VerdictBrush => verdict.Foreground;
    internal double StepsHeight => steps.ActualHeight;
    internal bool IsFollowingCurrent => followCurrent;
    internal event Action? SelectionChanged;

    internal BmsInjectionExecutionView()
    {
        FontSize = TextPresentation.BodySize;
        FontWeight = FontWeights.Normal;
        ListScrolling.EnableRecycling(cases);
        ListScrolling.EnableRecycling(steps);
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/InjectionExecution.xaml", UriKind.Relative) });
        var root = new Grid { UseLayoutRounding = true, Background = Brushes.White };
        root.ColumnDefinitions.Add(new() { Width = new(280), MinWidth = 240, MaxWidth = 520 });
        root.ColumnDefinitions.Add(new() { Width = new(8) }); root.ColumnDefinitions.Add(new());
        var dividerBrush = ExecutionBrush("AuthoringDivider");
        var layer = ExecutionBrush("AuthoringField");
        cases.Background = steps.Background = layer;
        cases.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "ExecutionCaseItem");
        steps.SetResourceReference(DataGrid.RowStyleProperty, "ExecutionStepRow");
        detail.SetResourceReference(StyleProperty, "ExecutionTechnicalText");
        StyleTool(locate); StyleTool(folder);
        caseVisibility.SetResourceReference(StyleProperty, "ToggleSwitchCheckBoxStyle");
        caseVisibility.Margin = new(8, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(caseVisibility, ProtocolTestUi.Text("Injection.View.ShowDisabled"));
        void DivideColumns(Grid grid)
        {
            var line = new Border { Width = 1, Background = dividerBrush, HorizontalAlignment = HorizontalAlignment.Center };
            Grid.SetColumn(line, 1);
            grid.Children.Add(line);
        }
        DockPanel Section(string title, Control content, Control? action = null)
        {
            var panel = new DockPanel();
            var label = Heading(14);
            label.Text = title;
            label.VerticalAlignment = VerticalAlignment.Center;
            var heading = new DockPanel();
            if (action is not null) { DockPanel.SetDock(action, Dock.Right); heading.Children.Add(action); }
            heading.Children.Add(label);
            var band = new Border { Height = 41, Padding = new(12, 0, 12, 0), Background = layer, BorderBrush = dividerBrush,
                BorderThickness = new(0, 0, 0, 1), Child = heading };
            DockPanel.SetDock(band, Dock.Top);
            panel.Children.Add(band);
            panel.Children.Add(content);
            return panel;
        }
        cases.ItemTemplate = CaseTemplate(); ScrollViewer.SetHorizontalScrollBarVisibility(cases, ScrollBarVisibility.Disabled);
        NameScope.SetNameScope(this, new NameScope());
        RegisterName("ExecutionCaseList", cases);
        RegisterName("ExecutionStepList", steps);
        RegisterName("ExecutionCaseVisibilityButton", caseVisibility);
        root.Children.Add(Section("用例列表", cases, caseVisibility));
        var splitterLine = new Border { Width = 1, Background = dividerBrush, HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetColumn(splitterLine, 1); root.Children.Add(splitterLine);
        var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ShowsPreview = false };
        Grid.SetColumn(splitter, 1); root.Children.Add(splitter); RegisterName("ExecutionCaseSplitter", splitter);
        var body = new DockPanel(); Grid.SetColumn(body, 2); root.Children.Add(body);
        var header = new StackPanel();
        var commands = new DockPanel(); var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(locate); buttons.Children.Add(folder); DockPanel.SetDock(buttons, Dock.Right); commands.Children.Add(buttons); commands.Children.Add(verdict);
        verdict.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(commands); phase.Margin = new(0, 4, 0, 0); phase.Foreground = ExecutionBrush("AuthoringMuted"); header.Children.Add(phase);
        selectedReason.Margin = new(0, 4, 0, 10);
        var statusBand = new Border { Child = header, Background = layer, Padding = new(12, 6, 6, 8),
            BorderBrush = dividerBrush, BorderThickness = new(0, 0, 0, 1) };
        DockPanel.SetDock(statusBand, Dock.Top); body.Children.Add(statusBand);
        technical.Content = detail;
        var columns = new Grid(); columns.ColumnDefinitions.Add(new() { Width = new(1.35, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new() { Width = new(10) }); columns.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        AddColumn("Injection.Run.Step", nameof(StepRow.Name), 2.1, 92);
        AddColumn("Injection.View.Expectation", nameof(StepRow.Value), 1.15, 76);
        AddColumn("Injection.Run.Status", nameof(StepRow.Status), 1, 88);
        foreach (var column in steps.Columns.Cast<DataGridTextColumn>())
        {
            var style = new Style(typeof(TextBlock)); style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
            style.Setters.Add(new Setter(ToolTipProperty, new Binding(column.Binding is Binding binding ? binding.Path.Path : nameof(StepRow.Name))));
            if (column == steps.Columns[2]) style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new Binding(nameof(StepRow.StateBrush))));
            column.ElementStyle = style;
        }
        columns.Children.Add(Section("执行步骤", steps));
        DivideColumns(columns);
        var check = new DockPanel(); response.Margin = new(0, 0, 0, 10);
        var details = new TabControl { Name = "InjectionResultDetailTabs" };
        details.SetResourceReference(StyleProperty, "ExecutionDetailTabs");
        details.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "ExecutionDetailTab");
        ScrollViewer Scroll(object content) => new() { Content = content, Padding = new(12, 10, 8, 12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var explanation = new StackPanel(); explanation.Children.Add(response); explanation.Children.Add(selectedTitle); explanation.Children.Add(selectedReason);
        explanation.Children.Add(fields); explanation.Children.Add(technical);
        details.Items.Add(new TabItem { Header = "判定详情", Content = Scroll(explanation) });
        details.Items.Add(new TabItem { Header = "证据报文", Content = Scroll(CreateEvidencePanel()) });
        details.SelectedIndex = 0; check.Children.Add(details);
        Grid.SetColumn(check, 2); columns.Children.Add(check); body.Children.Add(columns); Content = root;
        cases.SelectionChanged += (_, _) => { if (!selecting) followCurrent = false; RefreshSelected(); RefreshRunButtons(); SelectionChanged?.Invoke(); };
        steps.SelectionChanged += (_, _) => { if (!selecting) followCurrent = false; RefreshDetail(); };
        steps.Loaded += (_, _) => { if (steps.SelectedItem is { } row) steps.ScrollIntoView(row); };
        locate.Click += (_, _) => { followCurrent = true; followed = null; FollowExecution(); };
        folder.Click += (_, _) =>
        {
            if (saved is null) return;
            try { Process.Start(new ProcessStartInfo(saved.DirectoryPath) { UseShellExecute = true }); }
            catch (Exception error) { detail.Text = error.Message; technical.IsExpanded = true; details.SelectedIndex = 0; }
        };
        caseVisibility.Checked += (_, _) => SetShowDisabledCases(true);
        caseVisibility.Unchecked += (_, _) => SetShowDisabledCases(false);
        RefreshLanguage();
    }

    internal void RefreshLanguage()
    {
        var selected = steps.SelectedItem as StepRow;
        var keys = new[] { "Injection.Run.Step", "Injection.View.Expectation", "Injection.Run.Status" };
        for (var i = 0; i < keys.Length; i++) steps.Columns[i].Header = ProtocolTestUi.Text(keys[i]);
        technical.Header = Text("Technical"); UpdateCaseVisibilityText();
        foreach (var row in allCaseRows) row.UpdateEnabled(row.Enabled, Text("EnabledBadge"), Text("DisabledBadge"));
        displayedTest = null; Refresh(latest, saved);
        if (selected is not null) SelectRow(steps.Items.OfType<StepRow>().FirstOrDefault(row => row.Kind == selected.Kind &&
            row.Id == selected.Id && row.ConditionIndex == selected.ConditionIndex));
    }

    internal void SetDefinition(TestCaseDefinition value, int? channelIndex = null)
    {
        presentation = null;
        runningChannel = channelIndex;
        definition = value; latest = null; saved = null; displayedTest = displayedResult = null; followed = null; followCurrent = true;
        duplicateTestIds = (value.InjectionSuite?.Tests ?? []).GroupBy(test => test.Id)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        selecting = true;
        try
        {
            allCaseRows = (value.InjectionSuite?.Tests ?? []).Select((item, index) =>
                new CaseRow(item.Id, $"{index + 1}. {item.Name}", item.Enabled, Text("EnabledBadge"), Text("DisabledBadge"))).ToArray();
            cases.ItemsSource = VisibleCaseRows();
            cases.SelectedIndex = cases.Items.Count > 0 ? 0 : -1;
        }
        finally { selecting = false; }
        Refresh(null, null);
    }

    internal void SetPresentation(BmsInjectionRunPresentation value)
    {
        if (ReferenceEquals(presentation, value)) return;
        presentation = value; definition = value.Definition; displayedTest = null;
    }

    private bool OriginallyEnabled(Guid id) => (presentation?.OriginalDefinition ?? definition).InjectionSuite?.Tests.FirstOrDefault(test => test.Id == id)?.Enabled == true;
    private string UnexecutedNote(Guid id) => !OriginallyEnabled(id) ? Text("DisabledNote") :
        presentation is not null && !presentation.SelectedTestIds.Contains(id) || latest?.SelectedTestIds.Count > 0 && !latest.SelectedTestIds.Contains(id)
            ? Text("NotSelected") : saved is not null ? Text(saved.Execution.End == BmsInjectionSuiteEnd.Canceled ? "AfterStop" : "AfterFault") : "";

    internal void RefreshDraft(TestCaseDefinition value)
    {
        if (latest is not null || saved is not null || ReferenceEquals(definition, value)) return;
        var selected = SelectedTestId; var selectedRow = steps.SelectedItem as StepRow;
        var wasFollowing = followCurrent; SetDefinition(value);
        if (selected is { } id) SelectCase(id);
        if (selectedRow is not null) SelectRow(steps.Items.OfType<StepRow>().FirstOrDefault(row => row.Kind == selectedRow.Kind && row.Id == selectedRow.Id && row.ConditionIndex == selectedRow.ConditionIndex));
        followCurrent = wasFollowing;
    }

    internal void Refresh(BmsInjectionSuiteProgressSnapshot? progress, StoredBmsInjectionRun? result)
    {
        if (result?.Presentation is { } context) SetPresentation(context);
        latest = progress; saved = result;
        var items = result?.Execution.Tests ?? progress?.CompletedItems ?? [];
        foreach (var row in allCaseRows)
        {
            row.UpdateEnabled(OriginallyEnabled(row.Id), Text("EnabledBadge"), Text("DisabledBadge"));
            if (duplicateTestIds.Contains(row.Id))
            {
                row.Update(new("配置错误", Brushes.Firebrick, ButtonIcon.Info), ProtocolIssueText.Description("INJECTION_ID_DUPLICATE"));
                continue;
            }
            var item = items.FirstOrDefault(item => item.TestId == row.Id);
            var state = !OriginallyEnabled(row.Id) ? BmsInjectionPresentation.State("Disabled") : item is not null ? BmsInjectionPresentation.Item(item) :
                result is null && progress?.TestId == row.Id ? BmsInjectionPresentation.State("Running") : BmsInjectionPresentation.State("NotRun");
            var note = item is not null ? BmsInjectionPresentation.Reason(item.Code == "INJECTION_ITEM_COMPLETED" ? item.DecisiveResponse?.Code : item.Code) :
                UnexecutedNote(row.Id);
            if (result is null && progress?.TestId == row.Id && item is null)
                note = ProtocolTestUi.Text("Injection.Stage." + progress.Stage);
            row.Update(state, note);
        }
        var overall = result is null ? BmsInjectionPresentation.State(progress is null ? allCaseRows.Length == 0 ? "NoTests" : "Ready" : "Running") :
            !result.IsFinalized ? BmsInjectionPresentation.State("Faulted") : result.Execution.End == BmsInjectionSuiteEnd.Canceled ? BmsInjectionPresentation.State("Stopped") :
            result.Execution.End != BmsInjectionSuiteEnd.Completed ? BmsInjectionPresentation.State(result.Execution.End == BmsInjectionSuiteEnd.PreparationFailed ? "PreparationFailed" :
                items.LastOrDefault()?.Code == "INJECTION_RESPONSE_COVERAGE_INCOMPLETE" ? "Indeterminate" : "Faulted") :
            BmsInjectionPresentation.State(items.All(item => item.BusinessState == BmsInjectionResponseState.Passed) ? "Passed" :
                items.Any(item => item.BusinessState == BmsInjectionResponseState.Violation) ? "Failed" : "Indeterminate");
        verdict.Text = overall.Text; verdict.Foreground = overall.Brush;
        phase.Text = result is null && progress is null ? Text("Draft") :
            ProtocolTestUi.Format("Injection.View.Counts", items.Count, presentation?.SelectedTestIds.Count ?? progress?.TotalTests ?? definition.InjectionSuite?.Tests.Count(test => test.Enabled) ?? 0,
                items.Count(item => item.BusinessState == BmsInjectionResponseState.Passed), items.Count(item => item.BusinessState == BmsInjectionResponseState.Violation));
        if (result is null && progress is not null) phase.Text += "  ·  " + ProtocolTestUi.Text("Injection.Stage." + progress.Stage);
        if (result is not null)
        {
            var faulted = items.FirstOrDefault(item => item.End != BmsInjectionSuiteEnd.Completed) ??
                items.FirstOrDefault(item => item.BusinessState == BmsInjectionResponseState.Violation) ??
                items.FirstOrDefault(item => item.BusinessState != BmsInjectionResponseState.Passed);
            if (!result.IsFinalized) phase.Text += "\n" + BmsInjectionPresentation.Reason("INJECTION_RESULT_PERSISTENCE_FAILED");
            else if (faulted is not null) phase.Text += "\n" + (definition.InjectionSuite?.Tests.FirstOrDefault(test => test.Id == faulted.TestId)?.Name ?? "") + ": " +
                BmsInjectionPresentation.Reason(faulted.End == BmsInjectionSuiteEnd.Completed ? faulted.DecisiveResponse?.Code : faulted.Code);
            else if ((result.ErrorCode ?? result.Execution.ErrorCode) is not null)
                phase.Text += "\n" + BmsInjectionPresentation.Reason(result.ErrorCode ?? result.Execution.ErrorCode);
        }
        phase.ToolTip = result?.DirectoryPath; folder.IsEnabled = result is not null; folder.ToolTip = result?.DirectoryPath;
        if (duplicateTestIds.Count > 0)
        {
            verdict.Text = "配置错误"; verdict.Foreground = Brushes.Firebrick;
            phase.Text = ProtocolIssueText.Description("INJECTION_ID_DUPLICATE");
        }
        locate.IsEnabled = progress?.TestId is not null && result is null;
        RefreshRunButtons();
        if (result is not null && displayedResult != result.RunId)
        {
            displayedResult = result.RunId;
            var first = items.FirstOrDefault(item => item.End != BmsInjectionSuiteEnd.Completed) ??
                items.FirstOrDefault(item => item.BusinessState == BmsInjectionResponseState.Violation) ??
                items.FirstOrDefault(item => item.BusinessState != BmsInjectionResponseState.Passed) ?? items.FirstOrDefault();
            if (first is not null) SelectCase(first.TestId);
            RefreshSelected(); SelectOutcomeRow();
        }
        else if (followCurrent && result is null) FollowExecution();
        RefreshSelected();
    }

    private void SelectCase(Guid id)
    {
        selecting = true;
        try { cases.SelectedItem = cases.Items.OfType<CaseRow>().FirstOrDefault(row => row.Id == id); }
        finally { selecting = false; }
    }

    private CaseRow[] VisibleCaseRows() => allCaseRows.Where(row => showDisabledCases || row.Enabled).ToArray();

    private void ApplyCaseFilter(Guid? preferred)
    {
        selecting = true;
        try
        {
            cases.ItemsSource = VisibleCaseRows();
            cases.SelectedItem = preferred is { } id ? cases.Items.OfType<CaseRow>().FirstOrDefault(row => row.Id == id) : null;
            if (cases.SelectedItem is null && cases.Items.Count > 0) cases.SelectedIndex = 0;
        }
        finally { selecting = false; }
        UpdateCaseVisibilityText();
        RefreshSelected(); RefreshRunButtons(); SelectionChanged?.Invoke();
    }

    private void SetShowDisabledCases(bool value)
    {
        if (showDisabledCases == value) return;
        var selected = SelectedTestId; showDisabledCases = value; ApplyCaseFilter(selected);
    }

    private void UpdateCaseVisibilityText()
    {
        caseVisibility.Content = ProtocolTestUi.Text("Injection.View.ShowDisabled");
        System.Windows.Automation.AutomationProperties.SetName(caseVisibility, ProtocolTestUi.Text("Injection.View.ShowDisabled"));
        if (caseVisibility.IsChecked != showDisabledCases) caseVisibility.IsChecked = showDisabledCases;
    }

    private void FollowExecution()
    {
        if (latest?.TestId is not { } id) return;
        var position = (latest.TestId, latest.StepId, latest.Stage);
        if (followed == position) return;
        followed = position; SelectCase(id); RefreshSelected();
        var kind = latest.Stage switch
        {
            BmsInjectionRunStage.CheckingPreparation => RowKind.PreparationCheck,
            BmsInjectionRunStage.CheckingResponse => RowKind.Response,
            BmsInjectionRunStage.Interval => RowKind.Interval,
            _ => RowKind.Action
        };
        SelectRow(steps.Items.OfType<StepRow>().FirstOrDefault(row => row.Kind == kind &&
            (latest.StepId is null || row.Step?.Id == latest.StepId)));
    }

    private void SelectOutcomeRow()
    {
        var completed = Completed();
        var rows = steps.Items.OfType<StepRow>().ToArray();
        SelectRow(rows.FirstOrDefault(row => row.Check is { State: not BmsInjectionPreparationState.Passed }) ??
            rows.FirstOrDefault(row => row.Execution is { Execution.Succeeded: false }) ??
            rows.FirstOrDefault(row => row.ResponseCheck?.Id is { } responseId &&
            responseId == completed?.DecisiveResponse?.ResponseId) ??
            rows.FirstOrDefault(row => Observed(Selected()!, row, completed) is
                { State: BmsInjectionResponseState.Violation or BmsInjectionResponseState.Indeterminate }) ??
            rows.LastOrDefault(row => row.Execution is not null || row.Check is not null));
    }
    private void SelectRow(StepRow? row)
    {
        if (row is null) return;
        selecting = true; try { steps.SelectedItem = row; } finally { selecting = false; }
        steps.ScrollIntoView(row);
        if (!steps.IsLoaded) _ = Dispatcher.InvokeAsync(() =>
        {
            if (ReferenceEquals(steps.SelectedItem, row) && steps.ActualHeight > 0) steps.ScrollIntoView(row);
        }, DispatcherPriority.Loaded);
        RefreshDetail();
    }
    private TestInjectionDefinition? Selected() => definition.InjectionSuite?.Tests.FirstOrDefault(item => item.Id == SelectedTestId);
    private BmsInjectionItemExecution? Completed() => (saved?.Execution.Tests ?? latest?.CompletedItems ?? []).FirstOrDefault(item => item.TestId == SelectedTestId);

    private void RefreshSelected()
    {
        if (rendering) return;
        rendering = true;
        try
        {
            if (SelectedTestId is { } id && duplicateTestIds.Contains(id))
            {
                steps.ItemsSource = null; fields.Children.Clear(); targetText = "";
                selectedTitle.Text = "配置错误"; selectedReason.Text = ProtocolIssueText.Description("INJECTION_ID_DUPLICATE");
                selectedReason.Foreground = Brushes.Firebrick; response.Text = "未执行"; detail.Text = "INJECTION_ID_DUPLICATE";
                SetEvidence([], "配置错误，尚无执行证据。");
                return;
            }
            var item = Selected(); var completed = Completed();
            if (item is null)
            {
                steps.ItemsSource = null; selectedTitle.Text = selectedReason.Text = response.Text = targetText = detail.Text = "";
                fields.Children.Clear(); SetEvidence([], "尚未选择可查看的步骤。"); return;
            }
            selectedTitle.Text = item.Name;
            selectedReason.Text = completed is not null ? BmsInjectionPresentation.Explanation(completed) :
                UnexecutedNote(item.Id) is { Length: > 0 } note ? note : saved is not null ? Text("NoExecution") :
                    latest?.TestId == item.Id ? ProtocolTestUi.Text("Injection.Stage." + latest.Stage) : Text("Draft");
            selectedReason.Foreground = completed is not null ? BmsInjectionPresentation.Item(completed).Brush : TextPresentation.MutedBrush;
            if (displayedTest != item.Id)
            {
                displayedTest = item.Id;
                var rows = new List<StepRow>();
                foreach (var step in item.Preparation) rows.Add(ActionRow(step, true));
                for (var i = 0; i < item.PreparationConditions.Count; i++)
                    rows.Add(new(RowKind.PreparationCheck, Text("PreparationCheck") + "\n" + item.PreparationConditions[i].Signal?.SignalName,
                        Expectation(item.PreparationConditions[i]), conditionIndex: i));
                foreach (var step in item.Steps)
                {
                    if (step.DelayAfterPreviousMilliseconds.Parameter is not null || step.DelayAfterPreviousMilliseconds.Number != 0)
                        rows.Add(new(RowKind.Interval, Text("Interval"), Operand(Resolve(step.DelayAfterPreviousMilliseconds)) + " ms", step));
                    rows.Add(ActionRow(step, false));
                    for (var i = 0; i < item.Responses.Count; i++)
                        if (item.Responses[i].TriggerStepId == step.Id)
                            rows.Add(ResponseRow(item.Responses[i], i));
                }
                for (var i = 0; i < item.Responses.Count; i++)
                    if (!item.Steps.Any(step => step.Id == item.Responses[i].TriggerStepId))
                        rows.Add(ResponseRow(item.Responses[i], i));
                selecting = true; try { steps.ItemsSource = rows; steps.SelectedIndex = rows.Count > 0 ? 0 : -1; } finally { selecting = false; }
            }
            var executions = completed?.Steps ?? (latest?.TestId == item.Id ? latest.Steps : []);
            var checks = completed?.PreparationChecks ?? (latest?.TestId == item.Id ? latest.PreparationChecks : []);
            foreach (var row in steps.Items.OfType<StepRow>())
            {
                row.Execution = row.Step is null ? null : executions.FirstOrDefault(execution => execution.StepId == row.Step.Id && execution.IsPreparation == row.Preparation);
                row.Check = row.ConditionIndex is { } index ? checks.FirstOrDefault(check => check.ConditionIndex == index) : null;
                var active = saved is null && latest?.TestId == item.Id;
                var state = BmsInjectionPresentation.State("NotRun");
                if (row.Kind == RowKind.Action)
                    state = row.Execution is { } action ? BmsInjectionPresentation.State(action.Execution.Succeeded ? "Confirmed" :
                        action.Execution.Outcome == BmsInjectionOutcome.Canceled ? "Stopped" : "Faulted") :
                        active && row.Step?.Id == latest?.StepId && latest?.Stage is BmsInjectionRunStage.Preparation or BmsInjectionRunStage.Injection
                            ? BmsInjectionPresentation.State("Running") : state;
                else if (row.Kind == RowKind.PreparationCheck)
                    state = row.Check is { } check ? BmsInjectionPresentation.State(check.State == BmsInjectionPreparationState.Passed ? "Passed" :
                        active && latest?.Stage == BmsInjectionRunStage.CheckingPreparation ? "Waiting" : "PreparationFailed") : state;
                else if (row.Kind == RowKind.Response)
                    state = Observed(item, row, completed)?.State switch
                    {
                        BmsInjectionResponseState.Passed => BmsInjectionPresentation.State("Passed"),
                        BmsInjectionResponseState.Violation => BmsInjectionPresentation.State("Violation"),
                        BmsInjectionResponseState.Indeterminate => BmsInjectionPresentation.State(
                            Observed(item, row, completed)?.ContextError == "INJECTION_SUITE_STOPPED" ? "Stopped" : "Indeterminate"),
                        BmsInjectionResponseState.AwaitingConfirmation or BmsInjectionResponseState.Pending => BmsInjectionPresentation.State(completed is null ? "Pending" : "Indeterminate"),
                        _ => state
                    };
                else if (row.Kind == RowKind.Interval)
                {
                    if (active && latest?.Stage == BmsInjectionRunStage.Interval && latest.StepId == row.Step?.Id)
                    {
                        state = BmsInjectionPresentation.State("Waiting");
                        row.Value = ProtocolTestUi.Format("Injection.View.Remaining", Number(latest.IntervalRemainingMilliseconds));
                    }
                    else if (row.Execution is not null) state = BmsInjectionPresentation.State("Passed");
                }
                row.Update(state);
            }
        }
        finally { rendering = false; }
        RefreshDetail();
    }

    private StepRow ActionRow(TestInjectionStep step, bool preparation) => new(RowKind.Action,
        Text(preparation ? "PreparationAction" : "FormalAction") + "\n" + BmsInjectionDesignUi.Parameter(step.ParameterId),
        step.Operation == TestInjectionOperation.Cancel ? ProtocolTestUi.Text("Injection.Operation.Cancel") : step.Value?.Parameter is { } p ? "$" + p :
            step.Value?.RawBytes is { } bytes ? BmsInjectionDesignUi.ExternalValueText(bytes) :
                BmsInjectionDesignUi.ValueText(step.ParameterId, step.Value?.PhysicalValue) + " " + BmsInjectionDesignUi.ValueUnit(step.ParameterId), step, preparation);
    private StepRow ResponseRow(TestInjectionResponse check, int index) => new(RowKind.Response,
        $"{Text("ResponseCheck")} {index + 1}\n" + check.Target.Signal?.SignalName,
        Expectation(check.Target) + "\n" + (check.RequireContinuousHold ? "保持 " : "") + Operand(Resolve(check.ResponseMilliseconds)) + " ms" +
            (check.UseTimingTolerance ? " ± " + (check.TimingToleranceMilliseconds is { } tolerance
                ? ProtocolTestUi.Numeric(tolerance) + " ms" : "自动（周期 × 2）") : ""), responseCheck: check);

    private BmsInjectionResponseSnapshot? Observed(TestInjectionDefinition test, StepRow row, BmsInjectionItemExecution? completed)
    {
        if (row.ResponseCheck is not { } check) return null;
        var snapshots = completed?.Responses ?? (latest?.TestId == test.Id ? latest.Responses : []);
        return snapshots.FirstOrDefault(snapshot => snapshot.ResponseId == check.Id ||
            snapshot.ResponseId == Guid.Empty && test.Responses.Count == 1 && snapshot.TriggerStepId == check.TriggerStepId);
    }

    private void RefreshDetail()
    {
        if (rendering) return;
        fields.Children.Clear(); targetText = ""; detail.Text = "";
        var item = Selected(); var row = steps.SelectedItem as StepRow; var completed = Completed();
        if (item is null || row is null) { response.Text = ""; SetEvidence([], "尚未选择可查看的步骤。"); return; }
        response.Text = row.Status; response.Foreground = row.StateBrush;
        if (row.Kind == RowKind.Action)
        {
            AddField(Text("Action"), row.Name); AddField(Text("Expectation"), row.Value);
            if (row.Execution is { } step)
            {
                AddField(Text("BmsConfirmation"), ProtocolTestUi.Text(step.Execution.InjectionConfirmed ? "Injection.Run.Confirmed" : "Injection.Run.AwaitingResponse"));
                AddField(ProtocolTestUi.Text("Injection.Run.SdkResult"), step.Execution.SendResult is { } sent ?
                    sent.Succeeded ? ProtocolTestUi.Text("Injection.Run.SdkSucceeded") : sent.Error?.Code.ToString() ?? Text("Faulted") : "--",
                    step.Execution.SendResult is { Succeeded: false });
                AddField(ProtocolTestUi.Text("Injection.Run.Confirmation"), Number(step.Execution.Reply?.Evidence.DeviceRelativeTimeSeconds is { } time ? (decimal)time : null) + " s");
                detail.Text = ProtocolTestUi.Text("Injection.Run.Request") + ": " + Hex(step.Execution.Request?.Frame.Data) + "\n" +
                    ProtocolTestUi.Text("Injection.Run.Reply") + ": " + Hex(step.Execution.Reply?.Evidence.Frame.Data);
                AddCodes(step.Execution.Outcome.ToString(), step.Execution.Error?.Code.ToString());
            }
        }
        else if (row.Kind == RowKind.PreparationCheck)
        {
            var condition = row.Check?.Condition ?? item.PreparationConditions[row.ConditionIndex!.Value];
            DescribeCondition(condition, row.Check?.Sample, row.Check?.ObservationSeconds, row.Check?.DataValidity);
            AddField(Text("WaitLimit"), Operand(Resolve(item.PreparationTimeoutMilliseconds)) + " ms");
            AddField(Text("ReasonLabel"), row.Check is null ? completed is null ? Text("NoExecution") : Text("LegacyChecks") :
                ProtocolTestUi.Text(completed is not null && row.Check.State == BmsInjectionPreparationState.Missing ?
                    "Injection.Preparation.NoSample" : "Injection.Preparation." + row.Check.State));
            AddSample(row.Check?.Sample);
            if (completed?.End == BmsInjectionSuiteEnd.PreparationFailed) AddCodes(completed.Code);
        }
        else if (row.ResponseCheck is { } check)
        {
            var observed = Observed(item, row, completed);
            DescribeCondition(check.Target, observed?.Target, observed?.ObservationSeconds);
            var anchor = item.Steps.FirstOrDefault(step => step.Id == check.TriggerStepId);
            AddField(Text("Anchor"), anchor is null ? ProtocolTestUi.Text("Test.Unresolved") :
                $"{Array.FindIndex(item.Steps.ToArray(), step => step.Id == anchor.Id) + 1}. " + BmsInjectionDesignUi.Parameter(anchor.ParameterId));
            AddField(Text("Parallel"), Text("ParallelNote"));
            if (check.RequireContinuousHold)
                AddField(ProtocolTestUi.Text("Injection.Design.HoldTime"), Operand(Resolve(check.ResponseMilliseconds)) + " ms");
            else if (check.UseTimingTolerance)
            {
                AddField("期望响应时长", Operand(Resolve(check.ResponseMilliseconds)) + " ms");
                AddField("误差时间", observed?.TimingToleranceMilliseconds is { } measuredTolerance ? Number(measuredTolerance) + " ms" :
                    check.TimingToleranceMilliseconds is { } tolerance ? ProtocolTestUi.Numeric(tolerance) + " ms" : "自动（报文周期 × 2）");
                AddField("允许响应窗口", observed?.WindowStartSeconds is { } lower && observed.ConfirmationSeconds is { } origin && observed.DeadlineSeconds is { } upper
                    ? $"[{Number((lower - origin) * 1000)}, {Number((upper - origin) * 1000)}] ms（确认后，含边界）" : "等待注入确认后确定");
            }
            AddField(check.RequireContinuousHold ? "已观察时长" : "实际响应时长",
                observed?.ObservedBeforeConfirmation == true ? "确认前已观测到满足采样" : Number(observed?.ResponseMilliseconds) + " ms",
                observed?.State == BmsInjectionResponseState.Violation && check.UseTimingTolerance);
            AddField(ProtocolTestUi.Text("Injection.Run.Confirmation"), Number(observed?.ConfirmationSeconds) + " s");
            AddField(ProtocolTestUi.Text("Injection.Run.Deadline"), Number(observed?.DeadlineSeconds) + " s");
            AddField(ProtocolTestUi.Text("Injection.Run.Observation"), Number(observed?.ObservationSeconds) + " s");
            AddField(Text("ReasonLabel"), BmsInjectionPresentation.Reason(observed?.ContextError ?? observed?.Code ?? "INJECTION_RESPONSE_NOT_ARMED"));
            if (observed?.DataAvailability is { } quality)
            {
                AddField("期望报文周期", ProtocolTestUi.Numeric(quality.ExpectedPeriodMilliseconds) + " ms");
                AddField("周期延迟容差", ProtocolTestUi.Numeric(quality.AllowedPeriodDeviationPercent) + "%");
                AddField("连续超限次数", $"{quality.ConsecutiveExceededIntervals} / {quality.RequiredConsecutiveIntervals}");
                AddField("最近报文间隔", Number(quality.LastIntervalMilliseconds) + " ms");
            }
            AddSample(observed?.Target);
            AddCodes(observed?.Code, observed?.ContextError, completed?.Code);
        }
        else
        {
            AddField(Text("Interval"), Operand(Resolve(row.Step!.DelayAfterPreviousMilliseconds)) + " ms");
            AddField(Text("ReasonLabel"), Text("IntervalNote"));
            if (latest?.TestId == item.Id && latest.Stage == BmsInjectionRunStage.Interval) AddField(Text("Waiting"), row.Value);
        }
        if (completed is not null) AddCodes(completed.Code);
        if (saved is not null) AddCodes(saved.ErrorCode, saved.Execution.ErrorCode);
        RefreshEvidence(item, row, completed);
    }

    private void DescribeCondition(TestSignalCondition condition, BmsInjectionResponseSample? sample, decimal? now, ResolvedTestDataValidity? validity = null)
    {
        var signal = condition.Signal;
        AddField(Text("Signal"), signal is null ? "--" : $"0x{signal.MessageId:X} / {signal.MessageName}\n{signal.SignalName}");
        AddField(ProtocolTestUi.Text("Test.Comparison"), ProtocolTestUi.Text("Test.Compare." + condition.Comparison));
        AddField(ProtocolTestUi.Text("Test.Value"), Operand(Resolve(condition.Value)) + " " + signal?.Unit);
        if (condition.UpperValue is { } upper) AddField(ProtocolTestUi.Text("Injection.Preparation.UpperValue"), Operand(Resolve(upper)));
        AddField(ProtocolTestUi.Text("Injection.Preparation.Tolerance"), Operand(Resolve(condition.Tolerance)));
        var value = Resolve(condition.Value).Enumeration is { } enumeration && sample?.RawValue is { } raw
            ? raw == enumeration.RawValue ? Operand(Resolve(condition.Value)) : raw.ToString(CultureInfo.CurrentCulture) : Number(sample?.NumericValue);
        AddField(ProtocolTestUi.Text("Injection.Run.Actual"), value + " " + signal?.Unit,
            sample is not null && sample.InvalidReason is null && TestConditionComparison.EvaluateValue(sample.NumericValue, sample.RawValue,
                condition.Comparison, Resolve(condition.Value), Resolve(condition.Tolerance), condition.UpperValue is { } bound ? Resolve(bound) : null) == false);
        AddField(ProtocolTestUi.Text("Injection.Preparation.SampleTime"), Number(sample?.Seconds) + " s");
        AddField(ProtocolTestUi.Text("Injection.Preparation.Age"), Number(now is { } at && sample is not null ? (at - sample.Seconds) * 1000 : null) + " ms");
        AddField(ProtocolTestUi.Text("Injection.Preparation.Validity"), ((validity ?? sample?.DataValidity)?.Milliseconds.ToString(CultureInfo.CurrentCulture) ?? "--") + " ms");
    }

    private void AddField(string label, string value, bool bad = false)
    {
        targetText += label + ": " + value + "\n";
        var grid = new Grid { Margin = new(0, 0, 0, 7) }; grid.ColumnDefinitions.Add(new() { Width = new(95) }); grid.ColumnDefinitions.Add(new());
        var caption = Body(); caption.Text = label; caption.Foreground = TextPresentation.MutedBrush; caption.Margin = new(0, 0, 8, 0); grid.Children.Add(caption);
        var content = Body(); content.Text = value; if (bad) content.Foreground = Brushes.Firebrick; Grid.SetColumn(content, 1); grid.Children.Add(content); fields.Children.Add(grid);
    }
    private void AddSample(BmsInjectionResponseSample? sample)
    {
        if (sample is not null) detail.Text = Text("SampleFrame") + $": #{sample.Frame.SessionSequence} 0x{sample.Frame.Frame.Id:X} " + Hex(sample.Frame.Frame.Data);
    }
    private void AddCodes(params string?[] codes)
    {
        var present = detail.Text.Split('\n').ToHashSet(StringComparer.Ordinal);
        foreach (var code in codes.Where(code => !string.IsNullOrWhiteSpace(code)).Distinct())
            if (!present.Contains(code!)) detail.Text += (detail.Text.Length > 0 ? "\n" : "") + code;
    }
    private TestOperand Resolve(TestOperand operand) => operand.Parameter is { } name
        ? definition.Parameters.FirstOrDefault(parameter => parameter.Name == name)?.DefaultValue ?? operand : operand;
    private string Expectation(TestSignalCondition condition) => ProtocolTestUi.Text("Test.Compare." + condition.Comparison) + " " + Operand(Resolve(condition.Value));
    private static string Operand(TestOperand operand) => operand.Parameter is { } name ? "$" + name : operand.Enumeration is { } value ? $"{value.Name} ({value.RawValue})" : ProtocolTestUi.Numeric(operand.Number);
    private static string Number(decimal? value) => value?.ToString("0.#######", CultureInfo.CurrentCulture) ?? "--";
    private static string Hex(IEnumerable<byte>? bytes) => bytes is null ? "--" : string.Join(" ", bytes.Select(value => value.ToString("X2")));
    private static string Text(string key) => BmsInjectionPresentation.Text(key);
    private static TextBlock Body() => new() { TextWrapping = TextWrapping.Wrap, FontSize = TextPresentation.BodySize, FontWeight = FontWeights.Normal, Foreground = TextPresentation.BodyBrush };
    private static TextBlock Heading(double size) => new() { TextWrapping = TextWrapping.Wrap, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = TextPresentation.HeadingBrush };
    private Brush ExecutionBrush(string key) => (Brush)FindResource(key);
    private static void StyleTool(Button button) => button.SetResourceReference(StyleProperty, "InjectionAuthoringTool");
    private void AddColumn(string key, string property, double weight, double minWidth) => steps.Columns.Add(new DataGridTextColumn
    { Header = ProtocolTestUi.Text(key), Binding = new Binding(property), Width = new(weight, DataGridLengthUnitType.Star), MinWidth = minWidth });

    private DataTemplate CaseTemplate()
    {
        var root = new FrameworkElementFactory(typeof(DockPanel));
        var run = new FrameworkElementFactory(typeof(Button), "RunInjectionCaseButton");
        run.SetValue(DockPanel.DockProperty, Dock.Right); run.SetValue(WidthProperty, 32d); run.SetValue(HeightProperty, 32d);
        run.SetValue(MinHeightProperty, 32d); run.SetValue(Control.PaddingProperty, new Thickness(5)); run.SetValue(MarginProperty, new Thickness(6, 0, 0, 0));
        run.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center); run.SetValue(ButtonIcon.GlyphProperty, ButtonIcon.Play);
        run.SetResourceReference(ContentControl.ContentProperty, "Injection.Run.Selected");
        run.SetResourceReference(ContentControl.ContentTemplateProperty, "IconOnlyButtonContent");
        run.SetResourceReference(StyleProperty, "InjectionAuthoringPrimary");
        run.SetBinding(VisibilityProperty, new Binding(nameof(CaseRow.RunVisibility)));
        run.SetBinding(IsEnabledProperty, new Binding(nameof(CaseRow.RunEnabled)));
        run.SetBinding(ToolTipProperty, new Binding(nameof(CaseRow.RunLabel)));
        run.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(nameof(CaseRow.RunLabel)));
        run.AddHandler(Button.ClickEvent, new RoutedEventHandler(RunCase_Click)); root.AppendChild(run);
        var panel = new FrameworkElementFactory(typeof(StackPanel)); root.AppendChild(panel);
        var title = new FrameworkElementFactory(typeof(DockPanel)); panel.AppendChild(title);
        var badge = new FrameworkElementFactory(typeof(Border)); badge.SetValue(DockPanel.DockProperty, Dock.Right);
        badge.SetValue(Border.CornerRadiusProperty, new CornerRadius(3)); badge.SetValue(Border.PaddingProperty, new Thickness(6, 2, 6, 2));
        badge.SetValue(MarginProperty, new Thickness(8, 0, 0, 0)); badge.SetValue(VerticalAlignmentProperty, VerticalAlignment.Top);
        badge.SetBinding(Border.BackgroundProperty, new Binding(nameof(CaseRow.EnabledBackground)));
        var badgeText = new FrameworkElementFactory(typeof(TextBlock)); badgeText.SetBinding(TextBlock.TextProperty, new Binding(nameof(CaseRow.EnabledText)));
        badgeText.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(CaseRow.EnabledForeground)));
        badgeText.SetValue(TextBlock.FontSizeProperty, TextPresentation.CaptionSize); badgeText.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        badge.AppendChild(badgeText); title.AppendChild(badge);
        var name = new FrameworkElementFactory(typeof(TextBlock)); name.SetBinding(TextBlock.TextProperty, new Binding(nameof(CaseRow.Name)));
        name.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap); name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); title.AppendChild(name);
        var status = new FrameworkElementFactory(typeof(StackPanel)); status.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal); status.SetValue(MarginProperty, new Thickness(0, 6, 0, 3));
        status.SetValue(MinHeightProperty, 20d);
        status.SetBinding(VisibilityProperty, new Binding(nameof(CaseRow.ExecutionStatusVisibility)));
        var icon = new FrameworkElementFactory(typeof(ContentControl)); icon.SetBinding(ContentControl.ContentProperty, new Binding(nameof(CaseRow.Icon)));
        icon.SetResourceReference(ContentControl.ContentTemplateProperty, "LucideIconContent"); icon.SetBinding(ForegroundProperty, new Binding(nameof(CaseRow.StateBrush))); icon.SetValue(MarginProperty, new Thickness(0, 0, 6, 0)); status.AppendChild(icon);
        var text = new FrameworkElementFactory(typeof(TextBlock)); text.SetBinding(TextBlock.TextProperty, new Binding(nameof(CaseRow.Status)));
        text.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(CaseRow.StateBrush))); status.AppendChild(text); panel.AppendChild(status);
        var note = new FrameworkElementFactory(typeof(TextBlock)); note.SetBinding(TextBlock.TextProperty, new Binding(nameof(CaseRow.Note)));
        note.SetBinding(VisibilityProperty, new Binding(nameof(CaseRow.ExecutionNoteVisibility)));
        note.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap); note.SetValue(TextBlock.FontSizeProperty, TextPresentation.CaptionSize);
        note.SetValue(TextBlock.ForegroundProperty, TextPresentation.MutedBrush); panel.AppendChild(note);
        return new() { VisualTree = root };
    }

    private enum RowKind { Action, PreparationCheck, Interval, Response }
    private sealed class StepRow(RowKind kind, string name, string value, TestInjectionStep? step = null, bool preparation = false,
        int? conditionIndex = null, TestInjectionResponse? responseCheck = null) : INotifyPropertyChanged
    {
        public RowKind Kind { get; } = kind;
        public Guid Id => Step?.Id ?? ResponseCheck?.Id ?? Guid.Empty;
        public TestInjectionStep? Step { get; } = step;
        public bool Preparation { get; } = preparation;
        public int? ConditionIndex { get; } = conditionIndex;
        public TestInjectionResponse? ResponseCheck { get; } = responseCheck;
        public string Name { get; } = name;
        private string value = value;
        public string Value { get => value; set { if (this.value == value) return; this.value = value; Changed(nameof(Value)); } }
        public string Status { get; private set; } = "";
        public Brush StateBrush { get; private set; } = TextPresentation.MutedBrush;
        public BmsInjectionStepExecution? Execution { get; set; }
        public BmsInjectionPreparationSnapshot? Check { get; set; }
        public void Update(InjectionDisplayState state) { if (Status == state.Text && StateBrush == state.Brush) return; Status = state.Text; StateBrush = state.Brush; Changed(nameof(Status)); Changed(nameof(StateBrush)); }
        private void Changed(string property) => PropertyChanged?.Invoke(this, new(property));
        public event PropertyChangedEventHandler? PropertyChanged;
    }
    private sealed class CaseRow(Guid id, string name, bool enabled, string enabledText, string disabledText) : INotifyPropertyChanged
    {
        public Guid Id => id;
        public string Name { get; } = name;
        public string Label => Name + "\n" + Status;
        public string Status { get; private set; } = "";
        public string Note { get; private set; } = "";
        public string Icon { get; private set; } = ButtonIcon.History;
        public Brush StateBrush { get; private set; } = TextPresentation.MutedBrush;
        public bool Enabled { get; private set; } = enabled;
        public string EnabledText { get; private set; } = enabled ? enabledText : disabledText;
        public Visibility ExecutionStatusVisibility => Enabled ? Visibility.Visible : Visibility.Hidden;
        public Visibility ExecutionNoteVisibility => Enabled && !string.IsNullOrWhiteSpace(Note) ? Visibility.Visible : Visibility.Collapsed;
        public Brush EnabledBackground { get; private set; } = enabled ? new SolidColorBrush(Color.FromRgb(229, 246, 234)) : new SolidColorBrush(Color.FromRgb(224, 224, 224));
        public Brush EnabledForeground { get; private set; } = enabled ? new SolidColorBrush(Color.FromRgb(14, 96, 39)) : new SolidColorBrush(Color.FromRgb(82, 82, 82));
        public string RunLabel => "运行用例：" + Name;
        public Visibility RunVisibility { get; private set; } = Visibility.Collapsed;
        public bool RunEnabled { get; private set; }
        internal void SetRunState(Visibility visibility, bool enabled)
        {
            if (RunVisibility == visibility && RunEnabled == enabled) return;
            RunVisibility = visibility; RunEnabled = enabled; PropertyChanged?.Invoke(this, new(string.Empty));
        }
        internal void Update(InjectionDisplayState state, string note)
        {
            if (Status == state.Text && Note == note && StateBrush == state.Brush) return;
            Status = state.Text; Note = note; Icon = state.Icon; StateBrush = state.Brush; PropertyChanged?.Invoke(this, new(string.Empty));
        }
        internal void UpdateEnabled(bool value, string enabledLabel, string disabledLabel)
        {
            var label = value ? enabledLabel : disabledLabel;
            if (Enabled == value && EnabledText == label) return;
            Enabled = value; EnabledText = label;
            EnabledBackground = value ? new SolidColorBrush(Color.FromRgb(229, 246, 234)) : new SolidColorBrush(Color.FromRgb(224, 224, 224));
            EnabledForeground = value ? new SolidColorBrush(Color.FromRgb(14, 96, 39)) : new SolidColorBrush(Color.FromRgb(82, 82, 82));
            PropertyChanged?.Invoke(this, new(string.Empty));
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
