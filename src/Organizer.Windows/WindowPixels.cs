using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Organizer.Windows;

/// <summary>Client rendering diagnostic for private test windows, not a DWM screen capture.</summary>
public static class WindowPixels
{
    public static Bitmap ReadClient(nint window, Rectangle area)
    {
        if (area.Location != Point.Empty || area.Width <= 0 || area.Height <= 0)
            throw new ArgumentException("Client diagnostics require a positive area at the client origin.", nameof(area));
        NativeMethods.GetWindowThreadProcessId(window, out var process);
        if (window == 0 || process != Environment.ProcessId) throw new InvalidOperationException("Readback requires an application-owned window.");
        var source = GetDC(window);
        if (source == 0) throw new Win32Exception();
        var image = new Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            using var graphics = Graphics.FromImage(image);
            var target = graphics.GetHdc();
            try
            {
                var layered = (NativeMethods.GetWindowLongPtr(window, -20).ToInt64() & 0x80000) != 0;
                if (!(layered ? PrintWindow(window, target, 3) : BitBlt(target, 0, 0, area.Width, area.Height, source, area.X, area.Y, 0x00CC0020)))
                    throw new Win32Exception();
            }
            finally { graphics.ReleaseHdc(target); }
            return image;
        }
        catch { image.Dispose(); throw; }
        finally { ReleaseDC(window, source); }
    }
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PrintWindow(nint window, nint target, uint flags);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
}
