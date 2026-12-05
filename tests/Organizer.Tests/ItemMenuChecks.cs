using Organizer.Windows;
using System.Runtime.InteropServices;

internal static class ItemMenuChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var menu = NativeMethods.CreatePopupMenu();
        try
        {
            NativeMethods.AppendMenu(menu, 0x3, 9, "Empty");
            string? Verb(uint id) => id == 8 ? "empty" : null;
            check(ShellActions.EnableRecycleBinEmpty(menu, false, () => 1, Verb) is null && (GetMenuState(menu, 0, 0x400) & 3) != 0,
                "non-recycle menus never enable the empty command");
            check(ShellActions.EnableRecycleBinEmpty(menu, true, () => 0, Verb) is null
                && ShellActions.EnableRecycleBinEmpty(menu, true, () => null, Verb) is null
                && (GetMenuState(menu, 0, 0x400) & 3) != 0, "empty or unreadable recycle bins remain disabled");
            check(ShellActions.EnableRecycleBinEmpty(menu, true, () => 1, Verb) == 9 && (GetMenuState(menu, 0, 0x400) & 3) == 0,
                "nonempty recycle bin enables the disabled Shell empty verb without invoking it");
            check(ShellActions.EnableRecycleBinEmpty(menu, true, () => 1, Verb) is null,
                "already enabled Shell verbs retain their original dispatch");
        }
        finally { NativeMethods.DestroyMenu(menu); }
        var root = Path.Combine(Path.GetTempPath(), "gexu-item-menu-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var first = Path.Combine(root, "first.txt"); var second = Path.Combine(root, "second.txt");
            var folder = Path.Combine(root, "folder"); var shortcut = Path.Combine(root, "example.url");
            var link = Path.Combine(root, "example.lnk");
            File.WriteAllText(first, "original first"); File.WriteAllText(second, "original second");
            File.WriteAllText(shortcut, "[InternetShortcut]\r\nURL=https://example.com/\r\n"); Directory.CreateDirectory(folder);
            object? shell = null, linkObject = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
                linkObject = ((dynamic)shell!).CreateShortcut(link);
                ((dynamic)linkObject).TargetPath = first; ((dynamic)linkObject).Save();
            }
            finally
            {
                if (linkObject is not null) System.Runtime.InteropServices.Marshal.ReleaseComObject(linkObject);
                if (shell is not null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            }
            CheckMenu([first], "a real document exposes its Windows Shell context menu without displaying it");
            CheckMenu([folder], "a real folder exposes its Windows Shell context menu without displaying it");
            CheckMenu([shortcut], "a shortcut exposes its Windows Shell context menu without displaying it");
            CheckMenu([link], "a Windows shortcut exposes its system context menu");
            CheckMenu([first, second], "two files from the same Shell parent expose one batch system menu");
            CheckMenu(["::{645FF040-5081-101B-9F08-00AA002F954E}"], "Recycle Bin exposes its system context menu");
            CheckMenu(["::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"], "This PC exposes its system context menu");
            CheckMenu(["::{2CC5CA98-6485-489A-920E-B3E88A6CCCE3}"], "Spotlight exposes its system context menu");
            var other = Path.Combine(folder, "other.txt"); File.WriteAllText(other, "other");
            check(ShellActions.ProbeItemMenu([first, other]) == -1,
                "objects from different Shell parents are rejected before showing a misleading batch menu");
            check(File.ReadAllText(first) == "original first" && File.ReadAllText(second) == "original second"
                && File.ReadAllText(other) == "other", "read-only Shell menu queries preserve all fixture file contents");
            void CheckMenu(string[] locations, string name) => check(ShellActions.ProbeItemMenu(locations) > 0, name);
        }
        finally { Directory.Delete(root, true); }
    }
    [DllImport("user32.dll")] private static extern uint GetMenuState(nint menu, uint item, uint flags);
}
