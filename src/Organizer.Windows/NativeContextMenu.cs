using System.ComponentModel;
using System.Runtime.InteropServices;
using Organizer.Core;

namespace Organizer.Windows;

internal static class NativeContextMenu
{
    internal const uint FirstShellCommand = 1, LastShellCommand = 0x7FFF;
    internal const uint NewPanelId = 0x8001, StartupId = 0x8002, ExitId = 0x8003;

    internal static DesktopMenuCommand Show(object menuObject, nint owner, int x, int y, bool startupEnabled)
    {
        var context = (IContextMenu)menuObject;
        var menu = NativeMethods.CreatePopupMenu();
        if (menu == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var extended = (System.Windows.Forms.Control.ModifierKeys & System.Windows.Forms.Keys.Shift) != 0;
            Marshal.ThrowExceptionForHR(context.QueryContextMenu(menu, 0, FirstShellCommand, LastShellCommand, extended ? 0x100U : 0));
            AppendOrganizerEntries(menu, startupEnabled);
            var bridge = new MessageBridge(owner, menuObject);
            uint command;
            try { NativeMethods.SetForegroundWindow(owner); command = NativeMethods.TrackPopupMenuEx(menu, 0x100 | 0x2, x, y, owner, 0); }
            finally { bridge.ReleaseHandle(); }
            NativeMethods.PostMessage(owner, 0, 0, 0);
            var selection = Classify(command);
            if (selection != DesktopMenuCommand.SystemCommand) return selection;
            // Pass the invocation point to Shell verbs such as New and Paste.
            var invoke = new CommandInfoEx
            {
                Size = Marshal.SizeOf<CommandInfoEx>(), Mask = 0x4000 | 0x20000000,
                Owner = owner, Verb = (nint)(command - FirstShellCommand), VerbW = (nint)(command - FirstShellCommand),
                Show = 1, Point = new() { X = x, Y = y }
            };
            Marshal.ThrowExceptionForHR(((IContextMenuExtendedInvoke)menuObject).InvokeCommand(ref invoke));
            return selection;
        }
        finally { NativeMethods.DestroyMenu(menu); }
    }

    internal static void AppendOrganizerEntries(nint menu, bool startupEnabled)
    {
        Append(menu, 0x800, 0, null);
        Append(menu, 0, NewPanelId, "新建分区");
        var tools = NativeMethods.CreatePopupMenu();
        if (tools == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            Append(tools, startupEnabled ? 8U : 0, StartupId, "开机启动");
            Append(tools, 0, ExitId, "退出桌面整理（恢复系统图标）");
            Append(menu, 0x10, (nuint)tools, "桌面整理工具");
        }
        catch { NativeMethods.DestroyMenu(tools); throw; }
    }
    private static void Append(nint menu, uint flags, nuint id, string? label)
    { if (!NativeMethods.AppendMenu(menu, flags, id, label)) throw new Win32Exception(Marshal.GetLastPInvokeError()); }
    internal static DesktopMenuCommand Classify(uint command) => command switch
    {
        0 => DesktopMenuCommand.None,
        NewPanelId => DesktopMenuCommand.NewPanel,
        StartupId => DesktopMenuCommand.ToggleStartup,
        ExitId => DesktopMenuCommand.Exit,
        >= FirstShellCommand and <= LastShellCommand => DesktopMenuCommand.SystemCommand,
        _ => DesktopMenuCommand.None
    };

    private sealed class MessageBridge : System.Windows.Forms.NativeWindow
    {
        private readonly object _menu;
        internal MessageBridge(nint owner, object menu) { _menu = menu; AssignHandle(owner); }
        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg is 0x0117 or 0x002B or 0x002C or 0x0120)
            {
                if (_menu is IContextMenu3 menu3 && menu3.HandleMenuMsg2((uint)m.Msg, m.WParam, m.LParam, out var result) >= 0) { m.Result = result; return; }
                if (_menu is IContextMenu2 menu2 && menu2.HandleMenuMsg((uint)m.Msg, m.WParam, m.LParam) >= 0) return;
            }
            base.WndProc(ref m);
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct CommandInfoEx
    {
        internal int Size; internal uint Mask; internal nint Owner, Verb, Parameters, Directory;
        internal int Show; internal uint HotKey; internal nint Icon, Title, VerbW, ParametersW, DirectoryW, TitleW;
        internal NativeMethods.POINT Point;
    }
    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenuExtendedInvoke
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref CommandInfoEx info);
        [PreserveSig] int GetCommandString(nuint id, uint type, nint reserved, nint name, uint max);
    }
}
