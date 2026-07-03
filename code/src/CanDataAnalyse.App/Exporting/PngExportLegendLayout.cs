using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Exporting;

public sealed record PngExportLegendLayout
{
    internal const int HorizontalPadding = 16;
    internal const int ItemGap = 18;
    internal const int SwatchAndGapWidth = 34;
    internal const double LegendFontSize = 12;
    internal static readonly Typeface LegendTypeface = new("Segoe UI");

    private PngExportLegendLayout(
        IReadOnlyList<PngExportLegendItem> items,
        int height)
    {
        Items = items;
        Height = height;
    }

    public IReadOnlyList<PngExportLegendItem> Items { get; }

    public int Height { get; }

    public static PngExportLegendLayout Create(
        int width,
        IEnumerable<PngExportLegendItem> items)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentNullException.ThrowIfNull(items);

        var itemArray = items.ToArray();
        if (itemArray.Length == 0)
        {
            return new PngExportLegendLayout(itemArray, 0);
        }

        var requiredWidth = HorizontalPadding * 2 +
            Math.Max(0, itemArray.Length - 1) * ItemGap +
            itemArray.Sum(MeasureItemWidth);
        if (requiredWidth > width)
        {
            throw new InvalidOperationException(
                LocalizationRuntime.GetStringOrFallback(
                    "Export.LegendTooWide",
                    "导出图例无法完整放下，请隐藏部分曲线后重试。"));
        }

        return new PngExportLegendLayout(itemArray, 44);
    }

    internal static int MeasureItemWidth(PngExportLegendItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var textWidth = (int)Math.Ceiling(MeasureTextWidth(item.Label));
        return SwatchAndGapWidth + Math.Max(24, textWidth);
    }

    internal static FormattedText CreateFormattedText(string text, Brush brush)
    {
        return new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            LegendTypeface,
            LegendFontSize,
            brush,
            1);
    }

    private static double MeasureTextWidth(string text)
    {
        return CreateFormattedText(text, Brushes.Black).WidthIncludingTrailingWhitespace;
    }
}
