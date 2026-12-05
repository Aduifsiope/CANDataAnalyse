using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionParameterDeclarationsEditor : UserControl
{
    private TestCaseDefinition definition;
    private readonly DataGrid table;
    private readonly ContentControl details = new();
    private readonly TextBlock error = new() { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
    private readonly Dictionary<string, TextBox> boxes = new(StringComparer.Ordinal);
    private ComboBox? unit;
    private int selected = -1;
    private bool loading;
    internal event EventHandler? Edited;
    internal int SelectedIndex => selected;
    internal Func<bool>? CanNavigate { get; set; }

    internal NativeParameterTable.Cell[][] ParameterRows()
    {
        var columns = new[] { "Name", "DefaultValue", "Unit", "Minimum", "Maximum", "Description" };
        var invalid = new Dictionary<string, string>();
        TryRead(out _, invalid);
        return definition.InjectionSuite!.Parameters.Select((p, i) => new[]
            {
                p.Name, p.DefaultValue.ToString(CultureInfo.CurrentCulture), p.Unit,
                p.Minimum?.ToString(CultureInfo.CurrentCulture) ?? "", p.Maximum?.ToString(CultureInfo.CurrentCulture) ?? "", p.Description
            }.Select((value, j) => new NativeParameterTable.Cell(
                i == selected && columns[j] == "Unit" ? unit?.Text ?? value :
                i == selected && boxes.TryGetValue(columns[j], out var box) ? box.Text : value,
                invalid: invalid.ContainsKey($"InjectionSuite.Parameters[{i}].{columns[j]}"))).ToArray()).ToArray();
    }

    internal string? EditFailureReason { get; private set; }

    internal bool ApplyTableEdit(string action, int row, string field, string value)
    {
        EditFailureReason = null;
        if (action == "add") { var count = table.Items.Count; Add(); return count != table.Items.Count; }
        if (row < 0 || row >= table.Items.Count) return false;
        table.SelectedIndex = row;
        if (selected != row) return false;
        if (action == "delete")
        {
            var count = table.Items.Count;
            var suite = definition.InjectionSuite!;
            if (BmsInjectionParameterDeclarationCommands.FindReference(suite, suite.Parameters[row].Name) is { } reference)
            {
                var stage = reference.Preparation ? "测试前准备" : "正式注入";
                EditFailureReason = $"仍被用例「{reference.TestName}」的{stage}第 {reference.StepNumber} 步引用，请先修改该引用。";
                return false;
            }
            Delete(); return count != table.Items.Count;
        }
        loading = true;
        try
        {
            if (field == "Unit" && unit is not null) unit.Text = value;
            else if (boxes.TryGetValue(field, out var box)) box.Text = value;
            else return false;
        }
        finally { loading = false; }
        return CanNavigate?.Invoke() ?? TryRead(out _);
    }

    internal BmsInjectionParameterDeclarationsEditor(TestCaseDefinition definition, int selectedIndex = 0)
    {
        this.definition = TestCaseSnapshot.Detach(definition);
        var parameterStyles = new ResourceDictionary
        { Source = new Uri("/CanDataAnalyse.App;component/Resources/InjectionWorkspace.xaml", UriKind.Relative) };
        Resources.MergedDictionaries.Add(parameterStyles);
        var grid = new Grid { Margin = new(10) };
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new(12) });
        grid.ColumnDefinitions.Add(new() { Width = new(1.4, GridUnitType.Star) });
        var commands = new WrapPanel { Margin = new(0, 0, 0, 8) };
        var add = ProtocolTestUi.Button("Test.AddParameter", ButtonIcon.Add); add.Click += (_, _) => Add(); commands.Children.Add(add);
        var delete = ProtocolTestUi.Button("Test.Delete", ButtonIcon.Delete); delete.Click += (_, _) => Delete(); commands.Children.Add(delete);
        Grid.SetColumnSpan(commands, 3); grid.Children.Add(commands);
        table = new() { AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column,
            EnableRowVirtualization = true, EnableColumnVirtualization = true };
        table.SetResourceReference(StyleProperty, "ParameterTable");
        Column("Test.ParameterName", nameof(ParameterRow.Name), 1.2); Column("Test.DefaultValue", nameof(ParameterRow.DefaultValue), 1); Column("Test.Unit", nameof(ParameterRow.Unit), .65);
        Grid.SetRow(table, 1); grid.Children.Add(table);
        var right = new DockPanel(); DockPanel.SetDock(error, Dock.Bottom); right.Children.Add(error);
        right.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = details });
        Grid.SetRow(right, 1); Grid.SetColumn(right, 2); grid.Children.Add(right); Content = grid;
        table.SelectionChanged += (sender, e) =>
        {
            if (loading || e.Source != table) return;
            var next = table.SelectedIndex;
            if (CanNavigate?.Invoke() == false || !TryRead(out _))
            { loading = true; table.SelectedIndex = selected; loading = false; return; }
            selected = next; RefreshRows(); Build();
        };
        Refresh(selectedIndex);

        void Column(string key, string property, double weight) => table.Columns.Add(new DataGridTextColumn
        {
            Header = ProtocolTestUi.Label(key), Binding = new System.Windows.Data.Binding(property),
            Width = new(weight, DataGridLengthUnitType.Star),
            ElementStyle = (Style)parameterStyles[property == nameof(ParameterRow.DefaultValue) ? "ParameterTableNumber" : "ParameterTableText"],
            HeaderStyle = property == nameof(ParameterRow.DefaultValue) ? (Style)parameterStyles["ParameterTableNumberHeader"] : null,
        });
    }

    // Keep the latest step edits while retaining this editor's uncommitted declaration text.
    internal void SetSource(TestCaseDefinition source) => definition = source with
    { InjectionSuite = source.InjectionSuite! with { Parameters = definition.InjectionSuite!.Parameters } };

    internal bool TryRead(out TestCaseDefinition result, IDictionary<string, string>? recovery = null)
    {
        result = definition;
        var parameters = definition.InjectionSuite!.Parameters;
        if (selected < 0 || selected >= parameters.Count) return BmsInjectionParameterDeclarationCommands.NamesValid(result);
        var original = parameters[selected];
        var prefix = $"InjectionSuite.Parameters[{selected}]";
        var invalid = false;
        var value = Read("DefaultValue", original.DefaultValue) ?? original.DefaultValue;
        var minimum = Read("Minimum", original.Minimum);
        var maximum = Read("Maximum", original.Maximum);
        if (minimum > maximum || value < minimum || value > maximum)
        {
            foreach (var field in new[] { "DefaultValue", "Minimum", "Maximum" }) Preserve(field);
            value = original.DefaultValue; minimum = original.Minimum; maximum = original.Maximum;
        }
        var parameter = original with { Name = boxes["Name"].Text, Unit = unit!.Text,
            DefaultValue = value, Minimum = minimum, Maximum = maximum, Description = boxes["Description"].Text };
        var suite = definition.InjectionSuite with { Parameters = parameters.Select((p, i) => i == selected ? parameter : p).ToArray() };
        var candidate = definition with { InjectionSuite = suite };
        if (!BmsInjectionParameterDeclarationCommands.NamesValid(candidate))
        {
            Preserve("Name"); parameter = parameter with { Name = original.Name };
            suite = suite with { Parameters = parameters.Select((p, i) => i == selected ? parameter : p).ToArray() };
        }
        if (invalid) error.SetResourceReference(TextBlock.TextProperty, "Injection.Parameters.Invalid"); else error.Text = "";
        if (invalid && recovery is null) return false;
        suite = BmsInjectionParameterDeclarationCommands.Rename(suite, original.Name, parameter.Name);
        result = definition with { InjectionSuite = suite };
        if (!invalid && recovery is null)
        {
            definition = result;
            RefreshRows();
        }
        return true;

        decimal? Read(string field, decimal? fallback)
        {
            var text = boxes[field].Text;
            if (field != "DefaultValue" && string.IsNullOrWhiteSpace(text)) return null;
            if (BmsInjectionDesignUi.Decimal(text, out var number)) return number;
            Preserve(field); return fallback;
        }
        void Preserve(string field)
        {
            invalid = true;
            if (recovery is not null) recovery[prefix + "." + field] = boxes[field].Text;
        }
    }

    internal void RestoreRecovery(IReadOnlyDictionary<string, string> fields)
    {
        loading = true;
        try
        {
            for (var i = 0; i < definition.InjectionSuite!.Parameters.Count; i++)
                if (fields.Keys.Any(k => k.StartsWith($"InjectionSuite.Parameters[{i}].", StringComparison.Ordinal))) { Refresh(i); break; }
            loading = true;
            foreach (var (field, box) in boxes)
                if (fields.TryGetValue($"InjectionSuite.Parameters[{selected}].{field}", out var text)) box.Text = text;
        }
        finally { loading = false; }
    }

    private void Add()
    {
        if (CanNavigate?.Invoke() == false || !TryRead(out _)) return;
        var names = definition.Parameters.Select(p => p.Name).Concat(definition.InjectionSuite!.Parameters.Select(p => p.Name)).ToHashSet(StringComparer.Ordinal);
        var stem = ProtocolTestUi.Text("Injection.Parameters.NewName"); var name = stem; var number = 2;
        while (names.Contains(name)) name = stem + " " + number++;
        definition = definition with { InjectionSuite = definition.InjectionSuite! with
        { Parameters = definition.InjectionSuite.Parameters.Append(new() { Name = name, Unit = "mV", DefaultValue = 0m }).ToArray() } };
        Refresh(definition.InjectionSuite.Parameters.Count - 1); Edited?.Invoke(this, EventArgs.Empty);
    }

    private void Delete()
    {
        if (selected < 0 || CanNavigate?.Invoke() == false || !TryRead(out _)) return;
        if (BmsInjectionParameterDeclarationCommands.IsReferenced(definition.InjectionSuite!, definition.InjectionSuite!.Parameters[selected].Name))
        { error.SetResourceReference(TextBlock.TextProperty, "Injection.Parameters.Referenced"); return; }
        definition = definition with { InjectionSuite = definition.InjectionSuite with
        { Parameters = definition.InjectionSuite.Parameters.Where((_, i) => i != selected).ToArray() } };
        Refresh(selected); Edited?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh(int index)
    {
        selected = definition.InjectionSuite!.Parameters.Count == 0 ? -1 : Math.Clamp(index, 0, definition.InjectionSuite.Parameters.Count - 1);
        RefreshRows(); Build();
    }
    private void RefreshRows()
    {
        var wasLoading = loading; loading = true;
        table.ItemsSource = definition.InjectionSuite!.Parameters.Select(p => new ParameterRow(p.Name, p.DefaultValue.ToString(CultureInfo.CurrentCulture), p.Unit)).ToArray();
        table.SelectedIndex = selected; loading = wasLoading;
    }
    private void Build()
    {
        var wasLoading = loading; loading = true; boxes.Clear();
        try
        {
            if (selected < 0) { details.Content = null; unit = null; return; }
            var parameter = definition.InjectionSuite!.Parameters[selected];
            var body = new StackPanel { Margin = new(0, 0, 6, 10) };
            Field("Name", "Test.ParameterName", parameter.Name);
            Field("DefaultValue", "Test.DefaultValue", parameter.DefaultValue.ToString(CultureInfo.CurrentCulture), true);
            // The shared non-editable template has no PART_EditableTextBox.
            unit = new() { Style = new Style(typeof(ComboBox)), IsEditable = true, IsTextSearchEnabled = false, MinHeight = 30, ItemsSource = BmsInjectionParameters.All
                .Where(p => p.Kind != BmsInjectionValueKind.RawBytes).Select(p => p.Unit).Prepend("mV").Distinct(StringComparer.Ordinal).ToArray(), Text = parameter.Unit };
            unit.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => Changed()));
            body.Children.Add(ProtocolTestUi.Row("Test.Unit", unit, ProtocolTestUi.UnitWidth));
            Field("Minimum", "Test.Minimum", parameter.Minimum?.ToString(CultureInfo.CurrentCulture), true);
            Field("Maximum", "Test.Maximum", parameter.Maximum?.ToString(CultureInfo.CurrentCulture), true);
            Field("Description", "Test.Description", parameter.Description);
            boxes["Description"].AcceptsReturn = true; boxes["Description"].TextWrapping = TextWrapping.Wrap;
            details.Content = body;
            void Field(string name, string key, string? value, bool numeric = false)
            {
                var box = ProtocolTestUi.Box(value, numeric); box.Name = "InjectionParameter" + name + "Box";
                box.TextAlignment = TextAlignment.Left;
                boxes.Add(name, box); box.TextChanged += (_, _) => Changed();
                body.Children.Add(ProtocolTestUi.Row(key, box, numeric ? ProtocolTestUi.NumberWidth :
                    name == "Description" ? ProtocolTestUi.NotesWidth : ProtocolTestUi.NameWidth));
            }
        }
        finally { loading = wasLoading; }
    }
    private void Changed() { if (!loading) Edited?.Invoke(this, EventArgs.Empty); }
    private sealed record ParameterRow(string Name, string DefaultValue, string Unit);
}
