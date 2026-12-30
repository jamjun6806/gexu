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
    private readonly DispatcherTimer _autoSweepTimer;
    private readonly Stack<AutoOrganizeUndoEntry> _undoStack = new();
    private const int MaxUndoEntries = 10;
    private bool _checkingRecycle, _recycleRefreshPending, _autoSweepRunning, _refreshingSuggestions;
    private int _catalogFailures, _eligibleSweepCount;
    private readonly Dictionary<string, ItemViewModel> _items = new(StringComparer.Ordinal);
    private bool _disposed;
    private int _layoutInteractions;
    private bool _refreshPending, _pendingNativeLayout;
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
        _autoSweepTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(5) };
        _autoSweepTimer.Tick += (_, _) => TryAutoSweep();
        _autoSweepTimer.Start();
    }
    public AutoOrganizeSettings AutoOrganize => Service.State.AutoOrganize;
    public bool CanUndoAutoOrganize => _undoStack.Count > 0;
    public string UndoHint => _undoStack.Count > 0 ? "撤销：" + _undoStack.Peek().Description : "暂无可撤销操作";
    public int EligibleManualSweepCount => _eligibleSweepCount;
    public IReadOnlyList<(Guid CollectionId, string DisplayName, string CollectionName)> TargetCollections
    {
        get
        {
            var targets = Service.State.Collections.Where(c => !c.IsInbox).ToList();
            var nameCounts = targets.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            var seenNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var list = new List<(Guid, string, string)>(targets.Count);
            foreach (var panel in Service.State.Panels)
            {
                foreach (var id in panel.CollectionIds)
                {
                    var col = targets.FirstOrDefault(c => c.Id == id);
                    if (col is null) continue;
                    string display;
                    if (nameCounts.GetValueOrDefault(col.Name) > 1)
                    {
                        var ordinal = seenNames.GetValueOrDefault(col.Name) + 1;
                        seenNames[col.Name] = ordinal;
                        display = $"{col.Name}（{ordinal}）";
                    }
                    else display = col.Name;
                    list.Add((col.Id, display, col.Name));
                }
            }
            return list;
        }
    }
    private static DateTimeOffset? GetFileLastActivityUtc(string location)
    {
        try
        {
            if (File.Exists(location))
            {
                var created = File.GetCreationTimeUtc(location);
                var modified = File.GetLastWriteTimeUtc(location);
                return new DateTimeOffset(created > modified ? created : modified, TimeSpan.Zero);
            }
            if (Directory.Exists(location))
            {
                var created = Directory.GetCreationTimeUtc(location);
                var modified = Directory.GetLastWriteTimeUtc(location);
                return new DateTimeOffset(created > modified ? created : modified, TimeSpan.Zero);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }
    private void PushUndo(AutoOrganizeUndoEntry entry)
    {
        if (_undoStack.Count >= MaxUndoEntries)
        {
            var kept = _undoStack.Take(MaxUndoEntries - 1).Reverse().ToArray();
            _undoStack.Clear();
            foreach (var old in kept) _undoStack.Push(old);
        }
        _undoStack.Push(entry);
    }
    private async void TryAutoSweep()
    {
        if (_disposed || _autoSweepRunning || !_catalogLoaded || IsLayoutInteracting || IsSelectionInteraction) return;
        var settings = Service.State.AutoOrganize;
        if (!settings.Enabled || Service.FindInbox() is null) return;
        var now = DateTimeOffset.UtcNow;
        var owned = Service.State.Collections.SelectMany(c => c.ItemIds).ToHashSet(StringComparer.Ordinal);
        var ignored = settings.IgnoredItemIds.ToHashSet(StringComparer.Ordinal);
        var snapshot = _items.Values
            .Where(i => !i.Missing && i.Item.Kind != ItemKind.System && !owned.Contains(i.Id) && !ignored.Contains(i.Id))
            .Select(i => i.Item)
            .ToArray();
        if (snapshot.Length == 0) return;

        var intervalDue = settings.IntervalHours > 0
            && (settings.LastSweepUtc is null || now - settings.LastSweepUtc.Value >= TimeSpan.FromHours(settings.IntervalHours));
        var thresholdPossible = settings.CountThreshold > 0 && snapshot.Length >= settings.CountThreshold;
        if (!intervalDue && !thresholdPossible) return;

        _autoSweepRunning = true;
        try
        {
            var grace = settings.RecentFileGraceMinutes;
            Dictionary<string, DateTimeOffset?>? timestamps = null;
            if (grace > 0)
            {
                timestamps = await Task.Run(() =>
                {
                    var map = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
                    foreach (var item in snapshot) map[item.Id] = GetFileLastActivityUtc(item.Location);
                    return map;
                });
            }
            if (_disposed || IsLayoutInteracting || IsSelectionInteraction) return;
            var inbox = Service.FindInbox();
            if (inbox is null || !Service.State.AutoOrganize.Enabled) return;
            var checkTime = DateTimeOffset.UtcNow;
            var liveById = _items.Values.Where(i => !i.Missing).ToDictionary(i => i.Id, i => i.Item, StringComparer.Ordinal);
            var candidates = AutoOrganizeEngine.SelectSweepCandidates(
                Service.State,
                snapshot.Where(s => liveById.ContainsKey(s.Id)).Select(s => liveById[s.Id]),
                path =>
                {
                    if (timestamps is null) return checkTime;
                    var match = snapshot.FirstOrDefault(s => string.Equals(s.Location, path, StringComparison.Ordinal));
                    return match is not null && timestamps.TryGetValue(match.Id, out var ts) ? ts : null;
                },
                checkTime,
                manual: false);
            if (!AutoOrganizeEngine.ShouldAutoSweep(Service.State, candidates.Count, checkTime)) return;
            CommitSweep(inbox, candidates, checkTime, manual: false);
        }
        finally { _autoSweepRunning = false; }
    }
    internal PhysicalDisplay ResolveDisplay(string? monitorId)
    {
        if (Displays.Count == 0) throw new InvalidOperationException("没有可用显示器。");
        var matched = WorkspaceService.MatchDisplay(Displays.Select(d => d.Logical).ToArray(), monitorId);
        return matched is not null ? Displays.First(d => string.Equals(d.Id, matched.Id, StringComparison.OrdinalIgnoreCase)) : Displays[0];
    }
    public PanelViewModel EnsureInboxPanel(string? monitorId = null, PointD? position = null)
    {
        var display = ResolveDisplay(monitorId);
        var existing = Service.FindInbox();
        RectD? bounds = null;
        if (existing is null)
        {
            var x = position?.X ?? Math.Max(24, display.Logical.WorkArea.Width - 468);
            var y = position?.Y ?? 48;
            bounds = WorkspaceService.Clamp(new(x, y, 440, 480), display.Logical.WorkArea.Width, display.Logical.WorkArea.Height);
        }
        var (panelModel, _, _) = Service.EnsureInbox(display.Id, bounds);
        RebuildPanels();
        var panelVm = Panels.Single(p => p.Id == panelModel.Id);
        if (panelVm.IsCollapsed)
            panelVm.ToggleCollapsed(display.Logical.WorkArea.Width, display.Logical.WorkArea.Height);
        Changed();
        return panelVm;
    }
    private int CommitSweep(Collection inbox, IReadOnlyList<DesktopItem> candidates, DateTimeOffset now, bool manual)
    {
        if (candidates.Count == 0)
        {
            if (manual) Status = "桌面已经很整洁，没有可收拢的散落文件";
            RefreshInboxSuggestions();
            return 0;
        }
        PushUndo(new(
            manual ? $"收拢 {candidates.Count} 个散落文件" : $"定时收拢 {candidates.Count} 个散落文件",
            candidates.Select(c => new AutoOrganizeUndoItem(c.Id, null, inbox.Id)).ToArray()));
        Service.State.AutoOrganize.LastSweepUtc = now;
        Assign(candidates.Select(c => c.Id), inbox.Id, recordHabit: false);
        Status = $"已收拢 {candidates.Count} 个散落文件到「{inbox.Name}」";
        return candidates.Count;
    }
    public int SweepDesktopToInbox(bool manual, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var inbox = Service.FindInbox();
        if (inbox is null)
        {
            if (!manual) return 0;
            EnsureInboxPanel();
            inbox = Service.FindInbox()!;
        }
        var candidates = AutoOrganizeEngine.SelectSweepCandidates(
            Service.State, _items.Values.Where(i => !i.Missing).Select(i => i.Item), GetFileLastActivityUtc, now, manual);
        if (!manual && !AutoOrganizeEngine.ShouldAutoSweep(Service.State, candidates.Count, now)) return 0;
        return CommitSweep(inbox, candidates, now, manual);
    }
    public bool MoveInboxItemToCollection(ItemViewModel item, Guid targetCollectionId)
    {
        if (item.Missing) return false;
        var target = Service.State.Collections.FirstOrDefault(c => c.Id == targetCollectionId);
        if (target is null || target.IsInbox) return false;
        var previousOwner = Service.OwnerOf(item.Id);
        if (previousOwner == targetCollectionId) return false;
        var rejected = item.SuggestedCollectionId;
        item.IsSelected = false;
        PushUndo(new($"归入「{target.Name}」", [new AutoOrganizeUndoItem(item.Id, previousOwner, targetCollectionId)]));
        AutoOrganizeEngine.RecordFeedback(Service.State, item.Item, targetCollectionId, rejected);
        Assign([item.Id], targetCollectionId, recordHabit: false);
        Status = $"已将「{item.Name}」转入「{target.Name}」并记住习惯";
        return true;
    }
    public int AcceptAllInboxSuggestions()
    {
        var inbox = Service.FindInbox();
        if (inbox is null) return 0;
        RefreshInboxSuggestions();
        var pairs = new List<(ItemViewModel Item, Guid TargetId)>();
        foreach (var id in inbox.ItemIds.ToArray())
        {
            if (FindItem(id) is not { Missing: false, HasSuggestion: true } item) continue;
            var targetId = item.SuggestedCollectionId!.Value;
            if (Service.State.Collections.Any(c => c.Id == targetId && !c.IsInbox))
                pairs.Add((item, targetId));
        }
        if (pairs.Count == 0) return 0;
        PushUndo(new($"按建议分入 {pairs.Count} 个项目", pairs.Select(p => new AutoOrganizeUndoItem(p.Item.Id, inbox.Id, p.TargetId)).ToArray()));
        foreach (var (item, targetId) in pairs)
        {
            item.IsSelected = false;
            AutoOrganizeEngine.RecordFeedback(Service.State, item.Item, targetId);
            Service.Assign([item.Id], targetId);
        }
        SyncPanels(notifyGeometry: false);
        Changed();
        Status = $"已按建议分入 {pairs.Count} 个项目";
        return pairs.Count;
    }
    public int RestoreAllInboxToDesktop()
    {
        var inbox = Service.FindInbox();
        if (inbox is null) return 0;
        var items = inbox.ItemIds
            .Select(FindItem)
            .OfType<ItemViewModel>()
            .Where(item => !item.Missing)
            .ToArray();
        if (items.Length == 0) return 0;
        PushUndo(new($"全部放回桌面 ({items.Length} 项)", items.Select(i => new AutoOrganizeUndoItem(i.Id, inbox.Id, null)).ToArray()));
        foreach (var item in items) item.IsSelected = false;
        Service.Assign(items.Select(i => i.Id), null);
        SyncPanels(notifyGeometry: false);
        Changed();
        Status = $"已将待整理中 {items.Length} 个项目全部放回桌面";
        return items.Length;
    }
    public void RestoreFromInboxToDesktop(ItemViewModel item, bool ignoreFutureAutoCollect)
    {
        if (item.Missing) return;
        var previousOwner = Service.OwnerOf(item.Id);
        IReadOnlyList<string>? addedIgnored = null;
        if (ignoreFutureAutoCollect)
        {
            if (!Service.State.AutoOrganize.IgnoredItemIds.Contains(item.Id, StringComparer.Ordinal))
            {
                Service.AddIgnoredAutoCollect(item.Id);
                addedIgnored = [item.Id];
            }
        }
        item.IsSelected = false;
        PushUndo(new(
            ignoreFutureAutoCollect ? $"放回桌面并永不收拢「{item.Name}」" : $"放回桌面「{item.Name}」",
            [new AutoOrganizeUndoItem(item.Id, previousOwner, null)],
            addedIgnored));
        Assign([item.Id], null, recordHabit: false);
        Status = ignoreFutureAutoCollect
            ? $"已放回桌面并设为永不自动收拢：{item.Name}"
            : $"已将「{item.Name}」放回桌面";
    }
    public bool UndoLastAutoOrganize()
    {
        if (_undoStack.Count == 0) return false;
        var entry = _undoStack.Pop();
        if (entry.AddedIgnoredIds is not null)
        {
            foreach (var ignoredId in entry.AddedIgnoredIds)
                Service.State.AutoOrganize.IgnoredItemIds.RemoveAll(id => string.Equals(id, ignoredId, StringComparison.Ordinal));
        }
        var validCollections = Service.State.Collections.Select(c => c.Id).ToHashSet();
        var restored = 0;
        var skipped = 0;
        foreach (var record in entry.Items)
        {
            if (!_items.TryGetValue(record.ItemId, out var item) || item.Missing) { skipped++; continue; }
            if (Service.OwnerOf(record.ItemId) != record.ExpectedCurrentCollectionId) { skipped++; continue; }
            if (record.PreviousCollectionId is { } prev && !validCollections.Contains(prev)) { skipped++; continue; }
            item.IsSelected = false;
            Service.Assign([record.ItemId], record.PreviousCollectionId);
            restored++;
        }
        SyncPanels(notifyGeometry: false);
        Changed();
        Status = skipped > 0
            ? $"已撤销：{entry.Description}（恢复 {restored} 项，跳过 {skipped} 项已变动或失效）"
            : "已撤销：" + entry.Description;
        return restored > 0;
    }
    public void UpdateAutoOrganizeSchedule(bool? enabled = null, int? intervalHours = null, int? countThreshold = null, bool clearIgnored = false)
    {
        var settings = Service.State.AutoOrganize;
        if (enabled is { } en) settings.Enabled = en;
        if (intervalHours is { } hours) settings.IntervalHours = Math.Clamp(hours, 0, 8760);
        if (countThreshold is { } count) settings.CountThreshold = Math.Clamp(count, 0, 10000);
        if (clearIgnored) Service.ClearIgnoredAutoCollect();
        RefreshInboxSuggestions();
        Changed();
    }
    public void RefreshInboxSuggestions()
    {
        if (_refreshingSuggestions) return;
        _refreshingSuggestions = true;
        try
        {
            var owned = Service.State.Collections.SelectMany(c => c.ItemIds).ToHashSet(StringComparer.Ordinal);
            var ignored = Service.State.AutoOrganize.IgnoredItemIds.ToHashSet(StringComparer.Ordinal);
            _eligibleSweepCount = _items.Values.Count(i => !i.Missing && i.Item.Kind != ItemKind.System && !owned.Contains(i.Id) && !ignored.Contains(i.Id));

            var inbox = Service.FindInbox();
            if (inbox is not null)
            {
                var catalog = _items.Values.Where(i => !i.Missing).ToDictionary(i => i.Id, i => i.Item, StringComparer.Ordinal);
                var index = AutoOrganizeEngine.BuildIndex(Service.State, catalog);
                foreach (var id in inbox.ItemIds)
                {
                    if (_items.TryGetValue(id, out var item) && !item.Missing)
                        item.SetSuggestion(AutoOrganizeEngine.Suggest(item.Item, index));
                }
            }
            foreach (var panel in Panels) panel.NotifyInboxState();
        }
        finally { _refreshingSuggestions = false; }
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
            RebuildPanels(); Status = $"{items.Count} 个桌面项目 · {Panels.Count} 个分区"; Changed();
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
                    await item.UpdateRecycleIconAsync(value);
            } while (_recycleRefreshPending && !_disposed);
        }
        catch (Exception e) when (e is IOException or System.Runtime.InteropServices.ExternalException or ObjectDisposedException) { Diagnostic?.Invoke(e); }
        finally { _checkingRecycle = false; }
    }
    public void RebuildPanels() => SyncPanels(notifyGeometry: true);
    private void SyncPanels(bool notifyGeometry)
    {
        var byId = Panels.ToDictionary(p => p.Id);
        foreach (var removed in Panels.Where(p => !Service.State.Panels.Contains(p.Model)).ToArray()) Panels.Remove(removed);
        foreach (var model in Service.State.Panels)
        {
            if (!byId.TryGetValue(model.Id, out var panel)) { Panels.Add(new(model, this)); continue; }
            panel.Rebuild();
            if (!notifyGeometry) continue;
            panel.Notify(nameof(panel.X)); panel.Notify(nameof(panel.Y));
            panel.Notify(nameof(panel.Width)); panel.Notify(nameof(panel.Height));
        }
        RefreshInboxSuggestions();
        LayoutChanged?.Invoke();
    }
    public void CreatePanel(string name, string? monitorId = null, PointD? position = null)
    {
        var display = ResolveDisplay(monitorId);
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
            display.Id == ResolveDisplay(panel.Model.MonitorId).Id && IsTitleMergeArea(panel.Width,
                new((screenPoint.X - display.WorkingArea.X) / display.Scale - panel.X,
                    (screenPoint.Y - display.WorkingArea.Y) / display.Scale - panel.Y))));
    }
    internal static bool IsTitleMergeArea(double width, PointD point) => point.X >= 64 && point.X < width - 64 && point.Y >= 6 && point.Y < 32;
    internal void PreviewMerge(Guid? target) { foreach (var panel in Panels) panel.IsMergeTarget = panel.Id == target; }
    internal void EndDragFeedback() { PreviewMerge(null); DragFeedbackEnded?.Invoke(); }
    internal void MergePanels(Guid source, Guid target)
    { Service.MergePanels(source, target); RebuildPanels(); Changed(); }
    public void Assign(IEnumerable<string> ids, Guid? target, string? monitor = null, PointD? position = null, int? index = null, bool recordHabit = true)
    {
        var array = ids.Distinct(StringComparer.Ordinal).ToArray();
        var targetCollection = target is { } targetId ? Service.State.Collections.FirstOrDefault(c => c.Id == targetId) : null;
        var inboxId = Service.FindInbox()?.Id;
        foreach (var id in array)
        {
            var previousOwner = Service.OwnerOf(id);
            if (previousOwner != target && _items.TryGetValue(id, out var movingItem))
                movingItem.IsSelected = false;
            if (recordHabit && targetCollection is { IsInbox: false } && previousOwner != targetCollection.Id
                && _items.TryGetValue(id, out var item) && !item.Missing)
            {
                var rejected = previousOwner == inboxId ? item.SuggestedCollectionId : null;
                AutoOrganizeEngine.RecordFeedback(Service.State, item.Item, targetCollection.Id, rejected);
            }
        }
        Service.Assign(array, target, index);
        if (target is null && monitor is not null && position is not null)
        {
            var count = 0;
            foreach (var id in array) if (_items.TryGetValue(id, out var item)) { item.Move(monitor, new(position.X + count * 16, position.Y + count * 16)); count++; }
            Service.ClampToDisplays(Displays.Select(x => x.Logical).ToArray());
        }
        // A drop can target a newly created model, but does not resize existing panels.
        SyncPanels(notifyGeometry: false);
        Changed();
    }
    public async Task ImportAsync(IEnumerable<string> locations, Guid? target, string monitor, PointD point, int? index = null)
    {
        var paths = locations.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var imported = new List<string>(paths.Length); var createdShortcut = false;
        // Resolve all known paths in one background pass. After the await, check
        // the current record again in case the catalog changed during the drop.
        var knownPaths = _items.Values.Select(item => item.Location).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var identities = await Task.Run(() => paths.Where(knownPaths.Contains)
            .ToDictionary(path => path, path => DesktopCatalog.Identity(path, ItemKind.File), StringComparer.OrdinalIgnoreCase));
        foreach (var path in paths)
        {
            if (_disposed) return;
            if (identities.TryGetValue(path, out var currentId) && FindItem(currentId) is { Missing: false } existing
                && existing.Location.Equals(path, StringComparison.OrdinalIgnoreCase))
            {
                imported.Add(currentId); continue;
            }
            var shortcut = await Shell.CreateDesktopShortcutAsync(path);
            createdShortcut = true;
            var (id, isFolder) = await Task.Run(() => (DesktopCatalog.Identity(shortcut, ItemKind.File), Directory.Exists(shortcut)));
            if (_disposed) return;
            if (!Service.State.Items.TryGetValue(id, out var state))
                Service.State.Items[id] = state = new ItemState { Id = id, LastLocation = shortcut, MonitorId = monitor, Position = point };
            else state.LastLocation = shortcut;
            var kind = isFolder ? ItemKind.Folder : Path.GetExtension(shortcut).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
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
    public void Dispose() { _disposed = true; _save.Stop(); _catalogRetry.Stop(); _autoSweepTimer.Stop(); Save(); }
}
