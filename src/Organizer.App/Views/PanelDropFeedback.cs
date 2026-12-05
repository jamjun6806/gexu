using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

public partial class PanelControl
{
    private DispatcherTimer? _dragFeedbackTimer;
    private string? _lastDragTrace;
    private void TraceDrag(string detail)
    {
        if (_lastDragTrace == detail) return;
        _lastDragTrace = detail;
        if (Application.Current is App app) app.TraceDrag(detail);
    }
    internal bool HasInsertionPreview => InsertionMarker.Visibility == Visibility.Visible;
    internal void HideInsertion() => InsertionMarker.Visibility = Visibility.Collapsed;
    internal void ClearDropPreview()
    {
        _dragFeedbackTimer?.Stop(); HideInsertion();
        if ((_backdropPanel ?? DataContext as PanelViewModel) is { } panel) panel.IsMergeTarget = false;
    }
    internal static DragDropEffects FileDropEffect(IDataObject data, DragDropEffects allowed)
    {
        if (data.GetDataPresent(SurfaceWindow.TabFormat)) return allowed & DragDropEffects.Move;
        if (!(data.GetDataPresent(SurfaceWindow.ItemFormat) || data.GetDataPresent(DataFormats.FileDrop)
            || data.GetDataPresent(Organizer.Windows.ShellDropReader.Format))) return DragDropEffects.None;
        if ((allowed & DragDropEffects.Link) != 0) return DragDropEffects.Link;
        if ((allowed & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
        // Some desktop namespace objects advertise only Move. Allow Drop to validate
        // their identities, but never return Move from the completed external drop.
        if ((allowed & DragDropEffects.Move) != 0 && data.GetDataPresent(Organizer.Windows.ShellDropReader.Format)
            && !data.GetDataPresent(DataFormats.FileDrop) && !data.GetDataPresent(SurfaceWindow.ItemFormat)) return DragDropEffects.Move;
        return DragDropEffects.None;
    }
    internal (bool Grouped, DragDropEffects Effect) DropSystemShellItems(IDataObject data, Point point, Guid? tab = null)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) || data.GetDataPresent(SurfaceWindow.ItemFormat)
            || data.GetData(Organizer.Windows.ShellDropReader.Format) is not Stream stream) return (false, DragDropEffects.None);
        var ids = Organizer.Windows.ShellDropReader.ReadIds(stream).Distinct(StringComparer.Ordinal).ToArray();
        // Validate the entire payload; never partially accept mixed/unknown/file items.
        if (ids.Length == 0 || ids.Any(id => Surface.Workspace.FindItem(id) is not
            { Missing: false, Item.Kind: Organizer.Core.ItemKind.System })) return (false, DragDropEffects.None);
        // This is a local metadata association, not a Shell transfer. Return None
        // so the original OLE source performs no source-side move cleanup.
        // WPF does not forward Performed DropEffect writes to the native source.
        DropItems(ids, point, tab);
        TraceDrag($"system-shell-grouped count={ids.Length} source-effect=None spotlight={ids.Any(id => id.Contains("2CC5CA98-6485-489A-920E-B3E88A6CCCE3", StringComparison.OrdinalIgnoreCase))}");
        return (true, DragDropEffects.None);
    }
    internal void WatchDragFeedback()
    {
        if (!HasInsertionPreview && !Panel.IsMergeTarget) return;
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
        _dragFeedbackTimer.Start();
    }
    internal void CheckDragFeedback(bool buttonDown, bool cancelled, Point? localPosition)
    {
        if (!buttonDown || cancelled || localPosition is not { } point
            || !new Rect(0, 0, ActualWidth, ActualHeight).Contains(point)) ClearDropPreview();
    }
    internal int? PreviewFileInsertion(IDataObject data, Point point)
    {
        if (data.GetDataPresent(SurfaceWindow.TabFormat) ||
            !(data.GetDataPresent(SurfaceWindow.ItemFormat) || data.GetDataPresent(DataFormats.FileDrop)
                || data.GetDataPresent(Organizer.Windows.ShellDropReader.Format)))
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
    internal int? PreviewInsertion(Point point)
    {
        HideInsertion();
        if (Panel.IsCollapsed) return null;
        var bodyOrigin = ItemBody.TranslatePoint(new(0, 0), this);
        if (!new Rect(bodyOrigin, ItemBody.RenderSize).Contains(point)) return null;
        var candidates = Descendants<ItemTile>(ItemBody).Where(t => t.IsVisible && t.ActualHeight > 0)
            .Select(tile => (Tile: tile, Origin: tile.TranslatePoint(new(0, 0), this)))
            .Where(t => t.Origin.Y + t.Tile.ActualHeight > bodyOrigin.Y && t.Origin.Y < bodyOrigin.Y + ItemBody.ActualHeight).ToArray();
        if (candidates.Length == 0)
        {
            Canvas.SetLeft(InsertionMarker, bodyOrigin.X + 12);
            Canvas.SetTop(InsertionMarker, bodyOrigin.Y + 4);
            InsertionMarker.Width = Math.Max(8, ItemBody.ActualWidth - 24);
            InsertionMarker.Visibility = Visibility.Visible;
            return Panel.Active.ItemIds.Count;
        }
        var nearest = candidates.OrderBy(t => Math.Abs(point.Y - Math.Clamp(point.Y, t.Origin.Y, t.Origin.Y + t.Tile.ActualHeight)))
            .ThenBy(t => Math.Abs(point.X - (t.Origin.X + t.Tile.ActualWidth / 2))).First();
        if (nearest.Tile.DataContext is not ItemViewModel item) return null;
        var after = Panel.IsList ? point.Y >= nearest.Origin.Y + nearest.Tile.ActualHeight / 2
            : point.X >= nearest.Origin.X + nearest.Tile.ActualWidth / 2;
        var index = Panel.Active.ItemIds.IndexOf(item.Id) + (after ? 1 : 0);
        var y = nearest.Origin.Y + (after ? nearest.Tile.ActualHeight : 0);
        Canvas.SetLeft(InsertionMarker, nearest.Origin.X + 3);
        Canvas.SetTop(InsertionMarker, Math.Clamp(y - 1, bodyOrigin.Y, bodyOrigin.Y + ItemBody.ActualHeight - 3));
        InsertionMarker.Width = Math.Max(8, nearest.Tile.ActualWidth - 6);
        InsertionMarker.Visibility = Visibility.Visible; return index;
    }
    internal void DropItems(string[] ids, Point point, Guid? tab = null)
    {
        var target = tab ?? Panel.Active.Id;
        var gap = target == Panel.Active.Id ? PreviewInsertion(point) : null;
        var scroll = Descendants<ScrollViewer>(ItemBody).FirstOrDefault(); var offset = scroll?.VerticalOffset ?? 0;
        Surface.Workspace.Assign(ids, target, index: gap); HideInsertion();
        if (scroll is not null) Dispatcher.BeginInvoke(() => scroll.ScrollToVerticalOffset(offset));
    }
    internal async Task DropFilesAsync(string[] files, Point point, Guid? tab = null)
    {
        var target = tab ?? Panel.Active.Id;
        var gap = target == Panel.Active.Id ? PreviewInsertion(point) : null;
        var scroll = Descendants<ScrollViewer>(ItemBody).FirstOrDefault(); var offset = scroll?.VerticalOffset ?? 0;
        try { await Surface.Workspace.ImportAsync(files, target, Surface.ScreenId, new(16, 16), index: gap); }
        finally
        {
            HideInsertion();
            if (scroll is not null) _ = Dispatcher.BeginInvoke(() => scroll.ScrollToVerticalOffset(offset));
        }
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T value) yield return value;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }
}
