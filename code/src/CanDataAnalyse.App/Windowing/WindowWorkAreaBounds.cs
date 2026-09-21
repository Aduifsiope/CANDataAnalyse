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
        var left = ClampCoordinate(
            requestedBounds.Left,
            workArea.Left,
            horizontalTravel);
        var top = ClampCoordinate(
            requestedBounds.Top,
            workArea.Top,
            verticalTravel);
        return new Rect(left, top, width, height);
    }

    private static double ClampCoordinate(double value, double origin, double travel)
    {
        if (travel <= 0d)
        {
            return origin;
        }

        var maximum = origin + travel;
        if (maximum <= origin)
        {
            return origin;
        }

        return Math.Clamp(value, origin, maximum);
    }
}
