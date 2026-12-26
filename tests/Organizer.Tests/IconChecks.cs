using Organizer.Core;
using Organizer.Windows;

internal static class IconChecks
{
    internal static void Run(Action<bool, string> check)
    {
        using var sta = new StaExecutor();
        var icons = new IconProvider(sta);
        var empty = icons.RecycleBinIconAsync(false).GetAwaiter().GetResult();
        var full = icons.RecycleBinIconAsync(true).GetAwaiter().GetResult();
        check(empty is { Length: > 0 } && full is { Length: > 0 } && !empty.SequenceEqual(full),
            "Windows supplies distinct empty and full Recycle Bin icons");
        var original = icons.GetAsync("not-on-disk.txt", ItemKind.File).GetAwaiter().GetResult();
        check(original is { Length: > 0 }, "ordinary document icon loads from its type without accessing a source file");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocked = sta.RunAsync(() => { entered.Set(); release.Wait(TimeSpan.FromSeconds(5)); });
        try
        {
            check(entered.Wait(TimeSpan.FromSeconds(3)), "icon worker can be held busy for the cache regression");
            var cached = icons.GetAsync("another-folder/another-document.txt", ItemKind.File);
            check(cached.IsCompletedSuccessfully && ReferenceEquals(original, cached.Result),
                "cached document icons are immediately available even while Shell extraction is blocked");
        }
        finally { release.Set(); blocked.GetAwaiter().GetResult(); }
        check(new uint[] { 0x8005, 0x8006, 0x8007, 0x8008, 0x8009, 0x800A, 0x800B }.All(t => !DesktopChangeMonitor.IsCatalogChange(t)),
            "focus selection drag location and state changes cannot queue a desktop directory scan");
        check(new uint[] { 0x8000, 0x8001, 0x8004, 0x800C }.All(DesktopChangeMonitor.IsCatalogChange),
            "create delete reorder and rename still refresh the desktop catalog");
        using var first = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        var calls = 0;
        using var monitor = new DesktopChangeMonitor(() =>
        {
            if (Interlocked.Increment(ref calls) == 1) { first.Set(); finish.Wait(TimeSpan.FromSeconds(3)); }
            else second.Set();
        }, observeDesktop: false);
        monitor.SignalChange();
        try
        {
            check(first.Wait(TimeSpan.FromSeconds(2)), "desktop event dispatch does not require periodic polling");
            for (var i = 0; i < 100; i++) monitor.SignalChange();
            check(calls == 1, "a desktop event burst cannot overlap an active callback");
        }
        finally { finish.Set(); }
        check(second.Wait(TimeSpan.FromSeconds(2)) && calls == 2, "events arriving during processing are coalesced into one trailing refresh");
        monitor.Dispose(); monitor.SignalChange();
        Thread.Sleep(150);
        check(calls == 2, "disposed change monitoring ignores later events and pending timers");
        CheckIconNormalization(check);
        CheckRecycleBinMonitorCoalescing(check);
    }

    private static void CheckIconNormalization(Action<bool, string> check)
    {
        using var padded32 = new System.Drawing.Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(padded32))
            g.FillRectangle(System.Drawing.Brushes.Gold, 2, 4, 28, 22);
        var cropped32 = IconProvider.NormalizeIconBitmap(padded32);
        try
        {
            check(cropped32.Width == 32 && cropped32.Height == 32 && cropped32.GetPixel(10, 10).A == 255,
                "a 32x32 icon drawn in the top-left corner of a 64x64 canvas is cropped cleanly to 32x32");
        }
        finally { if (!ReferenceEquals(cropped32, padded32)) cropped32.Dispose(); }

        using var padded16 = new System.Drawing.Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(padded16))
            g.FillRectangle(System.Drawing.Brushes.Gold, 1, 2, 13, 12);
        var cropped16 = IconProvider.NormalizeIconBitmap(padded16);
        try
        {
            check(cropped16.Width == 16 && cropped16.Height == 16 && cropped16.GetPixel(5, 5).A == 255,
                "a 16x16 icon drawn in the top-left corner of a 64x64 canvas is cropped cleanly to 16x16");
        }
        finally { if (!ReferenceEquals(cropped16, padded16)) cropped16.Dispose(); }

        using var full = new System.Drawing.Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(full))
            g.FillRectangle(System.Drawing.Brushes.OrangeRed, 9, 4, 46, 56);
        var keptFull = IconProvider.NormalizeIconBitmap(full);
        check(ReferenceEquals(keptFull, full), "a normal 64x64 icon is kept unchanged");

        using var empty = new System.Drawing.Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var keptEmpty = IconProvider.NormalizeIconBitmap(empty);
        check(ReferenceEquals(keptEmpty, empty), "a fully transparent icon canvas is kept unchanged without crashing");
    }

    private static void CheckRecycleBinMonitorCoalescing(Action<bool, string> check)
    {
        using var first = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        var calls = 0;
        using var monitor = new RecycleBinMonitor(() =>
        {
            if (Interlocked.Increment(ref calls) == 1) { first.Set(); finish.Wait(TimeSpan.FromSeconds(3)); }
            else second.Set();
        }, observeShell: false);
        monitor.SignalChange();
        try
        {
            check(first.Wait(TimeSpan.FromSeconds(2)), "Recycle Bin event dispatch does not require periodic polling");
            for (var i = 0; i < 100; i++) monitor.SignalChange();
            check(calls == 1, "a Recycle Bin event burst cannot overlap an active callback");
        }
        finally { finish.Set(); }
        check(second.Wait(TimeSpan.FromSeconds(2)) && calls == 2, "Recycle Bin events arriving during processing coalesce into one trailing refresh");
        monitor.Dispose();
        monitor.SignalChange();
        Thread.Sleep(220);
        check(calls == 2, "disposed Recycle Bin monitoring ignores later events and pending timers");
        using (var liveMonitor = new RecycleBinMonitor(() => { }, observeShell: true))
            check(liveMonitor.IsObserving, "Recycle Bin Shell notification monitor registers and disposes cleanly");
    }
}
