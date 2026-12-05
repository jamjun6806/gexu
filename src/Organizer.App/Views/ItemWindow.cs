using System.Windows;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

public abstract class ItemWindow : Window
{
    public abstract WorkspaceViewModel Workspace { get; }
    public abstract string ScreenId { get; }
    public abstract double SurfaceWidth { get; }
    public abstract double SurfaceHeight { get; }
    public abstract PanelViewModel? ActivePanel { get; set; }
    public abstract ItemInteraction Actions { get; }
    public abstract nint Handle { get; }
    internal FrostedBackdrop? Backdrop { get; private set; }
    internal event Action? BackdropChanged;
    internal bool IsLayoutInteracting { get; private set; }
    internal bool IsPanelResizing { get; private set; }
    internal event Action? LayoutInteractionChanged;
    protected void SetLayoutInteraction(bool active, bool resizing = false)
    { IsLayoutInteracting = active; IsPanelResizing = active && resizing; LayoutInteractionChanged?.Invoke(); }
    internal virtual bool TryMovePanel(PanelViewModel panel) => false;
    internal virtual bool TryDragTab(Guid id, Organizer.Core.PointD point, Organizer.Core.PointD grab) => false;
    internal virtual bool TryResizePanel(Organizer.Core.PanelEdge edge) => false;
    internal virtual void BeginPanelResize() { }
    internal virtual void EndPanelResize() { }
    internal void SetBackdrop(FrostedBackdrop? backdrop) { Backdrop = backdrop; OnBackdropChanged(); BackdropChanged?.Invoke(); }
    protected virtual void OnBackdropChanged() { }
    internal virtual bool UsesNativeDesktop => false;
    internal virtual void FinishItemDrag(string[] ids, bool cancelled) { }
    internal virtual void FinishTabDrag(Guid tab, bool cancelled) { }
}
