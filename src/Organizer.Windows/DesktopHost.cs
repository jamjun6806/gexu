using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Organizer.Windows;

public sealed record NativeDesktop(nint ViewWindow, nint IconWindow, int ExplorerPid, long ExplorerStartedUtcTicks, bool IconsVisible);
public sealed record DesktopLease(long IconWindow, long ViewWindow, int ExplorerPid, long ExplorerStartedUtcTicks, bool WasVisible, bool UsesNativeItems = false, IReadOnlyList<NativeDesktopEntry>? Items = null);

/// <summary>All undocumented desktop window topology assumptions are confined to this adapter.</summary>
public sealed class DesktopHost : IDesktopSurfaceHost
{
    private const int ErrorAccessDenied = 5;
    private static readonly nint HwndBottom = 1;
    private readonly List<(nint Window, nint Owner, nint Style, nint ExStyle)> _surfaces = [];
    private nint[]? _handles;
    private nint[] SurfaceHandles => _handles ??= _surfaces.Select(s => s.Window).ToArray();
    private NativeDesktop? _desktop;
    private string? _leasePath;
    private nint _foregroundHook;
    private NativeMethods.WinEventProc? _foregroundCallback;
    private readonly object _journalGate = new();
    private DesktopLease? _lease;
    public bool Active => _desktop is not null;
    public bool SurfacesVisible => _surfaces.All(s => IsPresented(s.Window));

    public static NativeDesktop FindDesktop()
    {
        nint view = 0;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            var candidate = NativeMethods.FindWindowEx(hwnd, 0, "SHELLDLL_DefView", null);
            if (candidate == 0) return true;
            if (NativeMethods.FindWindowEx(candidate, 0, "SysListView32", null) == 0) return true;
            view = candidate; return false;
        }, 0);
        if (view == 0) throw new InvalidOperationException("没有找到 Windows 桌面图标窗口。请在交互式桌面会话中运行，并退出现有桌面整理软件。");
        var icons = NativeMethods.FindWindowEx(view, 0, "SysListView32", null);
        NativeMethods.GetWindowThreadProcessId(view, out var pid);
        using var explorer = Process.GetProcessById((int)pid);
        if (!explorer.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("桌面宿主不是 Windows Explorer，未进行接管。");
        return new(view, icons, (int)pid, explorer.StartTime.ToUniversalTime().Ticks, NativeMethods.IsWindowVisible(icons));
    }

    public void Prepare(string leasePath)
    {
        if (Active) throw new InvalidOperationException("已经接管桌面。");
        var desktop = FindDesktop();
        if (!desktop.IconsVisible && DesktopViewOptions.Read()?.ShowIcons != false) throw new InvalidOperationException("原生桌面图标目前不可见。请退出现有整理软件，并恢复系统的“显示桌面图标”后重试。");
        var lease = new DesktopLease(desktop.IconWindow, desktop.ViewWindow, desktop.ExplorerPid, desktop.ExplorerStartedUtcTicks, desktop.IconsVisible, true, []);
        Directory.CreateDirectory(Path.GetDirectoryName(leasePath)!);
        File.WriteAllText(leasePath + ".tmp", JsonSerializer.Serialize(lease));
        File.Move(leasePath + ".tmp", leasePath, true);
        _desktop = desktop; _leasePath = leasePath; _lease = lease;
        _foregroundCallback = (_, _, _, _, _, _, _) => MaintainDesktopOrder();
        _foregroundHook = NativeMethods.SetWinEventHook(3, 3, 0, _foregroundCallback, 0, 0, 0);
    }

    public void Attach(nint surface, System.Drawing.Rectangle physicalBounds)
    {
        if (_desktop is null) throw new InvalidOperationException("先准备桌面会话。");
        var oldOwner = NativeMethods.GetWindowLongPtr(surface, -8);
        var oldStyle = NativeMethods.GetWindowLongPtr(surface, -16);
        var oldExStyle = NativeMethods.GetWindowLongPtr(surface, -20);
        _surfaces.Add((surface, oldOwner, oldStyle, oldExStyle));
        _handles = null;
        // Keep WPF's own top-level style. Its WindowChrome expects a signed
        // 32-bit window style; forcing WS_POPUP here breaks title/icon updates.
        ConfigureSurfaceStyle(surface);
        var desktopRoot = NativeMethods.GetAncestor(_desktop.ViewWindow, 2);
        var previous = NativeMethods.GetWindow(desktopRoot, 3);
        var flags = 0x0010U | 0x0020U | 0x0040U;
        if (previous == surface) flags |= 0x0004;
        if (!NativeMethods.SetWindowPos(surface, previous, physicalBounds.X, physicalBounds.Y, physicalBounds.Width, physicalBounds.Height, flags))
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != ErrorAccessDenied)
                throw new Win32Exception(error, "无法定位桌面分区窗口，已保留 Windows 桌面。");

            // Some system windows cannot be used as Z-order anchors. Explorer's
            // desktop may stay below HWND_BOTTOM, so verify the actual position.
            if (!NativeMethods.SetWindowPos(surface, HwndBottom, physicalBounds.X, physicalBounds.Y, physicalBounds.Width, physicalBounds.Height, flags & ~0x0004U))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "无法定位桌面分区窗口，已保留 Windows 桌面。");
            if (NativeMethods.GetWindow(desktopRoot, 3) != surface)
                throw new InvalidOperationException("分区窗口未能放到 Windows 桌面上方，已保留原生桌面。");
        }
        NativeMethods.DwmFlush();
    }
    public static void ConfigureSurfaceStyle(nint surface)
    {
        var style = NativeMethods.GetWindowLongPtr(surface, -16).ToInt64();
        if ((style & 0x40000000L) != 0) throw new InvalidOperationException("分区必须是独立的顶层窗口。");
        var extended = NativeMethods.GetWindowLongPtr(surface, -20).ToInt64();
        NativeMethods.SetWindowLongPtr(surface, -20, (nint)((extended | 0x80) & ~0x40000L));
        NativeMethods.SetWindowLongPtr(surface, -8, 0);
    }

    // Native icon window is never hidden. Only explicitly grouped Shell view items are removed.
    public void Commit()
    {
        if (_desktop is null) throw new InvalidOperationException("桌面尚未就绪。");
        if (!IsHealthy() || !SurfacesVisible) throw new InvalidOperationException("桌面展示层尚未可见，保留系统图标。");
    }
    public void RecordNativeItems(IReadOnlyList<NativeDesktopEntry> items)
    {
        lock (_journalGate)
        {
            if (_lease is null || _leasePath is null) throw new IOException("桌面恢复日志未准备好。");
            _lease = _lease with { Items = items.ToArray() };
            File.WriteAllText(_leasePath + ".tmp", JsonSerializer.Serialize(_lease));
            File.Move(_leasePath + ".tmp", _leasePath, true);
        }
    }
    public void UpdateSurface(nint surface, System.Drawing.Rectangle bounds)
    {
        if (!_surfaces.Any(s => s.Window == surface)) { Attach(surface, bounds); return; }
        if (!NativeMethods.SetWindowPos(surface, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010 | 0x0004)) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
    public void RemoveSurface(nint surface)
    {
        if (_surfaces.RemoveAll(s => s.Window == surface) != 0) _handles = null;
    }

    public bool IsHealthy() => _desktop is not null && NativeMethods.IsWindow(_desktop.ViewWindow) && NativeMethods.IsWindow(_desktop.IconWindow)
        && _surfaces.All(s => NativeMethods.IsWindow(s.Window)
            && NativeMethods.GetWindowLongPtr(s.Window, -8) == 0
            && (NativeMethods.GetWindowLongPtr(s.Window, -16).ToInt64() & 0x40000000L) == 0);

    private static bool IsPresented(nint window)
    {
        if (!NativeMethods.IsWindowVisible(window)) return false;
        if (!NativeMethods.GetWindowRect(window, out var bounds) || bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top) return false;
        return NativeMethods.DwmGetWindowAttribute(window, 14, out var cloaked, sizeof(int)) != 0 || cloaked == 0;
    }

    public void MaintainDesktopOrder()
    {
        if (_desktop is null || !NativeMethods.IsWindow(_desktop.ViewWindow)) return;
        var foreground = NativeMethods.GetForegroundWindow();
        var root = NativeMethods.GetAncestor(_desktop.ViewWindow, 2);
        var desktopForeground = foreground == root || foreground == _desktop.ViewWindow || foreground == _desktop.IconWindow;
        DesktopSurfaceOrder.Maintain(root, SurfaceHandles, desktopForeground);
    }
    public void PromoteSurface(nint surface)
    {
        if (_desktop is null || !NativeMethods.IsWindow(_desktop.ViewWindow)) return;
        DesktopSurfaceOrder.Promote(NativeMethods.GetAncestor(_desktop.ViewWindow, 2), surface, SurfaceHandles);
    }

    public void Dispose()
    { Release(_leasePath is null || RestoreLease(_leasePath)); }
    public void Release(bool restored)
    {
        if (_foregroundHook != 0) { NativeMethods.UnhookWinEvent(_foregroundHook); _foregroundHook = 0; }
        foreach (var surface in _surfaces)
        {
            if (!NativeMethods.IsWindow(surface.Window)) continue;
            NativeMethods.ShowWindow(surface.Window, 0);
            NativeMethods.SetWindowLongPtr(surface.Window, -8, surface.Owner);
            NativeMethods.SetWindowLongPtr(surface.Window, -16, surface.Style);
            NativeMethods.SetWindowLongPtr(surface.Window, -20, surface.ExStyle);
        }
        _surfaces.Clear(); _handles = null; _desktop = null; _lease = null;
        if (restored && _leasePath is not null && File.Exists(_leasePath)) File.Delete(_leasePath);
        _leasePath = null;
        _foregroundCallback = null;
    }

    public static bool RestoreLease(string leasePath)
    {
        if (!File.Exists(leasePath)) return true;
        var lease = JsonSerializer.Deserialize<DesktopLease>(File.ReadAllText(leasePath));
        if (lease is null || !lease.UsesNativeItems && !lease.WasVisible) return true;
        try
        {
            using var process = Process.GetProcessById(lease.ExplorerPid);
            if (!process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) || process.StartTime.ToUniversalTime().Ticks != lease.ExplorerStartedUtcTicks) return true;
            var icons = (nint)lease.IconWindow;
            NativeMethods.GetWindowThreadProcessId(icons, out var pid);
            if (!NativeMethods.IsWindow(icons) || pid != lease.ExplorerPid || NativeMethods.ClassName(icons) != "SysListView32" || NativeMethods.GetParent(icons) != (nint)lease.ViewWindow) return true;
            if (lease.UsesNativeItems) return NativeShellItems.RestoreDesktop(lease.Items ?? []);
            NativeMethods.ShowWindow(icons, 5);
            return NativeMethods.IsWindowVisible(icons);
        }
        catch (ArgumentException) { return true; }
    }
}

public sealed class RecoveryGuard : IRecoveryWatch
{
    private readonly EventWaitHandle _ready;
    private readonly EventWaitHandle _stop;
    private readonly Process _process;
    public bool IsAlive => !_process.HasExited;
    public RecoveryGuard(string executable, string leasePath)
    {
        var eventName = "Local\\DesktopOrganizer.Recovery." + Guid.NewGuid().ToString("N");
        _ready = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
        _stop = new EventWaitHandle(false, EventResetMode.ManualReset, eventName + ".stop");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        info.ArgumentList.Add(Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks.ToString());
        info.ArgumentList.Add(leasePath); info.ArgumentList.Add(eventName); info.ArgumentList.Add(eventName + ".stop");
        _process = Process.Start(info) ?? throw new IOException("无法启动桌面恢复进程。");
        if (!_ready.WaitOne(TimeSpan.FromSeconds(8)) || _process.HasExited)
        { _process.Dispose(); _ready.Dispose(); _stop.Dispose(); throw new IOException("桌面恢复进程没有就绪，未接管原生图标。"); }
    }
    public void Dispose() { _stop.Set(); _process.WaitForExit(3000); _stop.Dispose(); _ready.Dispose(); _process.Dispose(); }
    public void Detach() { _stop.Dispose(); _ready.Dispose(); _process.Dispose(); } // Child keeps watching the parent; do not signal it early.
}
