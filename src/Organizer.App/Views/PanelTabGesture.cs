using Organizer.App.ViewModels;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App.Views;

public sealed partial class PanelWindow
{
    internal override bool TryDragTab(Guid id, PointD point, PointD grab)
    {
        if (_createPanel is null) return false; // Preview windows retain their existing OLE interaction.
        if (Panel.Locked || Panel.Model.CollectionIds.Count < 2) return true;
        var display = Workspace.Displays.FirstOrDefault(d => d.Bounds.Contains((int)point.X, (int)point.Y)) ?? _display;
        grab = DetachedTitleGrab(grab, Math.Min(Math.Max(260, Math.Min(Panel.Width, 420)), display.Logical.WorkArea.Width));
        RunTabGesture(id, point, grab, floating =>
        {
            // Window creation can take long enough for the pointer to move, and
            // the initial model rectangle is constrained to the work area.
            // Anchor the actual window to the current pointer before the native
            // move loop begins; its final position is constrained on release.
            if (WindowPlacement.Cursor() is { } current) floating.AlignDetachedTitle(current, grab);
            return floating.RunNativeMove();
        });
        return true;
    }

    internal bool RunTabGesture(Guid id, PointD point, PointD grab, Func<PanelWindow, bool> move)
    {
        if (_createPanel is null || Panel.Locked || IsLayoutInteracting || Panel.Model.CollectionIds.Count < 2 || !Panel.Model.CollectionIds.Contains(id)) return false;
        var index = Panel.Model.CollectionIds.IndexOf(id); var selected = Panel.Model.ActiveCollectionId;
        var display = Workspace.Displays.FirstOrDefault(d => d.Bounds.Contains((int)point.X, (int)point.Y)) ?? _display;
        PanelWindow? floating = null; Panel? detached = null; var completed = false;
        Workspace.BeginLayoutInteraction();
        try
        {
            var bounds = DetachedBounds(display, point, grab);
            detached = Workspace.Service.DetachCollection(id, display.Id, bounds);
            Workspace.RebuildPanels();
            floating = _createPanel(Workspace.Panels.Single(p => p.Id == detached.Id), display);
            completed = move(floating);
            return completed;
        }
        finally
        {
            try
            {
                if (!completed && Workspace.Service.State.Panels.Contains(Panel.Model))
                {
                    // Esc or a failed window/gesture returns the exact original tab and selection.
                    Workspace.Service.MoveCollection(id, Panel.Id, index);
                    Panel.Model.ActiveCollectionId = selected; Workspace.RebuildPanels();
                }
                if (floating is not null && (detached is null || !Workspace.Service.State.Panels.Contains(detached))) floating.CloseForSession();
            }
            finally { Workspace.EndDragFeedback(); Workspace.EndLayoutInteraction(); }
        }
    }

    private RectD DetachedBounds(PhysicalDisplay display, PointD point, PointD grab)
        => WorkspaceService.ClampPanel(new((point.X - display.WorkingArea.X) / display.Scale - grab.X,
            (point.Y - display.WorkingArea.Y) / display.Scale - grab.Y,
            Math.Min(Panel.Width, 420), Math.Min(Panel.Bounds.Height, 440)),
            Panel.IsCollapsed, display.Logical.WorkArea.Width, display.Logical.WorkArea.Height);

    // A long title can be wider in the original panel than in the compact
    // window. Keep the grab point within the new title viewport, before its
    // blank drag grip and right-side buttons.
    internal static PointD DetachedTitleGrab(PointD grab, double width)
        => grab with { X = Math.Clamp(grab.X, 0, Math.Max(0, width - 105)) };

    internal void AlignDetachedTitle(PointD pointer, PointD grab)
    {
        var display = Workspace.Displays.FirstOrDefault(d => d.Bounds.Contains((int)pointer.X, (int)pointer.Y)) ?? _display;
        _display = display;
        var target = PhysicalBounds;
        WindowPlacement.Apply(Handle, new((int)Math.Round(pointer.X - grab.X * display.Scale),
            (int)Math.Round(pointer.Y - grab.Y * display.Scale), target.Width, target.Height));
    }
}
