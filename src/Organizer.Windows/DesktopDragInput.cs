using System.Runtime.InteropServices;
using Organizer.Core;

namespace Organizer.Windows;

/// <summary>Read-only physical input used while an external OLE drag owns capture.</summary>
public readonly record struct DesktopDragInput(bool ButtonDown, bool Cancelled, PointD? Position)
{
    public static DesktopDragInput Read() => new(
        Down(1) || Down(2) || Down(4), Down(0x1B), WindowPlacement.Cursor());
    private static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
