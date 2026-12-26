using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Organizer.Windows;

/// <summary>Watches Windows Recycle Bin Shell notifications without periodic polling.</summary>
public sealed class RecycleBinMonitor : IDisposable
{
    private const int WmShellNotify = 0x8041;
    private const uint NotifySources = 0x8003; // SHCNRF_NewDelivery | SHCNRF_ShellLevel | SHCNRF_InterruptLevel
    private const int NotifyEvents = 0x0002B81F; // Create/Delete/MkDir/RmDir/Rename/Update/Extended
    private static readonly Guid RecycleBinFolderId = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");

    private readonly Action _changed;
    private readonly System.Threading.Timer _timer;
    private readonly object _gate = new();
    private readonly int _ownerThreadId;
    private readonly NotifyWindow? _window;
    private uint _registration;
    private bool _pending, _scheduled, _disposed;
    internal bool IsObserving => _registration != 0;

    public RecycleBinMonitor(Action changed) : this(changed, true) { }

    internal RecycleBinMonitor(Action changed, bool observeShell)
    {
        _changed = changed;
        _ownerThreadId = Environment.CurrentManagedThreadId;
        _timer = new(_ => Drain(), null, Timeout.Infinite, Timeout.Infinite);
        if (!observeShell) return;
        nint pidl = 0;
        try
        {
            var folderId = RecycleBinFolderId;
            if (SHGetKnownFolderIDList(ref folderId, 0, 0, out pidl) < 0 || pidl == 0) return;
            _window = new NotifyWindow(SignalChange);
            _window.CreateHandle(new CreateParams { Parent = new nint(-3) }); // HWND_MESSAGE
            var entry = new SHChangeNotifyEntry { Pidl = pidl, Recursive = true };
            _registration = SHChangeNotifyRegister(_window.Handle, NotifySources, NotifyEvents, WmShellNotify, 1, ref entry);
            if (_registration == 0)
            {
                _window.DestroyHandle();
                _window = null;
            }
        }
        catch (Exception e) when (e is ExternalException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (_window is { Handle: not 0 }) _window.DestroyHandle();
            _window = null;
            _registration = 0;
        }
        finally
        {
            if (pidl != 0) Marshal.FreeCoTaskMem(pidl);
        }
    }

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
            // First event is immediate; bursts coalesce into one trailing refresh
            // after 150 ms, then the timer stops until another Shell notification arrives.
            lock (_gate) { if (!_disposed) _timer.Change(150, Timeout.Infinite); }
        }
    }

    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; _timer.Dispose(); }
        if (_registration != 0) { _ = SHChangeNotifyDeregister(_registration); _registration = 0; }
        if (_window is { Handle: not 0 } && Environment.CurrentManagedThreadId == _ownerThreadId)
            _window.DestroyHandle();
    }

    private sealed class NotifyWindow(Action notify) : NativeWindow
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmShellNotify)
            {
                var lockHandle = SHChangeNotification_Lock(m.WParam, (int)m.LParam, out _, out _);
                if (lockHandle != 0)
                {
                    try { }
                    finally { SHChangeNotification_Unlock(lockHandle); }
                    notify();
                }
                return;
            }
            base.WndProc(ref m);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHChangeNotifyEntry
    {
        internal nint Pidl;
        [MarshalAs(UnmanagedType.Bool)] internal bool Recursive;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderIDList(ref Guid rfid, uint flags, nint token, out nint pidl);

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotifyRegister")]
    private static extern uint SHChangeNotifyRegister(nint hwnd, uint sources, int events, uint message, int entryCount, ref SHChangeNotifyEntry entries);

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotifyDeregister")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHChangeNotifyDeregister(uint id);

    [DllImport("shell32.dll")]
    private static extern nint SHChangeNotification_Lock(nint change, int processId, out nint pidls, out int eventId);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHChangeNotification_Unlock(nint lockHandle);
}
