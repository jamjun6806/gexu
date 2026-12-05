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
    }
}
