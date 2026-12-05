using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;
using Organizer.Windows;

namespace Organizer.App.Views;

/// <summary>Bounded geometry-only evidence from actual resize gestures; never captures desktop pixels.</summary>
internal sealed class PanelResizeTrace : IDisposable
{
    private readonly PanelWindow _window;
    private readonly string _path;
    private readonly FrameworkElement _actions;
    private readonly WindowFrameState _initial;
    private readonly double _rightInset;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly Queue<object> _frames = [];
    private readonly Dictionary<int, int> _messages = [];
    private int _side, _samples, _renderFrames, _clipFrames, _visibilityChanges;
    private double _maxRenderError, _maxLeftRightDrift;
    private bool _disposed;
    private object? _livePresentation;
    internal void ObserveLivePresentation(object? statistics) => _livePresentation = statistics;
    internal PanelResizeTrace(PanelWindow window, string path)
    {
        _window = window; _path = path;
        _actions = (FrameworkElement)((PanelControl)window.Content).FindName("HeaderActions");
        _initial = WindowFrame.Read(window.Handle); _rightInset = _initial.Window.Right - _actions.PointToScreen(new(0, 0)).X;
        CompositionTarget.Rendering += OnRendering; Capture("Begin");
    }
    internal void ObserveMessage(int message, nint wParam, nint lParam)
    {
        if (message is not (0x0046 or 0x0047 or 0x0005 or 0x0083 or 0x0214 or 0x0232 or 0x007C)) return;
        _messages[message] = _messages.GetValueOrDefault(message) + 1;
        if (message == 0x0214) _side = (int)wParam;
        if (message == 0x007C && unchecked((int)wParam) == -16)
        {
            var style = Marshal.PtrToStructure<StyleChange>(lParam);
            if (((style.Before ^ style.After) & 0x10000000) != 0) _visibilityChanges++;
        }
    }
    private void OnRendering(object? sender, EventArgs args) => Capture("Rendering");
    internal void Capture(string phase)
    {
        if (_disposed) return;
        try
        {
            var frame = WindowFrame.Read(_window.Handle); var point = _actions.PointToScreen(new(0, 0));
            var error = point.X - (frame.Window.Right - _rightInset);
            if (frame.ClipRegion is not null) _clipFrames++;
            if (_side is 1 or 4 or 7) _maxLeftRightDrift = Math.Max(_maxLeftRightDrift, Math.Abs(frame.Window.Right - _initial.Window.Right));
            if (phase == "Rendering") { _renderFrames++; _maxRenderError = Math.Max(_maxRenderError, Math.Abs(error)); }
            _frames.Enqueue(new { Phase = phase, Side = _side, Milliseconds = Stopwatch.GetElapsedTime(_started).TotalMilliseconds,
                Frame = frame, Model = _window.Panel.Bounds, ContentWidth = ((FrameworkElement)_window.Content).ActualWidth,
                ActionsScreenX = point.X, ActionsError = error });
            _samples++; if (_frames.Count > 256) _frames.Dequeue();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
    public void Dispose()
    {
        if (_disposed) return;
        CompositionTarget.Rendering -= OnRendering; Capture("End"); _disposed = true;
        var report = new { StartedAt = _startedAt, FrameImplementation = "FullClient", Initial = _initial, Side = _side,
            WindowRenderMode = HwndSource.FromHwnd(_window.Handle)?.CompositionTarget.RenderMode.ToString(),
            ProcessRenderMode = RenderOptions.ProcessRenderMode.ToString(), HardwareTier = RenderCapability.Tier >> 16,
            Presentation = _livePresentation is null ? "WpfPerPixelLayeredFallback" : "LiveResizeFrameSubmission",
            LivePresentation = _livePresentation, AllowsTransparency = _window.AllowsTransparency,
            UsesPerPixelOpacity = HwndSource.FromHwnd(_window.Handle)?.CompositionTarget.UsesPerPixelOpacity,
            TotalSamples = _samples, RenderFrames = _renderFrames, ClipFrames = _clipFrames,
            VisibilityStyleChanges = _visibilityChanges, MaximumRenderButtonError = _maxRenderError,
            MaximumFixedRightDrift = _maxLeftRightDrift, Messages = _messages, Frames = _frames.ToArray() };
        _ = Task.Run(() =>
        {
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(temporary, JsonSerializer.Serialize(report)); File.Move(temporary, _path, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        });
    }
    [StructLayout(LayoutKind.Sequential)] private struct StyleChange { internal uint Before, After; }
}
