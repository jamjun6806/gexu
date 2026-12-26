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
    public double TileWidth => IsList ? Width - 28 : 100;
    public double TileHeight => IsList ? Math.Max(34, IconSize + 10) : 100;
    public string Title => Active.Name;
    public Collection Active => _owner.Service.GetCollection(_dragPreviewCollection is { } id && Model.CollectionIds.Contains(id) ? id : Model.ActiveCollectionId);
    public ObservableCollection<TabViewModel> Tabs { get; } = [];
    public ObservableCollection<IconRow> Rows { get; } = [];
    public int AvailableItemCount => Active.ItemIds.Count(id => _owner.FindItem(id) is { Missing: false });
    public bool IsEmpty => !HasSearch && AvailableItemCount == 0;
    public string ItemCount => HasSearch ? $"匹配 {Rows.Sum(row => row.Items.Count)} / {AvailableItemCount} 个项目" : AvailableItemCount + " 个项目";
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
                    _dragPreviewCollection = null;
                    Model.ActiveCollectionId = id;
                    RefreshActiveCollection();
                    _owner.Changed();
                }));
        }
        RefreshActiveCollection();
    }
    internal bool PreviewDragCollection(Guid id)
    {
        if (!Model.CollectionIds.Contains(id) || Active.Id == id) return false;
        _dragPreviewCollection = id; RefreshActiveCollection(); return true;
    }
    internal void FinishDragCollection(bool commit, Guid? target = null)
    {
        if (_dragPreviewCollection is null) return;
        var next = target is { } selected && Model.CollectionIds.Contains(selected) ? selected : Active.Id;
        _dragPreviewCollection = null;
        if (commit && Model.CollectionIds.Contains(next)) Model.ActiveCollectionId = next;
        RefreshActiveCollection();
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
    internal void CommitGeometry(string monitor, RectD bounds, double maxWidth, double maxHeight)
    {
        var before = Bounds; var next = WorkspaceService.ClampPanel(bounds, IsCollapsed, maxWidth, maxHeight);
        if (before == next && Model.MonitorId == monitor) return;
        Model.MonitorId = monitor; Model.Bounds = next;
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
        _owner.Service.SetPanelCollapsed(Id, !IsCollapsed, width, height);
        if (IsCollapsed) CloseSearch();
        foreach (var property in new[] { nameof(IsCollapsed), nameof(Height), nameof(CanResize), nameof(CollapseHint), nameof(X), nameof(Y), nameof(Bounds), nameof(VisibleBounds) }) Notify(property);
        _owner.Changed(); _owner.RebuildPanels();
    }
    public void UpdateAppearance()
    { Notify(nameof(Background)); Notify(nameof(SurfaceBackground)); Notify(nameof(FontSize)); Notify(nameof(IconSize)); Notify(nameof(Locked)); Notify(nameof(LockHint)); Notify(nameof(CanResize)); RebuildRows(); _owner.Changed(); }
    public void ToggleLocked() { Model.Locked = !Locked; UpdateAppearance(); }
}
