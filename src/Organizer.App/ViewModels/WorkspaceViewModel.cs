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
    private int _catalogFailures, _eligibleSweepCount, _eligibleSmartPartitionCount;
    private string _smartPartitionTooltip = "点击预先查看每个图标去向，确认后再归入分区";
    private SmartPartitionPreviewViewModel? _smartPartitionPreview;
    private bool _openingSmartPreview;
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
    public int EligibleSmartPartitionCount => _eligibleSmartPartitionCount;
    public string SmartPartitionTooltip => _smartPartitionTooltip;
    public SmartPartitionPreviewViewModel? SmartPartitionPreview => _smartPartitionPreview;
    public bool HasSmartPartitionPreview => _smartPartitionPreview is not null;
    internal bool IsPresentedInPanel(string itemId)
        => Service.OwnerOf(itemId) is not null
            || (_smartPartitionPreview?.ContainsItem(itemId) == true);
    internal HashSet<string> PresentedItemIds()
    {
        var ids = Service.State.Collections
            .SelectMany(c => c.ItemIds)
            .Where(id => FindItem(id) is { Missing: false })
            .ToHashSet(StringComparer.Ordinal);
        if (_smartPartitionPreview is { } preview)
        {
            foreach (var row in preview.AllRows)
            {
                if (!row.Item.Missing) ids.Add(row.Id);
            }
        }
        return ids;
    }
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
        if (_disposed || _autoSweepRunning || !_catalogLoaded || IsLayoutInteracting || IsSelectionInteraction || HasSmartPartitionPreview) return;
        var settings = Service.State.AutoOrganize;
        if (!settings.Enabled || Service.FindInbox() is null) return;
        var now = DateTimeOffset.UtcNow;
        var owned = Service.State.Collections.SelectMany(c => c.ItemIds).ToHashSet(StringComparer.Ordinal);
        var ignored = settings.IgnoredItemIds.ToHashSet(StringComparer.Ordinal);
        var snapshot = _items.Values
            .Where(i => !i.Missing && i.Item.Kind != ItemKind.System && !AutoOrganizeEngine.IsIgnoredSystemOrTempFile(i.Item) && !owned.Contains(i.Id) && !ignored.Contains(i.Id))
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
            if (_disposed || IsLayoutInteracting || IsSelectionInteraction || HasSmartPartitionPreview) return;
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
    public (int AutoAssignedCount, int InboxCount) SmartPartitionDesktop()
    {
        var nonInboxCollections = Service.State.Collections.Where(c => !c.IsInbox).ToDictionary(c => c.Id);
        if (nonInboxCollections.Count == 0)
        {
            Status = "请先创建目标分区（如系统、开发、软件、文件）后再执行智能划分";
            return (0, 0);
        }

        var liveCatalog = _items.Values.Where(i => !i.Missing).ToDictionary(i => i.Id, i => i.Item, StringComparer.Ordinal);
        var plan = AutoOrganizeEngine.PlanSmartPartition(Service.State, liveCatalog, includeInboxItems: true, includeSystemItems: true);
        var existingInbox = Service.FindInbox();
        Guid? createdInboxId = null;
        var needsInboxPanel = existingInbox is null && plan.Any(m => !m.AutoAssigned);
        if (needsInboxPanel)
        {
            EnsureInboxPanel();
            existingInbox = Service.FindInbox()!;
            createdInboxId = existingInbox.Id;
        }

        var undoItems = new List<AutoOrganizeUndoItem>(plan.Count);
        var assignedByCollection = new Dictionary<Guid, int>();
        var autoAssignedCount = 0;
        var movedToInboxCount = 0;

        foreach (var move in plan)
        {
            var targetId = move.AutoAssigned ? move.TargetCollectionId : existingInbox?.Id;
            if (targetId is null) continue;
            var previousOwner = Service.OwnerOf(move.Item.Id);
            if (previousOwner == targetId) continue;

            if (_items.TryGetValue(move.Item.Id, out var vm)) vm.IsSelected = false;
            undoItems.Add(new AutoOrganizeUndoItem(move.Item.Id, previousOwner, targetId));
            Service.Assign([move.Item.Id], targetId);

            if (move.AutoAssigned)
            {
                autoAssignedCount++;
                assignedByCollection[targetId.Value] = assignedByCollection.GetValueOrDefault(targetId.Value) + 1;
            }
            else
            {
                movedToInboxCount++;
            }
        }

        var remainingInbox = existingInbox is null
            ? 0
            : existingInbox.ItemIds.Count(id => _items.TryGetValue(id, out var vm) && !vm.Missing);

        if (undoItems.Count > 0)
        {
            PushUndo(new($"智能划分 {undoItems.Count} 个项目", undoItems, CreatedInboxCollectionId: createdInboxId));
            SyncPanels(notifyGeometry: false);
            Changed();

            var parts = new List<string>(2);
            if (autoAssignedCount > 0)
            {
                var breakdown = string.Join("、", assignedByCollection
                    .OrderByDescending(p => p.Value)
                    .Select(p => $"{nonInboxCollections[p.Key].Name} {p.Value}"));
                parts.Add($"自动归入 {autoAssignedCount} 项（{breakdown}）");
            }
            if (movedToInboxCount > 0)
                parts.Add($"{movedToInboxCount} 项待确认已放入「{existingInbox!.Name}」");
            Status = "智能划分完成：" + string.Join("，", parts);
        }
        else if (remainingInbox > 0)
        {
            RefreshInboxSuggestions();
            Status = $"「{existingInbox!.Name}」中有 {remainingInbox} 个拿不准的项目，请按需选择分区";
        }
        else
        {
            RefreshInboxSuggestions();
            Status = "桌面项目均已按分区归类，无需再次划分";
        }

        if (remainingInbox > 0 && existingInbox is not null)
        {
            var host = Panels.FirstOrDefault(p => p.Model.CollectionIds.Contains(existingInbox.Id));
            if (host is not null)
            {
                if (host.IsCollapsed)
                {
                    var display = ResolveDisplay(host.Model.MonitorId);
                    host.ToggleCollapsed(display.Logical.WorkArea.Width, display.Logical.WorkArea.Height);
                }
                if (host.Active.Id != existingInbox.Id)
                    host.Tabs.FirstOrDefault(t => t.Id == existingInbox.Id)?.Select.Execute(null);
            }
        }

        return (autoAssignedCount, movedToInboxCount);
    }
    internal bool IsOpeningSmartPreview => _openingSmartPreview;
    public void OpenSmartPartitionPreview(string? monitorId = null, PointD? position = null)
    {
        _openingSmartPreview = true;
        try
        {
            var existingInbox = Service.FindInbox();
            Guid? autoCreatedInboxId = null;
            if (existingInbox is null)
            {
                EnsureInboxPanel(monitorId, position);
                existingInbox = Service.FindInbox()!;
                autoCreatedInboxId = existingInbox.Id;
            }
            else
            {
                var host = Panels.FirstOrDefault(p => p.Model.CollectionIds.Contains(existingInbox.Id));
                if (host is not null)
                {
                    if (host.IsCollapsed)
                    {
                        var display = ResolveDisplay(host.Model.MonitorId);
                        host.ToggleCollapsed(display.Logical.WorkArea.Width, display.Logical.WorkArea.Height);
                    }
                    if (host.Active.Id != existingInbox.Id)
                        host.Tabs.FirstOrDefault(t => t.Id == existingInbox.Id)?.Select.Execute(null);
                }
            }

            if (_smartPartitionPreview is null)
            {
                _smartPartitionPreview = new SmartPartitionPreviewViewModel(this, autoCreatedInboxId);
                _smartPartitionPreview.PropertyChanged += OnSmartPreviewPropertyChanged;
            }
            else
            {
                if (autoCreatedInboxId.HasValue)
                    _smartPartitionPreview.AutoCreatedInboxCollectionId = autoCreatedInboxId;
                _smartPartitionPreview.RebuildFromWorkspace();
            }

            ClearSelection();
            var previewHost = Panels.FirstOrDefault(p => p.IsActiveInbox);
            if (previewHost is { IsSearchOpen: true }) previewHost.CloseSearch();
            foreach (var panel in Panels) panel.NotifyInboxState();
            LayoutChanged?.Invoke();
            Status = _smartPartitionPreview.TotalCount > 0
                ? $"已打开智能划分预览（共 {_smartPartitionPreview.TotalCount} 项），确认后再归入分区"
                : _smartPartitionPreview.EmptyTitle;
        }
        finally { _openingSmartPreview = false; }
    }
    private void OnSmartPreviewPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SmartPartitionPreviewViewModel.FooterSummaryText))
        {
            foreach (var panel in Panels)
                if (panel.IsSmartPreviewActive) panel.Notify(nameof(panel.ItemCount));
        }
    }
    private void DetachSmartPreview(SmartPartitionPreviewViewModel preview)
    {
        preview.PropertyChanged -= OnSmartPreviewPropertyChanged;
        preview.ReleaseAllIcons();
    }
    public void CancelSmartPartitionPreview()
    {
        var preview = _smartPartitionPreview;
        if (preview is null) return;
        _smartPartitionPreview = null;
        DetachSmartPreview(preview);

        var deletedEmptyInbox = TryRemoveAutoCreatedEmptyInbox(preview.AutoCreatedInboxCollectionId);
        if (deletedEmptyInbox)
        {
            SyncPanels(notifyGeometry: false);
            Changed();
        }
        else
        {
            foreach (var panel in Panels) panel.NotifyInboxState();
            LayoutChanged?.Invoke();
        }
        Status = "已取消智能划分，未改动任何图标";
    }
    public (int AutoAssignedCount, int InboxCount) ConfirmSmartPartitionPreview()
    {
        var preview = _smartPartitionPreview;
        if (preview is null) return (0, 0);
        if (!preview.HasTargetCollections)
        {
            CancelSmartPartitionPreview();
            return (0, 0);
        }

        var nonInboxCollections = Service.State.Collections.Where(c => !c.IsInbox).ToDictionary(c => c.Id);
        var inbox = Service.FindInbox();
        var undoItems = new List<AutoOrganizeUndoItem>(preview.AllRows.Count);
        var assignedByCollection = new Dictionary<Guid, int>();
        var movedToCollection = 0;
        var movedToInbox = 0;

        foreach (var row in preview.AllRows)
        {
            if (row.Item.Missing) continue;
            Guid? targetId = row.DestinationKind switch
            {
                SmartPreviewDestinationKind.Collection when row.TargetCollectionId is { } cid && nonInboxCollections.ContainsKey(cid) => cid,
                SmartPreviewDestinationKind.Inbox when !row.IsSystemOrUserProfile => inbox?.Id,
                _ => null
            };
            if (targetId is null) continue;
            var previousOwner = Service.OwnerOf(row.Item.Id);
            if (previousOwner == targetId) continue;

            row.Item.IsSelected = false;
            if (row.IsUserOverridden && row.DestinationKind == SmartPreviewDestinationKind.Collection && !row.IsSystemOrUserProfile)
            {
                var rejected = row.InitialSuggestion?.CollectionId;
                AutoOrganizeEngine.RecordFeedback(Service.State, row.Item.Item, targetId.Value, rejected == targetId ? null : rejected);
            }
            undoItems.Add(new AutoOrganizeUndoItem(row.Item.Id, previousOwner, targetId));
            Service.Assign([row.Item.Id], targetId);

            if (inbox is not null && targetId == inbox.Id)
            {
                movedToInbox++;
            }
            else
            {
                movedToCollection++;
                assignedByCollection[targetId.Value] = assignedByCollection.GetValueOrDefault(targetId.Value) + 1;
            }
        }

        Guid? keptCreatedInboxId = null;
        if (preview.AutoCreatedInboxCollectionId is { } createdId)
        {
            if (!TryRemoveAutoCreatedEmptyInbox(createdId))
                keptCreatedInboxId = createdId;
        }

        _smartPartitionPreview = null;
        if (undoItems.Count > 0)
            PushUndo(new($"智能划分 {undoItems.Count} 个项目", undoItems, CreatedInboxCollectionId: keptCreatedInboxId));

        // Sync panels before releasing preview icon leases so icons that moved into visible rows stay warm without flickering.
        SyncPanels(notifyGeometry: false);
        DetachSmartPreview(preview);
        if (undoItems.Count > 0 || keptCreatedInboxId is null && preview.AutoCreatedInboxCollectionId.HasValue)
            Changed();

        if (undoItems.Count > 0)
        {
            var parts = new List<string>(2);
            if (movedToCollection > 0)
            {
                var breakdown = string.Join("、", assignedByCollection
                    .OrderByDescending(p => p.Value)
                    .Select(p => $"{nonInboxCollections[p.Key].Name} {p.Value}"));
                parts.Add($"归入 {movedToCollection} 项（{breakdown}）");
            }
            if (movedToInbox > 0 && inbox is not null)
                parts.Add($"{movedToInbox} 项留入「{inbox.Name}」");
            Status = "智能划分完成：" + string.Join("，", parts);
        }
        else
        {
            Status = "未移动任何项目";
        }
        return (movedToCollection, movedToInbox);
    }
    private bool TryRemoveAutoCreatedEmptyInbox(Guid? createdInboxId)
    {
        if (createdInboxId is not { } id) return false;
        var createdInbox = Service.State.Collections.FirstOrDefault(c => c.Id == id && c.IsInbox);
        if (createdInbox is null || createdInbox.ItemIds.Count > 0) return false;
        var hostPanel = Service.State.Panels.FirstOrDefault(p => p.CollectionIds.Contains(id));
        if (hostPanel is null || hostPanel.CollectionIds.Count != 1) return false;
        Service.DeleteCollection(id);
        return true;
    }
    private int CommitSweep(Collection inbox, IReadOnlyList<DesktopItem> candidates, DateTimeOffset now, bool manual)
    {
        if (candidates.Count == 0)
        {
            if (manual) Status = "桌面已经很整洁，没有可收拢的散落文件";
            RefreshInboxSuggestions();
            return 0;
        }
        Service.State.AutoOrganize.LastSweepUtc = now;

        if (!manual && Service.State.AutoOrganize.SmartAssignOnSweep && Service.State.Collections.Any(c => !c.IsInbox))
        {
            var liveCatalog = _items.Values.Where(i => !i.Missing).ToDictionary(i => i.Id, i => i.Item, StringComparer.Ordinal);
            var index = AutoOrganizeEngine.BuildIndex(Service.State, liveCatalog);
            var undoItems = new List<AutoOrganizeUndoItem>(candidates.Count);
            var autoCount = 0;
            var inboxCount = 0;
            foreach (var candidate in candidates)
            {
                var suggestion = AutoOrganizeEngine.Suggest(candidate, index);
                var targetId = suggestion is { IsHighConfidence: true } ? suggestion.CollectionId : inbox.Id;
                if (_items.TryGetValue(candidate.Id, out var vm)) vm.IsSelected = false;
                undoItems.Add(new AutoOrganizeUndoItem(candidate.Id, null, targetId));
                Service.Assign([candidate.Id], targetId);
                if (targetId == inbox.Id) inboxCount++; else autoCount++;
            }
            if (undoItems.Count > 0)
            {
                PushUndo(new($"定时智能收拢 {undoItems.Count} 个项目", undoItems));
                SyncPanels(notifyGeometry: false);
                Changed();
                Status = autoCount > 0
                    ? $"定时整理：自动归入 {autoCount} 项，{inboxCount} 项放入「{inbox.Name}」"
                    : $"已收拢 {inboxCount} 个散落文件到「{inbox.Name}」";
            }
            return undoItems.Count;
        }

        PushUndo(new(
            manual ? $"收拢 {candidates.Count} 个散落文件" : $"定时收拢 {candidates.Count} 个散落文件",
            candidates.Select(c => new AutoOrganizeUndoItem(c.Id, null, inbox.Id)).ToArray()));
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
        if (entry.CreatedInboxCollectionId is { } createdInboxId)
        {
            var createdInbox = Service.State.Collections.FirstOrDefault(c => c.Id == createdInboxId && c.IsInbox);
            if (createdInbox is not null && createdInbox.ItemIds.Count == 0)
            {
                var hostPanel = Service.State.Panels.FirstOrDefault(p => p.CollectionIds.Contains(createdInboxId));
                if (hostPanel is not null && hostPanel.CollectionIds.Count == 1)
                    Service.DeleteCollection(createdInboxId);
            }
        }
        SyncPanels(notifyGeometry: false);
        Changed();
        Status = skipped > 0
            ? $"已撤销：{entry.Description}（恢复 {restored} 项，跳过 {skipped} 项已变动或失效）"
            : "已撤销：" + entry.Description;
        return restored > 0;
    }
    public void UpdateAutoOrganizeSchedule(bool? enabled = null, int? intervalHours = null, int? countThreshold = null, bool clearIgnored = false, bool? smartAssignOnSweep = null)
    {
        var settings = Service.State.AutoOrganize;
        if (enabled is { } en) settings.Enabled = en;
        if (smartAssignOnSweep is { } smart) settings.SmartAssignOnSweep = smart;
        if (intervalHours is { } hours) settings.IntervalHours = Math.Clamp(hours, 0, 8760);
        if (countThreshold is { } count) settings.CountThreshold = Math.Clamp(count, 0, 10000);
        if (clearIgnored) Service.ClearIgnoredAutoCollect();
        RefreshInboxSuggestions();
        if (HasSmartPartitionPreview) LayoutChanged?.Invoke();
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
            _eligibleSweepCount = _items.Values.Count(i => !i.Missing && !AutoOrganizeEngine.IsSystemOrUserProfile(i.Item) && !AutoOrganizeEngine.IsIgnoredSystemOrTempFile(i.Item) && !owned.Contains(i.Id) && !ignored.Contains(i.Id));

            var catalog = _items.Values.Where(i => !i.Missing).ToDictionary(i => i.Id, i => i.Item, StringComparer.Ordinal);
            var index = AutoOrganizeEngine.BuildIndex(Service.State, catalog);
            var inbox = Service.FindInbox();
            var inboxIds = inbox is not null ? inbox.ItemIds.ToHashSet(StringComparer.Ordinal) : [];
            if (inbox is not null)
            {
                foreach (var id in inbox.ItemIds)
                {
                    if (_items.TryGetValue(id, out var item) && !item.Missing)
                    {
                        var suggestion = AutoOrganizeEngine.Suggest(item.Item, index);
                        item.SetSuggestion(suggestion);
                    }
                }
            }

            var plan = AutoOrganizeEngine.PlanSmartPartition(Service.State, catalog, index, includeInboxItems: true, includeSystemItems: true);
            var targets = TargetCollections;
            var targetNames = targets.ToDictionary(t => t.CollectionId, t => t.DisplayName);
            var countsByTarget = new Dictionary<Guid, int>();
            var toInboxCount = 0;
            var actionableSmart = 0;
            foreach (var move in plan)
            {
                if (move.AutoAssigned && move.TargetCollectionId is { } tid)
                {
                    actionableSmart++;
                    countsByTarget[tid] = countsByTarget.GetValueOrDefault(tid) + 1;
                }
                else
                {
                    toInboxCount++;
                    if (!inboxIds.Contains(move.Item.Id)) actionableSmart++;
                }
            }
            _eligibleSmartPartitionCount = actionableSmart;
            if (targets.Count == 0)
            {
                _smartPartitionTooltip = "请先创建目标分区（如系统、开发、软件、文件）后再预览智能划分";
            }
            else if (plan.Count == 0)
            {
                _smartPartitionTooltip = "桌面和待整理中的项目均已按分区归类";
            }
            else
            {
                var summaryParts = targets
                    .Select(t => (Name: targetNames[t.CollectionId], Count: countsByTarget.GetValueOrDefault(t.CollectionId)))
                    .Where(x => x.Count > 0)
                    .Select(x => $"{x.Name} {x.Count}")
                    .ToList();
                if (toInboxCount > 0) summaryParts.Add($"待整理 {toInboxCount}");
                _smartPartitionTooltip = $"点击预先查看每个图标去向（预计：{string.Join(" · ", summaryParts)}），确认后再归入分区";
            }
            if (_smartPartitionPreview is not null)
            {
                var inboxVisible = inbox is not null && Service.State.Panels.Any(p => p.ActiveCollectionId == inbox.Id && !p.IsCollapsed);
                if (!inboxVisible && !_openingSmartPreview)
                {
                    var stale = _smartPartitionPreview;
                    _smartPartitionPreview = null;
                    DetachSmartPreview(stale);
                    TryRemoveAutoCreatedEmptyInbox(stale.AutoCreatedInboxCollectionId);
                }
                else
                {
                    _smartPartitionPreview.RebuildFromWorkspace();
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
    public void Dispose()
    {
        _disposed = true;
        _save.Stop(); _catalogRetry.Stop(); _autoSweepTimer.Stop();
        if (_smartPartitionPreview is not null)
        {
            var preview = _smartPartitionPreview;
            _smartPartitionPreview = null;
            DetachSmartPreview(preview);
            TryRemoveAutoCreatedEmptyInbox(preview.AutoCreatedInboxCollectionId);
        }
        Save();
    }
}
