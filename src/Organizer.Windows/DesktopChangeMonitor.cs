namespace Organizer.Windows;

/// <summary>Coalesces desktop changes. Periodic reconciliation also catches virtual Shell changes and dropped events.</summary>
public sealed class DesktopChangeMonitor : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly System.Threading.Timer _timer;
    private readonly System.Threading.Timer? _reconcileTimer;
    private readonly Action _changed;
    private readonly object _gate = new();
    private bool _pending, _scheduled, _disposed;
    private nint _hook;
    private NativeMethods.WinEventProc? _callback;
    public DesktopChangeMonitor(Action changed) : this(changed, true) { }
    internal DesktopChangeMonitor(Action changed, bool observeDesktop)
    {
        _changed = changed;
        _timer = new(_ => Drain(), null, Timeout.Infinite, Timeout.Infinite);
        if (!observeDesktop) return;
        _reconcileTimer = new(_ => SignalChange(), null, 30_000, 30_000);
        var icons = DesktopHost.FindDesktop().IconWindow;
        _callback = (_, type, window, _, child, _, _) =>
        { if (window == icons && IsCatalogChange(type) && (child > 0 || type == 0x8004)) SignalChange(); };
        // Only this ListView can generate relevant events. Avoid dispatching
        // accessibility traffic from every open window and popup to the WPF thread.
        var thread = NativeMethods.GetWindowThreadProcessId(icons, out var process);
        if (thread != 0) _hook = NativeMethods.SetWinEventHook(0x8000, 0x800C, 0, _callback, process, thread, 0);
        foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
        {
            var path = Environment.GetFolderPath(folder);
            if (!Directory.Exists(path)) continue;
            var watcher = new FileSystemWatcher(path) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
            watcher.Created += OnChange; watcher.Deleted += OnChange; watcher.Renamed += OnChange; watcher.Changed += OnChange;
            watcher.Error += (_, _) => SignalChange();
            watcher.EnableRaisingEvents = true; _watchers.Add(watcher);
        }
    }
    private void OnChange(object sender, FileSystemEventArgs e) => SignalChange();
    internal void SignalChange()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pending = true;
            if (_scheduled) return;
            _scheduled = true;
            _timer.Change(0, Timeout.Infinite);
        }
    }
    private void Drain()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (!_pending) { _scheduled = false; return; }
            _pending = false;
        }
        try { _changed(); }
        finally
        {
            // First event is immediate; a burst gets at most one trailing callback
            // per 100 ms. The timer stops once the burst has settled.
            lock (_gate) { if (!_disposed) _timer.Change(100, Timeout.Infinite); }
        }
    }
    internal static bool IsCatalogChange(uint type) => type is 0x8000 or 0x8001 or 0x8004 or 0x800C;
    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; _timer.Dispose(); _reconcileTimer?.Dispose(); }
        foreach (var watcher in _watchers) watcher.Dispose();
        if (_hook != 0) NativeMethods.UnhookWinEvent(_hook); _hook = 0; _callback = null;
    }
}
