using System.Windows;
using System.Windows.Controls;
using System.Text.Json;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolParameterEditor : UserControl
{
    public TextBox NameBox { get; }
    public TextBox UnitBox { get; }
    public TextBox DescriptionBox { get; }
    public TextBox MinimumBox { get; }
    public TextBox MaximumBox { get; }
    public ComboBox TypeBox { get; } = ProtocolTestUi.Choices(Enum.GetValues<TestParameterType>(), "Test.ParameterType.");
    public ProtocolSignalSelector EnumSignalBox { get; } = new() { MinHeight = 30 };
    public ProtocolOperandEditor ValueEditor { get; private set; } = null!;
    private readonly TestParameterDefinition original;
    private readonly ContentControl valueHost = new();
    private readonly Grid signalRow;
    public event EventHandler? Edited;

    public ProtocolParameterEditor(TestParameterDefinition parameter, IReadOnlyList<ProtocolSignalChoice> signals)
    {
        original = parameter;
        NameBox = ProtocolTestUi.Box(parameter.Name); UnitBox = ProtocolTestUi.Box(parameter.Unit);
        DescriptionBox = ProtocolTestUi.Box(parameter.Description);
        MinimumBox = ProtocolTestUi.Box(ProtocolTestUi.Numeric(parameter.Minimum), true);
        MaximumBox = ProtocolTestUi.Box(ProtocolTestUi.Numeric(parameter.Maximum), true);
        MinimumBox.TextAlignment = MaximumBox.TextAlignment = TextAlignment.Left;
        TypeBox.SelectedValue = parameter.Type;
        var choices = signals.Where(s => s.IsEnum).Cast<object>().ToList();
        object? selected = choices.OfType<ProtocolSignalChoice>().FirstOrDefault(s => s.Reference == parameter.EnumSignal);
        if (selected is null && parameter.EnumSignal is { } oldReference) { selected = new ProtocolUnresolvedSignal(oldReference); choices.Add(selected); }
        EnumSignalBox.ItemsSource = choices; EnumSignalBox.SelectedItem = selected;
        var body = new StackPanel { Margin = new(12) };
        body.Children.Add(ProtocolTestUi.Row("Test.ParameterName", NameBox, ProtocolTestUi.NameWidth));
        body.Children.Add(ProtocolTestUi.Row("Test.ParameterType", TypeBox, ProtocolTestUi.ChoiceWidth));
        signalRow = ProtocolTestUi.Row("Test.EnumSignal", EnumSignalBox, ProtocolTestUi.SignalWidth); body.Children.Add(signalRow);
        body.Children.Add(ProtocolTestUi.Row("Test.DefaultValue", valueHost, ProtocolTestUi.OperandWidth));
        body.Children.Add(ProtocolTestUi.Row("Test.Unit", UnitBox, ProtocolTestUi.UnitWidth));
        body.Children.Add(ProtocolTestUi.Row("Test.Minimum", MinimumBox, ProtocolTestUi.NumberWidth));
        body.Children.Add(ProtocolTestUi.Row("Test.Maximum", MaximumBox, ProtocolTestUi.NumberWidth));
        body.Children.Add(ProtocolTestUi.Row("Test.Description", DescriptionBox, ProtocolTestUi.NotesWidth));
        Content = body; BuildValue(parameter.DefaultValue); Refresh();
        TypeBox.SelectionChanged += (_, _) =>
        {
            if (TypeBox.SelectedValue is TestParameterType.Duration) UnitBox.Text = "ms";
            if (TypeBox.SelectedValue is TestParameterType.DbcEnum)
            { MinimumBox.Text = MaximumBox.Text = string.Empty; UnitBox.Text = string.Empty; }
            BuildValue(new()); Refresh(); Edited?.Invoke(this, EventArgs.Empty);
        };
        EnumSignalBox.SelectionChanged += (_, _) =>
        { if (TypeBox.SelectedValue is TestParameterType.DbcEnum) UnitBox.Text = string.Empty; BuildValue(new()); Edited?.Invoke(this, EventArgs.Empty); };
        foreach (var box in new[] { NameBox, UnitBox, DescriptionBox, MinimumBox, MaximumBox })
            box.TextChanged += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
    }
    public bool TryRead(out TestParameterDefinition parameter, IDictionary<string, string>? recovery = null, string path = "")
    {
        parameter = original;
        if (!ValueEditor.TryRead(out var value, recovery, path + ".DefaultValue")) return false;
        double? minimum = null, maximum = null;
        if (!ReadBound(MinimumBox.Text, out minimum, recovery, path + ".Minimum") || !ReadBound(MaximumBox.Text, out maximum, recovery, path + ".Maximum")) return false;
        var type = TypeBox.SelectedValue is TestParameterType selected ? selected : original.Type;
        parameter = original with { Name = NameBox.Text, Type = type, DefaultValue = value, Unit = UnitBox.Text,
            Description = DescriptionBox.Text, Minimum = minimum, Maximum = maximum,
            EnumSignal = type == TestParameterType.DbcEnum ? (EnumSignalBox.SelectedItem as ProtocolSignalChoice)?.Reference ?? original.EnumSignal : null };
        return true;
    }
    public void RestoreRecovery(IReadOnlyDictionary<string, string> fields, string path)
    {
        if (fields.TryGetValue(path + ".Type", out var typeText) &&
            Enum.TryParse<TestParameterType>(typeText, out var type) && Enum.IsDefined(type))
            TypeBox.SelectedValue = type;
        if (fields.TryGetValue(path + ".EnumSignal", out var signalText))
        {
            try
            {
                var signal = JsonSerializer.Deserialize<TestSignalReference>(signalText);
                if (signal is not null)
                    EnumSignalBox.SelectedItem = EnumSignalBox.Items
                        .OfType<ProtocolSignalChoice>()
                        .FirstOrDefault(choice => choice.Reference == signal);
            }
            catch (JsonException)
            {
                // Malformed recovery metadata must not replace the current signal selection.
            }
        }
        if (fields.TryGetValue(path + ".Name", out var name)) NameBox.Text = name;
        if (fields.TryGetValue(path + ".Unit", out var unit)) UnitBox.Text = unit;
        if (fields.TryGetValue(path + ".Description", out var description)) DescriptionBox.Text = description;
        if (fields.TryGetValue(path + ".DefaultValue.EnumRaw", out var rawText) &&
            long.TryParse(rawText, out var raw) &&
            fields.TryGetValue(path + ".DefaultValue.EnumName", out var enumName))
            SetEnumDefault(raw, enumName);
        else
            ValueEditor.RestoreRecovery(fields, path + ".DefaultValue");
        if (fields.TryGetValue(path + ".Minimum", out var min)) MinimumBox.Text = min;
        if (fields.TryGetValue(path + ".Maximum", out var max)) MaximumBox.Text = max;
    }

    internal void CaptureDraftText(IDictionary<string, string> fields, string path)
    {
        if (TypeBox.SelectedValue is TestParameterType type && type != original.Type)
            fields[path + ".Type"] = type.ToString();
        if (TypeBox.SelectedValue is TestParameterType.DbcEnum)
        {
            var signalChanged = false;
            if (EnumSignalBox.SelectedItem is ProtocolSignalChoice signal &&
                signal.Reference != original.EnumSignal)
            {
                fields[path + ".EnumSignal"] = JsonSerializer.Serialize(signal.Reference);
                signalChanged = true;
            }
            if (ValueEditor.TryRead(out var enumValue) &&
                enumValue.Enumeration is { } enumeration &&
                (signalChanged || enumeration != original.DefaultValue.Enumeration))
            {
                fields[path + ".DefaultValue.EnumRaw"] = enumeration.RawValue.ToString();
                fields[path + ".DefaultValue.EnumName"] = enumeration.Name;
            }
        }
        Preserve("Name", NameBox.Text, original.Name);
        Preserve("Unit", UnitBox.Text, original.Unit);
        Preserve("Description", DescriptionBox.Text, original.Description);
        if (TypeBox.SelectedValue is not TestParameterType.DbcEnum)
            Preserve("DefaultValue", ValueEditor.NumberBox.Text, ProtocolTestUi.Numeric(original.DefaultValue.Number));
        Preserve("Minimum", MinimumBox.Text, ProtocolTestUi.Numeric(original.Minimum));
        Preserve("Maximum", MaximumBox.Text, ProtocolTestUi.Numeric(original.Maximum));

        void Preserve(string field, string value, string baseline)
        {
            if (!string.Equals(value, baseline, StringComparison.Ordinal))
                fields[path + "." + field] = value;
        }
    }
    public void FocusIssue(string path, string code)
    {
        FrameworkElement field = path.StartsWith("DefaultValue", StringComparison.Ordinal) ? TypeBox.SelectedValue is TestParameterType.DbcEnum ? ValueEditor.EnumBox : ValueEditor.NumberBox :
            path.StartsWith("EnumSignal", StringComparison.Ordinal) ? EnumSignalBox.OpenButton : path.StartsWith("Type", StringComparison.Ordinal) ? TypeBox :
            path.StartsWith("Unit", StringComparison.Ordinal) ? UnitBox : path.StartsWith("Minimum", StringComparison.Ordinal) || code == "PARAMETER_RANGE_INVALID" ? MinimumBox :
            path.StartsWith("Maximum", StringComparison.Ordinal) ? MaximumBox : NameBox;
        field.BringIntoView(); field.Focus();
    }
    internal void SetEnumDefault(long raw, string name) => BuildValue(TestOperand.Enum(raw, name));

    private void BuildValue(TestOperand value)
    {
        var type = TypeBox.SelectedValue is TestParameterType selected ? selected : original.Type;
        ValueEditor = new(value, type, EnumSignalBox.SelectedItem as ProtocolSignalChoice, [], false);
        ValueEditor.NumberBox.TextAlignment = TextAlignment.Left;
        ValueEditor.Edited += (_, _) => Edited?.Invoke(this, EventArgs.Empty); valueHost.Content = ValueEditor;
    }
    private void Refresh()
    {
        signalRow.Visibility = TypeBox.SelectedValue is TestParameterType.DbcEnum ? Visibility.Visible : Visibility.Collapsed;
        MinimumBox.IsEnabled = MaximumBox.IsEnabled = TypeBox.SelectedValue is not TestParameterType.DbcEnum;
        UnitBox.IsEnabled = TypeBox.SelectedValue is not TestParameterType.DbcEnum;
    }
    private static bool ReadBound(string text, out double? value, IDictionary<string, string>? recovery, string path)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!ProtocolTestUi.Number(text, out var number))
        { if (recovery is null) return false; recovery[path] = text; return true; }
        value = number; return true;
    }
}
