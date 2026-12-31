using System.Collections.ObjectModel;
using System.Windows.Media;
using Organizer.Core;

namespace Organizer.App.ViewModels;

public sealed record IconRow(IReadOnlyList<ItemViewModel> Items)
{
    public ItemViewModel First => Items[0];
}
public sealed class TabViewModel(Collection model, Action select) : ObservableObject
{
    private bool _isActive;
    public Collection Model { get; } = model;
    public Guid Id => Model.Id;
    public string Name { get; } = model.Name;
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
    public RelayCommand Select { get; } = new(select);
}

public sealed class PanelViewModel : ObservableObject
{
    internal const byte SurfaceAlpha = 96;
    private readonly WorkspaceViewModel _owner;
    private string? _displayedTitle;
    private (int Total, int Visible, bool Searching)? _counts;
    private (bool List, double Width, double Height)? _tileLayout;
    private Guid? _dragPreviewCollection;
    private sealed class ListSlot : ObservableObject
    {
        private ItemViewModel? _first;
        public ItemViewModel? First { get => _first; set => Set(ref _first, value); }
    }
    private ListSlot[]? _slots;
    public System.Collections.IEnumerable DisplayRows => _slots is null ? Rows : _slots;
    private bool _isMergeTarget;
    private bool _isSearchOpen;
    private string _searchText = "";
    public PanelViewModel(Panel model, WorkspaceViewModel owner) { Model = model; _owner = owner; Rebuild(); }
    public Panel Model { get; }
    public RectD Bounds => Model.Bounds;
    public RectD VisibleBounds => Bounds with { Height = Height };
    public Guid Id => Model.Id;
    public double X => Model.Bounds.X;
    public double Y => Model.Bounds.Y;
    public double Width => Model.Bounds.Width;
    public double Height => IsCollapsed ? Panel.CollapsedHeight : Model.Bounds.Height;
    public bool IsCollapsed => Model.IsCollapsed;
    public bool CanResize => !Locked && !IsCollapsed;
    public string CollapseHint => IsCollapsed ? "展开分区" : "折叠分区";
    public bool IsSearchOpen { get => _isSearchOpen; private set => Set(ref _isSearchOpen, value); }
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value)) return;
            _owner.ClearSelection(); RebuildRows();
        }
    }
    public bool HasSearch => !string.IsNullOrWhiteSpace(SearchText);
    public bool HasNoSearchResults => HasSearch && Rows.Count == 0;
    public bool IsMergeTarget { get => _isMergeTarget; set { if (Set(ref _isMergeTarget, value)) Notify(nameof(FrameBrush)); } }
    public Brush FrameBrush => IsMergeTarget ? Brushes.Silver : new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
    public string LockHint => Locked ? "解锁分区" : "锁定分区";
    public double FontSize => Model.FontSize;
    public double IconSize => Model.IconSize;
    public bool Locked => Model.Locked;
    public bool IsList => Model.View == ItemView.List;
    public bool IsActiveInbox => Active.IsInbox;
    public bool IsSmartPreviewActive => IsActiveInbox && _owner.HasSmartPartitionPreview;
    public bool CanOpenSearch => !IsSmartPreviewActive;
    public SmartPartitionPreviewViewModel? SmartPreview => IsActiveInbox ? _owner.SmartPartitionPreview : null;
    public bool ShowInboxRowActions => IsActiveInbox && IsList;
    public string SmartPartitionButtonText => _owner.EligibleSmartPartitionCount > 0 ? $"智能划分 ({_owner.EligibleSmartPartitionCount})" : "智能划分";
    public string SmartPartitionTooltip => _owner.SmartPartitionTooltip;
    public int EligibleSweepCount => _owner.EligibleManualSweepCount;
    public string SweepButtonText => EligibleSweepCount > 0 ? $"收拢散落 ({EligibleSweepCount})" : "收拢散落";
    public int SuggestedItemCount => IsActiveInbox ? Active.ItemIds.Count(id => _owner.FindItem(id) is { Missing: false, HasSuggestion: true }) : 0;
    public bool CanAcceptAllSuggestions => SuggestedItemCount > 0;
    public string AcceptAllButtonText => SuggestedItemCount > 0 ? $"按建议分入 ({SuggestedItemCount})" : "按建议分入";
    public bool CanUndoAutoOrganize => _owner.CanUndoAutoOrganize;
    public string UndoHint => _owner.UndoHint;
    public string ScheduleSummary
    {
        get
        {
            var s = _owner.AutoOrganize;
            if (!s.Enabled) return "定时:关闭";
            if (s.IntervalHours == 6) return "定时:6小时";
            if (s.IntervalHours == 24) return "定时:每天";
            if (s.IntervalHours == 72) return "定时:3天";
            if (s.IntervalHours > 0) return $"定时:{s.IntervalHours}h";
            if (s.CountThreshold > 0) return $"满{s.CountThreshold}个";
            return "仅手动";
        }
    }
    public string EmptyTitle => IsActiveInbox ? "桌面很整洁" : "把桌面图标拖到这里";
    public string EmptySubtitle => IsActiveInbox ? "点上方“收拢散落”整理未分组文件\n或等待定时自动收拢" : "只改变分组，文件位置不变";
    public double TileWidth => IsList ? Width - 28 : 100;
    public double TileHeight => IsList ? Math.Max(34, IconSize + 10) : 100;
    public string Title => Active.Name;
    public Collection Active => _owner.Service.GetCollection(_dragPreviewCollection is { } id && Model.CollectionIds.Contains(id) ? id : Model.ActiveCollectionId);
    public ObservableCollection<TabViewModel> Tabs { get; } = [];
    public ObservableCollection<IconRow> Rows { get; } = [];
    public int AvailableItemCount => Active.ItemIds.Count(id => _owner.FindItem(id) is { Missing: false });
    public bool IsEmpty => !HasSearch && AvailableItemCount == 0;
    public string ItemCount
    {
        get
        {
            if (IsSmartPreviewActive && SmartPreview is { } preview) return preview.FooterSummaryText;
            if (HasSearch) return $"匹配 {Rows.Sum(row => row.Items.Count)} / {AvailableItemCount} 个项目";
            if (IsActiveInbox)
            {
                var suggested = SuggestedItemCount;
                return suggested > 0 ? $"{AvailableItemCount} 个待整理 · {suggested} 个有建议" : $"{AvailableItemCount} 个待整理";
            }
            return AvailableItemCount + " 个项目";
        }
    }
    internal void NotifyInboxState()
    {
        Notify(nameof(IsActiveInbox));
        Notify(nameof(IsSmartPreviewActive));
        Notify(nameof(CanOpenSearch));
        Notify(nameof(SmartPreview));
        Notify(nameof(ShowInboxRowActions));
        Notify(nameof(SmartPartitionButtonText));
        Notify(nameof(SmartPartitionTooltip));
        Notify(nameof(EligibleSweepCount));
        Notify(nameof(SweepButtonText));
        Notify(nameof(SuggestedItemCount));
        Notify(nameof(CanAcceptAllSuggestions));
        Notify(nameof(AcceptAllButtonText));
        Notify(nameof(CanUndoAutoOrganize));
        Notify(nameof(UndoHint));
        Notify(nameof(ScheduleSummary));
        Notify(nameof(EmptyTitle));
        Notify(nameof(EmptySubtitle));
        Notify(nameof(ItemCount));
    }
    public void OpenSearch() => IsSearchOpen = true;
    public void CloseSearch() { SearchText = ""; IsSearchOpen = false; }
    public Brush Background
        => BackgroundBrush((byte)(Model.Opacity * 255));
    public Brush SurfaceBackground => BackgroundBrush(SurfaceAlpha);
    private Brush BackgroundBrush(byte alpha)
    {
        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(Model.Color); } catch (FormatException) { color = Color.FromRgb(30, 30, 30); }
        color.A = alpha; var brush = new SolidColorBrush(color); brush.Freeze(); return brush;
    }
    public void Rebuild()
    {
        // File changes must not recreate tab buttons or cancel a pending title gesture.
        if (Tabs.Count != Model.CollectionIds.Count ||
            Tabs.Where((tab, index) => tab.Id != Model.CollectionIds[index] || tab.Name != tab.Model.Name).Any())
        {
            Tabs.Clear();
            foreach (var id in Model.CollectionIds)
                Tabs.Add(new(_owner.Service.GetCollection(id), () =>
                {
                    if (HasSearch) _owner.ClearSelection();
                    var leavingInbox = IsSmartPreviewActive && !_owner.IsOpeningSmartPreview
                        && _owner.Service.FindInbox()?.Id != id;
                    _dragPreviewCollection = null;
                    Model.ActiveCollectionId = id;
                    RefreshActiveCollection();
                    if (leavingInbox) _owner.CancelSmartPartitionPreview();
                    else NotifyInboxState();
                    _owner.Changed();
                }));
        }
        RefreshActiveCollection();
    }
    internal bool PreviewDragCollection(Guid id)
    {
        if (!Model.CollectionIds.Contains(id) || Active.Id == id) return false;
        _dragPreviewCollection = id; RefreshActiveCollection(); NotifyInboxState(); return true;
    }
    internal void FinishDragCollection(bool commit, Guid? target = null)
    {
        if (_dragPreviewCollection is null) return;
        var wasPreviewHost = _owner.HasSmartPartitionPreview && !_owner.IsOpeningSmartPreview
            && _owner.Service.FindInbox()?.Id is { } inboxId && Model.ActiveCollectionId == inboxId;
        var next = target is { } selected && Model.CollectionIds.Contains(selected) ? selected : Active.Id;
        _dragPreviewCollection = null;
        if (commit && Model.CollectionIds.Contains(next)) Model.ActiveCollectionId = next;
        RefreshActiveCollection();
        var leavingInbox = commit && wasPreviewHost && _owner.Service.FindInbox()?.Id != Model.ActiveCollectionId;
        if (leavingInbox) _owner.CancelSmartPartitionPreview();
        else NotifyInboxState();
        if (commit) _owner.Changed();
    }
    private void RefreshActiveCollection()
    {
        var active = Active.Id;
        foreach (var tab in Tabs) tab.IsActive = tab.Id == active;
        RebuildRows();
        if (_displayedTitle != Title) { _displayedTitle = Title; Notify(nameof(Title)); }
    }
    public void RebuildRows()
    {
        var columns = IsList ? 1 : Math.Max(1, (int)((Width - 28) / 100));
        var query = SearchText.Trim();
        var ids = Active.ItemIds;
        var items = new List<ItemViewModel>(ids.Count);
        var total = 0;
        foreach (var id in ids)
        {
            if (_owner.FindItem(id) is not { Missing: false } item) continue;
            total++;
            if (query.Length == 0 || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) items.Add(item);
            else item.IsSelected = false;
        }
        UpdateRows(items, columns);
        UpdateListSlots(items);
        var counts = (total, items.Count, query.Length > 0);
        if (_counts != counts)
        {
            _counts = counts;
            Notify(nameof(IsEmpty)); Notify(nameof(ItemCount)); Notify(nameof(HasSearch)); Notify(nameof(HasNoSearchResults));
        }
        var layout = (IsList, TileWidth, TileHeight);
        if (_tileLayout != layout)
        {
            _tileLayout = layout;
            Notify(nameof(IsList)); Notify(nameof(TileWidth)); Notify(nameof(TileHeight));
        }
    }
    private void UpdateListSlots(List<ItemViewModel> items)
    {
        // Only short, tabbed lists need spare rows. Keep the actual model rows
        // dense for search, hit testing, drag/drop and selection.
        const int limit = 32;
        var size = IsList && Tabs.Count > 1 && items.Count <= limit
            ? Math.Min(limit, Math.Max(_slots?.Length ?? 0, Tabs.Max(tab => tab.Model.ItemIds.Count))) : 0;
        var changed = size != (_slots?.Length ?? 0);
        if (changed) _slots = size == 0 ? null : Enumerable.Range(0, size).Select(_ => new ListSlot()).ToArray();
        if (_slots is not null)
            for (var i = 0; i < _slots.Length; i++) _slots[i].First = i < items.Count ? items[i] : null;
        if (changed) Notify(nameof(DisplayRows));
    }

    private void UpdateRows(List<ItemViewModel> items, int columns)
    {
        // Keep both sides of an insertion intact, including virtualized rows off screen.
        bool Matches(int oldIndex, int newIndex)
        {
            var row = Rows[oldIndex].Items;
            var start = newIndex * columns;
            if (row.Count != Math.Min(columns, items.Count - start)) return false;
            for (var i = 0; i < row.Count; i++)
                if (row[i] != items[start + i]) return false;
            return true;
        }
        var first = 0;
        var oldEnd = Rows.Count;
        var newEnd = (items.Count + columns - 1) / columns;
        while (first < oldEnd && first < newEnd && Matches(first, first)) first++;
        while (oldEnd > first && newEnd > first && Matches(oldEnd - 1, newEnd - 1)) { oldEnd--; newEnd--; }
        if (items.Count == 0 && Rows.Count > 0) { Rows.Clear(); return; }
        for (var i = oldEnd - 1; i >= newEnd; i--) Rows.RemoveAt(i);
        for (var i = first; i < newEnd; i++)
        {
            if (i < oldEnd && Matches(i, i)) continue;
            var start = i * columns;
            var row = new IconRow(items.GetRange(start, Math.Min(columns, items.Count - start)));
            if (i < oldEnd) Rows[i] = row;
            else Rows.Insert(i, row);
        }
    }
    public void Move(double dx, double dy, double maxWidth, double maxHeight)
    {
        if (Locked) return;
        CommitGeometry(Model.MonitorId, Bounds with { X = X + dx, Y = Y + dy }, maxWidth, maxHeight);
    }
    public void Resize(double dx, double dy, double maxWidth, double maxHeight)
    {
        if (Locked) return;
        CommitGeometry(Model.MonitorId, Bounds with { Width = Width + dx, Height = Height + dy }, maxWidth, maxHeight);
    }
    internal void CommitGeometry(string monitor, RectD bounds, double maxWidth, double maxHeight, bool preservePreferred = false)
    {
        var before = Bounds; var next = WorkspaceService.ClampPanel(bounds, IsCollapsed, maxWidth, maxHeight);
        var clearPreferred = !preservePreferred && (Model.PreferredMonitorId is not null || Model.PreferredBounds is not null);
        if (before == next && Model.MonitorId == monitor && !clearPreferred) return;
        Model.MonitorId = monitor; Model.Bounds = next;
        if (!preservePreferred)
        {
            Model.PreferredMonitorId = null; Model.PreferredBounds = null;
        }
        if (before.X != next.X) Notify(nameof(X)); if (before.Y != next.Y) Notify(nameof(Y));
        if (before.Width != next.Width) Notify(nameof(Width)); if (before.Height != next.Height) Notify(nameof(Height));
        if (before.Width != next.Width)
        {
            if (IsList) Notify(nameof(TileWidth)); else RebuildRows();
        }
        Notify(nameof(Bounds)); Notify(nameof(VisibleBounds)); _owner.Changed();
    }
    public void ToggleCollapsed(double width, double height)
    {
        var wasPreview = IsSmartPreviewActive;
        _owner.Service.SetPanelCollapsed(Id, !IsCollapsed, width, height);
        if (IsCollapsed) CloseSearch();
        foreach (var property in new[] { nameof(IsCollapsed), nameof(Height), nameof(CanResize), nameof(CollapseHint), nameof(X), nameof(Y), nameof(Bounds), nameof(VisibleBounds) }) Notify(property);
        _owner.Changed();
        if (IsCollapsed && wasPreview) _owner.CancelSmartPartitionPreview();
        _owner.RebuildPanels();
    }
    public void UpdateAppearance()
    { Notify(nameof(Background)); Notify(nameof(SurfaceBackground)); Notify(nameof(FontSize)); Notify(nameof(IconSize)); Notify(nameof(Locked)); Notify(nameof(LockHint)); Notify(nameof(CanResize)); RebuildRows(); _owner.Changed(); }
    public void ToggleLocked() { Model.Locked = !Locked; UpdateAppearance(); }
}
