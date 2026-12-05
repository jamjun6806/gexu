using System.Runtime.InteropServices;
using System.Text;

namespace Organizer.Windows;

internal static class NativeMethods
{
    internal delegate bool EnumWindowProc(nint hwnd, nint parameter);
    [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint FindWindow(string? className, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint FindWindowEx(nint parent, nint after, string? className, string? name);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumWindowProc callback, nint parameter);
    [DllImport("user32.dll")] internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll", SetLastError = true)] internal static extern nint SetParent(nint child, nint parent);
    [DllImport("user32.dll")] internal static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll")] internal static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] internal static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    internal delegate void WinEventProc(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] internal static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventProc callback, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] internal static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out int value, int size);
    [DllImport("dwmapi.dll")] internal static extern int DwmFlush();
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassName(nint hwnd, StringBuilder buffer, int length);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] internal static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] internal static extern bool ScreenToClient(nint hwnd, ref POINT point);
    [DllImport("user32.dll")] internal static extern bool ClientToScreen(nint hwnd, ref POINT point);
    [DllImport("user32.dll")] internal static extern bool GetClientRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] internal static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] internal static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] internal static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out POINT point);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] internal static extern int SHParseDisplayName(string name, nint context, out nint pidl, uint flags, out uint attributes);
    [DllImport("shell32.dll")] internal static extern int SHGetNameFromIDList(nint pidl, uint type, out nint name);
    [DllImport("shell32.dll")] internal static extern int SHGetDesktopFolder([MarshalAs(UnmanagedType.Interface)] out IShellFolder folder);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] internal static extern nint SHGetFileInfo(nint pidl, uint attributes, out SHFILEINFO info, uint size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")] internal static extern nint SHGetFileInfoPath(string path, uint attributes, out SHFILEINFO info, uint size, uint flags);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct SHFILEINFO
    { public nint Icon; public int IconIndex; public uint Attributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName; }
    [DllImport("user32.dll")] internal static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);
    [DllImport("user32.dll")] internal static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] internal static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool AppendMenu(nint menu, uint flags, nuint id, string? label);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint hwnd);

    internal static string ClassName(nint hwnd) { var buffer = new StringBuilder(256); GetClassName(hwnd, buffer, buffer.Capacity); return buffer.ToString(); }
    internal static string PidlName(nint pidl, uint type)
    { Marshal.ThrowExceptionForHR(SHGetNameFromIDList(pidl, type, out var text)); try { return Marshal.PtrToStringUni(text)!; } finally { Marshal.FreeCoTaskMem(text); } }
}

[ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellFolder
{
    [PreserveSig] int ParseDisplayName(nint hwnd, nint context, [MarshalAs(UnmanagedType.LPWStr)] string name, ref uint eaten, out nint pidl, ref uint attrs);
    [PreserveSig] int EnumObjects(nint hwnd, uint flags, out IEnumIDList list);
    [PreserveSig] int BindToObject(nint pidl, nint context, ref Guid iid, out nint obj);
    [PreserveSig] int BindToStorage(nint pidl, nint context, ref Guid iid, out nint obj);
    [PreserveSig] int CompareIDs(nint flags, nint a, nint b);
    [PreserveSig] int CreateViewObject(nint hwnd, ref Guid iid, out nint obj);
    [PreserveSig] int GetAttributesOf(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] nint[] pidls, ref uint attrs);
    [PreserveSig] int GetUIObjectOf(nint hwnd, uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] nint[] pidls, ref Guid iid, nint reserved, out nint obj);
    [PreserveSig] int GetDisplayNameOf(nint pidl, uint flags, nint name);
    [PreserveSig] int SetNameOf(nint hwnd, nint pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out nint newPidl);
}
[ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumIDList { [PreserveSig] int Next(uint count, out nint pidl, out uint fetched); [PreserveSig] int Skip(uint count); void Reset(); void Clone(out IEnumIDList clone); }
[ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFolderView
{
    void GetCurrentViewMode(out uint mode); void SetCurrentViewMode(uint mode); void GetFolder(ref Guid iid, out nint folder);
    void Item(int index, out nint pidl); void ItemCount(uint flags, out int count); void Items(uint flags, ref Guid iid, out nint items);
    void GetSelectionMarkedItem(out int index); void GetFocusedItem(out int index);
    [PreserveSig] int GetItemPosition(nint pidl, out NativeMethods.POINT point);
    void GetSpacing(out NativeMethods.POINT point); void GetDefaultSpacing(out NativeMethods.POINT point);
    [PreserveSig] int GetAutoArrange(); void SelectItem(int index, uint flags);
    void SelectAndPositionItems(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] nint[] pidls,
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] NativeMethods.POINT[] points, uint flags);
}
[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IComServiceProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out nint result); }
[ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellBrowser
{
    void GetWindow(out nint hwnd); void ContextSensitiveHelp(bool enter);
    void InsertMenusSB(nint menu, nint widths); void SetMenuSB(nint menu, nint oleMenu, nint active); void RemoveMenusSB(nint menu);
    void SetStatusTextSB(nint text); void EnableModelessSB(bool enable); void TranslateAcceleratorSB(nint msg, ushort id);
    void BrowseObject(nint pidl, uint flags); void GetViewStateStream(uint mode, out nint stream); void GetControlWindow(uint id, out nint hwnd);
    void SendControlMsg(uint id, uint msg, nint w, nint l, out nint result); void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
}

[ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellView
{
    void GetWindow(out nint window); void ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);
    [PreserveSig] int TranslateAccelerator(nint message);
    void EnableModeless([MarshalAs(UnmanagedType.Bool)] bool enable); void UIActivate(uint state); void Refresh();
    void CreateViewWindow(nint previous, nint settings, nint browser, nint rect, out nint window);
    void DestroyViewWindow(); void GetCurrentInfo(nint settings); void AddPropertySheetPages(uint reserved, nint callback, nint parameter);
    void SaveViewState(); void SelectItem(nint pidl, uint flags);
    [PreserveSig] int GetItemObject(uint item, ref Guid iid, out nint obj);
}
