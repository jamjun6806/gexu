using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

public partial class PanelControl
{
    private ItemViewModel[]? _potentialMarqueeBefore;
    private ItemViewModel[] _marqueeBefore = [];
    private HashSet<string> _marqueeSeed = [];
    private HashSet<string> _marqueeHits = [];
    private WorkspaceViewModel? _marqueeWorkspace;
    private Point? _marqueeStart;
    private Point _marqueeCurrent;
    private double _marqueeStartOffset;
    private bool _marqueeMoved;
    private DispatcherTimer? _marqueeScroll;
    internal bool IsMarqueeActive => _marqueeStart is not null;
    internal bool IsMarqueeVisible => MarqueeBox.Visibility == Visibility.Visible;
    internal bool MarqueeCaptureFailed { get; private set; }

    private void OnMarqueeDown(object sender, MouseButtonEventArgs e)
    {
        MarqueeCaptureFailed = false;
        DependencyObject? node = e.OriginalSource as DependencyObject;
        while (node is not null && node != ItemBody)
        {
            if (node is ScrollBar) return;
            if (node is ItemTile tile && !tile.IsMarqueeBackground(e.GetPosition(tile))) return;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        if (!Mouse.Capture(ItemBody, CaptureMode.SubTree))
        { MarqueeCaptureFailed = true; if (Application.Current is App failedApp) failedApp.TraceTitle("marquee-capture-failed"); return; }
        BeginMarquee(e.GetPosition(ItemBody), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        e.Handled = true;
    }
    internal void BeginMarquee(Point point, bool additive)
    {
        EndMarquee(false);
        _marqueeWorkspace = Surface.Workspace;
        _marqueeBefore = _potentialMarqueeBefore ?? _marqueeWorkspace.Selected();
        _potentialMarqueeBefore = null;
        _marqueeSeed = additive ? _marqueeBefore.Select(i => i.Id).ToHashSet(StringComparer.Ordinal) : [];
        if (!additive) _marqueeWorkspace.ClearSelection();
        _marqueeHits = _marqueeWorkspace.Selected().Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        _marqueeStart = _marqueeCurrent = point;
        _marqueeStartOffset = MarqueeScrollOffset(); _marqueeMoved = false;
        _marqueeWorkspace.BeginSelectionInteraction();
    }
    private void OnMarqueeMove(object sender, MouseEventArgs e)
    {
        if (!IsMarqueeActive || e.LeftButton != MouseButtonState.Pressed) return;
        UpdateMarquee(e.GetPosition(ItemBody)); e.Handled = true;
    }
    internal void UpdateMarquee(Point point, bool fromScroll = false)
    {
        if (_marqueeStart is not { } start || _marqueeWorkspace is null) return;
        _marqueeCurrent = point;
        if (!_marqueeMoved && !fromScroll && Math.Abs(point.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _marqueeMoved = true;
        var clipped = new Point(Math.Clamp(point.X, 0, ItemBody.ActualWidth), Math.Clamp(point.Y, 0, ItemBody.ActualHeight));
        var offset = MarqueeScrollOffset();
        var contentRect = new Rect(new Point(start.X, start.Y + _marqueeStartOffset), new Point(clipped.X, clipped.Y + offset));
        var displayRect = new Rect(new Point(start.X, start.Y + _marqueeStartOffset - offset), clipped);
        Canvas.SetLeft(MarqueeBox, displayRect.X); Canvas.SetTop(MarqueeBox, displayRect.Y);
        MarqueeBox.Width = displayRect.Width; MarqueeBox.Height = displayRect.Height; MarqueeBox.Visibility = Visibility.Visible;

        // Rows are uniform and virtualized. Infer their content origin from one
        // realized tile so selection also covers rows scrolled out of view.
        var tile = Descendants<ItemTile>(ItemBody).FirstOrDefault(t => t.IsVisible && t.DataContext is ItemViewModel && t.ActualHeight > 0);
        var hits = new HashSet<string>(_marqueeSeed, StringComparer.Ordinal);
        if (tile?.DataContext is ItemViewModel first)
        {
            var rowIndex = -1; var column = -1;
            for (var r = 0; r < Panel.Rows.Count && rowIndex < 0; r++)
                for (var c = 0; c < Panel.Rows[r].Items.Count; c++)
                    if (Panel.Rows[r].Items[c] == first) { rowIndex = r; column = c; break; }
            if (rowIndex >= 0)
            {
                var origin = tile.TranslatePoint(new Point(), ItemBody);
                var baseX = origin.X - column * Panel.TileWidth;
                var baseY = origin.Y + offset - rowIndex * Panel.TileHeight;
                var firstRow = Math.Max(0, (int)Math.Floor((contentRect.Top - baseY) / Panel.TileHeight) - 1);
                var lastRow = Math.Min(Panel.Rows.Count - 1, (int)Math.Floor((contentRect.Bottom - baseY) / Panel.TileHeight) + 1);
                for (var r = firstRow; r <= lastRow; r++)
                    for (var c = 0; c < Panel.Rows[r].Items.Count; c++)
                    {
                        var item = Panel.Rows[r].Items[c];
                        if (contentRect.IntersectsWith(new Rect(baseX + c * Panel.TileWidth, baseY + r * Panel.TileHeight, Panel.TileWidth, Panel.TileHeight)))
                            hits.Add(item.Id);
                    }
            }
        }
        foreach (var id in _marqueeHits.Except(hits))
            if (_marqueeWorkspace.FindItem(id) is { } item) item.IsSelected = false;
        foreach (var id in hits.Except(_marqueeHits))
            if (_marqueeWorkspace.FindItem(id) is { Missing: false } item) item.IsSelected = true;
        _marqueeHits = hits;
        UpdateMarqueeScroll();
    }
    private ScrollViewer? MarqueeViewer() => Descendants<ScrollViewer>(ItemBody).FirstOrDefault();
    private double MarqueeScrollOffset()
    {
        var viewer = MarqueeViewer();
        if (viewer is null) return 0;
        // VirtualizingStackPanel reports item-based offsets; pixel-based panels
        // already report DIP. Extent distinguishes these two modes.
        return viewer.CanContentScroll && viewer.ExtentHeight <= Panel.Rows.Count + 1
            ? viewer.VerticalOffset * Panel.TileHeight : viewer.VerticalOffset;
    }
    private void UpdateMarqueeScroll()
    {
        if (_marqueeScroll is null)
        {
            _marqueeScroll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            _marqueeScroll.Tick += (_, _) =>
            {
                if (!IsMarqueeActive || !_marqueeMoved) { _marqueeScroll.Stop(); return; }
                var viewer = MarqueeViewer(); if (viewer is null) return;
                if (_marqueeCurrent.Y < 24) viewer.LineUp();
                else if (_marqueeCurrent.Y > ItemBody.ActualHeight - 24) viewer.LineDown();
                else { _marqueeScroll.Stop(); return; }
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => UpdateMarquee(_marqueeCurrent, true));
            };
        }
        if (_marqueeCurrent.Y < 24 || _marqueeCurrent.Y > ItemBody.ActualHeight - 24) _marqueeScroll.Start();
        else _marqueeScroll.Stop();
    }
    private void OnMarqueeUp(object sender, MouseButtonEventArgs e)
    { if (IsMarqueeActive) { EndMarquee(true); e.Handled = true; } }
    private void OnMarqueeCaptureLost(object sender, MouseEventArgs e)
    { if (IsMarqueeActive && e.OriginalSource == ItemBody && Mouse.Captured != ItemBody) EndMarquee(false); }
    internal void EndMarquee(bool commit)
    {
        if (_marqueeStart is null || _marqueeWorkspace is null) return;
        var workspace = _marqueeWorkspace;
        if (!commit)
        {
            var before = _marqueeBefore.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var item in workspace.Items) item.IsSelected = !item.Missing && before.Contains(item.Id);
        }
        _marqueeStart = null; _marqueeWorkspace = null; _marqueeScroll?.Stop();
        MarqueeBox.Visibility = Visibility.Collapsed; workspace.EndSelectionInteraction();
        if (Mouse.Captured == ItemBody) Mouse.Capture(null);
    }
}
