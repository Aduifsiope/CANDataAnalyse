using System.Windows;

namespace CanDataAnalyse.App.Windowing;

public static class WindowWorkAreaBounds
{
    public static Rect Clamp(Rect requestedBounds, Rect workArea)
    {
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return requestedBounds;
        }

        var width = Math.Clamp(requestedBounds.Width, 1d, workArea.Width);
        var height = Math.Clamp(requestedBounds.Height, 1d, workArea.Height);
        var left = Math.Clamp(
            requestedBounds.Left,
            workArea.Left,
            workArea.Right - width);
        var top = Math.Clamp(
            requestedBounds.Top,
            workArea.Top,
            workArea.Bottom - height);
        return new Rect(left, top, width, height);
    }
}
