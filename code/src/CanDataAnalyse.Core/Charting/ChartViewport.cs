namespace CanDataAnalyse.Core.Charting;

public sealed record ChartViewport
{
    public ChartViewport(double startSeconds, double endSeconds, int pixelWidth)
    {
        if (!double.IsFinite(startSeconds) || !double.IsFinite(endSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(startSeconds),
                "Viewport bounds must be finite.");
        }

        if (endSeconds < startSeconds)
        {
            throw new ArgumentException(
                "Viewport end must be greater than or equal to its start.",
                nameof(endSeconds));
        }

        if (pixelWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pixelWidth),
                "Viewport width must be positive.");
        }

        StartSeconds = startSeconds;
        EndSeconds = endSeconds;
        PixelWidth = pixelWidth;
    }

    public double StartSeconds { get; }

    public double EndSeconds { get; }

    public int PixelWidth { get; }
}
