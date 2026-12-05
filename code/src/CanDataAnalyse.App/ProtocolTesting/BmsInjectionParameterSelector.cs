using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CanDataAnalyse.App.Controls;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionParameterSelector : UserControl
{
    public static readonly DependencyProperty SelectedValueProperty = DependencyProperty.Register(nameof(SelectedValue), typeof(ushort?),
        typeof(BmsInjectionParameterSelector), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, ValueChanged));
    private readonly bool ordinaryOnly;
    private readonly TextBlock summary = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    internal Button OpenButton { get; } = new() { MinHeight = 34, Padding = new(10, 6, 10, 6), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    internal IReadOnlyList<BmsInjectionParameterChoice> Items { get; }
    internal ushort? SelectedValue { get => (ushort?)GetValue(SelectedValueProperty); set => SetValue(SelectedValueProperty, value); }
    internal BmsInjectionParameterChoice? SelectedItem => Items.FirstOrDefault(choice => choice.Id == SelectedValue);
    internal int SelectedIndex { get => SelectedItem is { } item ? Items.ToList().IndexOf(item) : -1; set => SelectedValue = value >= 0 && value < Items.Count ? Items[value].Id : null; }
    internal string Text => summary.Text;
    internal event EventHandler? SelectionChanged;

    internal BmsInjectionParameterSelector(bool ordinaryOnly = false)
    {
        this.ordinaryOnly = ordinaryOnly;
        Items = BmsInjectionParameterChoice.All.Where(choice => !ordinaryOnly || !choice.IsCommand).ToArray();
        Focusable = false;
        OpenButton.SetResourceReference(StyleProperty, "RoundedButtonStyle");
        var content = new Grid();
        content.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); content.Children.Add(summary);
        var icon = new ContentControl { Content = ButtonIcon.Search, Margin = new(12, 0, 0, 0), Focusable = false };
        icon.SetResourceReference(ContentTemplateProperty, "LucideIconContent");
        Grid.SetColumn(icon, 1); content.Children.Add(icon); OpenButton.Content = content; Content = OpenButton;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        OpenButton.Click += (_, _) =>
        {
            var picker = CreatePicker();
            if (Window.GetWindow(this) is { IsVisible: true } owner) picker.Owner = owner;
            if (picker.ShowDialog() == true) ApplySelection(picker);
        };
        RefreshSummary();
    }

    internal BmsInjectionParameterPickerWindow CreatePicker() => new(ordinaryOnly, SelectedValue);
    internal void ApplySelection(BmsInjectionParameterPickerWindow picker)
    {
        if (picker.SelectedParameter is { } choice && Items.Any(item => item.Id == choice.Id))
            SetCurrentValue(SelectedValueProperty, (ushort?)choice.Id);
    }
    private static void ValueChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var selector = (BmsInjectionParameterSelector)sender;
        selector.RefreshSummary(); selector.SelectionChanged?.Invoke(selector, EventArgs.Empty);
    }
    private void RefreshSummary()
    {
        summary.Text = SelectedValue is { } id ? BmsInjectionDesignUi.Parameter(id) : "选择注入参数";
        ToolTip = OpenButton.ToolTip = SelectedItem is { } choice ? $"{choice.Identity}\n{choice.Summary}" : summary.Text;
        System.Windows.Automation.AutomationProperties.SetName(OpenButton, summary.Text);
    }
}
