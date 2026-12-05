using System.Runtime.InteropServices;
using System.Windows;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App.Views;

public sealed partial class PanelWindow
{
    private bool _nativeSizing;
    private RectD? _nativeResizeOrigin;
    private LiveResizePresentation? _liveResize;
    internal LiveResizePresentation? LiveResize => _liveResize;
    private void UpdateResizeFrame()
    {
        MinWidth = Math.Min(260, SurfaceWidth); MinHeight = Panel.IsCollapsed ? Organizer.Core.Panel.CollapsedHeight : Math.Min(200, SurfaceHeight);
        ResizeMode = Panel.CanResize ? ResizeMode.CanResize : ResizeMode.NoResize;
        if (Handle != 0) WindowFrame.Refresh(Handle);
    }
    internal override bool TryResizePanel(PanelEdge edge)
    {
        if (Panel.CanResize) WindowPlacement.ResizeFromEdge(Handle, edge);
        return true;
    }
    private bool HandleSizingMessage(int message, nint wParam, nint lParam)
    {
        if (message == 0x231 && !_moving && Panel.CanResize && !IsLayoutInteracting)
        {
            var actual = WindowPlacement.Read(Handle);
            _nativeResizeOrigin = new((actual.X - _display.WorkingArea.X) / _display.Scale, (actual.Y - _display.WorkingArea.Y) / _display.Scale,
                actual.Width / _display.Scale, actual.Height / _display.Scale);
            _nativeSizing = true; Workspace.BeginLayoutInteraction(); SetLayoutInteraction(true, resizing: true); MoveStarted?.Invoke();
            if (_resizeTracePath is not null) _resizeTrace = new(this, _resizeTracePath);
            _liveResize?.Dispose(); _liveResize = null;
            try { _liveResize = new(this); }
            catch (Exception error) { Workspace.Report(error); }
        }
        else if (message == 0x214 && _nativeSizing) // WM_SIZING: constrain only; Windows positions the HWND once.
        {
            var rect = Marshal.PtrToStructure<MoveRect>(lParam);
            var bounds = ConstrainNativeResize((int)wParam, new((rect.Left - _display.WorkingArea.X) / _display.Scale,
                (rect.Top - _display.WorkingArea.Y) / _display.Scale, (rect.Right - rect.Left) / _display.Scale, (rect.Bottom - rect.Top) / _display.Scale));
            rect.Left = _display.WorkingArea.X + (int)Math.Round(bounds.X * _display.Scale);
            rect.Top = _display.WorkingArea.Y + (int)Math.Round(bounds.Y * _display.Scale);
            rect.Right = rect.Left + (int)Math.Round(bounds.Width * _display.Scale); rect.Bottom = rect.Top + (int)Math.Round(bounds.Height * _display.Scale);
            Marshal.StructureToPtr(rect, lParam, false); return true;
        }
        else if (message == 0x232 && _nativeSizing) EndNativeSizing();
        return false;
    }
    internal RectD ConstrainNativeResize(int side, RectD proposed)
    {
        if (!_nativeSizing || _nativeResizeOrigin is not { } origin) return proposed;
        var neighbors = Workspace.Panels.Where(p => p.Id != Panel.Id && p.Model.MonitorId == ScreenId).Select(p => p.VisibleBounds).ToArray();
        var bounds = origin;
        if (side is 1 or 4 or 7) bounds = PanelSnapping.ResizeFromOrigin(bounds, proposed, PanelEdge.Left, SurfaceWidth, SurfaceHeight, neighbors);
        if (side is 2 or 5 or 8) bounds = PanelSnapping.ResizeFromOrigin(bounds, proposed, PanelEdge.Right, SurfaceWidth, SurfaceHeight, neighbors);
        if (side is 3 or 4 or 5) bounds = PanelSnapping.ResizeFromOrigin(bounds, proposed, PanelEdge.Top, SurfaceWidth, SurfaceHeight, neighbors);
        if (side is 6 or 7 or 8) bounds = PanelSnapping.ResizeFromOrigin(bounds, proposed, PanelEdge.Bottom, SurfaceWidth, SurfaceHeight, neighbors);
        return bounds;
    }
    private void EndNativeSizing()
    {
        try
        {
            var bounds = WindowPlacement.Read(Handle);
            Panel.CommitGeometry(ScreenId, new((bounds.X - _display.WorkingArea.X) / _display.Scale,
                (bounds.Y - _display.WorkingArea.Y) / _display.Scale, bounds.Width / _display.Scale, bounds.Height / _display.Scale), SurfaceWidth, SurfaceHeight);
        }
        finally
        {
            try { _liveResize?.Finish(); }
            catch (Exception error) { _liveResize?.Dispose(); Workspace.Report(error); }
            _resizeTrace?.ObserveLivePresentation(_liveResize?.Statistics);
            _resizeTrace?.Dispose(); _resizeTrace = null;
            _nativeResizeOrigin = null; _nativeSizing = false; Workspace.EndLayoutInteraction(); SetLayoutInteraction(false);
        }
    }
}
