using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CanDataAnalyse.App.Exporting;

namespace CanDataAnalyse.App.Tests.Exporting;

[Apartment(ApartmentState.STA)]
public sealed class PngExportLegendTests
{
    [Test]
    public void LayoutUsesVisibleItemsAndRejectsOverflow()
    {
        var visible = new[]
        {
            new PngExportLegendItem("Speed (km/h)", "#2563EB"),
            new PngExportLegendItem("Current (A)", "#DC2626")
        };

        var layout = PngExportLegendLayout.Create(500, visible);

        Assert.Multiple(() =>
        {
            Assert.That(layout.Items, Has.Count.EqualTo(2));
            Assert.That(layout.Height, Is.GreaterThan(0));
            Assert.Throws<InvalidOperationException>(
                () => PngExportLegendLayout.Create(
                    120,
                    Enumerable.Range(0, 12)
                        .Select(index => new PngExportLegendItem(
                            $"Signal{index:00}",
                            "#2563EB"))));
        });
    }

    [Test]
    public void LayoutUsesRenderedTextWidthForWideCharacters()
    {
        Assert.Throws<InvalidOperationException>(
            () => PngExportLegendLayout.Create(
                130,
                new[] { new PngExportLegendItem("WWWWWWWWWW", "#2563EB") }));
    }

    [Test]
    public void ComposerAddsBottomLegendAndKeepsRequestedDimensions()
    {
        var chartPath = TemporaryPngPath();
        var outputPath = TemporaryPngPath();
        try
        {
            WriteSolidPng(chartPath, 320, 180, Colors.White);
            var layout = PngExportLegendLayout.Create(
                320,
                new[] { new PngExportLegendItem("Speed (km/h)", "#2563EB", 4d) });

            PngExportLegendComposer.Compose(
                chartPath,
                outputPath,
                320,
                220,
                layout);

            var frame = ReadPng(outputPath);
            Assert.Multiple(() =>
            {
                Assert.That(frame.PixelWidth, Is.EqualTo(320));
                Assert.That(frame.PixelHeight, Is.EqualTo(220));
                Assert.That(ContainsBluePixelsInBottom(frame), Is.True);
            });
        }
        finally
        {
            File.Delete(chartPath);
            File.Delete(outputPath);
        }
    }

    private static void WriteSolidPng(
        string path,
        int width,
        int height,
        Color color)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = color.B;
            pixels[index + 1] = color.G;
            pixels[index + 2] = color.R;
            pixels[index + 3] = color.A;
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        using var stream = File.Create(path);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
    }

    private static BitmapFrame ReadPng(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = new PngBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        return decoder.Frames[0];
    }

    private static bool ContainsBluePixelsInBottom(BitmapFrame frame)
    {
        var converted = new FormatConvertedBitmap(
            frame,
            PixelFormats.Bgra32,
            null,
            0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        var startRow = converted.PixelHeight - 40;
        for (var row = startRow; row < converted.PixelHeight; row++)
        {
            for (var column = 0; column < converted.PixelWidth; column++)
            {
                var index = row * stride + column * 4;
                var blue = pixels[index];
                var green = pixels[index + 1];
                var red = pixels[index + 2];
                if (blue > 170 && green < 130 && red < 130)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string TemporaryPngPath() =>
        Path.Combine(
            Path.GetTempPath(),
            $"CanDataAnalyse-{Guid.NewGuid():N}.png");
}
