using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

public partial class PanelControl
{
    private DispatcherTimer? _dragFeedbackTimer;
    private IDataObject? _hoverData;
    private DropFormats _hoverFormats;
    private (DragDropEffects Allowed, DragDropEffects Accepted, DropFormats Formats)? _lastDragOver;
    private string? _lastDragTrace;

    private readonly record struct DropFormats(bool Tab, bool Internal, bool Files, bool Shell)
    {
        internal bool IsFileDrag => !Tab && (Internal || Files || Shell);
        internal bool IsShellOnly => Shell && !Tab && !Internal && !Files;
        internal static DropFormats Read(IDataObject data) => new(
            data.GetDataPresent(SurfaceWindow.TabFormat),
            data.GetDataPresent(SurfaceWindow.ItemFormat),
            data.GetDataPresent(DataFormats.FileDrop),
            data.GetDataPresent(Organizer.Windows.ShellDropReader.Format));
    }

    internal DragDropEffects UpdateDropFeedback(IDataObject data, DragDropEffects allowed, Point point, DependencyObject? source)
    {
        var workspace = Surface.Workspace;
        if (!ReferenceEquals(_hoverData, data))
        {
            // Clear the previous target only when feedback ownership changes.
            workspace.EndDragFeedback();
            _hoverFormats = DropFormats.Read(data);
            _hoverData = data;
        }

        var formats = _hoverFormats;
        var accepted = FileDropEffect(formats, allowed);
        var hoverTabId = FindTab(source)?.Id;
        var blockedByPreview = Panel.IsSmartPreviewActive && formats.IsFileDrag && (hoverTabId is null || hoverTabId == Panel.Active.Id);
        if (blockedByPreview) accepted = DragDropEffects.None;
        var acceptsFile = formats.IsFileDrag && accepted != DragDropEffects.None;
        var acceptsMerge = formats.Tab && accepted == DragDropEffects.Move && !Panel.Locked
            && WorkspaceViewModel.IsTitleMergeArea(Panel.Width, new(point.X, point.Y));
        Panel.IsMergeTarget = acceptsMerge;
        UpdateDragTabHover(acceptsFile, acceptsFile ? hoverTabId : null);
        ShowInsertion(acceptsFile && !Panel.IsSmartPreviewActive ? FindInsertion(point, source) : null);

        if (formats.Tab && !acceptsMerge) accepted = DragDropEffects.None;
        var state = (allowed, accepted, formats);
        if (App.TraceInteractions && (_lastDragOver is not { } previous || previous != state))
        {
            _lastDragOver = state;
            TraceDrag($"over allowed={allowed} accepted={accepted} shell={formats.Shell} files={formats.Files} internal={formats.Internal}");
        }

        WatchDragFeedback();
        workspace.Status = blockedByPreview ? "智能划分预览中，请先确认或取消后再拖入文件"
            : accepted == DragDropEffects.None ? "此项目不支持放入分区"
            : formats.Tab ? "合并分类标签"
            : formats.Internal || accepted == DragDropEffects.Move ? "加入分类 · 文件位置不变"
            : "创建桌面快捷方式 · 源文件不动";
        return accepted;
    }
    private void TraceDrag(string detail)
    {
        if (_lastDragTrace == detail) return;
        _lastDragTrace = detail;
        if (Application.Current is App app) app.TraceDrag(detail);
    }
    internal bool HasInsertionPreview => InsertionMarker.Visibility == Visibility.Visible;
    internal void HideInsertion()
    {
        if (InsertionMarker.Visibility != Visibility.Collapsed) InsertionMarker.Visibility = Visibility.Collapsed;
    }
    internal void ClearDropPreview()
    {
        _hoverData = null;
        _lastDragOver = null;
        _dragFeedbackTimer?.Stop(); HideInsertion();
        if ((_backdropPanel ?? DataContext as PanelViewModel) is { } panel) panel.IsMergeTarget = false;
    }
    internal static DragDropEffects FileDropEffect(IDataObject data, DragDropEffects allowed) =>
        FileDropEffect(DropFormats.Read(data), allowed);

    private static DragDropEffects FileDropEffect(DropFormats formats, DragDropEffects allowed)
    {
        if (formats.Tab) return allowed & DragDropEffects.Move;
        if (!formats.IsFileDrag) return DragDropEffects.None;
        if ((allowed & DragDropEffects.Link) != 0) return DragDropEffects.Link;
        if ((allowed & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
        // Some desktop namespace objects advertise only Move. Let Drop validate
        // their identities while reporting no completed move to the source.
        if (formats.IsShellOnly) return allowed & DragDropEffects.Move;
        return DragDropEffects.None;
    }
    internal (bool Grouped, DragDropEffects Effect) DropSystemShellItems(IDataObject data, Point point, Guid? tab = null) =>
        DropFormats.Read(data).IsShellOnly
        && data.GetData(Organizer.Windows.ShellDropReader.Format) is Stream stream
            ? DropSystemShellItems(stream, point, tab) : (false, DragDropEffects.None);

    private (bool Grouped, DragDropEffects Effect) DropSystemShellItems(Stream stream, Point point, Guid? tab)
    {
        var ids = Organizer.Windows.ShellDropReader.ReadIds(stream).Distinct(StringComparer.Ordinal).ToArray();
        // Validate the entire payload; never partially accept mixed/unknown/file items.
        if (ids.Length == 0 || ids.Any(id => Surface.Workspace.FindItem(id) is not
            { Missing: false, Item.Kind: Organizer.Core.ItemKind.System })) return (false, DragDropEffects.None);
        // This is a local metadata association, not a Shell transfer. Return None
        // so the original OLE source performs no source-side move cleanup.
        // WPF does not forward Performed DropEffect writes to the native source.
        DropItems(ids, point, tab);
        if (App.TraceInteractions) TraceDrag($"system-shell-grouped count={ids.Length} source-effect=None spotlight={ids.Any(id => id.Contains("2CC5CA98-6485-489A-920E-B3E88A6CCCE3", StringComparison.OrdinalIgnoreCase))}");
        return (true, DragDropEffects.None);
    }
    internal void WatchDragFeedback()
    {
        if (!HasInsertionPreview && !Panel.IsMergeTarget)
        {
            if (_dragFeedbackTimer is { IsEnabled: true }) _dragFeedbackTimer.Stop();
            return;
        }
        if (_dragFeedbackTimer is null)
        {
            _dragFeedbackTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(100) };
            _dragFeedbackTimer.Tick += (_, _) =>
            {
                if (!IsLoaded || DataContext is not PanelViewModel panel || (!HasInsertionPreview && !panel.IsMergeTarget))
                { ClearDropPreview(); return; }
                var input = Organizer.Windows.DesktopDragInput.Read();
                var local = input.Position is { } point ? PointFromScreen(new(point.X, point.Y)) : (Point?)null;
                CheckDragFeedback(input.ButtonDown, input.Cancelled, local);
            };
        }
        if (!_dragFeedbackTimer.IsEnabled) _dragFeedbackTimer.Start();
    }
    internal void CheckDragFeedback(bool buttonDown, bool cancelled, Point? localPosition)
    {
        if (!buttonDown || cancelled || localPosition is not { } point
            || !new Rect(0, 0, ActualWidth, ActualHeight).Contains(point)) ClearDropPreview();
    }
    internal int? PreviewFileInsertion(IDataObject data, Point point)
    {
        if (!DropFormats.Read(data).IsFileDrag)
        { HideInsertion(); return null; }
        // Hover only inspects advertised formats. Shell identity/file IO is deferred to Drop.
        return PreviewInsertion(point);
    }
    private void OnDragLeave(object sender, DragEventArgs e)
    {
        // OLE DragLeave can carry the last in-bounds point, including on cancellation.
        TraceDrag("leave");
        ClearDropPreview();
    }
    internal bool DropCollection(Guid id, Point point, int? index = null)
    {
        var source = Surface.Workspace.Panels.FirstOrDefault(p => p.Model.CollectionIds.Contains(id));
        if (Panel.Locked || source is null || source.Locked || !WorkspaceViewModel.IsTitleMergeArea(Panel.Width, new(point.X, point.Y))) return false;
        Surface.Workspace.Service.MoveCollection(id, Panel.Id, index);
        Surface.Workspace.RebuildPanels(); Surface.Workspace.Changed(); ClearDropPreview(); return true;
    }
    private readonly record struct Insertion(Rect Marker, string? ItemId, bool After);

    internal int? PreviewInsertion(Point point)
    {
        var insertion = FindInsertion(point);
        ShowInsertion(insertion);
        return InsertionIndex(insertion);
    }

    private Insertion? FindInsertion(Point point, DependencyObject? source = null)
    {
        if (Panel.IsCollapsed) return null;
        var body = new Rect(ItemBody.TranslatePoint(new Point(0, 0), this), ItemBody.RenderSize);
        if (!body.Contains(point)) return null;

        // Inside a tile, that tile wins both distance comparisons. Use the
        // traversal below for blank space and exact edges where ties matter.
        for (var node = source; node is Visual && node != ItemBody; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not ItemTile { IsVisible: true, ActualHeight: > 0 } hit) continue;
            var origin = hit.TranslatePoint(new Point(0, 0), this);
            if (point.X > origin.X && point.X < origin.X + hit.ActualWidth
                && point.Y > origin.Y && point.Y < origin.Y + hit.ActualHeight)
                return ForTile(hit, origin);
            break;
        }

        ItemTile? nearest = null;
        var nearestOrigin = new Point();
        var nearestY = double.PositiveInfinity;
        var nearestX = double.PositiveInfinity;
        foreach (var tile in Descendants<ItemTile>(ItemBody))
        {
            if (!tile.IsVisible || tile.ActualHeight <= 0) continue;
            var origin = tile.TranslatePoint(new Point(0, 0), this);
            var bottom = origin.Y + tile.ActualHeight;
            if (bottom <= body.Top || origin.Y >= body.Bottom) continue;
            var y = Math.Abs(point.Y - Math.Clamp(point.Y, origin.Y, bottom));
            var x = Math.Abs(point.X - (origin.X + tile.ActualWidth / 2));
            if (y > nearestY || (y == nearestY && x >= nearestX)) continue;
            nearest = tile; nearestOrigin = origin; nearestY = y; nearestX = x;
        }
        if (nearest is null)
            return new(new Rect(body.X + 12, body.Y + 4, Math.Max(8, body.Width - 24), 3), null, false);
        return ForTile(nearest, nearestOrigin);

        Insertion? ForTile(ItemTile tile, Point origin)
        {
            if (tile.DataContext is not ItemViewModel item) return null;
            var after = Panel.IsList ? point.Y >= origin.Y + tile.ActualHeight / 2
                : point.X >= origin.X + tile.ActualWidth / 2;
            var y = origin.Y + (after ? tile.ActualHeight : 0);
            return new(new Rect(origin.X + 3, Math.Clamp(y - 1, body.Top, Math.Max(body.Top, body.Bottom - 3)),
                Math.Max(8, tile.ActualWidth - 6), 3), item.Id, after);
        }
    }

    private int? InsertionIndex(Insertion? insertion)
    {
        if (insertion is not { } place) return null;
        var ids = Panel.Active.ItemIds;
        return place.ItemId is { } id ? ids.IndexOf(id) + (place.After ? 1 : 0) : ids.Count;
    }

    private void ShowInsertion(Insertion? insertion)
    {
        if (insertion is not { } place) { HideInsertion(); return; }
        var marker = place.Marker;
        if (Canvas.GetLeft(InsertionMarker) != marker.X) Canvas.SetLeft(InsertionMarker, marker.X);
        if (Canvas.GetTop(InsertionMarker) != marker.Y) Canvas.SetTop(InsertionMarker, marker.Y);
        if (InsertionMarker.Width != marker.Width) InsertionMarker.Width = marker.Width;
        if (!HasInsertionPreview) InsertionMarker.Visibility = Visibility.Visible;
    }

    internal void DropItems(string[] ids, Point point, Guid? tab = null)
    {
        var target = tab ?? Panel.Active.Id;
        var gap = target == Panel.Active.Id ? InsertionIndex(FindInsertion(point)) : null;
        var scroll = Descendants<ScrollViewer>(ItemBody).FirstOrDefault(); var offset = scroll?.VerticalOffset ?? 0;
        Surface.Workspace.Assign(ids, target, index: gap); HideInsertion();
        if (scroll is not null) Dispatcher.BeginInvoke(() => scroll.ScrollToVerticalOffset(offset));
    }
    internal async Task DropFilesAsync(string[] files, Point point, Guid? tab = null)
    {
        var target = tab ?? Panel.Active.Id;
        var gap = target == Panel.Active.Id ? InsertionIndex(FindInsertion(point)) : null;
        var scroll = Descendants<ScrollViewer>(ItemBody).FirstOrDefault(); var offset = scroll?.VerticalOffset ?? 0;
        try { await Surface.Workspace.ImportAsync(files, target, Surface.ScreenId, new(16, 16), index: gap); }
        finally
        {
            HideInsertion();
            if (scroll is not null) _ = Dispatcher.BeginInvoke(() => scroll.ScrollToVerticalOffset(offset));
        }
    }
    internal static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T value) yield return value;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }
}
