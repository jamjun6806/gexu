using System.Windows;
using System.Windows.Threading;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Windows;

namespace Organizer.App;

internal sealed class NativeSessionDependencies
{
    internal Func<IReadOnlyList<PhysicalDisplay>> Displays { get; init; } = DisplayService.Read;
    internal Func<IDesktopSurfaceHost> Host { get; init; } = () => new DesktopHost();
    internal Func<string, string, IRecoveryWatch> Recovery { get; init; } = (program, lease) => new RecoveryGuard(program, lease);
    internal bool ObserveChanges { get; init; } = true;
    internal bool Heartbeat { get; init; } = true;
    internal IReadOnlyList<TimeSpan> InitializationRetryDelays { get; init; } =
        [TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(3000)];
}

/// <summary>Serializes startup, projection and recovery. Metadata-only edits never re-enter Explorer.</summary>
internal sealed class NativePanelSession : IDisposable, IAsyncDisposable
{
    private readonly WorkspaceViewModel _workspace;
    private readonly string _directory;
    private readonly INativeDesktopItems _items;
    private readonly NativeSessionDependencies _dependencies;
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly Dictionary<Guid, PanelWindow> _windows = [];
    private readonly TabIconBuffer _tabIcons = new();
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _displayTimer;
    private IDesktopSurfaceHost? _host;
    private IRecoveryWatch? _guard;
    private DesktopChangeMonitor? _changes;
    private RecycleBinMonitor? _recycleMonitor;
    private CancellationTokenSource _startup = new();
    private Task? _stopTask;
    private HashSet<string>? _projectedGroups;
    private int _generation;
    private bool _disposed, _stopping, _dirty, _projectionQueued, _displayChangePending;
    public bool Active { get; private set; }
    internal event Action? RecoveryExitRequested;
    internal event Action? ExitRequested;
    internal IReadOnlyCollection<PanelWindow> Windows => _windows.Values;
    internal NativePanelSession(WorkspaceViewModel workspace, string directory, INativeDesktopItems items, NativeSessionDependencies? dependencies = null)
    {
        _workspace = workspace; _directory = directory; _items = items; _dependencies = dependencies ?? new();
        _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        _timer.Tick += OnTick;
        _displayTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _displayTimer.Tick += OnDisplayTimerTick;
        if (_dependencies.ObserveChanges) Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplayChanged;
    }
    private bool Current(int generation) => !_disposed && !_stopping && generation == _generation;
    private HashSet<string> Groups() => _workspace.Service.State.Collections.SelectMany(c => c.ItemIds)
        .Where(id => _workspace.FindItem(id) is { Missing: false }).ToHashSet(StringComparer.Ordinal);
    private void Trace(string phase)
    {
        try { File.AppendAllText(Path.Combine(_directory, "session-lifecycle.log"), DateTimeOffset.Now.ToString("o") + " " + phase + Environment.NewLine); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    public async Task StartAsync()
    {
        if (_disposed || _stopping || Active) return;
        await _serial.WaitAsync(); Exception? failure = null; var exit = false;
        try
        {
            if (_disposed || _stopping || Active) return;
            var generation = ++_generation; _startup.Dispose(); _startup = new(); var token = _startup.Token;
            Directory.CreateDirectory(_directory); File.Delete(Path.Combine(_directory, "session-ready.json")); Trace("preparing");
            var lease = Path.Combine(_directory, "desktop-lease.json");
            if (File.Exists(lease))
            {
                if (!await _items.RestoreLeaseAsync(lease).WaitAsync(token)) throw new IOException("上次桌面会话尚未恢复，保留原生桌面。");
                File.Delete(lease);
            }
            for (var attempt = 0; ; attempt++)
            {
                try { await _items.EnsureSupportedAsync(_directory).WaitAsync(token); break; }
                catch (NativeDesktopInitializationException error) when (error.IsTimeout && attempt < _dependencies.InitializationRetryDelays.Count)
                {
                    Trace($"native-init-timeout attempt={attempt + 1} stage={error.Stage}");
                    await Task.Delay(_dependencies.InitializationRetryDelays[attempt], token);
                    if (!Current(generation)) return;
                }
            }
            if (!Current(generation)) return;
            _workspace.SetDisplays(_dependencies.Displays()); await _workspace.RefreshAsync().WaitAsync(token);
            if (!Current(generation)) return;
            _host = _dependencies.Host();
            _host.Prepare(lease); _items.SetJournal(_host.RecordNativeItems);
            _guard = _dependencies.Recovery(Path.Combine(AppContext.BaseDirectory, "Organizer.Recovery.exe"), lease);
            if (!_guard.IsAlive) throw new IOException("恢复进程没有就绪，保留原生桌面。");
            Active = true; _workspace.LayoutChanged += LayoutChanged;
            await UpdateProjectionAsync(generation);
            if (!Current(generation) || !Active) return;
            if (_dependencies.ObserveChanges)
            {
                var dispatcher = Application.Current.Dispatcher;
                _changes = new(() => dispatcher.BeginInvoke(() => { if (Current(generation)) _ = _workspace.RefreshAsync(); }));
                _recycleMonitor = new(() => dispatcher.BeginInvoke(() => { if (Current(generation)) _ = _workspace.RefreshRecycleIconAsync(); }));
            }
            if (_dependencies.Heartbeat) _timer.Start();
            File.WriteAllText(Path.Combine(_directory, "session-ready.json"), System.Text.Json.JsonSerializer.Serialize(new
                { ProcessId = Environment.ProcessId, ReadyAt = DateTimeOffset.Now, NativeItemsApplied = true, PanelMaterialReady = true, Material = "Translucent", ScenePresented = true }));
            Trace("ready");
            if (_displayChangePending)
            {
                _displayChangePending = false;
                ScheduleDisplayRefresh();
            }
        }
        catch (OperationCanceledException) when (_stopping || _disposed) { }
        catch (Exception error) { failure = error; exit = !await StopCoreAsync(); }
        finally { _serial.Release(); }
        if (exit) RecoveryExitRequested?.Invoke();
        if (failure is not null) _workspace.Report(failure);
    }
    private void LayoutChanged()
    {
        _dirty = true;
        UpdatePendingItems();
        QueueProjection();
    }
    private void UpdatePendingItems()
    {
        var groups = Groups();
        foreach (var item in _workspace.Items)
            item.IsNativePending = groups.Contains(item.Id) && _projectedGroups?.Contains(item.Id) != true;
    }
    private void QueueProjection()
    {
        if (_projectionQueued || !Active || _disposed || _stopping || _workspace.IsLayoutInteracting) return;
        _projectionQueued = true;
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
        {
            _projectionQueued = false;
            await PulseAsync();
        }));
    }
    private async void OnTick(object? sender, EventArgs args) => await PulseAsync();
    internal async Task PulseAsync()
    {
        if (!Active || _disposed || _stopping || _workspace.IsLayoutInteracting || !await _serial.WaitAsync(0)) return;
        var restart = false; var exit = false; var busy = false; Exception? failure = null;
        try
        {
            var generation = _generation;
            if (_host?.IsHealthy() != true || _guard?.IsAlive != true) { exit = !await StopCoreAsync(); restart = !exit; }
            else
            {
                _host.MaintainDesktopOrder();
                if (_dirty) { _dirty = false; await UpdateProjectionAsync(generation); }
            }
        }
        catch (OperationCanceledException) when (_stopping || _disposed) { }
        catch (NativeDesktopBusyException) { _dirty = true; busy = true; }
        catch (Exception error) { failure = error; exit = !await StopCoreAsync(); }
        finally { _serial.Release(); }
        if (exit) RecoveryExitRequested?.Invoke();
        else if (restart && !_disposed && !_stopping) await StartAsync();
        if (failure is not null) _workspace.Report(failure);
        if (_dirty && !busy) QueueProjection();
    }
    private async Task UpdateProjectionAsync(int generation)
    {
        if (!Current(generation) || !Active) return;
        if (_workspace.IsLayoutInteracting) { _dirty = true; return; }
        UpdatePendingItems();
        var needsFirstFrame = false;
        var wanted = _workspace.Panels.Select(p => p.Id).ToHashSet();
        foreach (var removed in _windows.Keys.Where(id => !wanted.Contains(id)).ToArray()) _windows[removed].CloseForSession();
        foreach (var panel in _workspace.Panels.ToArray())
        {
            var display = _workspace.ResolveDisplay(panel.Model.MonitorId);
            if (_windows.TryGetValue(panel.Id, out var existing)) existing.UpdateBounds(display);
            else { OpenPanel(panel, display); needsFirstFrame = true; }
        }
        if (needsFirstFrame || _windows.Values.Any(w => !w.HasRendered))
            await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        if (!Current(generation) || !Active) return;
        if (_workspace.IsLayoutInteracting) { _dirty = true; return; }
        if (_windows.Values.Any(w => !w.HasRendered || !w.HasSolidBackground) || _host?.IsHealthy() != true || _guard?.IsAlive != true)
            throw new IOException("分区材质、首帧或恢复看护尚未就绪，保留原生图标。");
        var groups = Groups();
        if (_projectedGroups is null || !_projectedGroups.SetEquals(groups))
        {
            if (App.TraceInteractions) Trace("projecting " + groups.Count);
            // One drop is one acknowledged transaction. Per-item transactions repeat
            // recovery snapshots, IPC and Explorer painting for every file in a batch.
            for (var attempt = 0; ; attempt++)
            {
                try { await _items.ApplyAsync(groups); break; }
                catch (NativeDesktopBusyException) when (attempt < 20) { await Task.Delay(50); }
            }
            _projectedGroups = groups;
            if (!Current(generation) || !Active) return;
            UpdatePendingItems();
            if (App.TraceInteractions && _items is NativeShellItems { LastApplyTiming: { } timing })
                Trace($"handoff-ms count={groups.Count} queue={timing.QueueMilliseconds:F2} journal={timing.JournalMilliseconds:F2} bridge={timing.BridgeMilliseconds:F2}");
            if (!groups.SetEquals(Groups())) { _dirty = true; return; }
        }
        if (!Current(generation) || !Active) return;
        UpdatePendingItems();
        if (!groups.SetEquals(Groups())) { _dirty = true; return; }
        foreach (var window in _windows.Values.ToArray()) window.SetItemsPresented(true);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        if (!Current(generation)) return;
        _host!.Commit();
        _tabIcons.Refresh(_workspace);
        if (App.TraceInteractions) Trace("presented");
    }
    private PanelWindow OpenPanel(PanelViewModel panel, PhysicalDisplay display)
    {
        if (!Active || _host is null || _disposed || _stopping) throw new InvalidOperationException("桌面会话已结束。");
        var tracePath = App.TraceInteractions ? Path.Combine(_directory, $"resize-trace-{panel.Id:N}.json") : null;
        var window = new PanelWindow(_workspace, panel, display, OpenPanel, tracePath);
        nint handle = 0;
        window.SetItemsPresented(_projectedGroups is not null);
        window.UngroupDropped += (ids, point) => _ = UngroupAsync(ids, point);
        window.ExitRequested += () => ExitRequested?.Invoke();
        window.MoveStarted += () => _host?.PromoteSurface(handle);
        window.DisplayDpiChanged += ScheduleDisplayRefresh;
        window.LayoutInteractionChanged += () =>
        {
            if (Active && !_workspace.IsLayoutInteracting) _tabIcons.Refresh(_workspace);
        };
        window.Closed += (_, _) =>
        {
            window.DisplayDpiChanged -= ScheduleDisplayRefresh;
            _host?.RemoveSurface(handle);
            _windows.Remove(panel.Id);
        };
        _windows.Add(panel.Id, window);
        try
        {
            window.Show(); window.UpdateLayout(); handle = window.Handle;
            _host.Attach(handle, window.PhysicalBounds);
            window.UpdateBounds(display);
            window.UpdateLayout();
            _host.PromoteSurface(handle); return window;
        }
        catch { window.CloseForSession(); throw; }
    }
    private async Task UngroupAsync(string[] ids, Organizer.Core.PointD point)
    {
        try { await _items.PlaceAsync(ids, point); if (Active && !_stopping) _workspace.Assign(ids, null); }
        catch (Exception error) { if (!_stopping && !_disposed) _workspace.Report(error); }
    }
    public Task StopAsync()
    {
        if (_stopTask is not null) return _stopTask;
        _stopping = true; Active = false; ++_generation; _startup.Cancel(); _timer.Stop(); _displayTimer.Stop();
        foreach (var window in _windows.Values.ToArray()) { window.SetItemsPresented(false); window.CancelInteraction(); }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); _stopTask = completion.Task;
        _ = StopSerializedAsync(completion); return completion.Task;
    }
    private async Task StopSerializedAsync(TaskCompletionSource completion)
    {
        var exit = false;
        try
        {
            await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            await _serial.WaitAsync();
            try { exit = !await StopCoreAsync(); }
            finally { _serial.Release(); }
            completion.SetResult();
        }
        catch (Exception error) { completion.SetException(error); }
        finally { _stopTask = null; _stopping = false; }
        if (exit) RecoveryExitRequested?.Invoke();
    }
    private async Task<bool> StopCoreAsync()
    {
        Active = false; ++_generation; _timer.Stop(); _displayTimer.Stop(); _workspace.LayoutChanged -= LayoutChanged;
        _tabIcons.Clear();
        _changes?.Dispose(); _changes = null; _recycleMonitor?.Dispose(); _recycleMonitor = null; File.Delete(Path.Combine(_directory, "session-ready.json"));
        foreach (var window in _windows.Values.ToArray()) window.SetItemsPresented(false);
        var restored = true;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try { await _items.RestoreAsync(); break; }
                catch (IOException) when (attempt < 12) { await Task.Delay(75); }
            }
        }
        catch (Exception error) { restored = false; Trace("restore-pending " + error.Message); }
        try { _host?.Release(restored); }
        finally
        {
            _host = null;
            var guard = _guard; _guard = null;
            if (guard is not null) { if (restored) await Task.Run(guard.Dispose); else guard.Detach(); }
            foreach (var window in _windows.Values.ToArray()) window.CloseForSession(); _windows.Clear();
            _projectedGroups = null;
            foreach (var item in _workspace.Items) item.IsNativePending = false;
            _workspace.Save(); Trace(restored ? "stopped" : "watchdog-required");
        }
        return restored;
    }
    private void DisplayChanged(object? sender, EventArgs args)
    {
        var app = Application.Current;
        if (_disposed || app is null) return;
        _ = app.Dispatcher.BeginInvoke(ScheduleDisplayRefresh);
    }
    private void ScheduleDisplayRefresh()
    {
        if (_disposed) return;
        if (_stopping || !Active) { _displayChangePending = true; return; }
        _displayTimer.Stop();
        _displayTimer.Start();
    }
    private async void OnDisplayTimerTick(object? sender, EventArgs args)
    {
        _displayTimer.Stop();
        await RefreshDisplaysAsync();
    }
    internal async Task RefreshDisplaysAsync()
    {
        if (_disposed || _stopping) return;
        if (!Active) { _displayChangePending = true; return; }
        if (_workspace.IsLayoutInteracting) { _displayChangePending = true; ScheduleDisplayRefresh(); return; }
        var restart = false; var exit = false; var shouldRefreshCatalog = false; Exception? failure = null;
        await _serial.WaitAsync();
        try
        {
            if (_disposed || _stopping || !Active) { _displayChangePending = true; return; }
            if (_workspace.IsLayoutInteracting) { _displayChangePending = true; ScheduleDisplayRefresh(); return; }
            if (_host?.IsHealthy() == true && _guard?.IsAlive == true)
            {
                var displays = _dependencies.Displays();
                if (displays.Count > 0)
                {
                    _displayChangePending = false;
                    _workspace.SetDisplays(displays);
                    await UpdateProjectionAsync(_generation);
                    shouldRefreshCatalog = true;
                }
            }
            else
            {
                exit = !await StopCoreAsync();
                restart = !exit;
            }
        }
        catch (OperationCanceledException) when (_stopping || _disposed) { }
        catch (NativeDesktopBusyException) { _dirty = true; QueueProjection(); }
        catch (Exception error) { failure = error; exit = !await StopCoreAsync(); }
        finally { _serial.Release(); }
        if (exit) RecoveryExitRequested?.Invoke();
        else if (restart && !_disposed && !_stopping) await StartAsync();
        else if (shouldRefreshCatalog && !_disposed && !_stopping && Active) _ = _workspace.RefreshAsync();
        if (failure is not null) _workspace.Report(failure);
    }
    public void Dispose() => _ = DisposeAsync();
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return; _disposed = true;
        _displayTimer.Stop();
        if (_dependencies.ObserveChanges) Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        await StopAsync(); _startup.Dispose();
    }
}
