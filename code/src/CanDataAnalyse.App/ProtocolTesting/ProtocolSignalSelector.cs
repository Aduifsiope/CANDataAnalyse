using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using CanDataAnalyse.App.Controls;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolSignalSelector : UserControl
{
    public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(nameof(SelectedItem), typeof(object),
        typeof(ProtocolSignalSelector), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, SelectionChangedCallback));
    private readonly TextBlock summary = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    internal Button OpenButton { get; } = new() { MinHeight = 34, Padding = new(10, 6, 10, 6), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    public IEnumerable? ItemsSource { get; set; }
    public IEnumerable<object> Items => ItemsSource?.Cast<object>() ?? [];
    public object? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }
    public event EventHandler? SelectionChanged;

    public ProtocolSignalSelector()
    {
        Focusable = false;
        OpenButton.SetResourceReference(StyleProperty, "RoundedButtonStyle");
        var content = new Grid();
        content.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        content.Children.Add(summary);
        var icon = new ContentControl { Content = ButtonIcon.Search, Margin = new(12, 0, 0, 0), Focusable = false };
        icon.SetResourceReference(ContentTemplateProperty, "LucideIconContent");
        Grid.SetColumn(icon, 1); content.Children.Add(icon);
        OpenButton.Content = content;
        Content = OpenButton;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        OpenButton.Click += (_, _) =>
        {
            var picker = CreatePicker();
            if (Window.GetWindow(this) is { IsVisible: true } owner) picker.Owner = owner;
            if (picker.ShowDialog() == true) ApplySelection(picker);
        };
        RefreshSummary();
    }

    internal ProtocolSignalPickerWindow CreatePicker() => new(Items.OfType<ProtocolSignalChoice>().ToArray(), SelectedItem as ProtocolSignalChoice);
    internal void ApplySelection(ProtocolSignalPickerWindow picker)
    {
        if (picker.SelectedSignal is { } selected && Items.OfType<ProtocolSignalChoice>().Any(choice => choice.Reference == selected.Reference))
            SetCurrentValue(SelectedItemProperty, selected);
    }
    private static void SelectionChangedCallback(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var selector = (ProtocolSignalSelector)sender;
        selector.RefreshSummary(); selector.SelectionChanged?.Invoke(selector, EventArgs.Empty);
    }
    private void RefreshSummary()
    {
        summary.Text = SelectedItem switch
        {
            ProtocolSignalChoice choice => choice.DisplayIdentity,
            ProtocolUnresolvedSignal unresolved => $"{ProtocolSignalIdentityText.Signal(unresolved.Reference)} ({ProtocolTestUi.Text("Test.Unresolved")})",
            _ => SelectedItem?.ToString() ?? "选择 DBC 信号"
        };
        ToolTip = OpenButton.ToolTip = SelectedItem is null ? "打开信号选择窗口" : $"{summary.Text}\n点击更换信号";
        System.Windows.Automation.AutomationProperties.SetName(OpenButton, summary.Text);
    }
}
