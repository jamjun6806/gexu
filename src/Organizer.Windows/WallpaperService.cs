using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace Organizer.Windows;

public sealed record WallpaperFrame(string DisplayId, int Width, int Height, byte[] Pixels);

/// <summary>Reads wallpaper files only; never captures screen pixels or other applications.</summary>
public sealed class WallpaperService : IDisposable
{
    private readonly StaExecutor _sta = new();
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly Dictionary<string, (string Key, WallpaperFrame Frame)> _cache = [];
    public string? LastError { get; private set; }
    public int WallpaperFilesFound { get; private set; }
    private sealed record Source(PhysicalDisplay Display, string Path, uint Color, uint Position, Rectangle VirtualBounds);

    public async Task<IReadOnlyList<WallpaperFrame>> ReadAsync(IReadOnlyList<PhysicalDisplay> displays, CancellationToken cancellationToken = default)
    {
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            LastError = null;
            var sources = await _sta.RunAsync(() => ReadSources(displays)).WaitAsync(cancellationToken);
            WallpaperFilesFound = sources.Count(source => File.Exists(source.Path));
            return await Task.Run<IReadOnlyList<WallpaperFrame>>(() =>
            {
                var result = new List<WallpaperFrame>();
                foreach (var source in sources)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var modified = File.Exists(source.Path) ? File.GetLastWriteTimeUtc(source.Path).Ticks : 0;
                        var key = $"{source.Path}|{modified}|{source.Color}|{source.Position}|{source.Display}|{source.VirtualBounds}";
                        if (!_cache.TryGetValue(source.Display.Id, out var cached) || cached.Key != key)
                            _cache[source.Display.Id] = cached = (key, Render(source));
                        result.Add(cached.Frame);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or ExternalException)
                    { LastError = $"Wallpaper rendering failed: {e.GetType().Name} (0x{e.HResult:X8})."; }
                }
                foreach (var id in _cache.Keys.Except(displays.Select(d => d.Id)).ToArray()) _cache.Remove(id);
                return result;
            });
        }
        finally { _refresh.Release(); }
    }

    private Source[] ReadSources(IReadOnlyList<PhysicalDisplay> displays)
    {
        IDesktopWallpaper? wallpaper = null;
        var step = "Activate";
        try
        {
            wallpaper = (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"))!)!;
            step = "GetPosition/GetBackgroundColor";
            wallpaper.GetPosition(out var position); wallpaper.GetBackgroundColor(out var color);
            step = "GetMonitorDevicePathCount";
            wallpaper.GetMonitorDevicePathCount(out var count);
            var monitors = new List<(string Id, Rectangle Bounds)>();
            for (uint i = 0; i < count; i++)
            {
                try
                {
                    wallpaper.GetMonitorDevicePathAt(i, out var monitor); wallpaper.GetMonitorRECT(monitor, out var rect);
                    var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
                    if (bounds.Width > 0 && bounds.Height > 0) monitors.Add((monitor, bounds));
                }
                catch (COMException) { /* Disconnected display IDs can remain in the wallpaper catalog. */ }
            }
            var all = displays.Select(d => d.Bounds).Aggregate(Rectangle.Union);
            return displays.Select(display =>
            {
                var monitor = monitors.OrderByDescending(m => Rectangle.Intersect(m.Bounds, display.Bounds).Width * (long)Rectangle.Intersect(m.Bounds, display.Bounds).Height).FirstOrDefault();
                string? path;
                try { wallpaper.GetWallpaper(monitor.Id, out path); }
                catch (COMException) { path = FallbackPath(); }
                return new Source(display, path ?? "", color, position, all);
            }).ToArray();
        }
        catch (COMException e)
        {
            LastError = $"Wallpaper metadata {step} unavailable (0x{e.HResult:X8}); using static wallpaper fallback.";
            var path = FallbackPath(); var position = FallbackPosition();
            var all = displays.Select(d => d.Bounds).Aggregate(Rectangle.Union);
            return displays.Select(display => new Source(display, path, 0, position, all)).ToArray();
        }
        finally { if (wallpaper is not null) Marshal.ReleaseComObject(wallpaper); }
    }

    private static string FallbackPath()
    {
        var path = new StringBuilder(32768);
        return SystemParametersInfo(0x0073 /* SPI_GETDESKWALLPAPER */, (uint)path.Capacity, path, 0) ? path.ToString() : "";
    }
    private static uint FallbackPosition()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        if ((string?)key?.GetValue("TileWallpaper") == "1") return 1;
        return (string?)key?.GetValue("WallpaperStyle") switch { "0" => 0, "2" => 2, "6" => 3, "22" => 5, _ => 4 };
    }
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, StringBuilder value, uint flags);

    private static WallpaperFrame Render(Source source)
    {
        var work = source.Display.WorkingArea;
        var ratio = Math.Min(0.5 / source.Display.Scale, Math.Min(1280d / work.Width, 800d / work.Height));
        var width = Math.Max(1, (int)Math.Ceiling(work.Width * ratio));
        var height = Math.Max(1, (int)Math.Ceiling(work.Height * ratio));
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var color = source.Color;
            graphics.Clear(Color.FromArgb((byte)color, (byte)(color >> 8), (byte)(color >> 16)));
            graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            using var transform = new Matrix((float)width / work.Width, 0, 0, (float)height / work.Height, -(float)work.X * width / work.Width, -(float)work.Y * height / work.Height);
            graphics.Transform = transform;
            if (File.Exists(source.Path))
            {
                using var image = Image.FromFile(source.Path);
                var target = source.Position is 1 or 5 ? source.VirtualBounds : source.Display.Bounds;
                if (source.Position == 1)
                {
                    using var brush = new TextureBrush(image, WrapMode.Tile);
                    brush.TranslateTransform(target.X, target.Y); graphics.FillRectangle(brush, work);
                }
                else
                {
                    var scale = source.Position switch
                    {
                        0 => 1,
                        3 => Math.Min((double)target.Width / image.Width, (double)target.Height / image.Height),
                        _ => Math.Max((double)target.Width / image.Width, (double)target.Height / image.Height)
                    };
                    var w = source.Position == 2 ? target.Width : image.Width * scale;
                    var h = source.Position == 2 ? target.Height : image.Height * scale;
                    graphics.DrawImage(image, new RectangleF((float)(target.X + (target.Width - w) / 2), (float)(target.Y + (target.Height - h) / 2), (float)w, (float)h));
                }
            }
        }
        var pixels = new byte[width * height * 4];
        var data = bitmap.LockBits(new(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
        finally { bitmap.UnlockBits(data); }
        var radius = Math.Clamp((int)Math.Round(18 * width / source.Display.Logical.WorkArea.Width), 1, 24);
        Blur(pixels, width, height, radius);
        return new(source.Display.Id, width, height, pixels);
    }

    // Three bounded box passes approximate Gaussian blur; computed once per wallpaper change.
    internal static void Blur(byte[] pixels, int width, int height, int radius)
    {
        var buffer = new byte[pixels.Length]; var size = 2 * radius + 1;
        for (var pass = 0; pass < 3; pass++)
        {
            for (var y = 0; y < height; y++)
                for (var c = 0; c < 4; c++)
                {
                    var sum = 0;
                    for (var k = -radius; k <= radius; k++) sum += pixels[(y * width + Math.Clamp(k, 0, width - 1)) * 4 + c];
                    for (var x = 0; x < width; x++)
                    {
                        buffer[(y * width + x) * 4 + c] = (byte)(sum / size);
                        sum += pixels[(y * width + Math.Clamp(x + radius + 1, 0, width - 1)) * 4 + c] - pixels[(y * width + Math.Clamp(x - radius, 0, width - 1)) * 4 + c];
                    }
                }
            for (var x = 0; x < width; x++)
                for (var c = 0; c < 4; c++)
                {
                    var sum = 0;
                    for (var k = -radius; k <= radius; k++) sum += buffer[(Math.Clamp(k, 0, height - 1) * width + x) * 4 + c];
                    for (var y = 0; y < height; y++)
                    {
                        pixels[(y * width + x) * 4 + c] = (byte)(sum / size);
                        sum += buffer[(Math.Clamp(y + radius + 1, 0, height - 1) * width + x) * 4 + c] - buffer[(Math.Clamp(y - radius, 0, height - 1) * width + x) * 4 + c];
                    }
                }
        }
    }
    public void Dispose() => _sta.Dispose();

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] out string? path);
        void GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string id, out NativeMethods.RECT rect);
        void SetBackgroundColor(uint color); void GetBackgroundColor(out uint color);
        void SetPosition(uint position); void GetPosition(out uint position);
    }
}
