using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolOperandEditor : UserControl
{
    public ComboBox ModeBox { get; } = ProtocolTestUi.Choices(new[] { "Fixed", "Parameter" }, "Test.Operand.");
    public TextBox NumberBox { get; } = ProtocolTestUi.Box(number: true);
    public ComboBox EnumBox { get; } = new() { MinHeight = 30 };
    public ComboBox ParameterBox { get; } = new() { MinHeight = 30 };
    private readonly Button pickParameter = new() { MinHeight = 30, ToolTip = "搜索并选择参数" };
    private TestOperand original;
    private bool enumerated;
    private readonly TestParameterType type;
    private readonly ProtocolSignalChoice? signal;
    private bool updatingParameters;
    private readonly ColumnDefinition valueColumn = new();
    public event EventHandler? Edited;

    public ProtocolOperandEditor(TestOperand operand, TestParameterType type, ProtocolSignalChoice? signal,
        IReadOnlyList<TestParameterDefinition> parameters, bool allowParameters = true, bool injectionForm = false)
    {
        original = operand; this.type = type; this.signal = signal;
        enumerated = type == TestParameterType.DbcEnum;
        var parameterChoices = ParameterChoices(parameters, operand.Parameter);
        ParameterBox.ItemsSource = parameterChoices; ParameterBox.SelectedValuePath = nameof(ParameterChoice.Name);
        ParameterBox.ItemContainerStyle = ProtocolTestUi.AvailabilityStyle(ParameterBox.ItemContainerStyle);
        NumberBox.Text = ProtocolTestUi.Numeric(operand.Number);
        var enumChoices = signal?.Signal.ValueDescriptions.Select(p => new EnumChoice(new(p.RawValue, p.Text))).ToList() ?? [];
        if (operand.Enumeration is { } oldEnum && !enumChoices.Any(p => p.Value == oldEnum)) enumChoices.Add(new(oldEnum, false));
        EnumBox.ItemsSource = enumChoices; EnumBox.SelectedItem = enumChoices.FirstOrDefault(p => p.Value == operand.Enumeration);
        var enumStyle = ProtocolTestUi.AvailabilityStyle(EnumBox.ItemContainerStyle);
        EnumBox.ItemContainerStyle = injectionForm ? BmsInjectionDesignUi.StyleDropdownOptions(enumStyle) : enumStyle;
        ParameterBox.SelectedValue = operand.Parameter;
        ModeBox.SelectedValue = operand.Parameter is null ? "Fixed" : "Parameter";
        ModeBox.Visibility = allowParameters ? Visibility.Visible : Visibility.Collapsed;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(110) }); grid.ColumnDefinitions.Add(valueColumn);
        ModeBox.Margin = new(0, 0, 8, 0); grid.Children.Add(ModeBox);
        if (injectionForm)
        {
            BmsInjectionDesignUi.StylePicker(pickParameter);
            pickParameter.SetResourceReference(ContentControl.ContentTemplateProperty, "InjectionAuthoringPickerText");
            pickParameter.SetBinding(ToolTipProperty, new Binding(nameof(ContentControl.Content)) { Source = pickParameter });
        }
        else pickParameter.SetResourceReference(StyleProperty, "CompactCommandButton");
        ButtonIcon.SetGlyph(pickParameter, ButtonIcon.Search);
        pickParameter.SetBinding(ContentControl.ContentProperty, new Binding("SelectedItem") { Source = ParameterBox, TargetNullValue = "选择参数" });
        pickParameter.Click += (_, _) => PickParameter();
        foreach (var editor in new FrameworkElement[] { NumberBox, EnumBox, pickParameter })
        { Grid.SetColumn(editor, 1); grid.Children.Add(editor); }
        if (!allowParameters) grid.ColumnDefinitions[0].Width = new(0);
        Content = grid;
        RefreshMode();
        ModeBox.SelectionChanged += (_, _) => { RefreshMode(); Edited?.Invoke(this, EventArgs.Empty); };
        NumberBox.TextChanged += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
        EnumBox.SelectionChanged += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
        ParameterBox.SelectionChanged += (_, _) => { if (!updatingParameters) Edited?.Invoke(this, EventArgs.Empty); };
    }
    internal void UpdateParameterDeclarations(IReadOnlyList<TestParameterDefinition> parameters)
    {
        var selected = ParameterBox.SelectedValue as string;
        var choices = ParameterChoices(parameters, selected);
        if (ParameterBox.Items.Cast<ParameterChoice>().SequenceEqual(choices)) return;
        updatingParameters = true;
        try { ParameterBox.ItemsSource = choices; ParameterBox.SelectedValue = selected; }
        finally { updatingParameters = false; }
    }
    private List<ParameterChoice> ParameterChoices(IReadOnlyList<TestParameterDefinition> parameters, string? selected)
    {
        var choices = parameters.Where(p => p.Type == type &&
            (type != TestParameterType.DbcEnum || p.EnumSignal == signal?.Reference) &&
            (type != TestParameterType.Duration || p.Unit == "ms") &&
            (type != TestParameterType.Number || p.Unit == (signal?.Reference.Unit ?? "")))
            .Select(p => new ParameterChoice(p.Name, true,
                p.DefaultValue.Enumeration?.Name ?? (ProtocolTestUi.Numeric(p.DefaultValue.Number) + " " + p.Unit).Trim(),
                p.Description)).ToList();
        if (selected is not null && choices.All(p => p.Name != selected)) choices.Add(new(selected, false));
        return choices;
    }
    public bool TryRead(out TestOperand operand, IDictionary<string, string>? recovery = null, string path = "")
    {
        if (Equals(ModeBox.SelectedValue, "Parameter"))
        { operand = TestOperand.Reference((ParameterBox.SelectedItem as ParameterChoice)?.Name ?? string.Empty); return true; }
        if (enumerated)
        { operand = EnumBox.SelectedItem is EnumChoice { Value: var value } ? TestOperand.Enum(value.RawValue, value.Name) : original with { Parameter = null, Number = null }; return true; }
        operand = new();
        if (string.IsNullOrWhiteSpace(NumberBox.Text)) return true;
        if (!ProtocolTestUi.Number(NumberBox.Text, out var number))
        { if (recovery is null) return false; recovery[path] = NumberBox.Text; return true; }
        operand = TestOperand.Numeric(number); return true;
    }
    public void RestoreRecovery(IReadOnlyDictionary<string, string> fields, string path)
    { if (fields.TryGetValue(path, out var text)) NumberBox.Text = text; }
    public void FocusValue()
    {
        var editor = Equals(ModeBox.SelectedValue, "Parameter") ? (FrameworkElement)pickParameter : enumerated ? EnumBox : NumberBox;
        editor.BringIntoView(); editor.Focus();
    }
    private void RefreshMode()
    {
        var parameter = Equals(ModeBox.SelectedValue, "Parameter");
        valueColumn.MaxWidth = parameter || enumerated ? 330 : ProtocolTestUi.NumberWidth;
        pickParameter.Visibility = parameter ? Visibility.Visible : Visibility.Collapsed;
        EnumBox.Visibility = !parameter && enumerated ? Visibility.Visible : Visibility.Collapsed;
        NumberBox.Visibility = !parameter && !enumerated ? Visibility.Visible : Visibility.Collapsed;
    }
    internal bool ShowParameterPicker()
    {
        var choices = ParameterBox.Items.Cast<ParameterChoice>().Where(p => p.IsAvailable).ToArray();
        var selected = Array.IndexOf(choices, ParameterBox.SelectedItem);
        var picked = ProtocolParameterPicker.Show(Window.GetWindow(this),
            type == TestParameterType.Duration ? "选择时间参数（ms）" : "选择判断参数",
            choices.Select(p => new ProtocolParameterPicker.Choice(p.Name, p.DefaultText, p.Description)).ToArray(), selected);
        if (picked < 0) return false;
        ParameterBox.SelectedValue = choices[picked].Name;
        return true;
    }

    private void PickParameter() => ShowParameterPicker();
    private sealed record EnumChoice(TestEnumValue Value, bool IsAvailable = true)
    { public override string ToString() => $"{Value.Name} ({Value.RawValue})" + (IsAvailable ? "" : " (" + ProtocolTestUi.Text("Test.Unresolved") + ")"); }
    private sealed record ParameterChoice(string Name, bool IsAvailable, string DefaultText = "", string Description = "")
    {
        public override string ToString() => Name + (IsAvailable ? "" : " (" + ProtocolTestUi.Text("Test.Unresolved") + ")");
    }
}
