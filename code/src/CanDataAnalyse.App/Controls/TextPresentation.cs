using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace CanDataAnalyse.App.Controls;

internal static class TextPresentation
{
    public const double TitleSize = 18;
    public const double SectionSize = 15;
    public const double BodySize = 13;
    public const double CaptionSize = 12;
    public static readonly Brush BodyBrush = Frozen(37, 43, 49);
    public static readonly Brush MutedBrush = Frozen(92, 103, 115);
    public static readonly Brush HeadingBrush = Frozen(29, 48, 64);

    public static FlowDocument Document() => new()
    {
        FontFamily = new FontFamily("Segoe UI"), FontSize = BodySize, FontWeight = FontWeights.Normal,
        Foreground = BodyBrush, PagePadding = new Thickness(0), ColumnWidth = double.PositiveInfinity, LineHeight = 20
    };
    public static Paragraph Title(string text) => new(new Run(text))
    { FontSize = TitleSize, FontWeight = FontWeights.SemiBold, Foreground = HeadingBrush, Margin = new Thickness(0, 0, 0, 8), LineHeight = 26 };
    public static Paragraph Section(string text) => new(new Run(text))
    {
        FontSize = SectionSize, FontWeight = FontWeights.SemiBold, Foreground = HeadingBrush, Margin = new Thickness(0, 16, 0, 6),
        BorderBrush = Frozen(220, 226, 232), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 4), LineHeight = 23
    };
    public static Paragraph Body(string text) => new(new Run(text))
    { FontSize = BodySize, FontWeight = FontWeights.Normal, Margin = new Thickness(0, 0, 0, 8) };
    public static Paragraph Caption(string text) => new(new Run(text))
    { FontSize = CaptionSize, FontWeight = FontWeights.Normal, Foreground = MutedBrush, Margin = new Thickness(0, 0, 0, 6), LineHeight = 18 };
    public static TableCell FieldLabel(string text) => new(new Paragraph(new Run(text)) { Margin = new Thickness(0) })
    { FontSize = BodySize, FontWeight = FontWeights.Normal, Foreground = MutedBrush, Padding = new Thickness(0, 3, 10, 3) };

    private static Brush Frozen(byte red, byte green, byte blue)
    { var brush = new SolidColorBrush(Color.FromRgb(red, green, blue)); brush.Freeze(); return brush; }
}
