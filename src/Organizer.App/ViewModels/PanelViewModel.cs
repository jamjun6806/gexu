using System.Collections.ObjectModel;
using System.Windows.Media;
using Organizer.Core;

namespace Organizer.App.ViewModels;

public sealed record IconRow(IReadOnlyList<ItemViewModel> Items);
public sealed class TabViewModel(Collection model, Action select) : ObservableObject
{
    private bool _isActive;
    public Collection Model { get; } = model;
    public Guid Id => Model.Id;
    public string Name => Model.Name;
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
    public RelayCommand Select { get; } = new(select);
}

public sealed class PanelViewModel : ObservableObject
{
    internal const byte SurfaceAlpha = 96;
    private readonly WorkspaceViewModel _owner;
    private string? _contentSignature;
    private Guid? _dragPreviewCollection;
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
        var signature = string.Join("|", Active.Id, Model.View,
            string.Join(";", Model.CollectionIds.Select(id => id + ":" + _owner.Service.GetCollection(id).Name)),
            string.Join(";", Active.ItemIds.Select(id => id + ":" + _owner.FindItem(id)?.Name + ":" + _owner.FindItem(id)?.Missing)));
        if (_contentSignature == signature) return;
        _contentSignature = signature;
        Tabs.Clear();
        foreach (var id in Model.CollectionIds)
        {
            var tabId = id;
            Tabs.Add(new(_owner.Service.GetCollection(id), () => { if (HasSearch) _owner.ClearSelection(); _dragPreviewCollection = null; Model.ActiveCollectionId = tabId; Rebuild(); _owner.Changed(); }) { IsActive = Active.Id == id });
        }
        RebuildRows(); Notify(nameof(Title)); Notify(nameof(IsEmpty)); Notify(nameof(ItemCount)); Notify(nameof(Background)); Notify(nameof(SurfaceBackground));
    }
    internal bool PreviewDragCollection(Guid id)
    {
        if (!Model.CollectionIds.Contains(id) || Active.Id == id) return false;
        _dragPreviewCollection = id; RefreshDragPreview(); return true;
    }
    internal void FinishDragCollection(bool commit, Guid? target = null)
    {
        if (_dragPreviewCollection is null) return;
        var next = target is { } selected && Model.CollectionIds.Contains(selected) ? selected : Active.Id;
        _dragPreviewCollection = null;
        if (commit && Model.CollectionIds.Contains(next)) Model.ActiveCollectionId = next;
        RefreshDragPreview();
        if (commit) _owner.Changed();
    }
    private void RefreshDragPreview()
    {
        _contentSignature = null;
        foreach (var tab in Tabs) tab.IsActive = tab.Id == Active.Id;
        RebuildRows(); Notify(nameof(Title)); Notify(nameof(IsEmpty)); Notify(nameof(ItemCount));
    }
    public void RebuildRows()
    {
        var columns = Model.View == ItemView.List ? 1 : Math.Max(1, (int)((Width - 28) / 100));
        var items = Active.ItemIds.Select(_owner.FindItem).Where(x => x is { Missing: false }).Cast<ItemViewModel>().ToArray();
        if (HasSearch)
        {
            var matches = items.Where(item => item.Name.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var item in items.Except(matches)) item.IsSelected = false;
            items = matches;
        }
        var chunks = items.Chunk(columns).ToArray();
        if (Rows.Count != chunks.Length || Rows.Where((row, index) => !row.Items.SequenceEqual(chunks[index])).Any())
        {
            Rows.Clear(); foreach (var chunk in chunks) Rows.Add(new(chunk));
        }
        Notify(nameof(IsEmpty)); Notify(nameof(ItemCount)); Notify(nameof(HasSearch)); Notify(nameof(HasNoSearchResults));
        Notify(nameof(IsList)); Notify(nameof(TileWidth)); Notify(nameof(TileHeight));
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
