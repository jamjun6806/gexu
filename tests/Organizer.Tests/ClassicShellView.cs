using System.Runtime.InteropServices;
using Organizer.Windows;

internal sealed class ClassicShellView : IDisposable
{
    internal object View { get; }
    private readonly HostBrowser _host;
    internal ClassicShellView(nint parent, string path)
    {
        Marshal.ThrowExceptionForHR(NativeMethods.SHGetDesktopFolder(out var desktop));
        IShellFolder? folder = null; nint pidl = 0, folderPointer = 0, viewPointer = 0, browserPointer = 0;
        var settings = Marshal.AllocCoTaskMem(8); var rect = Marshal.AllocCoTaskMem(16);
        try
        {
            Marshal.ThrowExceptionForHR(NativeMethods.SHParseDisplayName(path, 0, out pidl, 0, out _));
            var folderId = typeof(IShellFolder).GUID;
            Marshal.ThrowExceptionForHR(desktop.BindToObject(pidl, 0, ref folderId, out folderPointer));
            folder = (IShellFolder)Marshal.GetObjectForIUnknown(folderPointer);
            var viewId = typeof(IShellView).GUID;
            Marshal.ThrowExceptionForHR(folder.CreateViewObject(parent, ref viewId, out viewPointer));
            View = Marshal.GetObjectForIUnknown(viewPointer); _host = new HostBrowser(parent, View);
            browserPointer = Marshal.GetComInterfaceForObject(_host, typeof(IHostBrowser));
            Marshal.WriteInt32(settings, 0, 1); Marshal.WriteInt32(settings, 4, 0x20 /* FWF_DESKTOP */ | 0x10000000);
            Marshal.StructureToPtr(new NativeMethods.RECT { Right = 780, Bottom = 540 }, rect, false);
            ((IShellView)View).CreateViewWindow(0, settings, browserPointer, rect, out _);
            ((IShellView)View).UIActivate(1);
        }
        finally
        {
            Marshal.FreeCoTaskMem(settings); Marshal.FreeCoTaskMem(rect);
            foreach (var pointer in new[] { pidl }) if (pointer != 0) Marshal.FreeCoTaskMem(pointer);
            foreach (var pointer in new[] { folderPointer, viewPointer, browserPointer }) if (pointer != 0) Marshal.Release(pointer);
            if (folder is not null) Marshal.ReleaseComObject(folder); Marshal.ReleaseComObject(desktop);
        }
    }
    public void Dispose() { ((IShellView)View).UIActivate(0); ((IShellView)View).DestroyViewWindow(); Marshal.ReleaseComObject(View); GC.KeepAlive(_host); }
}

[ComVisible(true), Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IHostBrowser
{
    [PreserveSig] int GetWindow(out nint window); [PreserveSig] int ContextSensitiveHelp(int enter);
    [PreserveSig] int InsertMenusSB(nint menu, nint widths); [PreserveSig] int SetMenuSB(nint menu, nint oleMenu, nint active);
    [PreserveSig] int RemoveMenusSB(nint menu); [PreserveSig] int SetStatusTextSB(nint text); [PreserveSig] int EnableModelessSB(int enable);
    [PreserveSig] int TranslateAcceleratorSB(nint message, ushort id); [PreserveSig] int BrowseObject(nint pidl, uint flags);
    [PreserveSig] int GetViewStateStream(uint mode, out nint stream); [PreserveSig] int GetControlWindow(uint id, out nint window);
    [PreserveSig] int SendControlMsg(uint id, uint message, nint w, nint l, out nint result);
    [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out object view);
    [PreserveSig] int OnViewWindowActive(nint view); [PreserveSig] int SetToolbarItems(nint buttons, uint count, uint flags);
}
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class HostBrowser(nint window, object view) : IHostBrowser
{
    private const int NotImplemented = unchecked((int)0x80004001);
    public int GetWindow(out nint result) { result = window; return 0; }
    public int ContextSensitiveHelp(int enter) => NotImplemented;
    public int InsertMenusSB(nint menu, nint widths) => NotImplemented;
    public int SetMenuSB(nint menu, nint oleMenu, nint active) => 0;
    public int RemoveMenusSB(nint menu) => 0;
    public int SetStatusTextSB(nint text) => 0;
    public int EnableModelessSB(int enable) => 0;
    public int TranslateAcceleratorSB(nint message, ushort id) => 1;
    public int BrowseObject(nint pidl, uint flags) => NotImplemented;
    public int GetViewStateStream(uint mode, out nint stream) { stream = 0; return NotImplemented; }
    public int GetControlWindow(uint id, out nint result) { result = 0; return NotImplemented; }
    public int SendControlMsg(uint id, uint message, nint w, nint l, out nint result) { result = 0; return NotImplemented; }
    public int QueryActiveShellView(out object result) { result = view; return 0; }
    public int OnViewWindowActive(nint active) => 0;
    public int SetToolbarItems(nint buttons, uint count, uint flags) => NotImplemented;
}
