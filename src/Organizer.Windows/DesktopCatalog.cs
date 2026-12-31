using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using Organizer.Core;

namespace Organizer.Windows;

public sealed class DesktopCatalog(StaExecutor executor, NativeShellItems? projection = null) : IDesktopCatalog
{
    private const int MaxShortcutHintCache = 512;
    private static readonly string UserProfilePath = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd(Path.DirectorySeparatorChar);
    private readonly Dictionary<string, (long LastWriteTicks, string? Hint)> _shortcutHints = new(StringComparer.Ordinal);
    private readonly Queue<string> _shortcutHintOrder = new();

    public Task<IReadOnlyList<DesktopItem>> ReadAsync(CancellationToken cancellationToken = default)
        => CatalogSnapshotRetry.ReadAsync(() => executor.RunAsync(() => ReadSnapshot(cancellationToken)), cancellationToken);
    private IReadOnlyList<DesktopItem> ReadSnapshot(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Marshal.ThrowExceptionForHR(NativeMethods.SHGetDesktopFolder(out var folder));
        var items = new Dictionary<string, DesktopItem>();
        IEnumIDList? list = null;
        object? view = null;
        try
        {
            view = GetDesktopView();
            // Resolve the Explorer window once, not once for every desktop item.
            var native = view is IFolderView ? DesktopHost.FindDesktop() : null;
            if (view is not IFolderView) Marshal.ThrowExceptionForHR(folder.EnumObjects(0, 0x20 | 0x40, out list));
            projection?.BeginSnapshot();
            foreach (var pidl in Enumerate(view as IFolderView, list))
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var item = Describe(folder, view as IFolderView, native, pidl, out var point);
                    items[item.Id] = item; projection?.Capture(item, pidl, point, true);
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
            // Removed view objects remain files at their original locations. Read
            // only assigned objects back from the Shell data source, not by display name.
            if (projection?.Groups.Count > 0 && view is IFolderView)
            {
                Marshal.ThrowExceptionForHR(folder.EnumObjects(0, 0x20 | 0x40, out list));
                foreach (var pidl in Enumerate(null, list))
                {
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        // Removed objects have no native-view position. Asking Explorer
                        // once for every data-source item adds synchronous UI-thread RPCs.
                        var item = Describe(folder, null, null, pidl, out var point);
                        if (!projection.Groups.Contains(item.Id) || items.ContainsKey(item.Id)) continue;
                        items[item.Id] = item; projection.Capture(item, pidl, point, false);
                    }
                    finally { Marshal.FreeCoTaskMem(pidl); }
                }
            }
            projection?.CommitSnapshot();
            return items.Values.ToArray();
        }
        finally
        {
            projection?.CancelSnapshot();
            if (view is not null && Marshal.IsComObject(view)) Marshal.ReleaseComObject(view);
            if (list is not null) Marshal.ReleaseComObject(list);
            Marshal.ReleaseComObject(folder);
        }
    }

    private DesktopItem Describe(IShellFolder folder, IFolderView? view, NativeDesktop? desktop, nint pidl, out PointD? nativePoint)
    {
        var location = NativeMethods.PidlName(pidl, 0x80028000); var name = NativeMethods.PidlName(pidl, 0);
        uint attributes = 0x20000000 | 0x40000000 | 0x10000 | 0x00400000;
        Marshal.ThrowExceptionForHR(folder.GetAttributesOf(1, [pidl], ref attributes));
        // Archives such as .zip expose both SFGAO_FOLDER and SFGAO_STREAM; treat them as files for shared type icons.
        var kind = (attributes & 0x40000000) == 0 ? ItemKind.System : (attributes & 0x10000) != 0 ? ItemKind.Shortcut : (attributes & 0x20000000) != 0 && (attributes & 0x00400000) == 0 ? ItemKind.Folder : ItemKind.File;
        nativePoint = null; PointD? position = null;
        if (view is not null && desktop is not null && view.GetItemPosition(pidl, out var point) == 0)
        {
            nativePoint = new(point.X, point.Y); NativeMethods.ClientToScreen(desktop.IconWindow, ref point);
            position = new(point.X, point.Y);
        }
        var id = Identity(location, kind);
        string? hint = null;
        if (kind == ItemKind.Shortcut && location.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            long lastWriteTicks = 0;
            try { lastWriteTicks = File.GetLastWriteTimeUtc(location).Ticks; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            if (!_shortcutHints.TryGetValue(id, out var cached) || cached.LastWriteTicks != lastWriteTicks || (cached.Hint is null && lastWriteTicks == 0))
            {
                if (!_shortcutHints.ContainsKey(id))
                {
                    while (_shortcutHints.Count >= MaxShortcutHintCache && _shortcutHintOrder.Count > 0)
                    {
                        var oldest = _shortcutHintOrder.Dequeue();
                        _shortcutHints.Remove(oldest);
                    }
                    _shortcutHintOrder.Enqueue(id);
                }
                hint = ShellActions.TryReadShortcutHint(location);
                _shortcutHints[id] = (lastWriteTicks, hint);
            }
            else
            {
                hint = cached.Hint;
            }
        }
        else if (kind == ItemKind.Folder && !string.IsNullOrEmpty(UserProfilePath))
        {
            try
            {
                if (string.Equals(Path.GetFullPath(location).TrimEnd(Path.DirectorySeparatorChar), UserProfilePath, StringComparison.OrdinalIgnoreCase))
                    hint = "shell:UserProfile";
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        return new(id, location, name, kind, position, hint);
    }

    private static IEnumerable<nint> Enumerate(IFolderView? view, IEnumIDList? list)
    {
        if (view is not null)
        {
            view.ItemCount(2, out var count);
            for (var i = 0; i < count; i++) { view.Item(i, out var pidl); yield return pidl; }
        }
        else if (list is not null)
        {
            while (true)
            {
                var hr = list.Next(1, out var pidl, out var fetched);
                if (hr == 1 || (hr == 0 && fetched == 0)) break; // S_FALSE: end of enumeration.
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                yield return pidl;
            }
        }
    }

    internal static object? GetDesktopView()
    {
        object? windows = null, browser = null, shellBrowser = null;
        try
        {
            windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!);
            object location = 0, root = 0;
            browser = ((dynamic)windows!).FindWindowSW(ref location, ref root, 8, out int _, 1);
            if (browser is not IComServiceProvider provider) return null; // Explorer may be rebuilding its desktop.
            var service = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var iid = typeof(IShellBrowser).GUID;
            Marshal.ThrowExceptionForHR(provider.QueryService(ref service, ref iid, out var ptr));
            if (ptr == 0) return null;
            try { shellBrowser = Marshal.GetObjectForIUnknown(ptr); }
            finally { Marshal.Release(ptr); }
            ((IShellBrowser)shellBrowser).QueryActiveShellView(out var view);
            return view;
        }
        catch (COMException) { return null; }
        catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return null; }
        finally
        {
            foreach (var obj in new[] { shellBrowser, browser, windows }) if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
        }
    }

    public static string Identity(string location, ItemKind kind)
    {
        if (kind == ItemKind.System) return "shell:" + location.ToUpperInvariant();
        using var file = CreateFile(location, 0, 7, 0, 3, 0x02200000, 0);
        if (!file.IsInvalid && GetFileInformationByHandle(file, out var info)) return $"file:{info.VolumeSerial:X8}:{info.IndexHigh:X8}{info.IndexLow:X8}:{info.Creation.dwHighDateTime:X8}{info.Creation.dwLowDateTime:X8}";
        return "path:" + Path.GetFullPath(location).ToUpperInvariant();
    }
    [StructLayout(LayoutKind.Sequential)] private struct FileInformation
    { public uint Attributes; public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write; public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);
}
