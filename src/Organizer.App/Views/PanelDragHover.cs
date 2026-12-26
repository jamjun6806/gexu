using System.Windows;
using System.Windows.Threading;
using Organizer.App.ViewModels;
using Organizer.Windows;

namespace Organizer.App.Views;

public partial class PanelControl
{
    private DispatcherTimer? _dragTabDelay, _dragTabGuard;
    private Guid? _dragTabCandidate;
    private PanelViewModel? _dragPreviewPanel;
    private bool _dragTabDropPending;
    private long? _dragReleasedAt;

    internal void UpdateDragTabHover(IDataObject data, DragDropEffects accepted, Guid? tab) =>
        UpdateDragTabHover(accepted != DragDropEffects.None && DropFormats.Read(data).IsFileDrag, tab);

    private void UpdateDragTabHover(bool fileDrag, Guid? tab)
    {
        if (!fileDrag || tab is null || !Panel.Model.CollectionIds.Contains(tab.Value) || Panel.Active.Id == tab.Value)
        {
            CancelDragTabCandidate();
            if (_dragPreviewPanel is null && _dragTabGuard is { IsEnabled: true }) _dragTabGuard.Stop();
            return;
        }
        if (_dragTabCandidate == tab) return;
        _dragTabCandidate = tab;
        _dragTabDelay ??= new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(600) };
        _dragTabDelay.Stop();
        _dragTabDelay.Tick -= OnDragTabDelay;
        _dragTabDelay.Tick += OnDragTabDelay;
        _dragTabDelay.Start();
        StartDragTabGuard();
    }
    private void OnDragTabDelay(object? sender, EventArgs e)
    {
        _dragTabDelay?.Stop();
        var input = DesktopDragInput.Read();
        var local = input.Position is { } screen ? PointFromScreen(new Point(screen.X, screen.Y)) : (Point?)null;
        TryActivateDragTabHover(input.ButtonDown, input.Cancelled, local);
    }
    internal void TryActivateDragTabHover(bool buttonDown, bool cancelled, Point? local)
    {
        if (!IsLoaded || !buttonDown || cancelled || local is not { } point || _dragTabCandidate is not { } candidate
            || !new Rect(0, 0, ActualWidth, ActualHeight).Contains(point)
            || FindTab(InputHitTest(point) as DependencyObject)?.Id != candidate) return;
        ActivateDragTabHover(candidate);
    }
    internal void ActivateDragTabHover(Guid tab)
    {
        if (!IsLoaded || DataContext is not PanelViewModel panel || _dragTabCandidate != tab) return;
        if (panel.PreviewDragCollection(tab)) { _dragPreviewPanel = panel; StartDragTabGuard(); }
        CancelDragTabCandidate();
    }
    private void StartDragTabGuard()
    {
        if (_dragTabGuard is null)
        {
            _dragTabGuard = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            _dragTabGuard.Tick += (_, _) =>
            {
                if (!IsLoaded) { EndDragTabHover(false); return; }
                var input = DesktopDragInput.Read();
                var local = input.Position is { } p ? PointFromScreen(new Point(p.X, p.Y)) : (Point?)null;
                CheckDragTabHover(input.ButtonDown, input.Cancelled, local, Environment.TickCount64);
            };
        }
        _dragTabGuard.Start();
    }
    internal void CheckDragTabHover(bool buttonDown, bool cancelled, Point? local, long now)
    {
        if (_dragTabDropPending) return;
        if (cancelled || local is not { } point || !new Rect(0, 0, ActualWidth, ActualHeight).Contains(point))
        { EndDragTabHover(false); return; }
        if (buttonDown) { _dragReleasedAt = null; return; }
        _dragReleasedAt ??= now;
        // Give the destination Drop event time to arrive before treating a
        // released button as cancellation (including external OLE sources).
        if (now - _dragReleasedAt >= 250) EndDragTabHover(false);
    }
    private void CancelDragTabCandidate()
    {
        if (_dragTabCandidate is null) return;
        _dragTabDelay?.Stop();
        _dragTabCandidate = null;
    }
    internal void BeginDragTabDrop() { _dragTabDropPending = true; CancelDragTabCandidate(); }
    internal void EndDragTabHover(bool commit, Guid? target = null)
    {
        CancelDragTabCandidate(); _dragTabGuard?.Stop(); _dragReleasedAt = null; _dragTabDropPending = false;
        var panel = _dragPreviewPanel; _dragPreviewPanel = null;
        panel?.FinishDragCollection(commit, target);
    }
}
