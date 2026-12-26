using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text;
using Organizer.Core;
using Organizer.Windows;

internal static class MenuChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var menu = NativeMethods.CreatePopupMenu();
        try
        {
            NativeMethods.AppendMenu(menu, 0, 1, "Existing system command");
            NativeMethods.AppendMenu(menu, 0, NativeContextMenu.LastShellCommand, "Existing extension command");
            NativeContextMenu.AppendOrganizerEntries(menu, true);
            check(GetMenuItemID(menu, 0) == 1 && GetMenuItemID(menu, 1) == NativeContextMenu.LastShellCommand,
                "appending organizer commands preserves existing Shell command IDs and order");
            var text = new StringBuilder(128); GetMenuString(menu, 1, text, text.Capacity, 0x400);
            check(text.ToString() == "Existing extension command", "appending organizer commands preserves existing Shell labels");
            check(GetMenuItemID(menu, 3) == NativeContextMenu.NewPanelId && GetMenuItemCount(menu) == 5,
                "new partition is a separate item following system commands");
            var tools = GetSubMenu(menu, 4);
            check((GetMenuState(tools, NativeContextMenu.StartupId, 0) & 8) != 0, "startup checkbox matches application state");
            check(NativeContextMenu.Classify(1) == DesktopMenuCommand.SystemCommand
                && NativeContextMenu.Classify(NativeContextMenu.LastShellCommand) == DesktopMenuCommand.SystemCommand
                && NativeContextMenu.Classify(NativeContextMenu.NewPanelId) == DesktopMenuCommand.NewPanel
                && NativeContextMenu.Classify(0) == DesktopMenuCommand.None, "Shell and organizer command ranges cannot collide");
        }
        finally { NativeMethods.DestroyMenu(menu); }
    }

    // Query only: no popup is shown, no command invoked and no input is sent.
    internal static int ReadOnlyDesktopProbe(int samples)
    {
        for (var sample = 0; sample < samples; sample++) QueryDesktopMenu(sample);
        return 0;
    }
    private static void QueryDesktopMenu(int sample)
    {
        object? view = null, menuObject = null; nint menu = 0;
        try
        {
            var watch = Stopwatch.StartNew();
            view = DesktopCatalog.GetDesktopView();
            if (view is not IShellView shellView) throw new IOException("Desktop Shell view unavailable.");
            var iid = typeof(IContextMenu).GUID;
            Marshal.ThrowExceptionForHR(shellView.GetItemObject(0, ref iid, out var pointer));
            try { menuObject = Marshal.GetObjectForIUnknown(pointer); } finally { Marshal.Release(pointer); }
            menu = NativeMethods.CreatePopupMenu();
            var bindMs = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            Marshal.ThrowExceptionForHR(((IContextMenu)menuObject).QueryContextMenu(menu, 0, 1, NativeContextMenu.LastShellCommand, 0));
            var queryMs = watch.Elapsed.TotalMilliseconds;
            var original = GetMenuItemCount(menu);
            var labels = Enumerable.Range(0, original).Select(index =>
            {
                var label = new StringBuilder(256); GetMenuString(menu, (uint)index, label, label.Capacity, 0x400); return label.ToString();
            }).Where(label => label.Length > 0).ToArray();
            NativeContextMenu.AppendOrganizerEntries(menu, false);
            if (GetMenuItemCount(menu) != original + 3) throw new IOException("System menu entry count changed unexpectedly.");
            var options = DesktopViewOptions.Read() ?? throw new IOException("Cannot read native desktop view settings.");
            if (options.IconSize <= 0 || options.Spacing.X <= 0 || options.Spacing.Y <= 0) throw new IOException("Invalid native desktop view settings.");
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { Sample = sample, BindMs = bindMs, QueryMs = queryMs,
                ReadOnly = true, PopupShown = false, SystemItems = original, SystemLabels = labels, WithOrganizerItems = GetMenuItemCount(menu), View = options }));
        }
        finally
        {
            if (menu != 0) NativeMethods.DestroyMenu(menu);
            if (menuObject is not null) Marshal.ReleaseComObject(menuObject);
            if (view is not null && Marshal.IsComObject(view)) Marshal.ReleaseComObject(view);
        }
    }
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] private static extern uint GetMenuItemID(nint menu, int position);
    [DllImport("user32.dll")] private static extern nint GetSubMenu(nint menu, int position);
    [DllImport("user32.dll")] private static extern uint GetMenuState(nint menu, uint id, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMenuStringW", CharSet = CharSet.Unicode)]
    private static extern int GetMenuString(nint menu, uint item, StringBuilder text, int maximum, uint flags);
}
