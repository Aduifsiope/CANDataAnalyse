using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolOperandEditor : UserControl
{
    public ComboBox ModeBox { get; } = ProtocolTestUi.Choices(new[] { "Fixed", "Parameter" }, "Test.Operand.");
    public TextBox NumberBox { get; } = ProtocolTestUi.Box(number: true);
    public ComboBox EnumBox { get; } = new() { MinHeight = 30 };
    public ComboBox ParameterBox { get; } = new() { MinHeight = 30 };
    private TestOperand original;
    private bool enumerated;
    public event EventHandler? Edited;

    public ProtocolOperandEditor(TestOperand operand, TestParameterType type, ProtocolSignalChoice? signal,
        IReadOnlyList<TestParameterDefinition> parameters, bool allowParameters = true)
    {
        original = operand;
        enumerated = type == TestParameterType.DbcEnum;
        var parameterChoices = parameters.Where(p => p.Type == type &&
            (type != TestParameterType.DbcEnum || p.EnumSignal == signal?.Reference) &&
            (type != TestParameterType.Duration || p.Unit == "ms") &&
            (type != TestParameterType.Number || p.Unit == (signal?.Reference.Unit ?? ""))).Select(p => new ParameterChoice(p.Name, true)).ToList();
        if (operand.Parameter is { } oldParameter && !parameterChoices.Any(p => p.Name == oldParameter)) parameterChoices.Add(new(oldParameter, false));
        ParameterBox.ItemsSource = parameterChoices; ParameterBox.SelectedValuePath = nameof(ParameterChoice.Name);
        ParameterBox.ItemContainerStyle = ProtocolTestUi.AvailabilityStyle(ParameterBox.ItemContainerStyle);
        NumberBox.Text = ProtocolTestUi.Numeric(operand.Number);
        var enumChoices = signal?.Signal.ValueDescriptions.Select(p => new EnumChoice(new(p.RawValue, p.Text))).ToList() ?? [];
        if (operand.Enumeration is { } oldEnum && !enumChoices.Any(p => p.Value == oldEnum)) enumChoices.Add(new(oldEnum, false));
        EnumBox.ItemsSource = enumChoices; EnumBox.SelectedItem = enumChoices.FirstOrDefault(p => p.Value == operand.Enumeration);
        EnumBox.ItemContainerStyle = ProtocolTestUi.AvailabilityStyle(EnumBox.ItemContainerStyle);
        ParameterBox.SelectedValue = operand.Parameter;
        ModeBox.SelectedValue = operand.Parameter is null ? "Fixed" : "Parameter";
        ModeBox.Visibility = allowParameters ? Visibility.Visible : Visibility.Collapsed;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(110) }); grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        ModeBox.Margin = new(0, 0, 8, 0); grid.Children.Add(ModeBox);
        foreach (var editor in new FrameworkElement[] { NumberBox, EnumBox, ParameterBox })
        { Grid.SetColumn(editor, 1); grid.Children.Add(editor); }
        if (!allowParameters) grid.ColumnDefinitions[0].Width = new(0);
        Content = grid;
        RefreshMode();
        ModeBox.SelectionChanged += (_, _) => { RefreshMode(); Edited?.Invoke(this, EventArgs.Empty); };
        NumberBox.TextChanged += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
        EnumBox.SelectionChanged += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
        ParameterBox.SelectionChanged += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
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
        var editor = Equals(ModeBox.SelectedValue, "Parameter") ? (FrameworkElement)ParameterBox : enumerated ? EnumBox : NumberBox;
        editor.BringIntoView(); editor.Focus();
    }
    private void RefreshMode()
    {
        var parameter = Equals(ModeBox.SelectedValue, "Parameter");
        ParameterBox.Visibility = parameter ? Visibility.Visible : Visibility.Collapsed;
        EnumBox.Visibility = !parameter && enumerated ? Visibility.Visible : Visibility.Collapsed;
        NumberBox.Visibility = !parameter && !enumerated ? Visibility.Visible : Visibility.Collapsed;
    }
    private sealed record EnumChoice(TestEnumValue Value, bool IsAvailable = true)
    { public override string ToString() => $"{Value.Name} ({Value.RawValue})" + (IsAvailable ? "" : " (" + ProtocolTestUi.Text("Test.Unresolved") + ")"); }
    private sealed record ParameterChoice(string Name, bool IsAvailable)
    { public override string ToString() => Name + (IsAvailable ? "" : " (" + ProtocolTestUi.Text("Test.Unresolved") + ")"); }
}
