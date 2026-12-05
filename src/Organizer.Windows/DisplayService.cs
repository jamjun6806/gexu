using Organizer.Core;

namespace Organizer.Windows;

public sealed record PhysicalDisplay(string Id, System.Drawing.Rectangle Bounds, System.Drawing.Rectangle WorkingArea, double Scale)
{
    public DisplayInfo Logical => new(Id, new(WorkingArea.X / Scale, WorkingArea.Y / Scale, WorkingArea.Width / Scale, WorkingArea.Height / Scale), Scale);
}
public static class DisplayService
{
    public static PointD IconSpacing(double scale) => new(NativeMethods.GetSystemMetricsForDpi(38, (uint)(96 * scale)) / scale, NativeMethods.GetSystemMetricsForDpi(39, (uint)(96 * scale)) / scale);
    public static IReadOnlyList<PhysicalDisplay> Read() => System.Windows.Forms.Screen.AllScreens.OrderByDescending(s => s.Primary).Select(s =>
    {
        var point = new Point(s.Bounds.Left + s.Bounds.Width / 2, s.Bounds.Top + s.Bounds.Height / 2);
        var monitor = MonitorFromPoint(point, 2);
        var scale = GetDpiForMonitor(monitor, 0, out var x, out _) == 0 ? x / 96.0 : 1;
        return new PhysicalDisplay(s.DeviceName, s.Bounds, s.WorkingArea, scale);
    }).ToArray();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [System.Runtime.InteropServices.DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
}
