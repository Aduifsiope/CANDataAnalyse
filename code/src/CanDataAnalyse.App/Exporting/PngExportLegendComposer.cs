using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CanDataAnalyse.App.Exporting;

public static class PngExportLegendComposer
{
    public static void Compose(
        string chartPngPath,
        string outputPath,
        int width,
        int height,
        PngExportLegendLayout layout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chartPngPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(layout);

        var chart = LoadBitmap(chartPngPath);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(
                Brushes.White,
                null,
                new Rect(0, 0, width, height));
            context.DrawImage(
                chart,
                new Rect(0, 0, width, Math.Max(1, height - layout.Height)));
            DrawLegend(context, width, height, layout);
        }

        var bitmap = new RenderTargetBitmap(
            width,
            height,
            96,
            96,
            PixelFormats.Pbgra32);
        bitmap.Render(visual);

        using var output = File.Create(outputPath);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(output);
    }

    private static BitmapSource LoadBitmap(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = new PngBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        return decoder.Frames[0];
    }

    private static void DrawLegend(
        DrawingContext context,
        int width,
        int height,
        PngExportLegendLayout layout)
    {
        if (layout.Height == 0)
        {
            return;
        }

        var top = height - layout.Height;
        context.DrawRectangle(
            Brushes.White,
            new Pen(new SolidColorBrush(Color.FromRgb(215, 222, 230)), 1),
            new Rect(0, top, width, layout.Height));

        var x = (double)PngExportLegendLayout.HorizontalPadding;
        var baseline = top + 13;
        foreach (var item in layout.Items)
        {
            var color = ParseColor(item.Color);
            var brush = new SolidColorBrush(color);
            context.DrawLine(
                new Pen(brush, Math.Clamp(item.LineWidth, 0.5d, 6d)),
                new Point(x, top + 23),
                new Point(x + 24, top + 23));
            context.DrawText(
                PngExportLegendLayout.CreateFormattedText(
                    item.Label,
                    new SolidColorBrush(Color.FromRgb(30, 41, 59))),
                new Point(x + PngExportLegendLayout.SwatchAndGapWidth, baseline));
            x += PngExportLegendLayout.MeasureItemWidth(item) + PngExportLegendLayout.ItemGap;
        }
    }

    private static Color ParseColor(string color)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(color)!;
        }
        catch (FormatException)
        {
            return Colors.Blue;
        }
    }
}
