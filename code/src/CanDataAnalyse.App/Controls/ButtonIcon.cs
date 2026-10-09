using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace CanDataAnalyse.App.Controls;

public static class ButtonIcon
{
    public const string Refresh = "\uE72C";
    public const string Connect = "\uE839";
    public const string Disconnect = "\uE711";
    public const string Info = "\uE946";
    public const string Settings = "\uE713";
    public const string Record = "\uE7C8";
    public const string Stop = "\uE71A";
    public const string Folder = "\uE838";
    public const string Delete = "\uE74D";
    public const string Send = "\uE724";
    public const string Play = "\uE768";
    public const string ChevronRight = "\uE76C";
    public const string ChevronLeft = "\uE76B";
    public const string OpenFile = "\uE8E5";
    public const string Document = "\uE8A5";
    public const string Chart = "\uE9D2";
    public const string Picture = "\uE8B9";
    public const string Table = "\uE80A";
    public const string Edit = "\uE70F";
    public const string Language = "\uE909";
    public const string FitPage = "\uE9A6";
    public const string Align = "\uE8E3";
    public const string Apply = "\uE8FB";
    public const string ClearSelection = "\uE8E6";
    public const string Pause = "\uE769";
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached(
        "Glyph", typeof(string), typeof(ButtonIcon), new PropertyMetadata(string.Empty, GlyphChanged));
    public static string GetGlyph(DependencyObject element) => (string)element.GetValue(GlyphProperty);
    public static void SetGlyph(DependencyObject element, string value) => element.SetValue(GlyphProperty, value);
    private static void GlyphChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is Button { ToolTip: null } button)
            BindingOperations.SetBinding(button, FrameworkElement.ToolTipProperty,
                new Binding(nameof(Button.Content)) { Source = button });
    }
}
