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
        var horizontalTravel = Math.Max(0d, workArea.Width - width);
        var verticalTravel = Math.Max(0d, workArea.Height - height);
        var left = Math.Clamp(
            requestedBounds.Left,
            workArea.Left,
            workArea.Left + horizontalTravel);
        var top = Math.Clamp(
            requestedBounds.Top,
            workArea.Top,
            workArea.Top + verticalTravel);
        return new Rect(left, top, width, height);
    }
}
