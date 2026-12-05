using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class BmsInjectionDesignUi
{
    internal static string Text(string name) => ProtocolTestUi.Text("Injection.Design." + name);
    internal static void AttachAuthoringStyles(FrameworkElement scope) => scope.Resources.MergedDictionaries.Add(new()
    {
        Source = new Uri("/CanDataAnalyse.App;component/Resources/InjectionAuthoring.xaml", UriKind.Relative)
    });
    private static readonly Brush Layer = Freeze(0xF4, 0xF4, 0xF4);
    private static readonly Brush Divider = Freeze(0xC6, 0xC6, 0xC6);
    private static Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush;
    }
    internal static Border Heading(string name) => new()
    {
        BorderBrush = Divider, BorderThickness = new(0, 1, 0, 0), Padding = new(0, 14, 0, 0), Margin = new(0, 16, 0, 12),
        Child = new TextBlock { Text = Text(name), FontSize = TextPresentation.SectionSize,
            FontWeight = FontWeights.SemiBold, Foreground = TextPresentation.HeadingBrush }
    };
    internal static Border Toolbar(Panel commands) => new()
    {
        Background = Layer, Padding = new(6, 3, 6, 3), Child = commands
    };
    internal static Grid Row(string name, FrameworkElement editor, double maximumEditorWidth = ProtocolTestUi.OperandWidth) =>
        FormField("Injection.Design." + name, editor, maximumEditorWidth);

    internal static Grid FormField(string key, FrameworkElement editor, double maximumEditorWidth)
    {
        var field = new Grid { Margin = new(0, 0, 0, 16) };
        field.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MaxWidth = maximumEditorWidth });
        field.RowDefinitions.Add(new() { Height = GridLength.Auto });
        field.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var label = new TextBlock();
        label.SetResourceReference(FrameworkElement.StyleProperty, "InjectionAuthoringLabel");
        label.SetResourceReference(TextBlock.TextProperty, key);
        AutomationProperties.SetLabeledBy(editor, label);
        field.Children.Add(label);
        Grid.SetRow(editor, 1);
        field.Children.Add(editor);
        return field;
    }

    internal static void StylePicker(Button button)
    {
        button.SetResourceReference(FrameworkElement.StyleProperty, "InjectionAuthoringPicker");
        button.ClearValue(Control.PaddingProperty);
    }
    internal static Style StyleDropdownOptions(Style style)
    {
        style.Setters.Add(new Setter(Control.TemplateProperty, new DynamicResourceExtension("InjectionAuthoringOptionTemplate")));
        return style;
    }
    internal static Button Command(string name, string icon, Action action)
    {
        var button = ProtocolTestUi.Button("Injection.Design." + name, icon);
        button.SetResourceReference(FrameworkElement.StyleProperty, "InjectionAuthoringPrimary");
        button.MinHeight = 32;
        button.Click += (_, _) => action(); return button;
    }
    internal static Button IconCommand(string key, string icon, Action action)
    {
        var button = ProtocolTestUi.Button(key, icon);
        button.SetResourceReference(FrameworkElement.StyleProperty, "InjectionAuthoringTool");
        button.SetResourceReference(ContentControl.ContentTemplateProperty, "IconOnlyButtonContent");
        button.Width = 32; button.Padding = new(5); button.ToolTip = ProtocolTestUi.Text(key);
        System.Windows.Automation.AutomationProperties.SetName(button, ProtocolTestUi.Text(key));
        button.Click += (_, _) => action(); return button;
    }
    internal static Grid CompactList(FrameworkElement list)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 950 });
        grid.Children.Add(list);
        return grid;
    }

    internal static DataGrid Table(params (string Header, string Property, double Width)[] columns)
    {
        var table = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column,
            EnableRowVirtualization = true, EnableColumnVirtualization = true, RowHeight = 36, MinHeight = 85, MaxHeight = 178,
            ColumnHeaderHeight = 34, Background = Layer, BorderThickness = new(0), SelectionUnit = DataGridSelectionUnit.FullRow,
            CanUserSortColumns = false, CanUserReorderColumns = false, CanUserResizeRows = false,
            Margin = new(0, 0, 0, 10), GridLinesVisibility = DataGridGridLinesVisibility.None };
        ListScrolling.EnableRecycling(table);
        foreach (var (header, property, width) in columns)
            table.Columns.Add(new DataGridTextColumn { Header = Text(header), Binding = new Binding(property),
                Width = width == 0 ? new(1, DataGridLengthUnitType.Star) : new(width) });
        return table;
    }
    internal static bool Decimal(string text, out decimal value)
    {
        var separator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
        return TestCaseSerializer.TryParseExactDecimal(separator == "." ? text.Trim() : text.Trim().Replace(separator, "."), out value);
    }
    internal static bool IsCellVoltage(ushort id) => id is >= 0x0101 and <= 0x011E or BmsInjectionRequest.SetAllCellVoltagesCommandId;
    internal static string ValueUnit(ushort id) => IsCellVoltage(id) ? "mV" :
        BmsInjectionParameters.TryGet(id, out var parameter) ? parameter.Unit : "";
    internal static string ExternalValueText(IReadOnlyList<byte> bytes) => bytes.Count == 4 && bytes[0] <= 1 && bytes.Skip(1).All(b => b == 0)
        ? bytes[0].ToString(CultureInfo.CurrentCulture) : string.Join(" ", bytes.Select(b => b.ToString("X2")));
    internal static string ValueText(ushort id, decimal? value)
    {
        if (value is null) return "";
        if (!IsCellVoltage(id)) return value.Value.ToString(CultureInfo.CurrentCulture);
        try { return (value.Value * 1000m).ToString("G29", CultureInfo.CurrentCulture); }
        catch (OverflowException) { return value.Value.ToString(CultureInfo.CurrentCulture) + "e3"; }
    }
    internal static bool ReadValue(ushort id, string text, out decimal value)
    {
        if (!Decimal(text, out value)) return false;
        if (!IsCellVoltage(id)) return true;
        var millivolts = value;
        value /= 1000m;
        try { return value * 1000m == millivolts; }
        catch (OverflowException) { return false; }
    }
    internal static string MosTemperatureName(BmsMosTemperatureChannel channel) =>
        $"{ProtocolTestUi.Text("Injection.Parameter.MosTemperature." + channel.Group)} {channel.Number}";

    internal static string Parameter(BmsInjectionParameter parameter) => parameter.Id == BmsInjectionRequest.ClearAllCommandId
        ? Text("ClearAllCommand") :
        parameter.Id == BmsInjectionRequest.SetAllCellVoltagesCommandId ? Text("SetAllCellVoltagesCommand") :
        parameter.MosTemperature is { } mos ? $"{MosTemperatureName(mos)} (0x{parameter.Id:X4})" :
        ProtocolTestUi.Text("Injection.Parameter." + parameter.Group) +
        (parameter.Group is BmsInjectionParameterGroup.CellVoltage or BmsInjectionParameterGroup.Temperature or BmsInjectionParameterGroup.ExternalRaw
            ? " " + (parameter.Id & 0xFF) : " / " + parameter.Key) + $" (0x{parameter.Id:X4})";
    internal static string Parameter(ushort id) => id == BmsInjectionRequest.ClearAllCommandId ? Text("ClearAllCommand") :
        BmsInjectionParameters.TryGet(id, out var parameter)
        ? Parameter(parameter) : $"0x{id:X4} ({ProtocolTestUi.Text("Test.Unresolved")})";
}
