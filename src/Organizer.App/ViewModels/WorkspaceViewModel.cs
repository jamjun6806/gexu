using System.Collections.ObjectModel;
using System.Windows.Threading;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App.ViewModels;

public sealed class WorkspaceViewModel : ObservableObject, IDisposable
{
    private readonly IWorkspaceStore _store;
    private readonly IDesktopCatalog _catalog;
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly DispatcherTimer _save;
    private readonly DispatcherTimer _catalogRetry;
    private bool _checkingRecycle, _recycleRefreshPending;
    private int _catalogFailures;
    private readonly Dictionary<string, ItemViewModel> _items = new(StringComparer.Ordinal);
    private bool _disposed;
    private int _layoutInteractions;
    private bool _refreshPending, _pendingNativeLayout;
    private bool _warmingIcons, _warmupPending;
    private bool _catalogLoaded;
    private int _selectionInteractions;
    internal bool IsSelectionInteraction => _selectionInteractions > 0;
    internal void BeginSelectionInteraction() => _selectionInteractions++;
    internal void EndSelectionInteraction() { if (_selectionInteractions > 0) _selectionInteractions--; }
    public bool IsLayoutInteracting => _layoutInteractions > 0;
    private string _status = "准备就绪";
    public WorkspaceService Service { get; }
    public IShellActions Shell { get; }
    public IconProvider Icons { get; }
    public ObservableCollection<PanelViewModel> Panels { get; } = [];
    public IEnumerable<ItemViewModel> Items => _items.Values;
    public IReadOnlyList<PhysicalDisplay> Displays { get; private set; } = [];
    public string Status { get => _status; set => Set(ref _status, value); }
    public event Action? LayoutChanged;
    internal event Action? DragFeedbackEnded;
    public event Action<string>? Error;
    public event Action<Exception>? ErrorDetail;
    public event Action<Exception>? Diagnostic;

    public WorkspaceViewModel(WorkspaceService service, IWorkspaceStore store, IDesktopCatalog catalog, IShellActions shell, IconProvider icons)
    {
        Service = service; _store = store; _catalog = catalog; Shell = shell; Icons = icons;
        _save = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
        _save.Tick += (_, _) => { _save.Stop(); Save(); };
        _catalogRetry = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
        _catalogRetry.Tick += (_, _) => { _catalogRetry.Stop(); _ = RefreshAsync(); };
    }
    public ItemViewModel? FindItem(string id) => _items.GetValueOrDefault(id);
    public void SetDisplays(IReadOnlyList<PhysicalDisplay> displays) { Displays = displays; Service.ClampToDisplays(displays.Select(x => x.Logical).ToArray()); RebuildPanels(); }
    public async Task RefreshAsync(bool adoptNativeLayout = false)
    {
        if (IsLayoutInteracting) { _refreshPending = true; _pendingNativeLayout |= adoptNativeLayout; return; }
        if (_disposed) return;
        if (!await _refresh.WaitAsync(0)) { _refreshPending = true; _pendingNativeLayout |= adoptNativeLayout; return; }
        try
        {
            var items = await _catalog.ReadAsync();
            _catalogFailures = 0; _catalogRetry.Stop();
            if (_disposed) return;
            if (IsLayoutInteracting) { _refreshPending = true; _pendingNativeLayout |= adoptNativeLayout; return; }
            // A periodic reconciliation must not restart icon work, layout or persistence
            // when the Shell snapshot is identical. Order is not part of file identity.
            if (_catalogLoaded && !adoptNativeLayout && items.Count == _items.Values.Count(i => !i.Missing)
                && items.All(item => _items.TryGetValue(item.Id, out var old) && !old.Missing && old.Item == item)) return;
            var nativeLayoutChanged = adoptNativeLayout && items.Any(item => item.OriginalPosition is not null
                && _items.TryGetValue(item.Id, out var old) && old.Item.OriginalPosition != item.OriginalPosition);
            foreach (var item in items)
            {
                if (Service.State.Items.ContainsKey(item.Id) || item.OriginalPosition is not { } position) continue;
                var display = Displays.FirstOrDefault(d => d.Bounds.Contains((int)position.X, (int)position.Y)) ?? Displays.First();
                Service.State.Items[item.Id] = new() { Id = item.Id, LastLocation = item.Location, MonitorId = display.Id, Position = new((position.X - display.WorkingArea.X) / display.Scale, (position.Y - display.WorkingArea.Y) / display.Scale) };
            }
            Service.Reconcile(items, Displays.Select(x => x.Logical).ToArray());
            if (nativeLayoutChanged)
            {
                foreach (var item in items.Where(i => i.OriginalPosition is not null && Service.OwnerOf(i.Id) is null))
                {
                    var position = item.OriginalPosition!;
                    var display = Displays.FirstOrDefault(d => d.Bounds.Contains((int)position.X, (int)position.Y)) ?? Displays.First();
                    var point = new PointD((position.X - display.WorkingArea.X) / display.Scale, (position.Y - display.WorkingArea.Y) / display.Scale);
                    if (_items.TryGetValue(item.Id, out var existing)) existing.Move(display.Id, point);
                }
                Service.ClampToDisplays(Displays.Select(x => x.Logical).ToArray());
            }
            var present = items.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (_items.TryGetValue(item.Id, out var existing)) existing.Update(item);
                else _items[item.Id] = new(item, Service.State.Items[item.Id]);
            }
            foreach (var id in Service.State.Collections.SelectMany(c => c.ItemIds))
            {
                if (present.Contains(id)) continue;
                if (_items.TryGetValue(id, out var missing)) missing.MarkMissing();
                else if (Service.State.Items.TryGetValue(id, out var state)) _items[id] = new(new(id, state.LastLocation, Path.GetFileName(state.LastLocation), ItemKind.File), state, true);
            }
            foreach (var key in _items.Keys.Where(id => !present.Contains(id) && Service.OwnerOf(id) is null).ToArray()) _items.Remove(key);
            _catalogLoaded = true;
            _ = RefreshRecycleIconAsync();
            RebuildPanels(); QueueIconWarmup(); Status = $"{items.Count} 个桌面项目 · {Panels.Count} 个分区"; Changed();
        }
        catch (DesktopCatalogChangedException e) when (_catalogLoaded)
        {
            // A failed/partial enumeration is not evidence that files disappeared.
            Diagnostic?.Invoke(e); Status = "桌面列表正在更新，保留当前分区";
            if (++_catalogFailures <= 2) _catalogRetry.Start();
        }
        catch (DesktopCatalogChangedException) { throw; }
        catch (Exception e) { Report(e); }
        finally
        {
            _refresh.Release();
            if (_refreshPending && !IsLayoutInteracting && !_disposed)
            {
                var adopt = _pendingNativeLayout; _refreshPending = _pendingNativeLayout = false;
                _ = Dispatcher.CurrentDispatcher.BeginInvoke(() => _ = RefreshAsync(adopt), DispatcherPriority.Background);
            }
        }
    }
    internal async Task RefreshRecycleIconAsync()
    {
        if (_disposed) return;
        if (_checkingRecycle) { _recycleRefreshPending = true; return; }
        _checkingRecycle = true;
        try
        {
            do
            {
                _recycleRefreshPending = false;
                var item = _items.Values.FirstOrDefault(i => !i.Missing && i.Item.Kind == ItemKind.System && IconProvider.IsRecycleBin(i.Location));
                if (item is null) return;
                var full = await Icons.RecycleBinFullAsync();
                if (!_disposed && full is { } value && _items.TryGetValue(item.Id, out var current) && ReferenceEquals(item, current))
                    await item.UpdateRecycleIconAsync(Icons, value);
            } while (_recycleRefreshPending && !_disposed);
        }
        catch (Exception e) when (e is IOException or System.Runtime.InteropServices.ExternalException or ObjectDisposedException) { Diagnostic?.Invoke(e); }
        finally { _checkingRecycle = false; }
    }
    public void RebuildPanels()
    {
        var byId = Panels.ToDictionary(p => p.Id);
        foreach (var removed in Panels.Where(p => !Service.State.Panels.Contains(p.Model)).ToArray()) Panels.Remove(removed);
        foreach (var model in Service.State.Panels)
        {
            if (byId.TryGetValue(model.Id, out var panel)) { panel.Rebuild(); panel.Notify(nameof(panel.X)); panel.Notify(nameof(panel.Y)); panel.Notify(nameof(panel.Width)); panel.Notify(nameof(panel.Height)); }
            else Panels.Add(new(model, this));
        }
        LayoutChanged?.Invoke();
    }
    private async void QueueIconWarmup()
    {
        _warmupPending = true;
        if (_warmingIcons || _disposed) return;
        _warmingIcons = true;
        try
        {
            while (_warmupPending && !_disposed)
            {
                _warmupPending = false;
                var grouped = Service.State.Collections.SelectMany(c => c.ItemIds).ToHashSet(StringComparer.Ordinal);
                // One outstanding extraction, grouped items first; never enqueue a whole
                // desktop of Shell work ahead of an icon requested by the visible viewport.
                foreach (var item in _items.Values.Where(i => !i.Missing).OrderByDescending(i => grouped.Contains(i.Id)).Take(512).ToArray())
                {
                    if (_disposed || _warmupPending) break;
                    await item.LoadIconAsync(Icons);
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
            }
        }
        finally { _warmingIcons = false; }
    }
    public void CreatePanel(string name, string? monitorId = null, PointD? position = null)
    {
        var display = Displays.FirstOrDefault(d => d.Id == monitorId) ?? Displays.First();
        Service.CreatePanel(name, display.Id, WorkspaceService.Clamp(new(position?.X ?? 170 + Panels.Count * 24, position?.Y ?? 80 + Panels.Count * 24, 420, 440), display.Logical.WorkArea.Width, display.Logical.WorkArea.Height));
        RebuildPanels(); Changed();
    }
    public void CreateDefaultPanel(string? monitorId = null, PointD? position = null)
    {
        var names = Service.State.Collections.Select(c => c.Name).ToHashSet();
        var name = "待命名分区";
        for (var i = 2; names.Contains(name); i++) name = "待命名分区 " + i;
        CreatePanel(name, monitorId, position);
    }
    internal PanelViewModel? FindMergeTarget(Guid source, PointD screenPoint)
    {
        return Panels.Reverse().FirstOrDefault(panel => panel.Id != source && !panel.Locked && Displays.Any(display =>
            display.Id == panel.Model.MonitorId && IsTitleMergeArea(panel.Width,
                new((screenPoint.X - display.WorkingArea.X) / display.Scale - panel.X,
                    (screenPoint.Y - display.WorkingArea.Y) / display.Scale - panel.Y))));
    }
    internal static bool IsTitleMergeArea(double width, PointD point) => point.X >= 64 && point.X < width - 64 && point.Y >= 6 && point.Y < 32;
    internal void PreviewMerge(Guid? target) { foreach (var panel in Panels) panel.IsMergeTarget = panel.Id == target; }
    internal void EndDragFeedback() { PreviewMerge(null); DragFeedbackEnded?.Invoke(); }
    internal void MergePanels(Guid source, Guid target)
    { Service.MergePanels(source, target); RebuildPanels(); Changed(); }
    public void Assign(IEnumerable<string> ids, Guid? target, string? monitor = null, PointD? position = null, int? index = null)
    {
        var array = ids.ToArray(); Service.Assign(array, target, index);
        if (target is null && monitor is not null && position is not null)
        {
            var count = 0;
            foreach (var id in array) if (_items.TryGetValue(id, out var item)) { item.Move(monitor, new(position.X + count * 16, position.Y + count * 16)); count++; }
            Service.ClampToDisplays(Displays.Select(x => x.Logical).ToArray());
        }
        RebuildPanels(); QueueIconWarmup(); Changed();
    }
    public async Task ImportAsync(IEnumerable<string> locations, Guid? target, string monitor, PointD point, int? index = null)
    {
        var imported = new List<string>(); var createdShortcut = false;
        foreach (var path in locations)
        {
            var matches = _items.Values.Where(i => i.Location.Equals(path, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 0)
            {
                // A replacement can reuse the same path while old, missing
                // identities still belong to a category. Recheck the current
                // file identity instead of reviving whichever path appears first.
                var currentId = await Task.Run(() => DesktopCatalog.Identity(path, ItemKind.File));
                var existing = matches.FirstOrDefault(i => !i.Missing && i.Id == currentId);
                if (existing is not null) { imported.Add(existing.Id); continue; }
            }
            var shortcut = await Shell.CreateDesktopShortcutAsync(path);
            createdShortcut = true;
            var id = await Task.Run(() => DesktopCatalog.Identity(shortcut, ItemKind.File));
            if (!Service.State.Items.TryGetValue(id, out var state))
                Service.State.Items[id] = state = new ItemState { Id = id, LastLocation = shortcut, MonitorId = monitor, Position = point };
            else state.LastLocation = shortcut;
            var kind = Directory.Exists(shortcut) ? ItemKind.Folder : Path.GetExtension(shortcut).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(shortcut).Equals(".url", StringComparison.OrdinalIgnoreCase) ? ItemKind.Shortcut : ItemKind.File;
            var name = kind == ItemKind.Shortcut ? Path.GetFileNameWithoutExtension(shortcut) : Path.GetFileName(shortcut);
            var current = new DesktopItem(id, shortcut, name, kind);
            if (_items.TryGetValue(id, out var known)) known.Update(current);
            else _items[id] = new(current, state);
            imported.Add(id);
        }
        Assign(imported, target, monitor, point, index);
        // Existing desktop files already have stable identities and cached icons.
        if (createdShortcut) await RefreshAsync();
    }
    public void Select(ItemViewModel item, bool additive)
    {
        if (!additive && item.IsSelected) return;
        if (!additive) foreach (var existing in _items.Values) existing.IsSelected = false;
        item.IsSelected = additive ? !item.IsSelected : true;
    }
    public void ClearSelection() { foreach (var item in Items) item.IsSelected = false; }
    internal void ClearSelection(IEnumerable<ItemViewModel> items) { foreach (var item in items) item.IsSelected = false; }
    internal void SelectOnly(ItemViewModel item)
    { foreach (var existing in _items.Values) existing.IsSelected = existing == item; }
    public ItemViewModel[] Selected() => Items.Where(i => i.IsSelected && !i.Missing).ToArray();
    internal void BeginLayoutInteraction() { _layoutInteractions++; _save.Stop(); }
    internal void EndLayoutInteraction()
    {
        if (_layoutInteractions == 0) return;
        if (--_layoutInteractions > 0 || _disposed) return;
        Changed();
        if (_refreshPending)
        {
            var adopt = _pendingNativeLayout; _refreshPending = _pendingNativeLayout = false;
            Dispatcher.CurrentDispatcher.BeginInvoke(() => _ = RefreshAsync(adopt), DispatcherPriority.Background);
        }
    }
    public void Changed() { _save.Stop(); if (!IsLayoutInteracting) _save.Start(); }
    public void Save()
    {
        try { _store.Save(Service.State); }
        catch (Exception e) { Report(e); }
    }
    public void Report(Exception e) { Status = e.Message; ErrorDetail?.Invoke(e); Error?.Invoke(e.Message); }
    public void Dispose() { _disposed = true; _save.Stop(); _catalogRetry.Stop(); Save(); }
}
