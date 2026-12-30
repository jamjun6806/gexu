using System.Windows;
using System.Windows.Media;
using Organizer.Core;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Windows;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static int CompareResizeFrame(PanelWindow window, LiveResizePresentation live)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var bounds = WindowPlacement.Read(window.Handle);
        var reference = new System.Windows.Media.Imaging.RenderTargetBitmap(bounds.Width, bounds.Height,
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        reference.Render((PanelControl)window.Content);
        var pixels = new int[bounds.Width * bounds.Height];
        reference.CopyPixels(pixels, bounds.Width * 4, 0);
        int differences = 0;
        for (int y = 0, i = 0; y < bounds.Height; y++)
            for (var x = 0; x < bounds.Width; x++, i++)
                if ((uint)pixels[i] != live.PixelAt(x, y)) differences++;
        return differences;
    }

    private static async Task CheckTallListResizeAsync(WorkspaceViewModel shared, double scale, string directory, Action<bool, string> check)
    {
        var area = new System.Drawing.Rectangle(0, 0, (int)(1200 * scale), (int)(1100 * scale));
        var display = new PhysicalDisplay("TALL-LIST", area, area, scale);
        var items = Enumerable.Range(0, 10).Select(i => new DesktopItem("tall:" + i,
            Path.Combine(directory, $"tall-{i}.txt"), i is >= 3 and <= 6 ? new string('长', 38) : $"文件 {i}", ItemKind.File)).ToArray();
        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(),
            new MutableCatalog { Items = items }, shared.Shell, shared.Icons);
        workspace.SetDisplays([display]); await workspace.RefreshAsync(); workspace.CreatePanel("文件");
        var panel = workspace.Panels.Single();
        workspace.Assign(items.Select(i => i.Id), panel.Active.Id);
        workspace.Service.AddCollection(panel.Id, "资料");
        workspace.Service.AddCollection(panel.Id, "工作");
        workspace.RebuildPanels();
        panel.Tabs.First().Select.Execute(null);
        panel.CommitGeometry(display.Id, new(240, 40, 338, 992), 1200, 1100);
        var window = new PanelWindow(workspace, panel, display);
        try
        {
            window.Show(); await Render();
            await AwaitCondition(() => panel.Rows.Count == 10 && panel.Rows.All(row => row.Items[0].Icon is not null));
            await Render();
            var origin = WindowPlacement.Read(window.Handle);
            WindowPlacement.SetInteractiveResize(window.Handle, true);
            try
            {
                var live = window.LiveResize!;
                foreach (var delta in new[] { -80, 40 })
                {
                    var before = live.ComposedFrames;
                    WindowPlacement.Apply(window.Handle, new(origin.X, origin.Y, origin.Width, origin.Height + delta));
                    var differences = CompareResizeFrame(window, live);
                    check(live.ComposedFrames > before && differences == 0,
                        $"tall list height change {delta} preserves exact footer and row pixels ({differences} different pixels)");
                }
                WindowPlacement.Apply(window.Handle, origin);
                var count = live.ComposedFrames;
                WindowPlacement.Apply(window.Handle, new(origin.X, origin.Y, origin.Width + 40, origin.Height));
                var labelDifferences = CompareResizeFrame(window, live);
                var firstTile = PanelControl.Descendants<ItemTile>((PanelControl)window.Content).First();
                check(Math.Abs(firstTile.ActualWidth - panel.TileWidth) < 0.51,
                    $"same frame list width {firstTile.ActualWidth}, property {firstTile.Width}, target {panel.TileWidth}, panel {panel.Width}");
                check(live.ComposedFrames > count && labelDifferences == 0,
                    $"ellipsized labels use the current width ({labelDifferences} different pixels, {live.ComposedFrames - count} composed)");
                count = live.ComposedFrames;
                WindowPlacement.Apply(window.Handle, new(origin.X, origin.Y, origin.Width + 40, (int)(220 * scale)));
                check(live.ComposedFrames == count, "newly overflowing rows trigger full scrollbar layout");
            }
            finally { WindowPlacement.SetInteractiveResize(window.Handle, false); }
            WindowPlacement.Apply(window.Handle, origin);
            panel.CommitGeometry(display.Id, new(240, 40, 338, 992), 1200, 1100);
            await Render();
            var samples = new List<object>();
            foreach (var side in new[] { 1, 2 })
            {
                var stopDelta = (int)Math.Round((side == 1 ? 84 : -48) * scale / 2.0);
                var startX = side == 1 ? origin.Left + 5 : origin.Right - 5;
                var pointer = startX + (side == 1 ? -stopDelta : stopDelta);
                var intended = PanelWindow.AtHorizontalPointer(panel.Bounds, side, startX, pointer, scale);
                check(Math.Abs(intended.Width * scale - origin.Width - stopDelta) < 0.01 &&
                    Math.Abs(intended.X * scale - origin.X + (side == 1 ? stopDelta : 0)) < 0.01,
                    $"side {side} follows the current pointer with its original grip offset");
                var stop = new System.Drawing.Rectangle(origin.X - (side == 1 ? stopDelta : 0), origin.Y, origin.Width + stopDelta, origin.Height);
                var rowTiles = PanelControl.Descendants<ItemTile>((PanelControl)window.Content).ToArray();
                WindowPlacement.SetInteractiveResize(window.Handle, true);
                var live = window.LiveResize!;
                int atRest;
                try
                {
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    var burstDeltas = new[] { 5, 19, 51, 89, 132, 178, 114, 68, 17, -21, -57, -102, -61, -14 }
                        .Select(d => (int)Math.Round(d * scale / 2.0)).Append(stopDelta);
                    foreach (var delta in burstDeltas)
                    {
                        var target = new System.Drawing.Rectangle(origin.X - (side == 1 ? delta : 0),
                            origin.Y, origin.Width + delta, origin.Height);
                        var before = timer.Elapsed.TotalMilliseconds;
                        var proposed = WindowPlacement.ReplaySizing(window.Handle, side, target);
                        WindowPlacement.Apply(window.Handle, proposed);
                        var elapsed = timer.Elapsed.TotalMilliseconds - before;
                        if (WindowPlacement.Read(live.Handle) != target)
                            throw new InvalidOperationException($"Horizontal resize missed target {side} {delta}");
                        if (rowTiles.Any(tile => Math.Abs(tile.ActualWidth - panel.TileWidth) * scale > 0.51))
                            throw new InvalidOperationException("A list row trails its window during the resize burst.");
                        samples.Add(new { side, delta, elapsed, live.LastNativeToVisibleMilliseconds, live.RasterMilliseconds,
                            live.CopyMilliseconds, live.SubmitMilliseconds, live.ComposedFrames, live.Frames });
                    }
                    atRest = live.Frames;
                    check(CompareResizeFrame(window, live) == 0, $"side {side} has current text at the final pointer position");
                    WindowPlacement.SynchronizeClientSize(window.Handle);
                    await Task.Delay(80);
                    var after = CompareResizeFrame(window, live);
                    check(atRest == live.Frames && WindowPlacement.Read(live.Handle) == stop && after == 0,
                        $"side {side} holds its final width without clipping or trailing frames ({after} different pixels)");
                }
                finally { WindowPlacement.SetInteractiveResize(window.Handle, false); }
                await Render();
                check(live.Frames == atRest && WindowPlacement.Read(window.Handle) == stop, $"releasing side {side} does not submit a duplicate or shift the window");
                panel.CommitGeometry(display.Id, new(240, 40, 338, 992), 1200, 1100);
                await Render();
            }
            File.WriteAllText(Path.Combine(directory, "horizontal-burst.json"), System.Text.Json.JsonSerializer.Serialize(samples));
        }
        finally { window.CloseForSession(); }
    }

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
                observations.Add(new { Bounds = proposed, RightPixel = RightPixel(), live.Frames, live.ComposedFrames, live.TotalMilliseconds, live.MaximumMilliseconds,
                    live.RasterMilliseconds, live.CopyMilliseconds, live.SubmitMilliseconds,
                    VisibleSubmitMilliseconds = live.LastNativeToVisibleMilliseconds, UpdateMilliseconds = updateMilliseconds });
                await Task.Delay(5);
            }
            check(rows.SequenceEqual(window.Panel.Rows), "live resize retains item rows and real-time layout");
            check((WindowFrame.Read(live.Handle).Style & 0x40000000) == 0, "presentation is an owned partition-sized top-level surface");
            File.WriteAllText(Path.Combine(directory, "live-resize-presentation.json"), System.Text.Json.JsonSerializer.Serialize(observations));
            check(live.ComposedFrames > 0, "stable list widths reuse rendered rows without resampling");
            foreach (var delta in new[] { -80, 80 })
            {
                var bounds = WindowPlacement.ReplaySizing(window.Handle, 2,
                    new(origin.X, origin.Y, origin.Width + delta, origin.Height));
                var before = live.ComposedFrames;
                WindowPlacement.Apply(window.Handle, bounds);
                var differences = CompareResizeFrame(window, live);
                check(live.ComposedFrames > before && differences == 0,
                    $"width change {delta} matches full resolution list drawing ({differences} different pixels)");
            }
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
