using System.Runtime.InteropServices;
using Organizer.Core;

namespace Organizer.Windows;

public sealed record PhysicalDisplay(string Id, System.Drawing.Rectangle Bounds, System.Drawing.Rectangle WorkingArea, double Scale, IReadOnlyList<string>? Aliases = null)
{
    public DisplayInfo Logical => new(Id, new(WorkingArea.X / Scale, WorkingArea.Y / Scale, WorkingArea.Width / Scale, WorkingArea.Height / Scale), Scale, Aliases);
}
public static class DisplayService
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint DisplayDeviceActive = 1;

    public static PointD IconSpacing(double scale) => new(NativeMethods.GetSystemMetricsForDpi(38, (uint)(96 * scale)) / scale, NativeMethods.GetSystemMetricsForDpi(39, (uint)(96 * scale)) / scale);
    public static uint GetDpiForBounds(System.Drawing.Rectangle bounds, out System.Drawing.Rectangle monitorBounds)
    {
        var rect = new NativeMethods.RECT { Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom };
        var monitor = MonitorFromRect(ref rect, MonitorDefaultToNearest);
        if (monitor != 0)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            monitorBounds = GetMonitorInfo(monitor, ref info)
                ? System.Drawing.Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom)
                : bounds;
            if (GetDpiForMonitor(monitor, 0, out var x, out _) == 0 && x > 0) return x;
        }
        monitorBounds = bounds;
        return 96;
    }
    public static IReadOnlyList<PhysicalDisplay> Read()
    {
        var entries = System.Windows.Forms.Screen.AllScreens
            .OrderByDescending(s => s.Primary)
            .Select(s =>
            {
                var point = new Point(s.Bounds.Left + s.Bounds.Width / 2, s.Bounds.Top + s.Bounds.Height / 2);
                var monitor = MonitorFromPoint(point, MonitorDefaultToNearest);
                var scale = monitor != 0 && GetDpiForMonitor(monitor, 0, out var x, out _) == 0 && x > 0 ? x / 96.0 : 1;
                var hardwareIds = ReadActiveHardwareIds(s.DeviceName);
                var candidateId = hardwareIds.FirstOrDefault() ?? s.DeviceName;
                return (Screen: s, Scale: scale, HardwareIds: hardwareIds, CandidateId: candidateId);
            })
            .ToArray();

        var hwCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            foreach (var hw in entry.HardwareIds)
                hwCounts[hw] = hwCounts.GetValueOrDefault(hw) + 1;
        }

        return entries.Select(e =>
        {
            var uniqueHardwareIds = e.HardwareIds
                .Where(hw => hwCounts.GetValueOrDefault(hw) == 1)
                .ToArray();
            var id = uniqueHardwareIds.FirstOrDefault() ?? e.Screen.DeviceName;
            var aliases = new List<string>();
            void AddAlias(string? value)
            {
                if (string.IsNullOrWhiteSpace(value) || string.Equals(value, id, StringComparison.OrdinalIgnoreCase)) return;
                if (!aliases.Any(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase))) aliases.Add(value);
            }
            foreach (var hw in uniqueHardwareIds) AddAlias(hw);
            AddAlias(e.Screen.DeviceName);
            return new PhysicalDisplay(id, e.Screen.Bounds, e.Screen.WorkingArea, e.Scale, aliases.Count > 0 ? aliases : null);
        }).ToArray();
    }
    private static List<string> ReadActiveHardwareIds(string deviceName)
    {
        var ids = new List<string>();
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint index = 0; EnumDisplayDevices(deviceName, index, ref device, 0); index++)
        {
            if ((device.StateFlags & DisplayDeviceActive) != 0 && !string.IsNullOrWhiteSpace(device.DeviceId))
            {
                if (!ids.Any(existing => string.Equals(existing, device.DeviceId, StringComparison.OrdinalIgnoreCase)))
                    ids.Add(device.DeviceId);
            }
            device.Size = Marshal.SizeOf<DisplayDevice>();
        }
        return ids;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        internal int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string DeviceString;
        internal uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string DeviceKey;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal NativeMethods.RECT Monitor;
        internal NativeMethods.RECT Work;
        internal uint Flags;
    }
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref NativeMethods.RECT rect, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice displayDevice, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
}
