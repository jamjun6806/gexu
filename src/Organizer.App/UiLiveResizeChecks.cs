using System.Windows;
using System.Windows.Media;
using Organizer.App.Views;
using Organizer.Windows;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static async Task CheckLivePresentationAsync(PanelWindow window, string directory, Action<bool, string> check)
    {
        var origin = WindowPlacement.Read(window.Handle);
        var modelOrigin = window.Panel.Bounds;
        var control = (PanelControl)window.Content;
        var settings = (FrameworkElement)control.FindName("SettingsButton");
        var dpi = VisualTreeHelper.GetDpi(window);
        var rows = window.Panel.Rows.ToArray();
        var observations = new List<object>();
        var source = System.Windows.Interop.HwndSource.FromHwnd(window.Handle);
        System.Drawing.Rectangle? expectedPrior = null;
        var priorObserved = false;
        nint Observe(nint handle, int message, nint w, nint l, ref bool handled)
        {
            if (message == 0x47 && expectedPrior is { } prior && window.LiveResize is { } live)
                priorObserved = WindowPlacement.Read(live.Handle) == prior;
            return 0;
        }
        source.AddHook(Observe);
        WindowPlacement.SetInteractiveResize(window.Handle, true);
        try
        {
            var live = window.LiveResize ?? throw new InvalidOperationException("Native sizing did not create live presentation.");
            var fillAlpha = live.PixelAt((int)(4 * dpi.DpiScaleX), (int)(100 * dpi.DpiScaleY)) >> 24;
            check(fillAlpha is > 0 and < 255, "live resize preserves per-pixel background transparency without fading text");
            check(window.Opacity == 0, "live resize conceals only its own asynchronous WPF surface");
            var passiveStyle = WindowFrame.Read(live.Handle).ExtendedStyle;
            check((passiveStyle & 0x080800A0) == 0x080800A0 && (passiveStyle & 0x40008) == 0,
                "live surface has no taskbar entry or topmost style and cannot activate or receive pointer input");
            int RightPixel()
            {
                var bounds = WindowPlacement.Read(live.Handle);
                var top = (int)(settings.TranslatePoint(new(0, 0), control).Y * dpi.DpiScaleY);
                for (var x = bounds.Width - 1; x >= Math.Max(0, bounds.Width - 400); x--)
                    for (var y = top; y < top + (int)(settings.ActualHeight * dpi.DpiScaleY); y++)
                    {
                        var pixel = live.PixelAt(x, y);
                        if ((pixel >> 24) > 200 && (pixel & 255) > 200 && ((pixel >> 8) & 255) > 200 && ((pixel >> 16) & 255) > 200)
                            return bounds.X + x;
                    }
                throw new InvalidOperationException("Live resize frame lost its header buttons.");
            }
            var right = RightPixel();
            foreach (var delta in new[] { 80, 160, 240, 320, 240, 160, 80, 0 })
            {
                var prior = WindowPlacement.Read(live.Handle);
                var proposed = WindowPlacement.ReplaySizing(window.Handle, 1, new(origin.X + delta, origin.Y, origin.Width - delta, origin.Height));
                expectedPrior = prior; priorObserved = false;
                var updateStart = System.Diagnostics.Stopwatch.GetTimestamp();
                WindowPlacement.Apply(window.Handle, proposed);
                var updateMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(updateStart).TotalMilliseconds;
                check(priorObserved, "unrendered native resize never moves the visible old bitmap " + delta);
                check(WindowPlacement.Read(live.Handle) == proposed && RightPixel() == right,
                    "fresh pixels and geometry share one fixed-right frame " + delta);
                observations.Add(new { Bounds = proposed, RightPixel = RightPixel(), live.Frames, live.TotalMilliseconds, live.MaximumMilliseconds,
                    live.RasterMilliseconds, live.CopyMilliseconds, live.SubmitMilliseconds,
                    VisibleSubmitMilliseconds = live.LastNativeToVisibleMilliseconds, UpdateMilliseconds = updateMilliseconds });
                await Task.Delay(5);
            }
            check(rows.SequenceEqual(window.Panel.Rows), "live resize retains item rows and real-time layout");
            check((WindowFrame.Read(live.Handle).Style & 0x40000000) == 0, "presentation is an owned partition-sized top-level surface");
            File.WriteAllText(Path.Combine(directory, "live-resize-presentation.json"), System.Text.Json.JsonSerializer.Serialize(observations));
        }
        finally
        {
            source.RemoveHook(Observe);
            WindowPlacement.Apply(window.Handle, origin);
            WindowPlacement.SetInteractiveResize(window.Handle, false);
        }
        check(window.Opacity == 1, "disposing live resize restores the interactive window");
        check(window.LiveResize is { IsDisposed: true, Handle: 0 }, "release destroys the temporary presentation window");
        foreach (var side in new[] { 2, 3, 6, 4, 5, 7, 8 })
        {
            WindowPlacement.SetInteractiveResize(window.Handle, true);
            var live = window.LiveResize!;
            try
            {
                var requested = new System.Drawing.Rectangle(origin.X + (side is 4 or 7 ? 40 : 0),
                    origin.Y + (side is 3 or 4 or 5 ? 40 : 0), origin.Width - 40, origin.Height - 40);
                var next = WindowPlacement.ReplaySizing(window.Handle, side, requested);
                WindowPlacement.Apply(window.Handle, next);
                await Render();
                check(live.Frames > 1 && WindowPlacement.Read(live.Handle) == next,
                    "synchronous real-time presentation follows edge or corner " + side);
                // A cancelled native gesture restores its initial rectangle.
                WindowPlacement.Apply(window.Handle, origin);
            }
            finally { WindowPlacement.SetInteractiveResize(window.Handle, false); }
            check(window.Opacity == 1 && WindowPlacement.Read(window.Handle) == origin,
                "cancelled geometry restores the interactive surface for edge " + side);
        }
        await Task.Delay(100);
        WindowPlacement.SetInteractiveResize(window.Handle, true);
        var resized = WindowPlacement.ReplaySizing(window.Handle, 2,
            new(origin.X, origin.Y, origin.Width - 80, origin.Height));
        WindowPlacement.Apply(window.Handle, resized);
        WindowPlacement.SetInteractiveResize(window.Handle, false);
        check(Math.Abs(window.Width * dpi.DpiScaleX - resized.Width) <= 1 &&
            Math.Abs(window.ActualWidth * dpi.DpiScaleX - resized.Width) <= 1 &&
            double.IsNaN(control.Width) && double.IsNaN(control.Height) &&
            control.HorizontalAlignment == HorizontalAlignment.Stretch && control.VerticalAlignment == VerticalAlignment.Stretch,
            "handoff restores WPF size state and automatic content layout after a changed final size");
        window.Panel.CommitGeometry(window.ScreenId, modelOrigin, window.SurfaceWidth, window.SurfaceHeight);
    }
}
