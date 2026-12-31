using System.Diagnostics;
using System.Runtime.InteropServices;
using Organizer.Core;

namespace Organizer.Windows;

public sealed class ShellActions(StaExecutor executor) : IShellActions
{
    public DesktopMenuCommand ShowDesktopContextMenu(nint owner, int x, int y, bool startupEnabled)
    {
        object? view = null, menuObject = null;
        try
        {
            view = DesktopCatalog.GetDesktopView();
            if (view is not IShellView shellView) throw new IOException("Windows 桌面菜单暂不可用，请重试。");
            var iid = typeof(IContextMenu).GUID;
            Marshal.ThrowExceptionForHR(shellView.GetItemObject(0 /* SVGIO_BACKGROUND */, ref iid, out var pointer));
            try { menuObject = Marshal.GetObjectForIUnknown(pointer); } finally { Marshal.Release(pointer); }
            return NativeContextMenu.Show(menuObject, owner, x, y, startupEnabled);
        }
        finally
        {
            if (menuObject is not null) Marshal.ReleaseComObject(menuObject);
            if (view is not null && Marshal.IsComObject(view)) Marshal.ReleaseComObject(view);
        }
    }
    public void Open(string location) => Process.Start(new ProcessStartInfo(location.StartsWith("::", StringComparison.Ordinal) ? "shell:" + location : location) { UseShellExecute = true });
    public void Reveal(string location)
    {
        var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        info.ArgumentList.Add("/select," + location); Process.Start(info);
    }
    public Task<string> CreateDesktopShortcutAsync(string target) => executor.RunAsync(() =>
    {
        if (!File.Exists(target) && !Directory.Exists(target)) throw new FileNotFoundException("源文件已不存在。", target);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var parent = Path.GetDirectoryName(Path.GetFullPath(target));
        if (string.Equals(parent, desktop, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(parent, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), StringComparison.OrdinalIgnoreCase)) return target;
        var stem = Path.GetFileNameWithoutExtension(target.TrimEnd(Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(stem)) stem = "快捷方式";
        var destination = Path.Combine(desktop, stem + " - 快捷方式.lnk");
        for (var i = 2; File.Exists(destination); i++) destination = Path.Combine(desktop, $"{stem} - 快捷方式 ({i}).lnk");
        CreateShortcut(destination, target, Directory.Exists(target) ? target : Path.GetDirectoryName(target));
        return destination;
    });

    internal static void CreateShortcut(string shortcutPath, string targetPath, string? workingDirectory = null)
    {
        var shellLink = (IShellLinkW)new ShellLink();
        try
        {
            shellLink.SetPath(targetPath);
            if (!string.IsNullOrWhiteSpace(workingDirectory)) shellLink.SetWorkingDirectory(workingDirectory);
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)shellLink).Save(shortcutPath, true);
        }
        finally { Marshal.ReleaseComObject(shellLink); }
    }

    internal static (string TargetPath, string WorkingDirectory) ReadShortcut(string shortcutPath)
    {
        var shellLink = (IShellLinkW)new ShellLink();
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)shellLink).Load(shortcutPath, 0);
            var target = new System.Text.StringBuilder(1024);
            var working = new System.Text.StringBuilder(1024);
            shellLink.GetPath(target, target.Capacity, 0, 0);
            shellLink.GetWorkingDirectory(working, working.Capacity);
            return (target.ToString(), working.ToString());
        }
        finally { Marshal.ReleaseComObject(shellLink); }
    }

    /// <summary>Reads target path, chrome_proxy hint and description without calling Resolve (never blocks or shows dialogs).</summary>
    internal static string? TryReadShortcutHint(string shortcutPath)
    {
        object? com = null;
        try
        {
            com = new ShellLink();
            var shellLink = (IShellLinkW)com;
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)shellLink).Load(shortcutPath, 0);
            var target = new System.Text.StringBuilder(512);
            var args = new System.Text.StringBuilder(512);
            var desc = new System.Text.StringBuilder(512);
            shellLink.GetPath(target, target.Capacity, 0, 4 /* SLGP_RAWPATH */);
            shellLink.GetArguments(args, args.Capacity);
            shellLink.GetDescription(desc, desc.Capacity);

            var parts = new List<string>(3);
            var targetPath = target.ToString().Trim();
            if (targetPath.Length > 0)
            {
                var leaf = Path.GetFileName(targetPath);
                var parent = Path.GetFileName(Path.GetDirectoryName(targetPath) ?? "");
                if (!string.IsNullOrWhiteSpace(parent)) parts.Add(parent);
                if (!string.IsNullOrWhiteSpace(leaf)) parts.Add(leaf);
            }
            var argsText = args.ToString();
            if (argsText.Contains("chrome_proxy", StringComparison.OrdinalIgnoreCase))
                parts.Add("chrome_proxy.exe");
            var descText = desc.ToString().Trim();
            if (descText.Length > 0)
                parts.Add(descText.Length > 160 ? descText[..160] : descText);
            return parts.Count == 0 ? null : string.Join(' ', parts);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            if (com is not null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int maxPath, nint findData, uint flags);
        void GetIDList(out nint pidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int maxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int maxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int maxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out ushort hotkey);
        void SetHotkey(ushort hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder iconPath, int maxPath, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pathRel, uint reserved);
        void Resolve(nint hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    public Task<OperationResult> ExecuteAsync(FileRequest request, nint owner) => executor.RunAsync(() =>
    {
        IFileOperation? operation = null;
        var acquired = new List<object>();
        try
        {
            operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("3AD05575-8857-4850-9277-11B85BDB8E09"))!)!;
            operation.SetOwnerWindow(owner);
            operation.SetOperationFlags(0x40 | 0x200 | 0x4000 | 0x80000 | 0x20000000);
            IShellItem? destination = null;
            if (request.Destination is not null) { destination = Item(request.Destination); acquired.Add(destination); }
            foreach (var source in request.Sources)
            {
                if (!File.Exists(source) && !Directory.Exists(source)) throw new FileNotFoundException("文件不存在。", source);
                var item = Item(source); acquired.Add(item);
                switch (request.Action)
                {
                    case FileAction.Copy: operation.CopyItem(item, destination ?? throw new ArgumentException("缺少目标目录。"), null, 0); break;
                    case FileAction.Move: operation.MoveItem(item, destination ?? throw new ArgumentException("缺少目标目录。"), null, 0); break;
                    case FileAction.Rename: operation.RenameItem(item, ValidLeaf(request.Name), 0); break;
                    case FileAction.Delete: operation.DeleteItem(item, 0); break;
                    default: throw new ArgumentException("不支持的文件操作。");
                }
            }
            if (request.Action == FileAction.NewFolder) operation.NewItem(destination ?? throw new ArgumentException("缺少目标目录。"), 0x10, ValidLeaf(request.Name), null, 0);
            operation.PerformOperations(); operation.GetAnyOperationsAborted(out var aborted);
            return new OperationResult(!aborted, aborted);
        }
        catch (Exception e) when (e is COMException or IOException or ArgumentException or UnauthorizedAccessException)
        { return new OperationResult(false, false, e.Message); }
        finally { foreach (var obj in acquired) Marshal.ReleaseComObject(obj); if (operation is not null) Marshal.ReleaseComObject(operation); }
    });

    // Classic Shell menu, including installed extensions. Must be called on the UI's STA.
    public bool ShowContextMenu(IReadOnlyList<string> locations, nint owner, int x, int y)
        => ShowContextMenu(locations, owner, x, y, out _);

    public bool ShowContextMenu(IReadOnlyList<string> locations, nint owner, int x, int y, out bool commandChosen)
    {
        commandChosen = false;
        using var binding = ItemMenuBinding.Create(locations, owner);
        if (binding is null) return false;
        var context = binding.Context;
        var recycle = locations.Count == 1 && IconProvider.IsRecycleBin(locations[0]);
        uint? repairedCommand = null;
        void RepairRecycleMenu()
        {
            var repaired = EnableRecycleBinEmpty(binding.Menu, recycle, RecycleBinCount, id => CommandVerb(context, id));
            if (repaired.HasValue) repairedCommand = repaired;
        }
        if (recycle) RepairRecycleMenu();
        var bridge = new MenuMessageWindow(owner, binding.MenuObject, binding.Menu, recycle ? RepairRecycleMenu : null);
        uint command;
        try { NativeMethods.SetForegroundWindow(owner); command = NativeMethods.TrackPopupMenuEx(binding.Menu, 0x100 | 0x2, x, y, owner, 0); }
        finally { bridge.ReleaseHandle(); }
        if (command != 0)
        {
            commandChosen = true;
            if (command == repairedCommand)
            {
                // Use Windows' confirmation and progress UI. The Shell menu's
                // disabled verb may otherwise refuse an otherwise valid request.
                var result = SHEmptyRecycleBin(0, null, 0);
                if (result != unchecked((int)0x800704C7)) Marshal.ThrowExceptionForHR(result);
            }
            else
            {
                var invoke = new CommandInfo { Size = Marshal.SizeOf<CommandInfo>(), Owner = owner, Verb = (nint)(command - 1), Show = 1 };
                Marshal.ThrowExceptionForHR(context.InvokeCommand(ref invoke));
            }
        }
        NativeMethods.PostMessage(owner, 0, 0, 0);
        return true;
    }
    // Read-only probe: construct and query the Shell menu without displaying or invoking it.
    internal static int ProbeItemMenu(IReadOnlyList<string> locations)
    { using var binding = ItemMenuBinding.Create(locations, 0); return binding is null ? -1 : GetMenuItemCount(binding.Menu); }
    internal static (long? Count, uint? Repaired) ProbeRecycleMenuRepair()
    {
        using var binding = ItemMenuBinding.Create([IconProvider.RecycleBinLocation], 0) ?? throw new IOException("回收站菜单不可用。");
        if (binding.MenuObject is IContextMenu3 menu3) menu3.HandleMenuMsg2(0x117, binding.Menu, 0, out _);
        else if (binding.MenuObject is IContextMenu2 menu2) menu2.HandleMenuMsg(0x117, binding.Menu, 0);
        var count = RecycleBinCount();
        return (count, EnableRecycleBinEmpty(binding.Menu, true, () => count, id => CommandVerb(binding.Context, id)));
    }

    internal static uint? EnableRecycleBinEmpty(nint menu, bool recycle, Func<long?> count, Func<uint, string?> verb)
    {
        if (!recycle) return null;
        var itemCount = GetMenuItemCount(menu);
        for (uint i = 0; i < itemCount; i++)
        {
            var id = GetMenuItemID(menu, (int)i);
            if (id is 0 or uint.MaxValue || (GetMenuState(menu, i, 0x400) & 3) == 0) continue;
            if (!string.Equals(verb(id - 1), "empty", StringComparison.OrdinalIgnoreCase)) continue;
            if (count() is not > 0) return null;
            return EnableMenuItem(menu, i, 0x400) == uint.MaxValue ? null : id;
        }
        return null;
    }
    private static string? CommandVerb(IContextMenu context, uint id)
    {
        var buffer = Marshal.AllocCoTaskMem(512);
        try { Marshal.WriteInt16(buffer, 0); return context.GetCommandString(id, 4, 0, buffer, 256) < 0 ? null : Marshal.PtrToStringUni(buffer); }
        finally { Marshal.FreeCoTaskMem(buffer); }
    }
    private static long? RecycleBinCount()
    {
        var info = new RecycleBinInfo { Size = Marshal.SizeOf<RecycleBinInfo>() };
        return SHQueryRecycleBin(null, ref info) >= 0 ? info.Items : null;
    }

    private sealed class ItemMenuBinding : IDisposable
    {
        private readonly List<nint> _absolute = [];
        private nint _parentPidl;
        private IShellFolder? _parent;
        private object? _menuObject;
        internal object MenuObject => _menuObject!;
        internal IContextMenu Context => (IContextMenu)_menuObject!;
        internal nint Menu { get; private set; }
        internal static ItemMenuBinding? Create(IReadOnlyList<string> locations, nint owner)
        {
            if (locations.Count is < 1 or > 4096) throw new ArgumentException("请选择有效的桌面项目。", nameof(locations));
            var binding = new ItemMenuBinding();
            try
            {
                var children = new nint[locations.Count];
                for (var index = 0; index < children.Length; index++)
                {
                    Marshal.ThrowExceptionForHR(NativeMethods.SHParseDisplayName(locations[index], 0, out var absolute, 0, out _));
                    binding._absolute.Add(absolute);
                    if (children.Length == 1) break;
                    var parentPidl = ILClone(absolute);
                    if (parentPidl == 0) throw new OutOfMemoryException();
                    if (!ILRemoveLastID(parentPidl)) { ILFree(parentPidl); throw new IOException("无法确定项目的系统菜单位置。"); }
                    if (binding._parentPidl == 0) binding._parentPidl = parentPidl;
                    else
                    {
                        var same = ILIsEqual(binding._parentPidl, parentPidl); ILFree(parentPidl);
                        if (!same) { binding.Dispose(); return null; }
                    }
                    if (index == 0) continue;
                    children[index] = ILFindLastID(absolute);
                    if (children[index] == 0) throw new IOException("无法解析系统菜单项目。");
                }
                var folderId = typeof(IShellFolder).GUID;
                Marshal.ThrowExceptionForHR(SHBindToParent(binding._absolute[0], ref folderId, out binding._parent, out children[0]));
                if (children[0] == 0 || Marshal.ReadInt16(children[0]) == 0) throw new IOException("无法解析系统菜单项目。");
                var menuId = typeof(IContextMenu).GUID;
                Marshal.ThrowExceptionForHR(binding._parent.GetUIObjectOf(owner, (uint)children.Length, children, ref menuId, 0, out var pointer));
                try { binding._menuObject = Marshal.GetObjectForIUnknown(pointer); } finally { Marshal.Release(pointer); }
                binding.Menu = NativeMethods.CreatePopupMenu();
                if (binding.Menu == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                Marshal.ThrowExceptionForHR(binding.Context.QueryContextMenu(binding.Menu, 0, 1, 0x7FFF, 0));
                return binding;
            }
            catch { binding.Dispose(); throw; }
        }
        public void Dispose()
        {
            if (Menu != 0) { NativeMethods.DestroyMenu(Menu); Menu = 0; }
            if (_menuObject is not null) { Marshal.ReleaseComObject(_menuObject); _menuObject = null; }
            if (_parent is not null) { Marshal.ReleaseComObject(_parent); _parent = null; }
            if (_parentPidl != 0) { ILFree(_parentPidl); _parentPidl = 0; }
            foreach (var pidl in _absolute) Marshal.FreeCoTaskMem(pidl);
            _absolute.Clear();
        }
    }

    private static string ValidLeaf(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or ".." || name.EndsWith(' ') || name.EndsWith('.')) throw new ArgumentException("文件名无效。");
        return name;
    }
    private static IShellItem Item(string path)
    { var iid = typeof(IShellItem).GUID; Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, 0, ref iid, out var item)); return item; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, nint context, ref Guid iid, out IShellItem item);
    [DllImport("shell32.dll")] private static extern int SHBindToParent(nint pidl, ref Guid iid, out IShellFolder parent, out nint child);
    [DllImport("shell32.dll")] private static extern nint ILClone(nint pidl);
    [DllImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ILRemoveLastID(nint pidl);
    [DllImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ILIsEqual(nint first, nint second);
    [DllImport("shell32.dll")] private static extern nint ILFindLastID(nint pidl);
    [DllImport("shell32.dll")] private static extern void ILFree(nint pidl);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] private static extern uint GetMenuItemID(nint menu, int position);
    [DllImport("user32.dll")] private static extern uint GetMenuState(nint menu, uint position, uint flags);
    [DllImport("user32.dll")] private static extern uint EnableMenuItem(nint menu, uint item, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct RecycleBinInfo { internal int Size; internal long Bytes, Items; }
    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref RecycleBinInfo info);
    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(nint owner, string? root, uint flags);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)] internal struct CommandInfo
    { public int Size; public uint Mask; public nint Owner, Verb, Parameters, Directory; public int Show, HotKey; public nint Icon; }

    private sealed class MenuMessageWindow : System.Windows.Forms.NativeWindow
    {
        private readonly object _menu;
        private readonly nint _rootMenu;
        private readonly Action? _initialize;
        internal MenuMessageWindow(nint owner, object menu, nint rootMenu, Action? initialize)
        {
            _menu = menu;
            _rootMenu = rootMenu;
            _initialize = initialize;
            AssignHandle(owner);
        }
        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg is 0x0117 or 0x002B or 0x002C or 0x0120)
            {
                var rootPopup = m.Msg == 0x0117 && m.WParam == _rootMenu;
                if (_menu is IContextMenu3 menu3 && menu3.HandleMenuMsg2((uint)m.Msg, m.WParam, m.LParam, out var result) >= 0) { if (rootPopup) _initialize?.Invoke(); m.Result = result; return; }
                if (_menu is IContextMenu2 menu2 && menu2.HandleMenuMsg((uint)m.Msg, m.WParam, m.LParam) >= 0) { if (rootPopup) _initialize?.Invoke(); return; }
            }
            base.WndProc(ref m);
        }
    }
}

[ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] internal interface IShellItem { }
[ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperation
{
    void Advise(nint sink, out uint cookie); void Unadvise(uint cookie); void SetOperationFlags(uint flags);
    void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message); void SetProgressDialog(nint dialog); void SetProperties(nint properties); void SetOwnerWindow(nint owner);
    void ApplyPropertiesToItem(IShellItem item); void ApplyPropertiesToItems(nint items);
    void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink); void RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string name);
    void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink); void MoveItems(nint items, IShellItem destination);
    void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink); void CopyItems(nint items, IShellItem destination);
    void DeleteItem(IShellItem item, nint sink); void DeleteItems(nint items);
    void NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, nint sink);
    void PerformOperations(); void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
}
[ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu
{
    [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
    [PreserveSig] int InvokeCommand(ref ShellActions.CommandInfo info);
    [PreserveSig] int GetCommandString(nuint id, uint type, nint reserved, nint name, uint max);
}
[ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu2 : IContextMenu
{
    [PreserveSig] new int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
    [PreserveSig] new int InvokeCommand(ref ShellActions.CommandInfo info);
    [PreserveSig] new int GetCommandString(nuint id, uint type, nint reserved, nint name, uint max);
    [PreserveSig] int HandleMenuMsg(uint message, nint wParam, nint lParam);
}
[ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu3 : IContextMenu2
{
    [PreserveSig] new int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
    [PreserveSig] new int InvokeCommand(ref ShellActions.CommandInfo info);
    [PreserveSig] new int GetCommandString(nuint id, uint type, nint reserved, nint name, uint max);
    [PreserveSig] new int HandleMenuMsg(uint message, nint wParam, nint lParam);
    [PreserveSig] int HandleMenuMsg2(uint message, nint wParam, nint lParam, out nint result);
}
