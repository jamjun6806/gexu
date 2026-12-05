using Organizer.Core;
using System.Runtime.InteropServices;

namespace Organizer.Windows;

public static class DesktopDropLocation
{
    public static PointD? ReadIfDesktop()
    {
        var desktop = DesktopHost.FindDesktop();
        if (!NativeMethods.GetCursorPos(out var point)) return null;
        var window = WindowFromPoint(point);
        if (window != desktop.IconWindow && window != desktop.ViewWindow && NativeMethods.GetAncestor(window, 2) != NativeMethods.GetAncestor(desktop.ViewWindow, 2)) return null;
        return new(point.X, point.Y);
    }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativeMethods.POINT point);
}
