using Organizer.Windows;
using System.Runtime.InteropServices;

internal static class ItemMenuChecks
{
    internal static void Run(Action<bool, string> check)
    {
        CheckDesktopBackgroundRegistration(check);
        var menu = NativeMethods.CreatePopupMenu();
        try
        {
            NativeMethods.AppendMenu(menu, 0, 10, "Open");
            NativeMethods.AppendMenu(menu, 0x3, 9, "Empty");
            var verbQueries = new List<uint>();
            var countQueries = 0;
            string? Verb(uint id) { verbQueries.Add(id); return id == 8 ? "empty" : null; }
            long? Count() { countQueries++; return 1; }
            check(ShellActions.EnableRecycleBinEmpty(menu, false, Count, Verb) is null && (GetMenuState(menu, 9, 0) & 3) != 0
                && verbQueries.Count == 0 && countQueries == 0,
                "non-recycle menus never enable the empty command");
            check(ShellActions.EnableRecycleBinEmpty(menu, true, () => 0, Verb) is null
                && ShellActions.EnableRecycleBinEmpty(menu, true, () => null, Verb) is null
                && (GetMenuState(menu, 9, 0) & 3) != 0, "empty or unreadable recycle bins remain disabled");
            verbQueries.Clear();
            check(ShellActions.EnableRecycleBinEmpty(menu, true, Count, Verb) == 9 && (GetMenuState(menu, 9, 0) & 3) == 0
                && verbQueries.SequenceEqual([8U]) && countQueries == 1,
                "nonempty recycle bin enables the disabled Shell empty verb without invoking it");
            verbQueries.Clear();
            check(ShellActions.EnableRecycleBinEmpty(menu, true, Count, Verb) is null
                && verbQueries.Count == 0 && countQueries == 1,
                "already enabled Shell verbs retain their original dispatch without another verb or count query");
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
            ShellActions.CreateShortcut(link, first);
            var cnDir = Path.Combine(root, "中文目录");
            Directory.CreateDirectory(cnDir);
            var cnFile = Path.Combine(cnDir, "格序测试文件.txt");
            var cnLink = Path.Combine(cnDir, "中文快捷方式.lnk");
            var cnFolderLink = Path.Combine(cnDir, "中文目录快捷方式.lnk");
            File.WriteAllText(cnFile, "unicode shortcut");
            ShellActions.CreateShortcut(cnLink, cnFile, cnDir);
            ShellActions.CreateShortcut(cnFolderLink, cnDir, cnDir);
            var readBack = ShellActions.ReadShortcut(cnLink);
            var folderReadBack = ShellActions.ReadShortcut(cnFolderLink);
            check(File.Exists(cnLink) && File.Exists(cnFolderLink)
                && string.Equals(readBack.TargetPath, cnFile, StringComparison.OrdinalIgnoreCase)
                && string.Equals(readBack.WorkingDirectory, cnDir, StringComparison.OrdinalIgnoreCase)
                && string.Equals(folderReadBack.TargetPath, cnDir, StringComparison.OrdinalIgnoreCase)
                && File.ReadAllText(cnFile) == "unicode shortcut",
                "Unicode shortcut creation and readback preserve Chinese file and directory paths without changing source content");
            CheckMenu([cnLink], "a Chinese-path Windows shortcut exposes its system context menu");
            CheckMenu([first], "a real document exposes its Windows Shell context menu without displaying it");
            CheckMenu([folder], "a real folder exposes its Windows Shell context menu without displaying it");
            CheckMenu([shortcut], "a shortcut exposes its Windows Shell context menu without displaying it");
            CheckMenu([link], "a Windows shortcut exposes its system context menu");
            CheckMenu([first, second], "two files from the same Shell parent expose one batch system menu");
            CheckMenu(["::{645FF040-5081-101B-9F08-00AA002F954E}"], "Recycle Bin exposes its system context menu");
            CheckMenu(["::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"], "This PC exposes its system context menu");
            using (var spotlightKey = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"CLSID\{2CC5CA98-6485-489A-920E-B3E88A6CCCE3}"))
            {
                if (spotlightKey is not null)
                    CheckMenu(["::{2CC5CA98-6485-489A-920E-B3E88A6CCCE3}"], "Spotlight exposes its system context menu");
            }
            var other = Path.Combine(folder, "other.txt"); File.WriteAllText(other, "other");
            check(ShellActions.ProbeItemMenu([first, other]) == -1,
                "objects from different Shell parents are rejected before showing a misleading batch menu");
            check(File.ReadAllText(first) == "original first" && File.ReadAllText(second) == "original second"
                && File.ReadAllText(other) == "other", "read-only Shell menu queries preserve all fixture file contents");
            void CheckMenu(string[] locations, string name) => check(ShellActions.ProbeItemMenu(locations) > 0, name);
        }
        finally { Directory.Delete(root, true); }
    }

    private static void CheckDesktopBackgroundRegistration(Action<bool, string> check)
    {
        const string executable = @"D:\Apps\格序 & 文件\Organizer.exe";
        foreach (var folder in new[] { @"D:\我的桌面\分组\", @"\\server\配置共享\", @"D:\我的桌面\分组" })
        {
            var command = DesktopBackgroundMenu.BuildCommand(executable, folder);
            var argv = CommandLineToArgvW(command, out var count);
            if (argv == 0) throw new InvalidOperationException("Could not parse the static Shell command.");
            try
            {
                var args = Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)));
                check(args.SequenceEqual([executable, "--new-panel", "--data-dir", folder]),
                    "the static desktop menu preserves the executable and workspace path as separate arguments");
            }
            finally { LocalFree(argv); }
        }
        check(DesktopBackgroundMenu.BuildCommand(@"D:\分区%1\Organizer.exe", @"D:\配置%L")
            == "\"D:\\分区%%1\\Organizer.exe\" --new-panel --data-dir \"D:\\配置%%L\"",
            "the static verb template escapes literal percent signs before Shell placeholder expansion");

        const string legacyClsid = "{47E7B601-0123-4567-89AB-CDEF01234567}";
        check(DesktopBackgroundMenu.IsLegacyHandler("Gexu.Native", legacyClsid)
            && DesktopBackgroundMenu.IsLegacyHandler("gexu.native.AABBCCDDEEFF0011", legacyClsid),
            "migration recognizes the unversioned and versioned Gexu menu registrations");
        check(!DesktopBackgroundMenu.IsLegacyHandler("Another.Native", legacyClsid)
            && !DesktopBackgroundMenu.IsLegacyHandler("Gexu.NativeOther", legacyClsid)
            && !DesktopBackgroundMenu.IsLegacyHandler("Gexu.Native.AABBCCDDEEFF0011", "{01234567-89AB-CDEF-0123-456789ABCDEF}")
            && !DesktopBackgroundMenu.IsLegacyHandler("Gexu.Native", "{47E7B601-bad}"),
            "migration leaves other handlers and unrecognized class IDs alone");
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern nint CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    [DllImport("user32.dll")] private static extern uint GetMenuState(nint menu, uint item, uint flags);
}
