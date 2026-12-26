using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Core;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static async Task CheckTabIconsAsync(WorkspaceViewModel shared, double scale, string root, Action<bool, string> check)
    {
        var area = new System.Drawing.Rectangle(0, 0, (int)(1200 * scale), (int)(1100 * scale));
        var display = new Organizer.Windows.PhysicalDisplay("TAB-ICONS", area, area, scale);
        var files = Enumerable.Range(0, 55).Select(i => new DesktopItem($"tab:{i}",
            Path.Combine(root, $"test-{i}." + (i < 26 ? "png" : i < 44 ? "docx" : "txt")), $"文件 {i}", ItemKind.File)).ToArray();
        var catalog = new MutableCatalog { Items = files };
        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), catalog, shared.Shell, shared.Icons);
        workspace.SetDisplays([display]); await workspace.RefreshAsync(); workspace.CreatePanel("图片");
        var panel = workspace.Panels.Single();
        var a = panel.Active.Id;
        var b = workspace.Service.AddCollection(panel.Id, "文档").Id;
        var c = workspace.Service.AddCollection(panel.Id, "笔记").Id;
        workspace.Assign(files[..26].Select(f => f.Id), a);
        workspace.Assign(files[26..44].Select(f => f.Id), b);
        workspace.Assign(files[44..54].Select(f => f.Id), c);
        panel.CommitGeometry(display.Id, new(20, 20, 338, 992), 1200, 1100);
        var projection = new ControlledProjection();
        await using var session = new NativePanelSession(workspace, Path.Combine(root, "tab-icons"), projection, new()
        {
            Displays = () => [display], ObserveChanges = false, Heartbeat = false,
            Host = () => new SessionTestHost(), Recovery = (_, _) => new SessionTestGuard()
        });
        await session.StartAsync();
        var window = session.Windows.Single();
        var control = (PanelControl)window.Content;
        var viewer = Children<ScrollViewer>(control.ItemBody).First();
        var expected = files[..54].Select(f => workspace.FindItem(f.Id)!).ToArray();
        await AwaitCondition(() => expected.All(item => item.Icon != null));
        var originalImages = expected.Select(item => item.Icon).ToArray();
        // Windows can cap the HWND below the simulated display's height. Check
        // that viewport first, then lay out the complete 992 DIP test fixture.
        if (control.ActualHeight < panel.Height - 1)
        {
            panel.Tabs[0].Select.Execute(null);
            await Render();
            var rows = panel.Rows.Count;
            var fits = rows * panel.TileHeight <= viewer.ActualHeight;
            check(viewer.ExtentHeight == rows && (viewer.ScrollableHeight == 0) == fits,
                "screen-limited tab viewport scrolls only when its rows exceed the available space");
            control.Height = panel.Height;
            await Render();
        }
        var ready = true;
        var reads = catalog.Reads;
        var samples = new List<object>();
        for (var i = 0; i < 12; i++)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            panel.Tabs[i % 3].Select.Execute(null);
            var missing = panel.Rows.Count(row => row.Items[0].Icon == null);
            window.UpdateLayout();
            var visible = Children<ItemTile>(window).Where(tile => tile.IsVisible).ToArray();
            var blanks = visible.Count(tile => tile.Icon.Source == null);
            ready &= missing == 0 && blanks == 0 && visible.Length == panel.Rows.Count &&
                visible.OrderBy(tile => tile.TranslatePoint(default, window).Y).Select(tile => tile.DataContext)
                    .SequenceEqual(panel.Rows.Select(row => row.Items[0])) &&
                visible.All(tile => tile.DataContext is ItemViewModel item && ReferenceEquals(tile.Icon.Source, item.Icon));
            await Render();
            var ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            ready &= viewer.ScrollableHeight == 0;
            samples.Add(new { Rows = panel.Rows.Count, MissingAtSelect = missing, BlankAtLayout = blanks, ToIdleMs = ms,
                WindowHeight = window.ActualHeight, LayoutHeight = control.ActualHeight, viewer.ScrollableHeight, Visible = visible.Length });
            await AwaitCondition(() => panel.Rows.All(row => row.Items[0].Icon != null));
        }
        File.WriteAllText(Path.Combine(root, "tab-icons.json"), System.Text.Json.JsonSerializer.Serialize(samples));
        check(ready && expected.Select((item, i) => ReferenceEquals(item.Icon, originalImages[i])).All(same => same),
            "twelve tab switches reuse first-screen icons immediately with no blank or mismatched image at layout");
        check(catalog.Reads == reads && projection.Applies == 1 && workspace.FindItem(files[^1].Id)!.Icon == null,
            "tab switches leave the catalog, native ownership and scattered icons alone");
        workspace.Assign([files[0].Id], null);
        await AwaitCondition(() => expected[0].Icon == null);
        check(expected[0].Icon == null && expected[1].Icon != null,
            "ungrouping releases only the removed tab icon");
        panel.SearchText = "文件 52";
        await Render();
        var matches = Children<ItemTile>(window).Where(tile => tile.IsVisible).ToArray();
        check(matches.Length == 1 && matches[0].DataContext == expected[52] && viewer.ScrollableHeight == 0,
            "unused tab slots show neither stale search matches nor extra scroll space");
        panel.CloseSearch();
        panel.Model.View = ItemView.Icons;
        panel.UpdateAppearance();
        await Render();
        check(Children<ItemTile>(window).Count(tile => tile.IsVisible && !tile.IsList) == 10,
            "switching a tabbed list to a grid has no spare tiles");
        await session.StopAsync();
        await AwaitCondition(() => expected.All(i => i.Icon is null));
        check(expected.All(i => i.Icon is null), "closing the session releases its first-screen icons");
    }

    private static async Task CheckVisibleIconLoadingAsync(WorkspaceViewModel workspace, PanelViewModel panel,
        PanelWindow window, IReadOnlyList<DesktopItem> files, Action<bool, string> check)
    {
        var body = (FrameworkElement)((PanelControl)window.Content).FindName("ItemBody");
        var viewer = Children<ScrollViewer>(body).First();
        var first = workspace.FindItem(files[0].Id)!;
        var second = workspace.FindItem(files[1].Id)!;
        var last = workspace.FindItem(files[^1].Id)!;

        await AwaitCondition(() => first.Icon is not null && second.Icon is not null);
        check(first.Icon is BitmapSource { IsFrozen: true } && ReferenceEquals(first.Icon, second.Icon)
            && last.Icon is null,
            "realized rows share a frozen type icon while distant rows remain undecoded");

        viewer.ScrollToVerticalOffset(files.Count / 2);
        await Render();
        viewer.ScrollToEnd();
        await AwaitCondition(() => first.Icon is null && last.Icon is not null);
        check(first.Icon is null && last.Icon is not null,
            "scrolling through a long list releases icons from recycled rows and loads the destination");

        var originalView = panel.Model.View;
        try
        {
            panel.Model.View = ItemView.Icons; panel.UpdateAppearance();
            viewer.ScrollToVerticalOffset(0);
            await Render();
            await AwaitCondition(() => first.Icon is not null && last.Icon is null);
            check(first.Icon is BitmapSource { IsFrozen: true } && last.Icon is null
                && Children<ItemTile>(body).Any(tile => tile.DataContext == first && !tile.IsList),
                "the grid reloads icons for the visible items and releases distant list icons");
        }
        finally
        {
            panel.Model.View = originalView; panel.UpdateAppearance();
            viewer.ScrollToVerticalOffset(0);
            await Render();
        }
        await AwaitCondition(() => first.Icon is not null);
        check(first.Icon is BitmapSource { IsFrozen: true }
            && Children<ItemTile>(body).Any(tile => tile.DataContext == first && tile.IsList),
            "switching back to the list keeps the first icon available through the list template");
    }
}
