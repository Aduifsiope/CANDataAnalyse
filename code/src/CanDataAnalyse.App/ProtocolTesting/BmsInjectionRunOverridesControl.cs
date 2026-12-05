using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionRunOverridesControl : UserControl
{
    private readonly List<(TestInjectionParameter Parameter, CheckBox Check, TextBox Value)> injection = [];
    private readonly List<(TestParameterDefinition Parameter, CheckBox Check, ProtocolOperandEditor Value)> business = [];
    internal event EventHandler? Edited;

    internal BmsInjectionRunOverridesControl(TestCaseDefinition definition, IReadOnlyList<ProtocolSignalChoice> signals)
    {
        var body = new StackPanel { Margin = new(10) };
        if (definition.InjectionSuite?.Parameters.Count > 0)
        {
            body.Children.Add(Heading("Injection.Run.InjectionOverrides"));
            foreach (var parameter in definition.InjectionSuite.Parameters)
            {
                var value = ProtocolTestUi.Box(parameter.DefaultValue.ToString(CultureInfo.CurrentCulture), true);
                var check = AddRow(body, parameter.Name, parameter.Unit, parameter.Minimum?.ToString(CultureInfo.CurrentCulture),
                    parameter.Maximum?.ToString(CultureInfo.CurrentCulture), value);
                injection.Add((parameter, check, value));
                value.TextChanged += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
            }
        }
        if (definition.Parameters.Count > 0)
        {
            body.Children.Add(Heading("Injection.Run.BusinessOverrides"));
            foreach (var parameter in definition.Parameters)
            {
                var value = new ProtocolOperandEditor(parameter.DefaultValue, parameter.Type,
                    signals.FirstOrDefault(s => s.Reference == parameter.EnumSignal), [], false);
                var check = AddRow(body, parameter.Name, parameter.Unit, ProtocolTestUi.Numeric(parameter.Minimum),
                    ProtocolTestUi.Numeric(parameter.Maximum), value, parameter.Type != TestParameterType.DbcEnum);
                business.Add((parameter, check, value));
                value.Edited += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
            }
        }
        if (injection.Count + business.Count == 0) body.Children.Add(ProtocolTestUi.Label("Injection.Run.NoOverrides"));
        Content = body;
    }

    internal (CheckBox Enabled, TextBox Value) InjectionControl(string name)
    { var row = injection.First(p => p.Parameter.Name == name); return (row.Check, row.Value); }
    internal (CheckBox Enabled, ProtocolOperandEditor Value) BusinessControl(string name)
    { var row = business.First(p => p.Parameter.Name == name); return (row.Check, row.Value); }

    internal bool TryRead(out IReadOnlyDictionary<string, decimal> injectionValues,
        out IReadOnlyDictionary<string, TestOperand> businessValues, out IReadOnlyList<TestCaseIssue> issues)
    {
        var decimals = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var operands = new Dictionary<string, TestOperand>(StringComparer.Ordinal);
        var failures = new List<TestCaseIssue>();
        foreach (var row in injection.Where(row => row.Check.IsChecked == true))
        {
            var path = $"InjectionOverrides[{row.Parameter.Name}]";
            if (!BmsInjectionDesignUi.Decimal(row.Value.Text, out var value)) failures.Add(new("INJECTION_VALUE_NOT_REPRESENTABLE", null, path));
            else if (!decimals.TryAdd(row.Parameter.Name, value)) failures.Add(new("PARAMETER_DUPLICATE", null, path));
        }
        foreach (var row in business.Where(row => row.Check.IsChecked == true))
        {
            var path = $"ParameterOverrides[{row.Parameter.Name}]";
            if (!row.Value.TryRead(out var value)) failures.Add(new("VALUE_INVALID", null, path));
            else if (!operands.TryAdd(row.Parameter.Name, value)) failures.Add(new("PARAMETER_DUPLICATE", null, path));
        }
        injectionValues = new ReadOnlyDictionary<string, decimal>(decimals);
        businessValues = new ReadOnlyDictionary<string, TestOperand>(operands);
        issues = failures.AsReadOnly();
        return failures.Count == 0;
    }

    internal void FocusIssue(TestCaseIssue issue)
    {
        for (var i = 0; i < injection.Count; i++)
        {
            var row = injection[i];
            if (issue.FieldPath != $"InjectionOverrides[{row.Parameter.Name}]" &&
                !issue.FieldPath.StartsWith($"InjectionSuite.Parameters[{i}]", StringComparison.Ordinal)) continue;
            Focus(row.Check.IsChecked == true ? row.Value : row.Check); return;
        }
        for (var i = 0; i < business.Count; i++)
        {
            var row = business[i];
            if (issue.FieldPath != $"ParameterOverrides[{row.Parameter.Name}]" &&
                !issue.FieldPath.StartsWith($"Parameters[{i}]", StringComparison.Ordinal)) continue;
            Focus(row.Check.IsChecked == true ? row.Value : row.Check); return;
        }
    }

    private CheckBox AddRow(Panel body, string name, string unit, string? minimum, string? maximum,
        FrameworkElement value, bool showRange = true)
    {
        var row = new Grid { Margin = new(0, 0, 0, 12) };
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = new(190) });
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) };
        labels.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(unit) ? name : $"{name} ({unit})",
            TextWrapping = TextWrapping.Wrap, Foreground = TextPresentation.BodyBrush, FontSize = TextPresentation.BodySize });
        if (showRange) labels.Children.Add(new TextBlock { Text = ProtocolTestUi.Format("Test.OverrideRange", minimum ?? "--", maximum ?? "--", unit),
            FontSize = TextPresentation.CaptionSize, Foreground = TextPresentation.MutedBrush, TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 0) });
        row.Children.Add(labels);
        var overrideLabel = ProtocolTestUi.Text("Test.RunOverrides") + ": " + name;
        var check = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 12, 0), MinWidth = 16, MinHeight = 20,
            ToolTip = overrideLabel };
        AutomationProperties.SetName(check, overrideLabel);
        value.IsEnabled = false; value.VerticalAlignment = VerticalAlignment.Center;
        check.Checked += (_, _) => { value.IsEnabled = true; Edited?.Invoke(this, EventArgs.Empty); };
        check.Unchecked += (_, _) => { value.IsEnabled = false; Edited?.Invoke(this, EventArgs.Empty); };
        Grid.SetColumn(check, 1); row.Children.Add(check); Grid.SetColumn(value, 2); row.Children.Add(value);
        body.Children.Add(row); return check;
    }
    private static TextBlock Heading(string key)
    {
        var title = ProtocolTestUi.Label(key); title.FontSize = TextPresentation.SectionSize;
        title.FontWeight = FontWeights.SemiBold; title.Foreground = TextPresentation.HeadingBrush; title.Margin = new(0, 0, 0, 12); return title;
    }
    private static void Focus(FrameworkElement element) { element.BringIntoView(); element.Focus(); }
}
