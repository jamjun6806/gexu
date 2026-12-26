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
    private readonly SemaphoreSlim _extractionSlot = new(1);
    public Task<bool?> RecycleBinFullAsync() => executor.RunAsync(() =>
    {
        var info = new RecycleInfo { Size = Marshal.SizeOf<RecycleInfo>() };
        return SHQueryRecycleBin(null, ref info) >= 0 ? (bool?)(info.Items > 0) : null;
    });
    public Task<byte[]?> RecycleBinIconAsync(bool full, CancellationToken cancellationToken = default)
    {
        var key = full ? "stock:recycle-full" : "stock:recycle-empty";
        if (_cache.TryGetValue(key, out var cached)) return Task.FromResult<byte[]?>(cached);
        return ExtractWhenReadyAsync(key, () => ExtractRecycleBinIcon(key, full), cancellationToken);
    }
    private byte[]? ExtractRecycleBinIcon(string key, bool full)
    {
        if (_cache.TryGetValue(key, out var cached)) return cached;
        var info = new StockIconInfo { Size = (uint)Marshal.SizeOf<StockIconInfo>(), Path = "" };
        if (SHGetStockIconInfo(full ? 32U : 31U, 0x100, ref info) < 0 || info.Icon == 0) return null;
        try
        {
            using var icon = Icon.FromHandle(info.Icon); using var bitmap = icon.ToBitmap();
            var normalized = NormalizeIconBitmap(bitmap);
            try
            {
                using var stream = new MemoryStream(); normalized.Save(stream, ImageFormat.Png);
                var bytes = stream.ToArray(); _cache[key] = bytes; _order.Enqueue(key);
                while (_cache.Count > 512 && _order.TryDequeue(out var removed)) _cache.TryRemove(removed, out _);
                return bytes;
            }
            finally { if (!ReferenceEquals(normalized, bitmap)) normalized.Dispose(); }
        }
        finally { NativeMethods.DestroyIcon(info.Icon); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct RecycleInfo { internal int Size; internal long Bytes, Items; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct StockIconInfo
    { internal uint Size; internal nint Icon; internal int SystemImageIndex, IconIndex; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Path; }
    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref RecycleInfo info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHGetStockIconInfo(uint id, uint flags, ref StockIconInfo info);
    public Task<byte[]?> GetAsync(string location, ItemKind? kind = null, CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(location).ToLowerInvariant();
        var generic = kind == ItemKind.File && extension is not ".exe" and not ".ico" and not ".lnk" and not ".url";
        var key = generic ? "extension:" + extension : location;
        if (_cache.TryGetValue(key, out var cached)) return Task.FromResult<byte[]?>(cached);
        return ExtractWhenReadyAsync(key, () => Extract(key, location, generic, kind), cancellationToken);
    }

    private async Task<byte[]?> ExtractWhenReadyAsync(string key, Func<byte[]?> extract, CancellationToken cancellationToken)
    {
        // Only the active extraction reaches Shell STA. Rows recycled before
        // their turn cancel the wait instead of leaving a backlog of Shell work.
        await _extractionSlot.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(key, out var cached)) return cached;
            return await executor.RunAsync(() => cancellationToken.IsCancellationRequested ? null : extract()).ConfigureAwait(false);
        }
        finally { _extractionSlot.Release(); }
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
                var normalized = NormalizeIconBitmap(bitmap);
                try
                {
                    using var stream = new MemoryStream(); normalized.Save(stream, ImageFormat.Png);
                    var bytes = stream.ToArray();
                    _cache[key] = bytes; _order.Enqueue(key);
                    while (_cache.Count > 512 && _order.TryDequeue(out var removed)) _cache.TryRemove(removed, out _);
                    return bytes;
                }
                finally { if (!ReferenceEquals(normalized, bitmap)) normalized.Dispose(); }
            }
            finally { NativeMethods.DestroyIcon(info.Icon); }
        }
        finally { if (pidl != 0) Marshal.FreeCoTaskMem(pidl); }
    }
    internal static Bitmap NormalizeIconBitmap(Bitmap source)
    {
        var width = source.Width;
        var height = source.Height;
        if (width < 32 || height < 32) return source;
        var rect = new Rectangle(0, 0, width, height);
        var data = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int minX = width, minY = height, maxX = -1, maxY = -1;
        try
        {
            var rowBytes = width * 4;
            var row = new byte[rowBytes];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, rowBytes);
                for (var x = 0; x < width; x++)
                {
                    if (row[x * 4 + 3] <= 8) continue;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }
        finally { source.UnlockBits(data); }
        if (maxX < minX || maxY < minY) return source;
        var maxAllowed = Math.Min(width, height) * 3;
        foreach (var cell in new[] { 16, 20, 24, 32, 40, 48 })
        {
            if (cell * 4 > maxAllowed) break;
            if (maxX < cell && maxY < cell && minX < cell / 2 && minY < cell / 2)
                return source.Clone(new Rectangle(0, 0, cell, cell), PixelFormat.Format32bppArgb);
        }
        return source;
    }

    public void Clear() { _cache.Clear(); while (_order.TryDequeue(out _)) { } }
}
