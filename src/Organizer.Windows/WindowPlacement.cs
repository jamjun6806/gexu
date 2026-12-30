using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using Organizer.Core;

namespace Organizer.Windows;

public static class WindowPlacement
{
    public static Rectangle Read(nint window)
    {
        if (!NativeMethods.GetWindowRect(window, out var rect)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }
    public static Rectangle ReadClient(nint window)
    {
        if (!NativeMethods.GetClientRect(window, out var rect)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }
    public static void Apply(nint window, Rectangle bounds)
    {
        var before = Read(window);
        var currentDpi = NativeMethods.GetDpiForWindow(window);
        var targetDpi = DisplayService.GetDpiForBounds(bounds, out _);
        var dpiDiffers = currentDpi > 0 && targetDpi > 0 && currentDpi != targetDpi;
        if (before == bounds && !dpiDiffers) return;
        var flags = 0x0010U | 0x0004U; // No activation or z-order changes.
        if (before.Location == bounds.Location && !dpiDiffers) flags |= 0x0002;
        if (before.Size == bounds.Size && !dpiDiffers) flags |= 0x0001;
        else flags |= 0x0100; // Avoid copying stale pixels during a move-and-resize.
        if (!SetBoundsDpiSafe(window, 0, bounds, flags))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
    public static bool SetBoundsDpiSafe(nint window, nint insertAfter, Rectangle bounds, uint flags)
    {
        if (bounds.Width > 0 && bounds.Height > 0 && (flags & 0x0001U) == 0)
        {
            var currentDpi = NativeMethods.GetDpiForWindow(window);
            var targetDpi = DisplayService.GetDpiForBounds(bounds, out var monitorRect);
            if (currentDpi > 0 && targetDpi > 0 && currentDpi != targetDpi)
            {
                // Move across DPI boundaries at a pre-scaled size so WM_DPICHANGED
                // transitions WPF's HwndTarget to targetDpi without double-scaling.
                var preWidth = Math.Max(1, (int)Math.Round(bounds.Width * (double)currentDpi / targetDpi));
                var preHeight = Math.Max(1, (int)Math.Round(bounds.Height * (double)currentDpi / targetDpi));
                var centerX = bounds.Left + bounds.Width / 2;
                var centerY = bounds.Top + bounds.Height / 2;
                var preX = centerX - preWidth / 2;
                var preY = centerY - preHeight / 2;
                if (monitorRect.Width > 0 && monitorRect.Height > 0)
                {
                    var maxLeft = Math.Max(monitorRect.Left, monitorRect.Right - preWidth);
                    var maxTop = Math.Max(monitorRect.Top, monitorRect.Bottom - preHeight);
                    preX = Math.Clamp(preX, monitorRect.Left, maxLeft);
                    preY = Math.Clamp(preY, monitorRect.Top, maxTop);
                }
                if (!NativeMethods.SetWindowPos(window, 0, preX, preY, preWidth, preHeight, 0x0010U | 0x0004U | 0x0100U))
                    return false;
                // The pre-positioning call moved the HWND, so final commit must not skip moving.
                flags &= ~0x0002U;
            }
        }
        return NativeMethods.SetWindowPos(window, insertAfter, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags);
    }
    public static double ScaleForWindow(nint window, double fallback = 1)
    {
        if (window == 0) return fallback > 0 ? fallback : 1;
        var dpi = NativeMethods.GetDpiForWindow(window);
        return dpi > 0 ? dpi / 96.0 : (fallback > 0 ? fallback : 1);
    }
    public static PointD? Cursor() => NativeMethods.GetCursorPos(out var point) ? new(point.X, point.Y) : null;
    public static void CancelInteraction(nint window) => SendMessage(window, 0x001F, 0, 0);
    public static void SynchronizeClientSize(nint window)
    {
        if (NativeMethods.GetWindowThreadProcessId(window, out var process) != GetCurrentThreadId() || process != Environment.ProcessId)
            throw new InvalidOperationException("Client synchronization belongs to the calling window thread.");
        var client = ReadClient(window);
        if (client.Width > short.MaxValue || client.Height > short.MaxValue) throw new InvalidOperationException("Client size exceeds WM_SIZE coordinates.");
        // Report the ACTUAL unchanged client size, without SetWindowPos. WPF's
        // layered OnResize path commits pending visual changes and waits for
        // CompleteRender; presentation handoff must not rely on a timed delay.
        SendMessage(window, 0x0005, 0, unchecked((int)(((uint)client.Height << 16) | (uint)client.Width)));
    }
    public static void SetInteractiveResize(nint window, bool active)
    {
        // Private-window regression replay only. Production enters these lifecycle
        // messages through the native frame and the actual Windows sizing loop.
        if (NativeMethods.GetWindowThreadProcessId(window, out var process) != GetCurrentThreadId() || process != Environment.ProcessId)
            throw new InvalidOperationException("Interactive resize belongs to the calling window thread.");
        SendMessage(window, active ? 0x0231 : 0x0232, 0, 0);
    }
    public static void ResizeFromEdge(nint window, PanelEdge edge)
    {
        if (NativeMethods.GetWindowThreadProcessId(window, out var process) != GetCurrentThreadId() || process != Environment.ProcessId)
            throw new InvalidOperationException("Resize belongs to the calling window thread.");
        ReleaseCapture();
        var side = edge switch { PanelEdge.Left => 1, PanelEdge.Right => 2, PanelEdge.Top => 3, _ => 6 };
        SendMessage(window, 0x0112, 0xF000 | side, 0); // SC_SIZE: actual Windows sizing loop.
    }
    public static int ProbeResizeHit(nint window, PointD screenPoint)
    {
        if (NativeMethods.GetWindowThreadProcessId(window, out var process) != GetCurrentThreadId() || process != Environment.ProcessId)
            throw new InvalidOperationException("Frame probe belongs to the calling window thread.");
        var packed = unchecked((int)(((uint)(ushort)(int)screenPoint.Y << 16) | (ushort)(int)screenPoint.X));
        return (int)SendMessage(window, 0x0084, 0, packed);
    }
    public static Rectangle ReplaySizing(nint window, int side, Rectangle proposed)
    {
        if (NativeMethods.GetWindowThreadProcessId(window, out var process) != GetCurrentThreadId() || process != Environment.ProcessId)
            throw new InvalidOperationException("Sizing replay belongs to the calling window thread.");
        var memory = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMethods.RECT>());
        try
        {
            Marshal.StructureToPtr(new NativeMethods.RECT { Left = proposed.Left, Top = proposed.Top, Right = proposed.Right, Bottom = proposed.Bottom }, memory, false);
            if (SendMessage(window, 0x0214, side, memory) != 1) throw new InvalidOperationException("Window did not constrain WM_SIZING.");
            var rect = Marshal.PtrToStructure<NativeMethods.RECT>(memory);
            return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }
        finally { Marshal.FreeHGlobal(memory); }
    }
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
}
