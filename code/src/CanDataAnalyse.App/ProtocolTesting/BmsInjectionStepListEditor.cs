using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionStepListEditor : UserControl
{
    internal event Action<string>? ProtocolVersionRequired;
    private IReadOnlyList<TestInjectionStep> steps;
    private readonly bool preparation;
    private IReadOnlyList<TestInjectionParameter> parameters;
    private IReadOnlyList<TestParameterDefinition> businessParameters;
    private readonly ContentControl details = new();
    private readonly TextBlock selectionError = new()
    {
        Text = "当前步骤有无效输入，请修正后再切换。",
        Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap,
        Margin = new(0, 0, 0, 8), Visibility = Visibility.Collapsed
    };
    private TestInjectionStep? selected;
    private bool loading;
    private BmsInjectionParameterSelector? parameterBox;
    private ComboBox? operationBox, modeBox;
    private Button? referenceButton;
    private string? referenceName;
    private ComboBox? externalBox;
    private TextBox? valueBox;
    private ProtocolOperandEditor? delay;
    private TextBlock? unit;
    private FrameworkElement? valueRow;
    private ColumnDefinition? valueColumn;
    internal DataGrid Table { get; }
    internal Guid? SelectedId => selected?.Id;
    internal TextBox? ValueBox => valueBox;
    internal string? ValueUnit => unit?.Text;
    internal BmsInjectionParameterSelector? ParameterBox => parameterBox;
    internal ComboBox? OperationBox => operationBox;
    internal Button? ReferenceButton => referenceButton;
    internal ComboBox? ExternalValueBox => externalBox;
    internal ProtocolOperandEditor? DelayEditor => delay;
    internal Guid? LinkedStepId { get; set; }
    internal ILookup<Guid, int> LinkedResponses { get; set; } = Array.Empty<Guid>().ToLookup(id => id, _ => 0);
    internal string? Error { get; private set; }
    internal event EventHandler? Edited;

    internal void UpdateBusinessParameterDeclarations(IReadOnlyList<TestParameterDefinition> declarations)
    { businessParameters = declarations; delay?.UpdateParameterDeclarations(declarations); }

    internal void UpdateParameterDeclarations(IReadOnlyList<TestInjectionParameter> declarations, IReadOnlyDictionary<string, string> renames)
    {
        var wasLoading = loading; loading = true;
        try
        {
            parameters = declarations;
            steps = steps.Select(step => step.Value?.Parameter is { } name && renames.TryGetValue(name, out var renamed)
                ? step with { Value = step.Value with { Parameter = renamed } } : step).ToArray();
            selected = steps.FirstOrDefault(step => step.Id == selected?.Id);
            if (referenceButton is not null)
            {
                if (referenceName is { } name && renames.TryGetValue(name, out var renamed)) referenceName = renamed;
                RefreshReferenceDisplay();
            }
            // Refresh captions without rebuilding the selected step's unfinished input fields.
            UpdateRows();
            Table.SelectedIndex = Array.FindIndex(steps.ToArray(), s => s.Id == selected?.Id);
        }
        finally { loading = wasLoading; }
    }

    internal BmsInjectionStepListEditor(IReadOnlyList<TestInjectionStep> steps, bool preparation,
        IReadOnlyList<TestInjectionParameter> parameters, IReadOnlyList<TestParameterDefinition> businessParameters)
    {
        this.steps = steps; this.preparation = preparation; this.parameters = parameters; this.businessParameters = businessParameters;
        BmsInjectionDesignUi.AttachAuthoringStyles(this);
        var body = new StackPanel();
        var commands = new WrapPanel();
        commands.Children.Add(BmsInjectionDesignUi.Command("AddStep", ButtonIcon.Add, () => Change(() =>
            this.steps = this.steps.Append(new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 0 } }).ToArray(), selectLast: true)));
        commands.Children.Add(BmsInjectionDesignUi.IconCommand("Test.Delete", ButtonIcon.Delete, Delete));
        commands.Children.Add(BmsInjectionDesignUi.IconCommand("Test.MoveUp", ButtonIcon.MoveUp, () => Move(-1)));
        commands.Children.Add(BmsInjectionDesignUi.IconCommand("Test.MoveDown", ButtonIcon.MoveDown, () => Move(1)));
        body.Children.Add(BmsInjectionDesignUi.CompactList(BmsInjectionDesignUi.Toolbar(commands)));
        Table = BmsInjectionDesignUi.Table(("Parameter", nameof(StepRow.Parameter), 0), ("Value", nameof(StepRow.Value), 160));
        if (!preparation) Table.Columns.Add(new DataGridTextColumn { Header = BmsInjectionDesignUi.Text("Delay"),
            Binding = new System.Windows.Data.Binding(nameof(StepRow.Delay)), Width = 155 });
        Table.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(SelectByPointer), handledEventsToo: true);
        Table.SelectionChanged += Select;
        body.Children.Add(BmsInjectionDesignUi.CompactList(Table));
        body.Children.Add(selectionError); body.Children.Add(details); Content = body;
        Refresh();
    }

    internal bool TryRead(out IReadOnlyList<TestInjectionStep> result, IDictionary<string, string>? recovery = null, string path = "")
    {
        result = steps;
        if (selected is null) return true;
        var operation = operationBox!.SelectedValue is TestInjectionOperation op ? op : selected.Operation;
        var id = parameterBox!.SelectedValue is ushort number ? number : selected.ParameterId;
        TestInjectionValue? value = null;
        BmsInjectionParameters.TryGet(id, out var parameter);
        var index = Array.FindIndex(steps.ToArray(), s => s.Id == selected.Id);
        if (operation == TestInjectionOperation.Set)
        {
            if (parameter is null) value = selected.Value;
            else if (parameter.Kind != BmsInjectionValueKind.RawBytes && Equals(modeBox!.SelectedValue, "Parameter")) value = new() { Parameter = referenceName ?? "" };
            else if (parameter.Kind == BmsInjectionValueKind.RawBytes)
            {
                var tokens = valueBox!.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var bytes = new byte[4];
                if (tokens.Length != 4 || tokens.Where((token, i) => i >= 4 || token.Length != 2 ||
                        !byte.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[i])).Any())
                {
                    if (recovery is null) return false;
                    recovery[$"{path}[{index}].Value"] = valueBox.Text; value = FixedRecoveryValue();
                }
                else value = new() { RawBytes = bytes };
            }
            else if (BmsInjectionDesignUi.ReadValue(id, valueBox!.Text, out var physical)) value = new() { PhysicalValue = physical };
            else
            {
                if (recovery is null) return false;
                recovery[$"{path}[{index}].Value"] = valueBox.Text; value = FixedRecoveryValue();
            }
        }
        var timing = selected.DelayAfterPreviousMilliseconds;
        if (delay is not null && !delay.TryRead(out timing, recovery, $"{path}[{index}].DelayAfterPreviousMilliseconds")) return false;
        var updated = selected with { ParameterId = id, Operation = operation, Value = value, DelayAfterPreviousMilliseconds = timing };
        steps = steps.Select(s => s.Id == selected.Id ? updated : s).ToArray(); selected = updated;
        result = steps; return true;
    }

    internal void RestoreRecovery(IReadOnlyDictionary<string, string> fields, string path)
    {
        var wasLoading = loading; loading = true;
        try
        {
            for (var i = 0; i < steps.Count; i++)
                if (fields.Keys.Any(key => key.StartsWith($"{path}[{i}].", StringComparison.Ordinal)))
                { Table.SelectedIndex = i; selected = steps[i]; Build(); break; }
            var index = Array.FindIndex(steps.ToArray(), s => s.Id == selected?.Id);
            if (valueBox is not null && fields.TryGetValue($"{path}[{index}].Value", out var text)) valueBox.Text = text;
            delay?.RestoreRecovery(fields, $"{path}[{index}].DelayAfterPreviousMilliseconds");
        }
        finally { loading = wasLoading; }
    }

    // Build infers fixed/reference mode from Parameter, including when restoring an invalid draft.
    private TestInjectionValue? FixedRecoveryValue() => selected?.Value is { } value ? value with { Parameter = null } : null;

    private void Refresh(Guid? id = null)
    {
        loading = true;
        Table.ItemsSource = steps.Select((s, i) => new StepRow(s, i)).ToArray();
        Table.SelectedIndex = Math.Max(0, Array.FindIndex(steps.ToArray(), s => s.Id == id));
        selected = Table.SelectedItem is StepRow row ? row.Step : null; Build(); loading = false;
    }
    private void SelectByPointer(object sender, MouseButtonEventArgs e)
    {
        if (loading || e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject origin ||
            ItemsControl.ContainerFromElement(Table, origin) is not DataGridRow row || row.Item is not StepRow item)
            return;

        // This is a single-selection read-only grid. Handle clicks on the row
        // even when the pointer hits a background rather than a cell's content.
        e.Handled = true;
        Table.SelectedItem = item;
        if (!ReferenceEquals(Table.SelectedItem, item)) return;
        for (var node = origin as Visual; node is not null && node != row; node = VisualTreeHelper.GetParent(node) as Visual)
        {
            if (node is not DataGridCell cell) continue;
            cell.Focus();
            return;
        }
        if (!Table.IsKeyboardFocusWithin) Table.Focus();
    }

    private void Select(object sender, SelectionChangedEventArgs e)
    {
        if (loading || e.OriginalSource != Table) return;
        var next = (Table.SelectedItem as StepRow)?.Step.Id;
        if (!TryRead(out _))
        {
            loading = true;
            try { Table.SelectedItem = Table.Items.OfType<StepRow>().FirstOrDefault(r => r.Step.Id == selected?.Id); }
            finally { loading = false; }
            selectionError.Visibility = Visibility.Visible;
            return;
        }
        selectionError.Visibility = Visibility.Collapsed;
        selected = steps.FirstOrDefault(s => s.Id == next); Build();
    }
    private void Build()
    {
        if (selected is null) { details.Content = null; referenceButton = null; referenceName = null; return; }
        var wasLoading = loading; loading = true;
        parameterBox = new() { MinHeight = 30, SelectedValue = selected.ParameterId };
        BmsInjectionDesignUi.StylePicker(parameterBox.OpenButton);
        operationBox = ProtocolTestUi.Choices(Enum.GetValues<TestInjectionOperation>(), "Injection.Operation."); operationBox.SelectedValue = selected.Operation;
        modeBox = ProtocolTestUi.Choices(new[] { "Fixed", "Parameter" }, "Test.Operand."); modeBox.SelectedValue = selected.Value?.Parameter is null ? "Fixed" : "Parameter";
        referenceName = selected.Value?.Parameter;
        referenceButton = new() { Name = "SelectInjectionValueParameterButton" };
        BmsInjectionDesignUi.StylePicker(referenceButton);
        referenceButton.SetResourceReference(ContentControl.ContentTemplateProperty, "InjectionAuthoringPickerText");
        System.Windows.Automation.AutomationProperties.SetName(referenceButton, "选择注入值参数");
        referenceButton.Click += (_, _) => PickReference();
        valueBox = ProtocolTestUi.Box(selected.Value?.RawBytes is { } raw ? string.Join(" ", raw.Select(b => b.ToString("X2"))) : BmsInjectionDesignUi.ValueText(selected.ParameterId, selected.Value?.PhysicalValue), true);
        externalBox = new() { MinHeight = 30, DisplayMemberPath = nameof(ExternalChoice.Label) };
        externalBox.ItemContainerStyle = BmsInjectionDesignUi.StyleDropdownOptions(ProtocolTestUi.AvailabilityStyle(externalBox.ItemContainerStyle));
        unit = new() { Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = TextPresentation.MutedBrush };
        var values = new Grid(); values.ColumnDefinitions.Add(new() { Width = new(120) });
        valueColumn = new() { MaxWidth = ProtocolTestUi.NumberWidth }; values.ColumnDefinitions.Add(valueColumn);
        values.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        modeBox.Margin = new(0, 0, 8, 0); values.Children.Add(modeBox);
        Grid.SetColumn(valueBox, 1); Grid.SetColumn(referenceButton, 1); Grid.SetColumn(externalBox, 1); Grid.SetColumn(unit, 2);
        values.Children.Add(valueBox); values.Children.Add(referenceButton); values.Children.Add(externalBox); values.Children.Add(unit);
        var body = new StackPanel(); body.Children.Add(BmsInjectionDesignUi.Row("Parameter", parameterBox, ProtocolTestUi.NameWidth));
        body.Children.Add(BmsInjectionDesignUi.Row("Operation", operationBox, ProtocolTestUi.ChoiceWidth));
        valueRow = BmsInjectionDesignUi.Row("Value", values); body.Children.Add(valueRow);
        var index = Array.FindIndex(steps.ToArray(), s => s.Id == selected.Id);
        delay = !preparation && index > 0 || selected.DelayAfterPreviousMilliseconds.Parameter is not null || selected.DelayAfterPreviousMilliseconds.Number != 0
            ? new(selected.DelayAfterPreviousMilliseconds, TestParameterType.Duration, null, businessParameters, injectionForm: true) : null;
        if (delay is not null) body.Children.Add(BmsInjectionDesignUi.Row("Delay", delay));
        details.Content = body; RefreshValueMode(); loading = wasLoading;
        parameterBox.SelectionChanged += (_, _) =>
        {
            if (!loading && parameterBox.SelectedValue is ushort parameterId)
            {
                ProtocolVersionRequired?.Invoke(BmsInjectionParameters.MinimumProtocolVersion(parameterId));
                if (parameterId == BmsInjectionRequest.ClearAllCommandId)
                    operationBox.SelectedValue = TestInjectionOperation.Cancel;
                else if (parameterId == BmsInjectionRequest.SetAllCellVoltagesCommandId)
                    operationBox.SelectedValue = TestInjectionOperation.Set;
            }
            RefreshValueMode(); ChangeValue();
        };
        operationBox.SelectionChanged += (_, _) => { RefreshValueMode(); ChangeValue(); };
        modeBox.SelectionChanged += (_, _) => { if (loading) return; RefreshValueMode(); ChangeValue(); };
        valueBox.TextChanged += (_, _) => { RefreshExternalChoice(); ChangeValue(); };
        externalBox.SelectionChanged += (_, _) =>
        {
            if (!loading && externalBox.SelectedItem is ExternalChoice { Value: { } value }) valueBox.Text = $"{value:X2} 00 00 00";
        };
        if (delay is not null) delay.Edited += (_, _) => ChangeValue();
    }
    private void RefreshValueMode()
    {
        var cancel = operationBox?.SelectedValue is TestInjectionOperation.Cancel;
        operationBox!.IsEnabled = parameterBox?.SelectedValue is not (BmsInjectionRequest.ClearAllCommandId or BmsInjectionRequest.SetAllCellVoltagesCommandId);
        if (valueRow is null) return;
        valueRow.Visibility = cancel ? Visibility.Collapsed : Visibility.Visible;
        BmsInjectionParameters.TryGet(parameterBox?.SelectedValue as ushort? ?? 0, out var parameter);
        var raw = parameter?.Kind == BmsInjectionValueKind.RawBytes;
        if (raw)
        {
            var wasLoading = loading; loading = true;
            try { modeBox!.SelectedValue = "Fixed"; }
            finally { loading = wasLoading; }
        }
        modeBox!.IsEnabled = !raw && parameter is not null;
        valueBox!.IsEnabled = parameter is not null;
        var reference = !raw && Equals(modeBox.SelectedValue, "Parameter");
        valueColumn!.MaxWidth = reference ? 300 : raw ? ProtocolTestUi.UnitWidth : ProtocolTestUi.NumberWidth;
        valueBox!.Visibility = reference || raw ? Visibility.Collapsed : Visibility.Visible;
        externalBox!.Visibility = raw ? Visibility.Visible : Visibility.Collapsed;
        referenceButton!.Visibility = reference ? Visibility.Visible : Visibility.Collapsed;
        referenceButton.IsEnabled = parameter?.Resolution is not null;
        RefreshExternalChoice();
        RefreshReferenceDisplay();
    }
    private void RefreshReferenceDisplay()
    {
        if (referenceButton is null || unit is null) return;
        var id = parameterBox?.SelectedValue ?? 0;
        BmsInjectionParameters.TryGet(id, out var parameter);
        var raw = parameter?.Kind == BmsInjectionValueKind.RawBytes;
        var reference = referenceButton.Visibility == Visibility.Visible;
        var declaration = parameters.FirstOrDefault(p => p.Name == referenceName);
        var summary = string.IsNullOrEmpty(referenceName) ? "选择注入值参数" :
            declaration is null ? referenceName + "（" + ProtocolTestUi.Text("Test.Unresolved") + "）" :
            parameter is not null && !parameter.AcceptsNamedValueUnit(declaration.Unit) ? referenceName + "（单位不匹配）" : referenceName;
        referenceButton.Content = summary;
        referenceButton.ToolTip = summary;
        unit!.Text = raw ? BmsInjectionDesignUi.Text("BinaryValue") : reference
            ? declaration?.Unit ?? BmsInjectionDesignUi.ValueUnit(id)
            : BmsInjectionDesignUi.ValueUnit(id);
    }
    private void PickReference()
    {
        if (referenceButton is not { IsVisible: true, IsEnabled: true } ||
            !BmsInjectionParameters.TryGet(parameterBox?.SelectedValue ?? 0, out var parameter)) return;
        var choices = parameters.Where(p => parameter.AcceptsNamedValueUnit(p.Unit)).ToArray();
        var picked = ProtocolParameterPicker.Show(Window.GetWindow(this), "选择注入值参数", choices.Select(p =>
            new ProtocolParameterPicker.Choice(p.Name, (p.DefaultValue.ToString(CultureInfo.CurrentCulture) + " " + p.Unit).Trim(), p.Description)).ToArray(),
            Array.FindIndex(choices, p => p.Name == referenceName));
        if (picked < 0 || choices[picked].Name == referenceName) return;
        referenceName = choices[picked].Name;
        RefreshReferenceDisplay();
        ChangeValue();
    }
    private void RefreshExternalChoice()
    {
        if (externalBox?.Visibility != Visibility.Visible || valueBox is null) return;
        var tokens = valueBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var bytes = new byte[4];
        var valid = tokens.Length == 4 && tokens.Select((token, i) => token.Length == 2 &&
            byte.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[i])).All(ok => ok) &&
            bytes[0] <= 1 && bytes.Skip(1).All(b => b == 0);
        var choices = new List<ExternalChoice> { new(0, "0"), new(1, "1") };
        if (!valid) choices.Add(new(null, ProtocolTestUi.Format("Injection.Design.InvalidExternalValue", valueBox.Text), false));
        var wasLoading = loading; loading = true;
        try
        {
            externalBox.ItemsSource = choices; externalBox.SelectedItem = valid ? choices[bytes[0]] : choices[^1];
            externalBox.ToolTip = valid ? null : choices[^1].Label;
        }
        finally { loading = wasLoading; }
    }
    private void ChangeValue()
    {
        if (loading) return;
        Error = null; Edited?.Invoke(this, EventArgs.Empty);
        if (TryRead(out _))
        {
            selectionError.Visibility = Visibility.Collapsed;
            UpdateRows();
        }
    }
    private void UpdateRows()
    {
        if (Table.ItemsSource is StepRow[] rows && rows.Length == steps.Count &&
            rows.Select(row => row.Step.Id).SequenceEqual(steps.Select(step => step.Id)))
        {
            for (var i = 0; i < rows.Length; i++) rows[i].Update(steps[i]);
            return;
        }
        var wasLoading = loading; loading = true;
        try
        {
            Table.ItemsSource = steps.Select((step, i) => new StepRow(step, i)).ToArray();
            Table.SelectedIndex = Array.FindIndex(steps.ToArray(), step => step.Id == selected?.Id);
        }
        finally { loading = wasLoading; }
    }
    private void Change(Action action, bool selectLast = false)
    {
        if (!TryRead(out _)) return;
        var id = selected?.Id; action(); Refresh(selectLast ? steps.LastOrDefault()?.Id : id); Error = null; Edited?.Invoke(this, EventArgs.Empty);
    }
    private void Delete()
    {
        if (selected is null) return;
        if (selected.Id == LinkedStepId || LinkedResponses.Contains(selected.Id))
        {
            Error = "LinkedStepDelete";
            var references = string.Join("、", LinkedResponses[selected.Id]);
            selectionError.Text = references.Length == 0 ? BmsInjectionDesignUi.Text(Error) :
                $"第 {references} 条响应检查仍引用此步骤。请先修改起算步骤或删除对应检查。";
            selectionError.Visibility = Visibility.Visible;
            Edited?.Invoke(this, EventArgs.Empty);
            return;
        }
        Change(() => steps = steps.Where(s => s.Id != selected!.Id).ToArray());
    }
    private void Move(int direction)
    {
        if (selected is null) return;
        Change(() => { var array = steps.ToArray(); var index = Array.FindIndex(array, s => s.Id == selected!.Id); var next = index + direction;
            if (next < 0 || next >= array.Length) return; (array[index], array[next]) = (array[next], array[index]); steps = array; });
    }
    private sealed record ExternalChoice(byte? Value, string Label, bool IsAvailable = true);
    private sealed class StepRow(TestInjectionStep step, int index) : INotifyPropertyChanged
    {
        public TestInjectionStep Step { get; private set; } = step;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Update(TestInjectionStep value)
        {
            Step = value;
            PropertyChanged?.Invoke(this, new(string.Empty));
        }
        public string Parameter => $"{index + 1}. " + BmsInjectionDesignUi.Parameter(Step.ParameterId);
        public string Value => Step.Operation == TestInjectionOperation.Cancel ? ProtocolTestUi.Text("Injection.Operation.Cancel") :
            Step.Value?.Parameter is { } p ? "$" + p : Step.Value?.RawBytes is { } bytes ? BmsInjectionDesignUi.ExternalValueText(bytes) :
            Step.Value?.PhysicalValue is { } value ? BmsInjectionDesignUi.ValueText(Step.ParameterId, value) + " " + BmsInjectionDesignUi.ValueUnit(Step.ParameterId) : "--";
        public string Delay => Step.DelayAfterPreviousMilliseconds.Parameter is { } p ? "$" + p : ProtocolTestUi.Numeric(Step.DelayAfterPreviousMilliseconds.Number) + " ms";
    }
}
