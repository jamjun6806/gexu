using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Organizer.Windows;

namespace Organizer.App.Views;

/// <summary>Repaints the current layout on every size change; never reuses a stretched screenshot.</summary>
internal sealed class LiveResizePresentation : IDisposable
{
    private readonly PanelWindow _window;
    private readonly LayeredFrameWindow _surface;
    private readonly double _opacity;
    private RenderTargetBitmap? _bitmap;
    private readonly FrameworkElement _control;
    private readonly double _controlWidth, _controlHeight;
    private readonly HorizontalAlignment _horizontalAlignment;
    private readonly VerticalAlignment _verticalAlignment;
    private bool _disposed;
    private long _positionAppliedAt;
    internal void PositionApplied() => _positionAppliedAt = Stopwatch.GetTimestamp();
    internal double LastNativeToVisibleMilliseconds { get; private set; }
    internal double TotalNativeToVisibleMilliseconds { get; private set; }
    internal double MaximumNativeToVisibleMilliseconds { get; private set; }
    internal int PositionedFrames { get; private set; }
    internal int Frames { get; private set; }
    internal double TotalMilliseconds { get; private set; }
    internal double MaximumMilliseconds { get; private set; }
    internal double RasterMilliseconds { get; private set; }
    internal double CopyMilliseconds { get; private set; }
    internal double SubmitMilliseconds { get; private set; }
    internal nint Handle => _surface.Handle;
    internal bool IsDisposed => _disposed;
    internal object Statistics => new { Frames, TotalMilliseconds, MaximumMilliseconds, RasterMilliseconds, CopyMilliseconds, SubmitMilliseconds,
        PositionedFrames, TotalNativeToVisibleMilliseconds, MaximumNativeToVisibleMilliseconds };
    internal uint PixelAt(int x, int y) => _surface.ReadPixel(x, y);
    internal LiveResizePresentation(PanelWindow window)
    {
        _window = window; _opacity = window.Opacity;
        _control = (FrameworkElement)window.Content;
        _controlWidth = _control.Width; _controlHeight = _control.Height;
        _horizontalAlignment = _control.HorizontalAlignment; _verticalAlignment = _control.VerticalAlignment;
        _surface = new(window.Handle);
        try { Present(); window.Opacity = 0; WindowPlacement.SynchronizeClientSize(window.Handle); }
        catch { Dispose(); throw; }
    }
    internal void Present()
    {
        if (_disposed) return;
        var started = Stopwatch.GetTimestamp();
        var control = _control;
        var bounds = WindowPlacement.Read(_window.Handle);
        var dpi = VisualTreeHelper.GetDpi(_window);
        // During this gesture only the presentation surface is visible. Lay out
        // its content directly. The hidden root's window layout is reconciled
        // once during handoff rather than rendered a second time per mouse move.
        var size = new Size(bounds.Width / dpi.DpiScaleX, bounds.Height / dpi.DpiScaleY);
        control.Width = size.Width; control.Height = size.Height;
        control.HorizontalAlignment = HorizontalAlignment.Left; control.VerticalAlignment = VerticalAlignment.Top;
        control.Measure(size); control.Arrange(new Rect(size));
        // Layout must correspond to these exact native bounds before any new
        // position is published. The old complete surface stays put meanwhile.
        if (Math.Abs(control.ActualWidth * dpi.DpiScaleX - bounds.Width) > 1 ||
            Math.Abs(control.ActualHeight * dpi.DpiScaleY - bounds.Height) > 1)
            throw new InvalidOperationException("Resize frame does not match the current client layout.");
        if (_bitmap is null || _bitmap.PixelWidth < bounds.Width || _bitmap.PixelHeight < bounds.Height ||
            _bitmap.DpiX != dpi.PixelsPerInchX || _bitmap.DpiY != dpi.PixelsPerInchY)
            _bitmap = new RenderTargetBitmap((bounds.Width + 63) / 64 * 64, (bounds.Height + 63) / 64 * 64,
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        else _bitmap.Clear();
        _bitmap.Render(control);
        var rasterEnd = Stopwatch.GetTimestamp();
        double copyTime = 0;
        _surface.Present(bounds, buffer =>
        {
            var copyStart = Stopwatch.GetTimestamp();
            _bitmap.CopyPixels(new Int32Rect(0, 0, bounds.Width, bounds.Height), buffer.Address, buffer.Length, buffer.Stride);
            copyTime = Stopwatch.GetElapsedTime(copyStart).TotalMilliseconds;
        });
        if (_positionAppliedAt != 0)
        {
            LastNativeToVisibleMilliseconds = Stopwatch.GetElapsedTime(_positionAppliedAt).TotalMilliseconds;
            TotalNativeToVisibleMilliseconds += LastNativeToVisibleMilliseconds;
            MaximumNativeToVisibleMilliseconds = Math.Max(MaximumNativeToVisibleMilliseconds, LastNativeToVisibleMilliseconds);
            PositionedFrames++; _positionAppliedAt = 0;
        }
        RasterMilliseconds += Stopwatch.GetElapsedTime(started, rasterEnd).TotalMilliseconds;
        CopyMilliseconds += copyTime;
        SubmitMilliseconds += Stopwatch.GetElapsedTime(rasterEnd).TotalMilliseconds - copyTime;
        Frames++;
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        TotalMilliseconds += elapsed; MaximumMilliseconds = Math.Max(MaximumMilliseconds, elapsed);
    }
    internal void Finish()
    {
        if (_disposed) return;
        Present(); Dispose();
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _control.Width = _controlWidth; _control.Height = _controlHeight;
            _control.HorizontalAlignment = _horizontalAlignment; _control.VerticalAlignment = _verticalAlignment;
            _window.Opacity = _opacity;
            if (_window.Handle != 0) WindowPlacement.SynchronizeClientSize(_window.Handle);
        }
        finally { _surface.Dispose(); _bitmap = null; }
    }
}
