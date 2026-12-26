using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Organizer.Windows;

public sealed record WindowFrameState(System.Drawing.Rectangle Window, System.Drawing.Rectangle Client,
    System.Drawing.Point ClientOrigin, System.Drawing.Rectangle? ClipRegion, bool Visible, long Style, long ExtendedStyle);
public sealed record ClientPreservation(int Result, System.Drawing.Rectangle Client,
    System.Drawing.Rectangle Destination, System.Drawing.Rectangle Source);

/// <summary>Native frame geometry for this application's windows only.</summary>
public static class WindowFrame
{
    public static nint ApplySizingConstraints(nint window, nint wParam, nint lParam) =>
        DefWindowProc(window, 0x0046, wParam, lParam);

    public static void Refresh(nint window)
    {
        RequireOwned(window);
        if (!NativeMethods.SetWindowPos(window, 0, 0, 0, 0, 0, 0x0020 | 0x0010 | 0x0004 | 0x0002 | 0x0001))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
    public static bool HandleMessage(nint window, int message, nint wParam, nint lParam, bool canResize, out nint result)
    {
        result = 0;
        if (message is not (0x0083 or 0x0085 or 0x0086 or 0x0084)) return false;
        RequireOwned(window);
        switch (message)
        {
            case 0x0083: // Entire window is client space; WPF owns the layered bitmap.
                return true;
            case 0x0085: // WM_NCPAINT: the application's border is in the client surface.
                return true;
            case 0x0086: // Suppress default non-client repaint without changing WS_VISIBLE.
                result = DefWindowProc(window, message, wParam, -1); return true;
            case 0x0084: // WM_NCHITTEST
                result = 1; // HTCLIENT
                if (!canResize) return true;
                var bounds = WindowPlacement.Read(window);
                var x = (short)(lParam.ToInt64() & 0xFFFF); var y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var border = Math.Max(1, (int)Math.Round(6.0 * NativeMethods.GetDpiForWindow(window) / 96));
                var left = x >= bounds.Left && x < bounds.Left + border; var right = x < bounds.Right && x >= bounds.Right - border;
                var top = y >= bounds.Top && y < bounds.Top + border; var bottom = y < bounds.Bottom && y >= bounds.Bottom - border;
                result = top ? left ? 13 : right ? 14 : 12 : bottom ? left ? 16 : right ? 17 : 15 : left ? 10 : right ? 11 : 1;
                return true;
            default: return false;
        }
    }
    public static System.Drawing.Size MinimumTrackSize(nint window)
    {
        RequireOwned(window);
        var info = new MinMaxInfo(); SendMinMaxMessage(window, 0x0024, 0, ref info);
        return new(info.MinTrack.X, info.MinTrack.Y);
    }
    public static ClientPreservation ProbeClientPreservation(nint window, System.Drawing.Rectangle proposed, System.Drawing.Rectangle previous)
    {
        RequireOwned(window);
        NativeMethods.RECT Rect(System.Drawing.Rectangle value) => new() { Left = value.Left, Top = value.Top, Right = value.Right, Bottom = value.Bottom };
        var placement = Marshal.AllocHGlobal(Marshal.SizeOf<WindowPosition>());
        Marshal.StructureToPtr(new WindowPosition { Window = window, X = proposed.X, Y = proposed.Y,
            Width = proposed.Width, Height = proposed.Height, Flags = 0x0010 | 0x0004 }, placement, false);
        var parameters = new ClientCalculation { Client = Rect(proposed), Destination = Rect(previous), Source = Rect(previous), WindowPosition = placement };
        var memory = Marshal.AllocHGlobal(Marshal.SizeOf<ClientCalculation>());
        try
        {
            Marshal.StructureToPtr(parameters, memory, false);
            var result = SendFrameMessage(window, 0x0083, 1, memory);
            parameters = Marshal.PtrToStructure<ClientCalculation>(memory);
            System.Drawing.Rectangle Area(NativeMethods.RECT value) => System.Drawing.Rectangle.FromLTRB(value.Left, value.Top, value.Right, value.Bottom);
            return new((int)result, Area(parameters.Client), Area(parameters.Destination), Area(parameters.Source));
        }
        finally { Marshal.FreeHGlobal(memory); Marshal.FreeHGlobal(placement); }
    }
    public static WindowFrameState Read(nint window)
    {
        RequireOwned(window);
        var bounds = WindowPlacement.Read(window); var client = WindowPlacement.ReadClient(window);
        var origin = new NativeMethods.POINT();
        if (!NativeMethods.ClientToScreen(window, ref origin)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        var region = CreateRectRgn(0, 0, 0, 0); System.Drawing.Rectangle? clip = null;
        try
        {
            if (GetWindowRgn(window, region) != 0 && GetRgnBox(region, out var rect) != 0)
                clip = System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }
        finally { DeleteObject(region); }
        return new(bounds, client, new(origin.X, origin.Y), clip, NativeMethods.IsWindowVisible(window),
            NativeMethods.GetWindowLongPtr(window, -16).ToInt64(), NativeMethods.GetWindowLongPtr(window, -20).ToInt64());
    }
    private static void RequireOwned(nint window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out var process);
        if (process != Environment.ProcessId) throw new InvalidOperationException("Frame access requires an application-owned window.");
    }
    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint window, nint region);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern nint DefWindowProc(nint window, int message, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential)] private struct MinMaxInfo
    { internal NativeMethods.POINT Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
    [StructLayout(LayoutKind.Sequential)] private struct ClientCalculation
    { internal NativeMethods.RECT Client, Destination, Source; internal nint WindowPosition; }
    [StructLayout(LayoutKind.Sequential)] private struct WindowPosition
    { internal nint Window, InsertAfter; internal int X, Y, Width, Height; internal uint Flags; }
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendFrameMessage(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMinMaxMessage(nint window, int message, nint wParam, ref MinMaxInfo info);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int GetRgnBox(nint region, out NativeMethods.RECT rect);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);
}
