using System.Runtime.InteropServices;
using System.Text.Json;
using Organizer.Windows;

internal static class ShellDragProbe
{
    internal static int Run(string location)
    {
        Marshal.ThrowExceptionForHR(NativeMethods.SHGetDesktopFolder(out var folder));
        nint pidl = 0, pointer = 0; object? raw = null;
        try
        {
            Marshal.ThrowExceptionForHR(NativeMethods.SHParseDisplayName(location, 0, out pidl, 0, out _));
            uint attributes = 0x40000007;
            Marshal.ThrowExceptionForHR(folder.GetAttributesOf(1, [pidl], ref attributes));
            var iid = typeof(System.Runtime.InteropServices.ComTypes.IDataObject).GUID;
            Marshal.ThrowExceptionForHR(folder.GetUIObjectOf(0, 1, [pidl], ref iid, 0, out pointer));
            raw = Marshal.GetObjectForIUnknown(pointer);
            var data = new System.Windows.Forms.DataObject(raw);
            var formats = data.GetFormats(false);
            data.TryGetData<MemoryStream>(ShellDropReader.Format, out var shell);
            data.TryGetData<MemoryStream>("Preferred DropEffect", out var preferred);
            uint? preferredEffect = preferred is { Length: >= 4 } ? BitConverter.ToUInt32(preferred.ToArray(), 0) : null;
            var ids = shell is Stream stream ? ShellDropReader.ReadIds(stream) : [];
            using var sta = new StaExecutor();
            var catalog = new DesktopCatalog(sta).ReadAsync().GetAwaiter().GetResult();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ReadOnly = true, Location = location, CanCopy = (attributes & 1) != 0,
                CanMove = (attributes & 2) != 0, CanLink = (attributes & 4) != 0,
                FileSystem = (attributes & 0x40000000) != 0, Formats = formats, PreferredEffect = preferredEffect,
                ShellPayloadType = shell?.GetType().FullName, Ids = ids,
                CatalogMatches = catalog.Where(i => i.Location == location).ToArray()
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        finally
        {
            if (raw is not null && Marshal.IsComObject(raw)) Marshal.ReleaseComObject(raw);
            if (pointer != 0) Marshal.Release(pointer);
            if (pidl != 0) Marshal.FreeCoTaskMem(pidl);
            Marshal.ReleaseComObject(folder);
        }
    }
}
