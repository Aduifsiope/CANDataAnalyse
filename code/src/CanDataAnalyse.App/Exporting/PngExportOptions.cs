namespace CanDataAnalyse.App.Exporting;

public sealed record PngExportOptions
{
    public PngExportOptions(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }

    public static PngExportOptions FullHd { get; } = new(1920, 1080);
}
