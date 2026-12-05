using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Organizer.Windows;

internal static class CatalogTimingProbe
{
    internal static int Run(string leasePath)
    {
        using var lease = JsonDocument.Parse(File.ReadAllText(leasePath));
        var groups = lease.RootElement.GetProperty("Items").EnumerateArray()
            .Select(item => item.GetProperty("Id").GetString()!).ToArray();
        using var sta = new StaExecutor();
        var catalog = new DesktopCatalog(sta, new NativeShellItems(sta, groups));
        var snapshots = new List<object>();
        for (var sample = 0; sample < 3; sample++)
        {
            var watch = Stopwatch.StartNew(); var items = catalog.ReadAsync().GetAwaiter().GetResult();
            snapshots.Add(new { Items = items.Count, Milliseconds = watch.Elapsed.TotalMilliseconds });
        }
        var positionQueries = sta.RunAsync(() =>
        {
            var view = DesktopCatalog.GetDesktopView();
            Marshal.ThrowExceptionForHR(NativeMethods.SHGetDesktopFolder(out var folder));
            IEnumIDList? list = null;
            try
            {
                if (view is not IFolderView native) throw new IOException("Native view unavailable.");
                Marshal.ThrowExceptionForHR(folder.EnumObjects(0, 0x60, out list));
                var present = 0; var absent = 0; double presentMilliseconds = 0, absentMilliseconds = 0;
                while (list.Next(1, out var pidl, out var fetched) == 0 && fetched == 1)
                {
                    try
                    {
                        var watch = Stopwatch.StartNew(); var status = native.GetItemPosition(pidl, out _);
                        var milliseconds = watch.Elapsed.TotalMilliseconds;
                        if (status == 0) { present++; presentMilliseconds += milliseconds; }
                        else { absent++; absentMilliseconds += milliseconds; }
                    }
                    finally { Marshal.FreeCoTaskMem(pidl); }
                }
                return new { Present = present, Absent = absent, PresentMilliseconds = presentMilliseconds, AbsentMilliseconds = absentMilliseconds };
            }
            finally
            {
                if (view is not null && Marshal.IsComObject(view)) Marshal.ReleaseComObject(view);
                if (list is not null) Marshal.ReleaseComObject(list);
                Marshal.ReleaseComObject(folder);
            }
        }).GetAwaiter().GetResult();
        Console.WriteLine(JsonSerializer.Serialize(new { ReadOnly = true, UserFilesChanged = false, Groups = groups.Length, Snapshots = snapshots, RedundantDataSourcePositionQueries = positionQueries }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
}
