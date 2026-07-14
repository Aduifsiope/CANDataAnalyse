using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace CanDataAnalyse.App.Windowing;

public static class WindowMonitorWorkArea
{
    private const uint MonitorDefaultToNearest = 2;

    public static Rect GetForWindow(
        IntPtr windowHandle,
        Matrix transformFromDevice,
        Rect fallbackWorkArea)
    {
        if (!OperatingSystem.IsWindows() || windowHandle == IntPtr.Zero)
        {
            return fallbackWorkArea;
        }

        var monitor = MonitorFromWindow(windowHandle, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return fallbackWorkArea;
        }

        var monitorInfo = new MonitorInfo
        {
            Size = Marshal.SizeOf<MonitorInfo>()
        };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return fallbackWorkArea;
        }

        return ToDeviceIndependentRect(
            new Rect(
                monitorInfo.Work.Left,
                monitorInfo.Work.Top,
                monitorInfo.Work.Right - monitorInfo.Work.Left,
                monitorInfo.Work.Bottom - monitorInfo.Work.Top),
            transformFromDevice);
    }

    public static Rect ToDeviceIndependentRect(Rect deviceRect, Matrix transformFromDevice) =>
        Rect.Transform(deviceRect, transformFromDevice);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(
        IntPtr windowHandle,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(
        IntPtr monitor,
        ref MonitorInfo monitorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
