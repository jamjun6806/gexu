namespace Organizer.Windows;

/// <summary>Keeps a stable block above the desktop without cycling overlapping surfaces.</summary>
internal static class DesktopSurfaceOrder
{
    internal static int Maintain(nint root, IReadOnlyCollection<nint> surfaces, bool reveal)
    {
        // The normal heartbeat only needs to verify an already contiguous group.
        if (surfaces is nint[] windows && windows.Length <= 16 && InOrder(root, windows, reveal)) return 0;
        var live = surfaces.Where(NativeMethods.IsWindow).ToHashSet();
        foreach (var window in live)
            if (reveal && !NativeMethods.IsWindowVisible(window)) NativeMethods.ShowWindow(window, 4);
        var above = NativeMethods.GetWindow(root, 3); var contiguous = 0;
        while (live.Contains(above)) { contiguous++; above = NativeMethods.GetWindow(above, 3); }
        if (contiguous == live.Count) return 0;
        var ordered = new List<nint>();
        NativeMethods.EnumWindows((window, _) => { if (live.Contains(window)) ordered.Add(window); return true; }, 0);
        var changes = 0;
        foreach (var window in ordered)
        {
            if (NativeMethods.GetWindow(window, 3) != above)
            {
                NativeMethods.SetWindowPos(window, above, 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002);
                changes++;
            }
            above = window;
        }
        return changes;
    }

    private static bool InOrder(nint root, ReadOnlySpan<nint> windows, bool reveal)
    {
        var current = root;
        for (var i = 0; i < windows.Length; i++)
        {
            current = NativeMethods.GetWindow(current, 3);
            if (current == 0 || !windows.Contains(current) || (reveal && !NativeMethods.IsWindowVisible(current)))
                return false;
        }
        return true;
    }
    internal static void Promote(nint root, nint window, IReadOnlyCollection<nint> surfaces)
    {
        if (!surfaces.Contains(window)) return;
        Maintain(root, surfaces, false);
        var live = surfaces.ToHashSet(); var above = NativeMethods.GetWindow(root, 3);
        while (live.Contains(above)) above = NativeMethods.GetWindow(above, 3);
        if (NativeMethods.GetWindow(window, 3) != above)
            NativeMethods.SetWindowPos(window, above, 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002);
    }
}
