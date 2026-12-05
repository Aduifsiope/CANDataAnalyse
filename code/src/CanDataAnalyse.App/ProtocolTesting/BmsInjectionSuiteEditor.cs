using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionSuiteEditor : UserControl
{
    private TestCaseDefinition definition;
    private readonly IReadOnlyList<ProtocolSignalChoice> signals;
    private readonly ListBox tests = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl details = new();
    private readonly TextBlock error = new() { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
    private Guid? selected;
    private bool loading;
    private TextBox? nameBox;
    private DataGrid? responseTable;
    private List<TestInjectionResponse> responses = [];
    private IReadOnlyList<TestInjectionStep> responseSteps = [];
    private int responseIndex;
    private bool placeholderResponse;
    private ComboBox? anchor;
    internal CheckBox? ContinuousHoldBox { get; private set; }
    private ProtocolOperandEditor? responseTime;
    internal BmsInjectionTimingToleranceEditor? TimingToleranceEditor { get; private set; }
    internal ProtocolOperandEditor? PreparationTimeoutEditor { get; private set; }
    private ContentControl? responseFields;
    internal BmsInjectionStepListEditor? PreparationEditor { get; private set; }
    internal BmsInjectionStepListEditor? StepsEditor { get; private set; }
    internal ProtocolConditionEditor? TargetEditor { get; private set; }
    private BmsInjectionConditionListEditor? conditions;
    internal Guid? SelectedTestId => selected;
    internal void SelectIssueRow(string path, int section)
    {
        var key = section switch { 1 => "Preparation", 2 => "PreparationConditions", 3 => "Steps", 4 => "Responses", _ => "" };
        if (key.Length == 0) return;
        var start = path.IndexOf("." + key + "[", StringComparison.Ordinal);
        if (start < 0 || !ProtocolTestUi.FieldIndex(path[(start + 1)..], key, out var index)) return;
        if (section == 2) conditions?.SelectIssueRow(index);
        else if (section == 4 && responseTable is { } table && index < table.Items.Count)
            table.SelectedIndex = index;
        else if ((section == 1 ? PreparationEditor : StepsEditor) is { } editor && index < editor.Table.Items.Count)
            editor.Table.SelectedIndex = index;
    }

    internal void FocusSectionIssue(string path, int section)
    {
        bool Has(string field) => path.Contains(field, StringComparison.Ordinal);
        var step = section == 1 ? PreparationEditor : StepsEditor;
        var condition = section == 2 ? conditions?.Editor : TargetEditor;
        if (Has("PreparationTimeoutMilliseconds")) { PreparationTimeoutEditor?.FocusValue(); return; }
        if (Has("DelayAfterPreviousMilliseconds") && step?.DelayEditor is { } delay) { delay.FocusValue(); return; }
        if (Has("ResponseMilliseconds")) { responseTime?.FocusValue(); return; }
        if ((section is 2 or 4) && condition is not null)
        {
            var operand = Has(".UpperValue") ? condition.UpperValueEditor : Has(".Tolerance") ? condition.ToleranceEditor :
                Has(".Value") ? condition.ValueEditor : null;
            if (operand is not null) { operand.FocusValue(); return; }
        }
        FrameworkElement? target = section switch
        {
            1 or 3 when Has(".ParameterId") => step?.ParameterBox?.OpenButton,
            1 or 3 when Has(".Value.Parameter") && step?.ReferenceButton is { IsVisible: true } reference => reference,
            1 or 3 when Has(".Value") && step?.ValueBox is { IsVisible: true } value => value,
            1 or 3 => step?.Table,
            2 => condition?.SignalBox.OpenButton,
            4 when Has("TimingToleranceMilliseconds") => TimingToleranceEditor?.ValueBox,
            4 when Has("TriggerStepId") => anchor,
            4 => condition?.SignalBox.OpenButton,
            _ => nameBox,
        };
        target?.BringIntoView();
        target?.Focus();
    }
    internal FrameworkElement TakeSection(int section)
    {
        if (details.Content is not StackPanel body) throw new InvalidOperationException("未选中用例。");
        // These are the same editors used for validation and draft recovery.
        var headings = body.Children.OfType<Border>().Where(border => border.Child is TextBlock).ToArray();
        if (section < 0 || section >= headings.Length) throw new ArgumentOutOfRangeException(nameof(section));
        var first = body.Children.IndexOf(headings[section]) + 1;
        var last = section + 1 == headings.Length ? body.Children.Count : body.Children.IndexOf(headings[section + 1]);
        var fields = new StackPanel { Margin = new(0, 4, 0, 8) };
        for (var i = first; i < last; i++)
        {
            var element = body.Children[first]; body.Children.RemoveAt(first); fields.Children.Add(element);
        }
        return fields;
    }

    internal void AuthoringCommand(string action)
    {
        switch (action)
        {
            case "add": AddTest(); break;
            case "copy": Change(d => BmsInjectionDesignCommands.CopyTest(d, selected!.Value), true); break;
            case "delete": Change(d => BmsInjectionDesignCommands.DeleteTest(d, selected!.Value)); break;
            case "up": Change(d => BmsInjectionDesignCommands.MoveTest(d, selected!.Value, -1)); break;
            case "down": Change(d => BmsInjectionDesignCommands.MoveTest(d, selected!.Value, 1)); break;
            case "enable": SetSelectedEnabled(true); break;
            case "disable": SetSelectedEnabled(false); break;
        }
    }
    internal event EventHandler? Edited;
    internal Func<bool>? CanNavigate { get; set; }

    internal void UpdateParameterDeclarations(TestCaseDefinition source)
    {
        var previous = definition.InjectionSuite!.Parameters;
        var current = source.InjectionSuite!.Parameters;
        var renames = previous.Count == current.Count ? previous.Zip(current)
            .Where(p => p.First.Name != p.Second.Name).ToDictionary(p => p.First.Name, p => p.Second.Name, StringComparer.Ordinal) : new Dictionary<string, string>(StringComparer.Ordinal);
        definition = source;
        var wasLoading = loading; loading = true;
        try
        {
            PreparationEditor?.UpdateParameterDeclarations(current, renames);
            StepsEditor?.UpdateParameterDeclarations(current, renames);
            PreparationEditor?.UpdateBusinessParameterDeclarations(source.Parameters);
            StepsEditor?.UpdateBusinessParameterDeclarations(source.Parameters);
            PreparationTimeoutEditor?.UpdateParameterDeclarations(source.Parameters);
            responseTime?.UpdateParameterDeclarations(source.Parameters);
            conditions?.UpdateParameterDeclarations(source.Parameters);
            TargetEditor?.UpdateParameterDeclarations(source.Parameters);
        }
        finally { loading = wasLoading; }
    }

    internal bool SelectTest(Guid id)
    {
        if (definition.InjectionSuite?.Tests.Any(t => t.Id == id) != true || CanNavigate?.Invoke() == false || !TryRead(out _)) return false;
        if (selected == id) return true;
        selected = id; Refresh(); return true;
    }

    internal BmsInjectionSuiteEditor(TestCaseDefinition definition, IReadOnlyList<ProtocolSignalChoice> signals, Guid? selectedTestId = null)
    {
        this.definition = TestCaseSnapshot.Detach(definition); this.signals = signals; selected = selectedTestId;
        BmsInjectionDesignUi.AttachAuthoringStyles(this);
        var grid = new Grid { Margin = new(8), Background = Brushes.White };
        grid.ColumnDefinitions.Add(new() { Width = new(205) }); grid.ColumnDefinitions.Add(new() { Width = new(12) }); grid.ColumnDefinitions.Add(new());
        var navigation = new DockPanel { Background = SystemColors.ControlBrush }; var commands = new WrapPanel();
        var navTitle = new TextBlock { Text = "用例列表", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new(10, 9, 10, 6) };
        DockPanel.SetDock(navTitle, Dock.Top); navigation.Children.Add(navTitle);
        commands.Children.Add(BmsInjectionDesignUi.Command("AddTest", ButtonIcon.Add, AddTest));
        commands.Children.Add(BmsInjectionDesignUi.IconCommand("Test.CopyRule", ButtonIcon.Copy, () => Change(d => BmsInjectionDesignCommands.CopyTest(d, selected!.Value), true)));
        commands.Children.Add(BmsInjectionDesignUi.IconCommand("Test.Delete", ButtonIcon.Delete, () => Change(d => BmsInjectionDesignCommands.DeleteTest(d, selected!.Value))));
        commands.Children.Add(BmsInjectionDesignUi.IconCommand("Test.MoveUp", ButtonIcon.MoveUp, () => Change(d => BmsInjectionDesignCommands.MoveTest(d, selected!.Value, -1))));
        commands.Children.Add(BmsInjectionDesignUi.IconCommand("Test.MoveDown", ButtonIcon.MoveDown, () => Change(d => BmsInjectionDesignCommands.MoveTest(d, selected!.Value, 1))));
        var toolbar = BmsInjectionDesignUi.Toolbar(commands);
        DockPanel.SetDock(toolbar, Dock.Top); navigation.Children.Add(toolbar);
        tests.BorderThickness = new(0); tests.Background = Brushes.Transparent;
        tests.SetResourceReference(ItemsControl.ItemTemplateProperty, "InjectionAuthoringTestItem");
        tests.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "InjectionAuthoringNavItem");
        ScrollViewer.SetHorizontalScrollBarVisibility(tests, ScrollBarVisibility.Disabled);
        navigation.Children.Add(tests); grid.Children.Add(navigation);
        var right = new DockPanel(); DockPanel.SetDock(error, Dock.Bottom); right.Children.Add(error);
        right.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = details });
        Grid.SetColumn(right, 2); grid.Children.Add(right); Content = grid;
        tests.SelectionChanged += Select; Refresh();
    }

    internal bool TryRead(out TestInjectionSuite? suite, IDictionary<string, string>? recovery = null, string path = "InjectionSuite")
    {
        SyncResponseLink();
        suite = definition.InjectionSuite;
        var item = suite?.Tests.FirstOrDefault(t => t.Id == selected);
        if (item is null) return true;
        var index = Array.FindIndex(suite!.Tests.ToArray(), t => t.Id == item.Id);
        var prefix = $"{path}.Tests[{index}]";
        if (!PreparationEditor!.TryRead(out var preparation, recovery, prefix + ".Preparation") ||
            !StepsEditor!.TryRead(out var steps, recovery, prefix + ".Steps") ||
            !conditions!.TryRead(out var initial, recovery, prefix + ".PreparationConditions") ||
            !PreparationTimeoutEditor!.TryRead(out var preparationTimeout, recovery, prefix + ".PreparationTimeoutMilliseconds")) return Invalid();
        if (!ReadResponse(recovery, prefix + ".Responses")) return Invalid();
        var changed = item with { Name = nameBox!.Text, Preparation = preparation, Steps = steps,
            PreparationConditions = initial, PreparationTimeoutMilliseconds = preparationTimeout,
            Responses = placeholderResponse ? [] : responses.ToArray() };
        try { definition = BmsInjectionDesignCommands.UpdateTest(definition, changed); }
        catch (InvalidOperationException exception) when (exception.Message is "INJECTION_ID_DUPLICATE" or "INJECTION_ID_EMPTY")
        {
            error.Text = ProtocolIssueText.Description(exception.Message) + $" ({exception.Message})";
            return false;
        }
        suite = definition.InjectionSuite;
        error.Text = PreparationEditor.Error is { } prepError ? BmsInjectionDesignUi.Text(prepError) : StepsEditor.Error is { } stepError ? BmsInjectionDesignUi.Text(stepError) : "";
        return true;
        bool Invalid() { error.Text = BmsInjectionDesignUi.Text("InvalidValue"); return false; }
    }

    internal IReadOnlyDictionary<string, string> CaptureRecoveryFields()
    {
        var recovery = new Dictionary<string, string>(StringComparer.Ordinal);
        TryRead(out _, recovery);
        return recovery;
    }

    internal void RestoreRecovery(IReadOnlyDictionary<string, string> fields, string path = "InjectionSuite")
    {
        var items = definition.InjectionSuite?.Tests ?? [];
        for (var i = 0; i < items.Count; i++) if (fields.Keys.Any(k => k.StartsWith($"{path}.Tests[{i}].", StringComparison.Ordinal))) { selected = items[i].Id; Refresh(); break; }
        var index = Array.FindIndex(items.ToArray(), t => t.Id == selected); var prefix = $"{path}.Tests[{index}]";
        PreparationEditor?.RestoreRecovery(fields, prefix + ".Preparation"); StepsEditor?.RestoreRecovery(fields, prefix + ".Steps");
        conditions?.RestoreRecovery(fields, prefix + ".PreparationConditions");
        var responsePath = prefix + ".Responses";
        for (var i = 0; i < responses.Count; i++)
            if (fields.Keys.Any(key => key.StartsWith($"{responsePath}[{i}].", StringComparison.Ordinal)))
            { responseTable!.SelectedIndex = i; break; }
        var checkPath = $"{responsePath}[{responseIndex}]";
        TargetEditor?.RestoreRecovery(fields, checkPath + ".Target");
        responseTime?.RestoreRecovery(fields, checkPath + ".ResponseMilliseconds");
        TimingToleranceEditor?.RestoreRecovery(fields, checkPath + ".TimingToleranceMilliseconds");
        PreparationTimeoutEditor?.RestoreRecovery(fields, prefix + ".PreparationTimeoutMilliseconds");
    }

    private void Select(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        var next = (tests.SelectedItem as TestChoice)?.Id;
        if (CanNavigate?.Invoke() == false || !TryRead(out _)) { loading = true; tests.SelectedItem = tests.Items.OfType<TestChoice>().FirstOrDefault(t => t.Id == selected); loading = false; return; }
        selected = next; Build();
    }
    private void AddTest()
    {
        if (CanNavigate?.Invoke() == false || !TryRead(out _)) return;
        definition = BmsInjectionDesignCommands.AddTest(definition, BmsInjectionDesignUi.Text("NewTest"));
        selected = definition.InjectionSuite!.Tests.Last().Id; Refresh(); Edited?.Invoke(this, EventArgs.Empty);
    }
    private void Change(Func<TestCaseDefinition, TestCaseDefinition> change, bool last = false)
    {
        if (selected is null || CanNavigate?.Invoke() == false || !TryRead(out _)) return;
        definition = change(definition); if (last) selected = definition.InjectionSuite!.Tests.Last().Id;
        Refresh(); Edited?.Invoke(this, EventArgs.Empty);
    }
    private void SetSelectedEnabled(bool value)
    {
        Change(current =>
        {
            var item = current.InjectionSuite!.Tests.Single(test => test.Id == selected);
            return BmsInjectionDesignCommands.UpdateTest(current, item with { Enabled = value });
        });
    }
    private void Refresh()
    {
        loading = true; var items = definition.InjectionSuite?.Tests ?? [];
        tests.ItemsSource = items.Select((t, i) => new TestChoice(t.Id, $"{i + 1}. {t.Name}",
            ProtocolTestUi.Format("Injection.Design.Counts", t.Preparation.Count, t.Steps.Count))).ToArray();
        tests.SelectedItem = tests.Items.OfType<TestChoice>().FirstOrDefault(t => t.Id == selected) ?? tests.Items.OfType<TestChoice>().FirstOrDefault();
        selected = (tests.SelectedItem as TestChoice)?.Id; Build(); loading = false;
    }
    private void Build()
    {
        var item = definition.InjectionSuite?.Tests.FirstOrDefault(t => t.Id == selected);
        if (item is null) { details.Content = null; PreparationEditor = StepsEditor = null; TargetEditor = null; conditions = null; return; }
        var wasLoading = loading; loading = true;
        var body = new StackPanel { Margin = new(0, 0, 8, 16) };
        body.Children.Add(BmsInjectionDesignUi.Heading("Basic"));
        nameBox = ProtocolTestUi.Box(item.Name); nameBox.Name = "InjectionTestNameBox";
        body.Children.Add(BmsInjectionDesignUi.Row("TestName", nameBox, ProtocolTestUi.NameWidth));
        body.Children.Add(BmsInjectionDesignUi.Heading("Preparation"));
        PreparationEditor = new(item.Preparation, true, definition.InjectionSuite!.Parameters, definition.Parameters); body.Children.Add(PreparationEditor);
        body.Children.Add(BmsInjectionDesignUi.Heading("PreparationConditions"));
        conditions = new(item.PreparationConditions, signals, definition.Parameters); body.Children.Add(conditions);
        PreparationTimeoutEditor = new(item.PreparationTimeoutMilliseconds, TestParameterType.Duration, null, definition.Parameters, injectionForm: true);
        body.Children.Add(BmsInjectionDesignUi.Row("PreparationTimeout", PreparationTimeoutEditor));
        body.Children.Add(new TextBlock { Text = BmsInjectionDesignUi.Text("PreparationTimeoutHelp"), TextWrapping = TextWrapping.Wrap,
            Foreground = TextPresentation.MutedBrush, Margin = new(0, 0, 0, 12) });
        body.Children.Add(BmsInjectionDesignUi.Heading("Formal"));
        StepsEditor = new(item.Steps, false, definition.InjectionSuite.Parameters, definition.Parameters); body.Children.Add(StepsEditor);
        body.Children.Add(BmsInjectionDesignUi.Heading("Response"));
        responses = item.Responses.ToList(); responseSteps = item.Steps;
        placeholderResponse = responses.Count == 0;
        if (placeholderResponse) responses.Add(NewResponse());
        responseIndex = 0;
        var commands = new WrapPanel();
        commands.Children.Add(BmsInjectionDesignUi.Command("AddResponse", ButtonIcon.Add, AddResponse));
        commands.Children.Add(BmsInjectionDesignUi.IconCommand("Test.Delete", ButtonIcon.Delete, DeleteResponse));
        body.Children.Add(BmsInjectionDesignUi.Toolbar(commands));
        responseTable = new() { Name = "InjectionResponseTable", AutoGenerateColumns = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            IsReadOnly = true, CanUserAddRows = false, CanUserSortColumns = false, SelectionMode = DataGridSelectionMode.Single,
            EnableRowVirtualization = true, MaxHeight = 170, Margin = new(0, 0, 0, 12) };
        responseTable.SetResourceReference(StyleProperty, "ParameterTable");
        foreach (var (title, member, width) in new (string, string, DataGridLength)[]
        {
            ("序号", nameof(ResponseLine.Order), 48), ("DBC 信号", nameof(ResponseLine.Signal), new(1, DataGridLengthUnitType.Star)),
            ("比较条件", nameof(ResponseLine.Expectation), new(1, DataGridLengthUnitType.Star)),
            ("起算步骤", nameof(ResponseLine.Step), new(1, DataGridLengthUnitType.Star)),
            ("期限 / 时长", nameof(ResponseLine.Limit), 120), ("时间误差", nameof(ResponseLine.Tolerance), 94)
        }) responseTable.Columns.Add(new DataGridTextColumn { Header = title, Binding = new Binding(member), Width = width });
        body.Children.Add(responseTable);
        responseFields = new(); body.Children.Add(responseFields);
        RefreshResponses();
        responseTable.SelectionChanged += (_, _) =>
        {
            if (loading || responseTable.SelectedIndex < 0 || responseTable.SelectedIndex == responseIndex) return;
            var next = responseTable.SelectedIndex;
            if (!ReadResponse()) { RefreshResponses(rebuild: false); return; }
            responseIndex = next;
            RefreshResponses();
        };
        details.Content = body; loading = wasLoading;
        nameBox.TextChanged += (_, _) => Changed();
        PreparationEditor.Edited += (_, _) => Changed(); conditions.Edited += (_, _) => Changed();
        PreparationEditor.ProtocolVersionRequired += AdoptProtocolVersion;
        StepsEditor.ProtocolVersionRequired += AdoptProtocolVersion;
        PreparationTimeoutEditor.Edited += (_, _) => Changed();
        StepsEditor.Edited += (_, _) =>
        {
            if (StepsEditor.TryRead(out var steps)) { responseSteps = steps; SetAnchors(steps, anchor?.SelectedValue as Guid?); RefreshResponses(rebuild: false); }
            Changed();
        };
    }

    private void BuildResponse()
    {
        var response = responses[responseIndex];
        var responseBody = new StackPanel();
        anchor = new() { MinHeight = 30, DisplayMemberPath = nameof(AnchorChoice.Label), SelectedValuePath = nameof(AnchorChoice.Id) };
        SetAnchors(responseSteps, response.TriggerStepId);
        responseBody.Children.Add(BmsInjectionDesignUi.Row("Anchor", anchor));
        var hold = new CheckBox { Content = "持续保持条件", IsChecked = response.RequireContinuousHold, Margin = new(0, 0, 0, 12) };
        ContinuousHoldBox = hold;
        responseBody.Children.Add(hold);
        responseTime = new(response.ResponseMilliseconds, TestParameterType.Duration, null, definition.Parameters, injectionForm: true);
        TimingToleranceEditor = new(response) { Margin = new(0, 8, 0, 0) };
        var timingRow = new StackPanel();
        timingRow.Children.Add(responseTime); timingRow.Children.Add(TimingToleranceEditor);
        var timingField = BmsInjectionDesignUi.Row("ResponseTime", timingRow);
        responseBody.Children.Add(timingField);
        var durationLabel = timingField.Children.OfType<TextBlock>().Single();
        void UpdateTimingMode()
        {
            var continuous = hold.IsChecked == true;
            durationLabel.SetResourceReference(TextBlock.TextProperty, continuous ? "Injection.Design.HoldTime" : "Injection.Design.ResponseTime");
            TimingToleranceEditor.Visibility = continuous ? Visibility.Collapsed : Visibility.Visible;
        }
        UpdateTimingMode();
        hold.Checked += (_, _) => { UpdateTimingMode(); ResponseEdited(); };
        hold.Unchecked += (_, _) => { UpdateTimingMode(); ResponseEdited(); };
        TargetEditor = new(response.Target, signals, definition.Parameters, injectionForm: true); responseBody.Children.Add(TargetEditor);
        TimingToleranceEditor.UpdateDefault(TargetEditor.SignalBox.SelectedItem as ProtocolSignalChoice);
        responseFields!.Content = responseBody;
        anchor.SelectionChanged += (_, _) => ResponseEdited();
        responseTime.Edited += (_, _) => ResponseEdited(); TimingToleranceEditor.Edited += (_, _) => ResponseEdited();
        TargetEditor.Edited += (_, _) => { TimingToleranceEditor.UpdateDefault(TargetEditor.SignalBox.SelectedItem as ProtocolSignalChoice); ResponseEdited(); };
    }

    private void ResponseEdited()
    {
        if (loading) return;
        placeholderResponse = false;
        if (ReadResponse()) RefreshResponses(rebuild: false);
        Changed();
    }

    private bool ReadResponse(IDictionary<string, string>? recovery = null, string path = "")
    {
        if (placeholderResponse || responseIndex < 0) return true;
        var field = $"{path}[{responseIndex}]";
        var continuous = ContinuousHoldBox!.IsChecked == true;
        double? tolerance = null;
        if (!TargetEditor!.TryRead(out var target, recovery, field + ".Target") ||
            !responseTime!.TryRead(out var time, recovery, field + ".ResponseMilliseconds") ||
            !continuous && !TimingToleranceEditor!.TryRead(out tolerance, recovery, field + ".TimingToleranceMilliseconds")) return false;
        responses[responseIndex] = responses[responseIndex] with
        {
            Target = target, TriggerStepId = anchor!.SelectedValue is Guid id ? id : Guid.Empty,
            ResponseMilliseconds = time, RequireContinuousHold = continuous,
            UseTimingTolerance = !continuous && TimingToleranceEditor!.EnabledBox.IsChecked == true,
            TimingToleranceMilliseconds = tolerance
        };
        SyncResponseLink();
        return true;
    }

    private static TestInjectionResponse NewResponse() => new() { TimingToleranceMilliseconds = 1000 };

    private void AddResponse()
    {
        if (!ReadResponse() || responses.Count >= 64) return;
        if (!placeholderResponse) responses.Add(NewResponse());
        placeholderResponse = false;
        responseIndex = responses.Count - 1;
        RefreshResponses(); Changed();
    }

    private void DeleteResponse()
    {
        if (placeholderResponse || responseIndex < 0) return;
        responses.RemoveAt(responseIndex);
        placeholderResponse = responses.Count == 0;
        if (placeholderResponse) responses.Add(NewResponse());
        responseIndex = Math.Min(responseIndex, responses.Count - 1);
        RefreshResponses(); Changed();
    }

    private void RefreshResponses(bool rebuild = true)
    {
        var wasLoading = loading; loading = true;
        try
        {
            var rows = responses.Select((check, index) =>
            {
                var step = responseSteps.ToList().FindIndex(item => item.Id == check.TriggerStepId);
                var condition = check.Target;
                var comparison = ProtocolTestUi.Text("Test.Compare." + condition.Comparison);
                var expected = condition.Comparison is TestComparison.Inside or TestComparison.Outside
                    ? $"{comparison} [{Operand(condition.Value)}, {Operand(condition.UpperValue)}]" : $"{comparison} {Operand(condition.Value)}";
                return new ResponseLine(index + 1, condition.Signal?.SignalName ?? "未选择信号", expected,
                    step < 0 ? "未选择步骤" : $"{step + 1}. {BmsInjectionDesignUi.Parameter(responseSteps[step].ParameterId)}",
                    (check.RequireContinuousHold ? "保持 " : "") + Operand(check.ResponseMilliseconds, " ms"),
                    check.RequireContinuousHold ? "—" : !check.UseTimingTolerance ? "未启用" :
                    check.TimingToleranceMilliseconds is { } tolerance ? ProtocolTestUi.Numeric(tolerance) + " ms" : "自动");
            }).ToArray();
            if (responseTable!.ItemsSource is not ResponseLine[] previous || !previous.SequenceEqual(rows)) responseTable.ItemsSource = rows;
            responseTable.SelectedIndex = responseIndex;
            if (rebuild) BuildResponse();
            SyncResponseLink();
        }
        finally { loading = wasLoading; }
        static string Operand(TestOperand? operand, string suffix = "") => operand?.Parameter is { } name ? "$" + name :
            operand?.Enumeration is { } e ? e.Name : operand?.Number is { } number ? ProtocolTestUi.Numeric(number) + suffix : "—";
    }
    private void SetAnchors(IReadOnlyList<TestInjectionStep> steps, Guid? id)
    {
        var wasLoading = loading; loading = true;
        var choices = steps.Select((s, i) => new AnchorChoice(s.Id, $"{i + 1}. " + BmsInjectionDesignUi.Parameter(s.ParameterId))).ToList();
        if (id is { } original && original != Guid.Empty && choices.All(c => c.Id != original)) choices.Add(new(original, ProtocolTestUi.Text("Test.Unresolved")));
        anchor!.ItemsSource = choices; anchor.SelectedValue = id; loading = wasLoading;
        SyncResponseLink();
    }
    private void AdoptProtocolVersion(string requiredVersion)
    {
        if (definition.InjectionSuite is not { } suite) return;
        var current = BmsInjectionParameters.VersionOrder(suite.ProtocolVersion);
        if (current > 0 && current < BmsInjectionParameters.VersionOrder(requiredVersion))
            definition = definition with { InjectionSuite = suite with { ProtocolVersion = requiredVersion } };
    }
    private void SyncResponseLink()
    {
        if (StepsEditor is not null)
            StepsEditor.LinkedResponses = (placeholderResponse ? Enumerable.Empty<TestInjectionResponse>() : responses)
                .Select((check, index) => (check.TriggerStepId, Number: index + 1))
                .Where(reference => reference.TriggerStepId != Guid.Empty).ToLookup(reference => reference.TriggerStepId, reference => reference.Number);
    }
    private void Changed()
    {
        if (loading) return;
        Edited?.Invoke(this, EventArgs.Empty);
        if (TryRead(out _))
        {
            loading = true;
            tests.ItemsSource = definition.InjectionSuite!.Tests.Select((t, i) => new TestChoice(t.Id, $"{i + 1}. {t.Name}", ProtocolTestUi.Format("Injection.Design.Counts", t.Preparation.Count, t.Steps.Count))).ToArray();
            tests.SelectedItem = tests.Items.OfType<TestChoice>().FirstOrDefault(t => t.Id == selected); loading = false;
        }
    }
    private sealed record TestChoice(Guid Id, string Name, string Counts);
    private sealed record AnchorChoice(Guid Id, string Label);
    private sealed record ResponseLine(int Order, string Signal, string Expectation, string Step, string Limit, string Tolerance);
}
