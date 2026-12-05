using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

public partial class PanelControl
{
    private Guid? _reorderingTab;
    private int? _tabReorderGap;
    private Point _tabReorderPoint;
    private WorkspaceViewModel? _tabReorderWorkspace;
    private DispatcherTimer? _tabReorderScroll;
    internal bool IsTabReordering => _reorderingTab is not null;
    internal bool IsTabInsertionVisible => TabInsertionMarker.Visibility == Visibility.Visible;

    internal bool BeginTabReorder(Guid id)
    {
        if (IsTabReordering || Panel.Locked || !CanDetachTitle(Panel.Tabs.Count) || !Panel.Model.CollectionIds.Contains(id)) return false;
        _reorderingTab = id; _tabReorderGap = null;
        _tabReorderWorkspace = Surface.Workspace; _tabReorderWorkspace.BeginLayoutInteraction();
        return true;
    }
    internal bool IsWithinTabDragStrip(Point point)
    {
        var header = HeaderBar.TranslatePoint(new Point(), this);
        return point.X >= -12 && point.X <= ActualWidth + 12
            && point.Y >= header.Y - 12 && point.Y <= header.Y + HeaderBar.ActualHeight + 12;
    }
    internal int? PreviewTabReorder(Point point)
    {
        if (!IsTabReordering) return null;
        _tabReorderPoint = point;
        var viewportOrigin = HeaderTabs.TranslatePoint(new Point(), this);
        var viewportLeft = viewportOrigin.X; var viewportRight = viewportLeft + HeaderTabs.ActualWidth;
        var buttons = Descendants<Button>(HeaderTabs)
            .Where(b => b.IsVisible && b.ActualWidth > 0 && b.DataContext is TabViewModel)
            .Select(b => (Button: b, Tab: (TabViewModel)b.DataContext, Origin: b.TranslatePoint(new Point(), this)))
            .Where(x => x.Origin.X + x.Button.ActualWidth > viewportLeft && x.Origin.X < viewportRight)
            .OrderBy(x => x.Origin.X).ToArray();
        if (buttons.Length == 0) { TabInsertionMarker.Visibility = Visibility.Collapsed; _tabReorderGap = null; return null; }
        var next = buttons.FirstOrDefault(x => point.X < x.Origin.X + x.Button.ActualWidth / 2);
        double markerX;
        if (next.Button is not null)
        {
            _tabReorderGap = Panel.Model.CollectionIds.IndexOf(next.Tab.Id);
            markerX = next.Origin.X;
        }
        else
        {
            var last = buttons[^1]; _tabReorderGap = Panel.Model.CollectionIds.IndexOf(last.Tab.Id) + 1;
            markerX = last.Origin.X + last.Button.ActualWidth;
        }
        if (_tabReorderGap < 0) { TabInsertionMarker.Visibility = Visibility.Collapsed; _tabReorderGap = null; return null; }
        markerX = Math.Clamp(markerX, viewportLeft, viewportRight);
        Canvas.SetLeft(TabInsertionMarker, markerX - 1); Canvas.SetTop(TabInsertionMarker, viewportOrigin.Y + 5);
        TabInsertionMarker.Visibility = Visibility.Visible;
        UpdateTabReorderScroll(viewportLeft, viewportRight);
        return _tabReorderGap;
    }
    private void UpdateTabReorderScroll(double left, double right)
    {
        if (_tabReorderScroll is null)
        {
            _tabReorderScroll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            _tabReorderScroll.Tick += (_, _) =>
            {
                if (!IsTabReordering || !IsLoaded) { _tabReorderScroll.Stop(); return; }
                var origin = HeaderTabs.TranslatePoint(new Point(), this);
                if (_tabReorderPoint.X < origin.X + 20) HeaderTabs.LineLeft();
                else if (_tabReorderPoint.X > origin.X + HeaderTabs.ActualWidth - 20) HeaderTabs.LineRight();
                else { _tabReorderScroll.Stop(); return; }
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => PreviewTabReorder(_tabReorderPoint));
            };
        }
        if (HeaderTabs.ScrollableWidth > 0 && (_tabReorderPoint.X < left + 20 || _tabReorderPoint.X > right - 20)) _tabReorderScroll.Start();
        else _tabReorderScroll.Stop();
    }
    internal void EndTabReorder(bool commit)
    {
        if (_reorderingTab is not { } id || _tabReorderWorkspace is not { } workspace) return;
        var gap = _tabReorderGap;
        _reorderingTab = null; _tabReorderGap = null; _tabReorderWorkspace = null;
        _tabReorderScroll?.Stop(); TabInsertionMarker.Visibility = Visibility.Collapsed;
        try
        {
            if (!commit || gap is null || Panel.Locked) return;
            var source = Panel.Model.CollectionIds.IndexOf(id);
            if (source < 0) return;
            // MoveCollection's index is measured after removal; the displayed gap
            // is measured before removal, so compensate when moving to the right.
            var destination = gap.Value - (source < gap.Value ? 1 : 0);
            destination = Math.Clamp(destination, 0, Panel.Model.CollectionIds.Count - 1);
            if (source == destination) return;
            var active = Panel.Model.ActiveCollectionId;
            workspace.Service.MoveCollection(id, Panel.Id, destination);
            Panel.Model.ActiveCollectionId = active;
            workspace.RebuildPanels();
        }
        catch (Exception error) { workspace.Report(error); }
        finally { workspace.EndLayoutInteraction(); }
    }
}
