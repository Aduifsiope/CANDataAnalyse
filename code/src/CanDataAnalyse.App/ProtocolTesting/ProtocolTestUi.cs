using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolTestUi
{
    internal const double NumberWidth = 220, ChoiceWidth = 240, UnitWidth = 160,
        NameWidth = 420, NotesWidth = 640, SignalWidth = 800, OperandWidth = 440;
    private static ResourceDictionary? fallback;
    public static string Text(string key) => LocalizationRuntime.IsInitialized
        ? LocalizationRuntime.Current.GetString(key)
        : (fallback ??= new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/Localization/Strings.zh-CN.xaml", UriKind.Relative) })[key]?.ToString() ?? key;
    public static string Format(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, Text(key), args);
    public static TextBlock Label(string key)
    {
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            FontSize = TextPresentation.BodySize, FontWeight = FontWeights.Normal, Foreground = TextPresentation.MutedBrush };
        label.SetResourceReference(TextBlock.TextProperty, key);
        return label;
    }
    public static Grid Row(string key, FrameworkElement editor, double maximumEditorWidth = double.PositiveInfinity)
    {
        var row = new Grid { Margin = new(0, 0, 0, 10) };
        row.ColumnDefinitions.Add(new() { Width = new(150) });
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MaxWidth = maximumEditorWidth });
        var label = Label(key); label.Margin = new(0, 0, 10, 0);
        row.Children.Add(label); Grid.SetColumn(editor, 1); row.Children.Add(editor);
        return row;
    }
    public static TextBox Box(string? value = null, bool number = false) => new()
    {
        Text = value ?? string.Empty, MinHeight = 30, Padding = new(6, 3, 6, 3), FontSize = TextPresentation.BodySize,
        FontWeight = FontWeights.Normal, Foreground = TextPresentation.BodyBrush,
        VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = number ? TextAlignment.Right : TextAlignment.Left
    };
    public static Button Button(string key, string glyph)
    {
        var button = new Button { Padding = new(10, 5, 10, 5), MinHeight = 30, Margin = new(0, 0, 6, 0) };
        button.SetResourceReference(ContentControl.ContentProperty, key);
        button.SetResourceReference(ContentControl.ContentTemplateProperty, "IconButtonContent");
        ButtonIcon.SetGlyph(button, glyph);
        return button;
    }
    public static ComboBox Choices<T>(IEnumerable<T> values, string prefix)
    {
        return new() { MinHeight = 30, ItemsSource = values.Select(v => new Choice<T>(v, prefix + v)).ToArray(),
            DisplayMemberPath = nameof(Choice<T>.Label), SelectedValuePath = nameof(Choice<T>.Value) };
    }
    public static bool Number(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
         double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && double.IsFinite(value);
    public static string Numeric(double? value) => value?.ToString("R", CultureInfo.CurrentCulture) ?? string.Empty;
    public static bool FieldIndex(string path, string prefix, out int index)
    {
        index = -1; var start = prefix.Length + 1; var end = path.IndexOf(']');
        return path.StartsWith(prefix + "[", StringComparison.Ordinal) && end > start &&
            int.TryParse(path.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out index) && index >= 0;
    }
    public static void AttachFallback(FrameworkElement window)
    {
        foreach (var name in new[] { "WorkspaceTheme.xaml", "InjectionWorkspace.xaml" })
            if (!window.Resources.MergedDictionaries.Any(dictionary => dictionary.Source?.OriginalString.EndsWith("/" + name, StringComparison.Ordinal) == true))
                window.Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/" + name, UriKind.Relative) });
        if (!window.Resources.Contains(typeof(Button))) window.Resources.Add(typeof(Button), new Style(typeof(Button), (Style)window.FindResource("RoundedButtonStyle")));
        if (!LocalizationRuntime.IsInitialized)
            window.Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/Localization/Strings.zh-CN.xaml", UriKind.Relative) });
    }
    public static void WrapIssues(ListBox list)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        list.ItemTemplate = new DataTemplate { VisualTree = text };
        list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
    }
    public static Style AvailabilityStyle(Style? basedOn)
    {
        var style = new Style(typeof(ComboBoxItem), basedOn);
        var unavailable = new DataTrigger { Binding = new System.Windows.Data.Binding("IsAvailable"), Value = false };
        unavailable.Setters.Add(new Setter(UIElement.IsEnabledProperty, false)); style.Triggers.Add(unavailable); return style;
    }
    public static void RefreshChoices(DependencyObject root)
    {
        if (root is ComboBox box) box.Items.Refresh();
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            RefreshChoices(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
    }
    private sealed record Choice<T>(T Value, string Key) { public string Label => Text(Key); }
}

internal sealed record ProtocolUnresolvedSignal(Core.ProtocolTesting.TestSignalReference Reference)
{
    public bool IsAvailable => false;
    public override string ToString() => $"0x{Reference.MessageId:X} / {Reference.MessageName} / {Reference.SignalName} ({ProtocolTestUi.Text("Test.Unresolved")})";
}
