using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Organizer.Core;

namespace Organizer.Windows;

public sealed class IconProvider(StaExecutor executor)
{
    public const string RecycleBinLocation = "::{645FF040-5081-101B-9F08-00AA002F954E}";
    public static bool IsRecycleBin(string location) => location.Equals(RecycleBinLocation, StringComparison.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte[]> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _order = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]?>>> _pending = new(StringComparer.OrdinalIgnoreCase);
    public Task<bool?> RecycleBinFullAsync() => executor.RunAsync(() =>
    {
        var info = new RecycleInfo { Size = Marshal.SizeOf<RecycleInfo>() };
        return SHQueryRecycleBin(null, ref info) >= 0 ? (bool?)(info.Items > 0) : null;
    });
    public Task<byte[]?> RecycleBinIconAsync(bool full)
    {
        var key = full ? "stock:recycle-full" : "stock:recycle-empty";
        if (_cache.TryGetValue(key, out var cached)) return Task.FromResult<byte[]?>(cached);
        return executor.RunAsync(() => ExtractRecycleBinIcon(key, full));
    }
    private byte[]? ExtractRecycleBinIcon(string key, bool full)
    {
        if (_cache.TryGetValue(key, out var cached)) return cached;
        var info = new StockIconInfo { Size = (uint)Marshal.SizeOf<StockIconInfo>(), Path = "" };
        if (SHGetStockIconInfo(full ? 32U : 31U, 0x100, ref info) < 0 || info.Icon == 0) return null;
        try
        {
            using var icon = Icon.FromHandle(info.Icon); using var bitmap = icon.ToBitmap();
            using var stream = new MemoryStream(); bitmap.Save(stream, ImageFormat.Png);
            var bytes = stream.ToArray(); _cache[key] = bytes; _order.Enqueue(key);
            while (_cache.Count > 512 && _order.TryDequeue(out var removed)) _cache.TryRemove(removed, out _);
            return bytes;
        }
        finally { NativeMethods.DestroyIcon(info.Icon); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct RecycleInfo { internal int Size; internal long Bytes, Items; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct StockIconInfo
    { internal uint Size; internal nint Icon; internal int SystemImageIndex, IconIndex; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Path; }
    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref RecycleInfo info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHGetStockIconInfo(uint id, uint flags, ref StockIconInfo info);
    public Task<byte[]?> GetAsync(string location, ItemKind? kind = null)
    {
        var extension = Path.GetExtension(location).ToLowerInvariant();
        var generic = kind == ItemKind.File && extension is not ".exe" and not ".ico" and not ".lnk" and not ".url";
        var key = generic ? "extension:" + extension : location;
        if (_cache.TryGetValue(key, out var cached)) return Task.FromResult<byte[]?>(cached);
        return AwaitExtractionAsync(key, location, generic, kind);
    }
    private async Task<byte[]?> AwaitExtractionAsync(string key, string location, bool generic, ItemKind? kind)
    {
        var pending = _pending.GetOrAdd(key, _ => new(() => executor.RunAsync(() => Extract(key, location, generic, kind))));
        try { return await pending.Value.ConfigureAwait(false); }
        finally { _pending.TryRemove(new KeyValuePair<string, Lazy<Task<byte[]?>>>(key, pending)); }
    }
    private byte[]? Extract(string key, string location, bool generic, ItemKind? kind)
    {
        var extension = Path.GetExtension(location).ToLowerInvariant();
        if (_cache.TryGetValue(key, out var cached)) return cached;
        if (kind is null) generic = !location.StartsWith("::", StringComparison.Ordinal) && !Directory.Exists(location) && extension is not ".lnk" and not ".url" and not ".exe" and not ".ico";
        nint pidl = 0;
        if (!generic && NativeMethods.SHParseDisplayName(location, 0, out pidl, 0, out _) < 0) return null;
        try
        {
            NativeMethods.SHFILEINFO info;
            if (generic) _ = NativeMethods.SHGetFileInfoPath("file" + extension, 0x80, out info, (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(), 0x100 | 0x10);
            else _ = NativeMethods.SHGetFileInfo(pidl, 0, out info, (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(), 0x100 | 0x8);
            if (info.Icon == 0) return null;
            try
            {
                using var icon = Icon.FromHandle(info.Icon);
                using var bitmap = icon.ToBitmap();
                using var stream = new MemoryStream(); bitmap.Save(stream, ImageFormat.Png);
                var bytes = stream.ToArray();
                _cache[key] = bytes; _order.Enqueue(key);
                while (_cache.Count > 512 && _order.TryDequeue(out var removed)) _cache.TryRemove(removed, out _);
                return bytes;
            }
            finally { NativeMethods.DestroyIcon(info.Icon); }
        }
        finally { if (pidl != 0) Marshal.FreeCoTaskMem(pidl); }
    }
    public void Clear() { _cache.Clear(); while (_order.TryDequeue(out _)) { } }
}
