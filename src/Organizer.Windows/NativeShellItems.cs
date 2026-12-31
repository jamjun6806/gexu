using System.Runtime.InteropServices;
using System.Diagnostics;
using Organizer.Core;

namespace Organizer.Windows;

public sealed record NativeDesktopEntry(string Id, string Location, byte[] Pidl, PointD? Position);
public sealed record NativeApplyTiming(double QueueMilliseconds, double JournalMilliseconds, double BridgeMilliseconds);

/// <summary>Compatibility-gated per-item Shell projection. No file operations, window hiding, or clipping.</summary>
public sealed class NativeShellItems(StaExecutor executor, IEnumerable<string> initialGroups) : INativeDesktopItems
{
    private readonly Dictionary<string, NativeDesktopEntry> _current = [];
    private readonly Dictionary<string, NativeDesktopEntry> _removed = [];
    private readonly HashSet<string> _visible = [];
    private HashSet<string> _groups = initialGroups.ToHashSet(StringComparer.Ordinal);
    private Action<IReadOnlyList<NativeDesktopEntry>>? _journal;
    private NativeBridgeClient? _bridge;
    private readonly Dictionary<string, PointD> _dropPoints = [];
    public NativeApplyTiming? LastApplyTiming { get; private set; }
    internal IReadOnlySet<string> Groups => _groups;
    private Dictionary<string, NativeDesktopEntry>? _snapshot;
    private HashSet<string>? _snapshotVisible;
    internal void BeginSnapshot() { _snapshot = []; _snapshotVisible = []; }
    internal void CommitSnapshot()
    {
        if (_snapshot is null || _snapshotVisible is null) throw new InvalidOperationException("No pending Shell snapshot.");
        _current.Clear();
        foreach (var entry in _snapshot)
        {
            _current.Add(entry.Key, entry.Value);
            if (_removed.ContainsKey(entry.Key)) _removed[entry.Key] = entry.Value;
        }
        _visible.Clear(); _visible.UnionWith(_snapshotVisible); CancelSnapshot();
    }
    internal void CancelSnapshot() { _snapshot = null; _snapshotVisible = null; }
    internal void Capture(DesktopItem item, nint pidl, PointD? nativePosition, bool visible)
    {
        var size = ILGetSize(pidl);
        if (pidl == 0 || size < 2 || size > 65536) throw new IOException("Shell 项目标识无效。");
        var bytes = new byte[size]; Marshal.Copy(pidl, bytes, 0, bytes.Length);
        var position = nativePosition ?? _removed.GetValueOrDefault(item.Id)?.Position;
        var entry = new NativeDesktopEntry(item.Id, item.Location, bytes, position);
        if (_snapshot is null || _snapshotVisible is null) throw new InvalidOperationException("No pending Shell snapshot.");
        _snapshot[item.Id] = entry;
        if (visible) _snapshotVisible.Add(item.Id);
    }
    public void SetJournal(Action<IReadOnlyList<NativeDesktopEntry>> journal) => _journal = journal;
    public Task<bool> RestoreLeaseAsync(string path) => executor.RunAsync(() => DesktopHost.RestoreLease(path));
    public Task EnsureSupportedAsync(string dataDirectory) => executor.RunAsync(() =>
    {
        _bridge = NativeBridgeClient.Connect(dataDirectory);
    });
    public Task ApplyAsync(IEnumerable<string> groups)
    {
        var queuedAt = Stopwatch.GetTimestamp();
        return executor.RunAsync(() =>
        {
        var startedAt = Stopwatch.GetTimestamp();
        var desired = groups.ToHashSet(StringComparer.Ordinal);
        if (_bridge is not null)
        {
            if (_journal is null) throw new IOException("恢复日志尚未准备好。");
            var journalUnion = _groups.Union(desired, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            _journal(_current.Values.Where(e => journalUnion.Contains(e.Id)).ToArray());
            var journalFinished = Stopwatch.GetTimestamp();
            _bridge.Reconcile(desired);
            _groups = desired;
            _journal(_current.Values.Where(e => desired.Contains(e.Id)).ToArray());
            LastApplyTiming = new(Stopwatch.GetElapsedTime(queuedAt, startedAt).TotalMilliseconds,
                Stopwatch.GetElapsedTime(startedAt, journalFinished).TotalMilliseconds,
                Stopwatch.GetElapsedTime(journalFinished).TotalMilliseconds);
            if (_dropPoints.Count > 0)
            {
                var current = DesktopCatalog.GetDesktopView();
                try
                {
                    if (current is IFolderView folder)
                        foreach (var id in _dropPoints.Keys.Where(id => !desired.Contains(id)).ToArray())
                        { if (_current.TryGetValue(id, out var entry)) WithPidl(entry, pidl => Position(folder, pidl, _dropPoints[id])); _dropPoints.Remove(id); }
                }
                finally { Release(current); }
            }
            return;
        }
        var view = DesktopCatalog.GetDesktopView();
        try { ApplyInline(Require(view), (IFolderView)view!, desired); }
        finally { Release(view); }
        });
    }
    internal void ApplyInline(INativeShellFolderView native, IFolderView folderView, HashSet<string> groups)
    {
        if (_journal is null) throw new IOException("独立恢复日志尚未准备好，未修改原生图标。");
        _groups = groups;
        foreach (var id in _removed.Keys.Where(id => !groups.Contains(id)).ToArray())
        {
            var entry = _current.GetValueOrDefault(id) ?? _removed[id];
            if (!_visible.Contains(id) && Exists(entry))
            {
                WithPidl(entry, pidl => { native.AddObject(pidl, out _); Position(folderView, pidl, entry.Position); });
                _visible.Add(id);
            }
            _removed.Remove(id); Persist();
        }
        foreach (var id in groups)
        {
            if (!_current.TryGetValue(id, out var entry)) continue; // Deleted/unavailable objects remain metadata only.
            if (!_removed.ContainsKey(id)) { _removed[id] = entry; Persist(); } // Write-ahead recovery before touching the view.
            if (_visible.Contains(id))
            {
                WithPidl(entry, pidl => native.RemoveObject(pidl, out _));
                _visible.Remove(id);
            }
        }
        Persist();
    }
    private void Persist() => _journal!(_removed.Values.ToArray());
    public Task RestoreAsync() => executor.RunAsync(() =>
    {
        if (_bridge is not null) { _bridge.Restore(true); _bridge = null; _journal?.Invoke([]); }
        else if (_removed.Count > 0)
        {
            var view = DesktopCatalog.GetDesktopView();
            try { ApplyInline(Require(view), (IFolderView)view!, []); }
            finally { Release(view); }
        }
    });
    public Task PlaceAsync(IEnumerable<string> ids, PointD screenPoint) => executor.RunAsync(() =>
    {
        var view = DesktopCatalog.GetDesktopView();
        try
        {
            if (view is not IFolderView folder) return;
            var desktop = DesktopHost.FindDesktop(); var point = new NativeMethods.POINT { X = (int)screenPoint.X, Y = (int)screenPoint.Y };
            NativeMethods.ScreenToClient(desktop.IconWindow, ref point);
            var offset = 0;
            foreach (var id in ids)
                if (_current.TryGetValue(id, out var entry))
                {
                    var position = new PointD(point.X + offset, point.Y + offset); offset += 20;
                    if (_bridge is not null) { _dropPoints[id] = position; continue; }
                    _current[id] = entry with { Position = position };
                    if (_removed.ContainsKey(id)) _removed[id] = entry with { Position = position };
                    else WithPidl(entry, pidl => Position(folder, pidl, position));
                }
            if (_journal is not null) Persist();
        }
        finally { Release(view); }
    });
    public static bool IsSupported()
    {
        var view = DesktopCatalog.GetDesktopView();
        try { return view is INativeShellFolderView; }
        finally { Release(view); }
    }
    public static bool RestoreDesktop(IReadOnlyList<NativeDesktopEntry> entries)
    {
        try { if (NativeBridgeClient.Find(includeLegacy: true) is { } bridge) { bridge.Restore(true, 0); return true; } }
        catch (IOException) { return false; } // Live owner must not be overridden by a stale lease.
        if (entries.Count == 0) return true;
        var view = DesktopCatalog.GetDesktopView();
        try
        {
            if (view is not INativeShellFolderView native || view is not IFolderView folder)
            { if (view is IShellView shell) shell.Refresh(); return view is not null; }
            var present = VisibleIds(folder);
            foreach (var entry in entries)
            {
                if (present.Contains(entry.Id) || !Exists(entry)) continue;
                WithPidl(entry, pidl => { native.AddObject(pidl, out _); Position(folder, pidl, entry.Position); });
                present.Add(entry.Id);
            }
            return true;
        }
        finally { Release(view); }
    }
    private static HashSet<string> VisibleIds(IFolderView folder)
    {
        var result = new HashSet<string>(); folder.ItemCount(2, out var count);
        for (var i = 0; i < count; i++)
        {
            folder.Item(i, out var pidl);
            try
            {
                var location = NativeMethods.PidlName(pidl, 0x80028000);
                result.Add(DesktopCatalog.Identity(location, location.StartsWith("::", StringComparison.Ordinal) ? ItemKind.System : ItemKind.File));
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        return result;
    }
    private static bool Exists(NativeDesktopEntry entry) => entry.Id.StartsWith("shell:", StringComparison.Ordinal) ||
        ((File.Exists(entry.Location) || Directory.Exists(entry.Location)) && DesktopCatalog.Identity(entry.Location, ItemKind.File) == entry.Id);
    private static void Position(IFolderView folder, nint pidl, PointD? position)
    {
        if (position is null) return;
        folder.SelectAndPositionItems(1, [pidl], [new() { X = (int)position.X, Y = (int)position.Y }], 0x80 /* SVSI_POSITIONITEM */);
    }
    private static void WithPidl(NativeDesktopEntry entry, Action<nint> action)
    {
        if (entry.Pidl.Length is < 2 or > 65536 || entry.Pidl[^1] != 0 || entry.Pidl[^2] != 0) throw new InvalidDataException("恢复日志中的 Shell 标识无效。");
        var pidl = Marshal.AllocCoTaskMem(entry.Pidl.Length);
        try { Marshal.Copy(entry.Pidl, 0, pidl, entry.Pidl.Length); action(pidl); }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }
    private static INativeShellFolderView Require(object? view) => view as INativeShellFolderView ?? throw new NotSupportedException("当前 Windows 不提供单图标桌面接入能力，已保留原生桌面；不会切换到模拟桌面。");
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
    [DllImport("shell32.dll")] private static extern uint ILGetSize(nint pidl);
}

// Deprecated Shell API: all assumptions and capability checks stay inside this adapter.
// Never pass a null PIDL to RemoveObject: that can remove the entire view.
[ComImport, Guid("37A378C0-F82D-11CE-AE65-08002B2E1262"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface INativeShellFolderView
{
    void Rearrange(nint sort); void GetArrangeParam(out nint sort); void ArrangeGrid(); void AutoArrange();
    [PreserveSig] int GetAutoArrange();
    void AddObject(nint pidl, out uint index); void GetObject(out nint pidl, uint index);
    void RemoveObject(nint pidl, out uint index); void GetObjectCount(out uint count);
}
