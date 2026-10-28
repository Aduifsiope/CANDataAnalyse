using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolConditionEditor : UserControl
{
    public ComboBox SignalBox { get; } = new() { MinHeight = 30 };
    public ComboBox ComparisonBox { get; } = ProtocolTestUi.Choices(Enum.GetValues<TestComparison>(), "Test.Compare.");
    public ComboBox ValidityBox { get; } = ProtocolTestUi.Choices(Enum.GetValues<TestDataValidityMode>(), "Test.Validity.");
    public TextBox ValidityValueBox { get; } = ProtocolTestUi.Box(number: true);
    public ProtocolOperandEditor ValueEditor { get; private set; } = null!;
    public ProtocolOperandEditor UpperValueEditor { get; private set; } = null!;
    public ProtocolOperandEditor ToleranceEditor { get; private set; } = null!;
    private readonly TestSignalCondition original;
    private readonly IReadOnlyList<TestParameterDefinition> parameters;
    private readonly ContentControl valueHost = new();
    private readonly ContentControl upperValueHost = new();
    private readonly ContentControl toleranceHost = new();
    private readonly TextBlock validitySource = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 0), FontSize = 12, Foreground = SystemColors.GrayTextBrush };
    private readonly Grid manualValidityRow;
    private readonly Grid valueRow;
    private readonly Grid upperValueRow;
    private bool loading;
    public event EventHandler? Edited;

    public ProtocolConditionEditor(TestSignalCondition condition, IReadOnlyList<ProtocolSignalChoice> signals,
        IReadOnlyList<TestParameterDefinition> parameters)
    {
        original = condition; this.parameters = parameters;
        var selected = signals.FirstOrDefault(s => s.Reference == condition.Signal);
        var choices = signals.Cast<object>().ToList();
        object? selection = selected;
        if (selected is null && condition.Signal is { } reference)
        { selection = new ProtocolUnresolvedSignal(reference); choices.Add(selection); }
        SignalBox.ItemsSource = choices; SignalBox.SelectedItem = selection;
        SignalBox.ItemContainerStyle = ProtocolTestUi.AvailabilityStyle(SignalBox.ItemContainerStyle);
        ComparisonBox.SelectedValue = condition.Comparison;
        var itemStyle = new Style(typeof(ComboBoxItem), ComparisonBox.ItemContainerStyle);
        foreach (var comparison in new[] { TestComparison.Greater, TestComparison.GreaterOrEqual, TestComparison.Less, TestComparison.LessOrEqual, TestComparison.Inside, TestComparison.Outside })
        {
            var trigger = new MultiDataTrigger();
            trigger.Conditions.Add(new(new Binding("Value"), comparison));
            trigger.Conditions.Add(new(new Binding("SelectedItem.IsEnum") { Source = SignalBox }, true));
            trigger.Setters.Add(new Setter(IsEnabledProperty, false)); itemStyle.Triggers.Add(trigger);
        }
        ComparisonBox.ItemContainerStyle = itemStyle;
        ValidityBox.SelectedValue = condition.DataValidity.Mode;
        ValidityValueBox.Text = ProtocolTestUi.Numeric(condition.DataValidity.ManualMilliseconds);
        var body = new StackPanel();
        body.Children.Add(ProtocolTestUi.Row("Test.Signal", SignalBox));
        body.Children.Add(ProtocolTestUi.Row("Test.Comparison", ComparisonBox));
        valueRow = ProtocolTestUi.Row("Test.Value", valueHost); body.Children.Add(valueRow);
        upperValueRow = ProtocolTestUi.Row("Test.UpperValue", upperValueHost); body.Children.Add(upperValueRow);
        body.Children.Add(ProtocolTestUi.Row("Test.Tolerance", toleranceHost));
        var validityRow = ProtocolTestUi.Row("Test.Validity", ValidityBox);
        validityRow.RowDefinitions.Add(new() { Height = GridLength.Auto });
        validityRow.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(validitySource, 1); Grid.SetRow(validitySource, 1); validityRow.Children.Add(validitySource);
        body.Children.Add(validityRow);
        manualValidityRow = ProtocolTestUi.Row("Test.ValidityMilliseconds", ValidityValueBox); body.Children.Add(manualValidityRow);
        Content = body;
        BuildOperands(condition.Value, condition.Tolerance, condition.UpperValue);
        Refresh();
        SignalBox.SelectionChanged += (_, _) =>
        {
            if (loading) return;
            BuildOperands(new(), TestOperand.Numeric(0), null); Refresh(); Edited?.Invoke(this, EventArgs.Empty);
        };
        ComparisonBox.SelectionChanged += (_, _) => { Refresh(); Edited?.Invoke(this, EventArgs.Empty); };
        ValidityBox.SelectionChanged += (_, _) => { Refresh(); Edited?.Invoke(this, EventArgs.Empty); };
        ValidityValueBox.TextChanged += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
    }
    public bool TryRead(out TestSignalCondition condition, IDictionary<string, string>? recovery = null, string path = "")
    {
        condition = original;
        if (!ValueEditor.TryRead(out var value, recovery, path + ".Value")) return false;
        var tolerance = TestOperand.Numeric(0);
        if (toleranceHost.IsEnabled && !ToleranceEditor.TryRead(out tolerance, recovery, path + ".Tolerance")) return false;
        var comparison = ComparisonBox.SelectedValue is TestComparison selected ? selected : original.Comparison;
        TestOperand? upper = null;
        if (comparison is TestComparison.Inside or TestComparison.Outside && !UpperValueEditor.TryRead(out upper, recovery, path + ".UpperValue")) return false;
        double? validity = null;
        if (ValidityBox.SelectedValue is TestDataValidityMode.Manual && !string.IsNullOrWhiteSpace(ValidityValueBox.Text))
        {
            if (!ProtocolTestUi.Number(ValidityValueBox.Text, out var number))
            { if (recovery is null) return false; recovery[path + ".DataValidity.ManualMilliseconds"] = ValidityValueBox.Text; }
            else validity = number;
        }
        condition = original with
        {
            Signal = (SignalBox.SelectedItem as ProtocolSignalChoice)?.Reference ?? original.Signal,
            Comparison = comparison, Value = value,
            Tolerance = SignalBox.SelectedItem is ProtocolSignalChoice { Signal.ValueDescriptions.Count: > 0 } ? TestOperand.Numeric(0) : tolerance,
            UpperValue = upper,
            DataValidity = new() { Mode = ValidityBox.SelectedValue is TestDataValidityMode mode ? mode : original.DataValidity.Mode, ManualMilliseconds = validity }
        };
        return true;
    }
    public void RestoreRecovery(IReadOnlyDictionary<string, string> fields, string path)
    {
        ValueEditor.RestoreRecovery(fields, path + ".Value"); UpperValueEditor.RestoreRecovery(fields, path + ".UpperValue"); ToleranceEditor.RestoreRecovery(fields, path + ".Tolerance");
        if (fields.TryGetValue(path + ".DataValidity.ManualMilliseconds", out var text)) ValidityValueBox.Text = text;
    }
    public void Refresh()
    {
        var interval = ComparisonBox.SelectedValue is TestComparison.Inside or TestComparison.Outside;
        upperValueRow.Visibility = interval ? Visibility.Visible : Visibility.Collapsed;
        ((TextBlock)valueRow.Children[0]).SetResourceReference(TextBlock.TextProperty, interval ? "Test.LowerValue" : "Test.Value");
        var manual = ValidityBox.SelectedValue is TestDataValidityMode.Manual;
        ValidityValueBox.IsEnabled = manual;
        manualValidityRow.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
        if (!manual && SignalBox.SelectedItem is ProtocolSignalChoice signal)
        {
            var resolved = TestDataValidityResolver.Resolve(new(), signal.Message);
            validitySource.Text = ProtocolTestUi.Format("Test.ValidityResolved", resolved.Milliseconds,
                ProtocolTestUi.Text("Test.ValiditySource." + resolved.Source));
        }
        else validitySource.Text = string.Empty;
        validitySource.Visibility = string.IsNullOrEmpty(validitySource.Text) ? Visibility.Collapsed : Visibility.Visible;
        toleranceHost.IsEnabled = ComparisonBox.SelectedValue is TestComparison.Equal or TestComparison.NotEqual &&
            SignalBox.SelectedItem is not ProtocolSignalChoice { Signal.ValueDescriptions.Count: > 0 };
        SignalBox.ToolTip = SignalBox.SelectedItem?.ToString() ?? SignalBox.Text;
    }
    public void FocusIssue(string field)
    {
        if (field.StartsWith("Value", StringComparison.Ordinal)) { ValueEditor.FocusValue(); return; }
        if (field.StartsWith("UpperValue", StringComparison.Ordinal)) { UpperValueEditor.FocusValue(); return; }
        if (field.StartsWith("Tolerance", StringComparison.Ordinal)) { ToleranceEditor.FocusValue(); return; }
        var editor = field.StartsWith("DataValidity", StringComparison.Ordinal)
            ? ValidityBox.SelectedValue is TestDataValidityMode.Manual ? (FrameworkElement)ValidityValueBox : ValidityBox
            : field.StartsWith("Comparison", StringComparison.Ordinal) ? ComparisonBox : SignalBox;
        editor.BringIntoView(); editor.Focus();
    }
    private void BuildOperands(TestOperand value, TestOperand tolerance, TestOperand? upper)
    {
        loading = true;
        var signal = SignalBox.SelectedItem as ProtocolSignalChoice;
        var type = signal?.Signal.ValueDescriptions.Count > 0 || value.Enumeration is not null ? TestParameterType.DbcEnum : TestParameterType.Number;
        ValueEditor = new(value, type, signal, parameters);
        UpperValueEditor = new(upper ?? new(), TestParameterType.Number, signal, parameters);
        ToleranceEditor = new(tolerance, TestParameterType.Number, signal, parameters);
        ValueEditor.Edited += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
        UpperValueEditor.Edited += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
        ToleranceEditor.Edited += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
        valueHost.Content = ValueEditor; upperValueHost.Content = UpperValueEditor; toleranceHost.Content = ToleranceEditor;
        loading = false;
    }
}
