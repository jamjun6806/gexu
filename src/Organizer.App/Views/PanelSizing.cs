using System.Runtime.InteropServices;
using System.Windows;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App.Views;

public sealed partial class PanelWindow
{
    private bool _nativeSizing;
    private RectD? _nativeResizeOrigin;
    private (int Side, double ScreenX)? _edgePress;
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
        if (Panel.CanResize)
        {
            if (edge is PanelEdge.Left or PanelEdge.Right && WindowPlacement.Cursor() is { } cursor)
                _edgePress = (edge == PanelEdge.Left ? 1 : 2, cursor.X);
            try { WindowPlacement.ResizeFromEdge(Handle, edge); }
            finally { _edgePress = null; }
        }
        return true;
    }
    private bool HandleSizingMessage(int message, nint wParam, nint lParam)
    {
        if (message == 0x00A1 && !_nativeSizing) // WM_NCLBUTTONDOWN, HTLEFT / HTRIGHT
        {
            _edgePress = Panel.CanResize && wParam is 10 or 11
                ? ((int)wParam - 9, unchecked((short)lParam.ToInt64())) : null;
        }
        else if (message is 0x00A2 or 0x0202 or 0x001F) _edgePress = null;
        else if (message == 0x231 && !_moving && Panel.CanResize && !IsLayoutInteracting)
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
            var proposed = new RectD((rect.Left - _display.WorkingArea.X) / _display.Scale,
                (rect.Top - _display.WorkingArea.Y) / _display.Scale, (rect.Right - rect.Left) / _display.Scale, (rect.Bottom - rect.Top) / _display.Scale);
            // A queued WM_SIZING can describe an older mouse position. Preserve
            // the original grip offset and never integrate snapped frame deltas.
            if (_edgePress is { } press && press.Side == (int)wParam && _nativeResizeOrigin is { } origin &&
                WindowPlacement.Cursor() is { } cursor)
                proposed = AtHorizontalPointer(origin, press.Side, press.ScreenX, cursor.X, _display.Scale);
            var bounds = ConstrainNativeResize((int)wParam, proposed);
            rect.Left = _display.WorkingArea.X + (int)Math.Round(bounds.X * _display.Scale);
            rect.Top = _display.WorkingArea.Y + (int)Math.Round(bounds.Y * _display.Scale);
            rect.Right = rect.Left + (int)Math.Round(bounds.Width * _display.Scale); rect.Bottom = rect.Top + (int)Math.Round(bounds.Height * _display.Scale);
            Marshal.StructureToPtr(rect, lParam, false); return true;
        }
        else if (message == 0x232 && _nativeSizing) EndNativeSizing();
        return false;
    }
    internal static RectD AtHorizontalPointer(RectD origin, int side, double startX, double cursorX, double scale)
    {
        var delta = (cursorX - startX) / scale;
        return side == 1 ? origin with { X = origin.X + delta, Width = origin.Width - delta }
            : origin with { Width = origin.Width + delta };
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
            var scale = WindowPlacement.ScaleForWindow(Handle, _display.Scale);
            Panel.CommitGeometry(ScreenId, new((bounds.X - _display.WorkingArea.X) / scale,
                (bounds.Y - _display.WorkingArea.Y) / scale, bounds.Width / scale, bounds.Height / scale), SurfaceWidth, SurfaceHeight);
        }
        finally
        {
            try { _liveResize?.Finish(); }
            catch (Exception error) { _liveResize?.Dispose(); Workspace.Report(error); }
            _resizeTrace?.ObserveLivePresentation(_liveResize?.Statistics);
            _resizeTrace?.Dispose(); _resizeTrace = null;
            _edgePress = null; _nativeResizeOrigin = null; _nativeSizing = false; Workspace.EndLayoutInteraction(); SetLayoutInteraction(false);
        }
    }
}
