using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static async Task CheckReplacementDropAsync(WorkspaceViewModel shared, double scale, List<string> checks, string directory)
    {
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException(name); checks.Add(name); }
        var file = Path.Combine(directory, "replacement-shortcut-fixture.lnk");
        File.WriteAllText(file, "replacement fixture");
        try
        {
            var id = DesktopCatalog.Identity(file, ItemKind.File);
            var old = new DesktopItem("old-shortcut-identity", file, "shortcut", ItemKind.Shortcut);
            var current = new DesktopItem(id, file, "shortcut", ItemKind.Shortcut);
            var catalog = new MutableCatalog { Items = [old] };
            var area = new System.Drawing.Rectangle(0, 0, (int)(1000 * scale), (int)(700 * scale));
            var display = new PhysicalDisplay("REPLACEMENT", area, area, scale);
            using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), catalog,
                new ReplacementDropShell(shared.Shell), shared.Icons);
            workspace.SetDisplays([display]); await workspace.RefreshAsync(); workspace.CreatePanel("旧分区");
            var original = workspace.Panels[0].Active.Id; workspace.Assign([old.Id], original);
            workspace.CreatePanel("目标分区"); var target = workspace.Panels[1].Active.Id;
            catalog.Items = [current]; // The file changed before the next desktop refresh.
            await workspace.ImportAsync([file], target, display.Id, new(16, 16));
            Check(workspace.Service.OwnerOf(id) == target && workspace.Service.OwnerOf(old.Id) == original
                && workspace.FindItem(old.Id) is { Missing: true } && File.ReadAllText(file) == "replacement fixture",
                "dropping a replaced shortcut before catalog refresh groups its current identity without changing the old identity or file");
            await workspace.ImportAsync([file], original, display.Id, new(16, 16));
            Check(workspace.Service.OwnerOf(id) == original && workspace.FindItem(id) is { Missing: false }
                && File.ReadAllText(file) == "replacement fixture",
                "a missing old record at the same path cannot intercept later drops of the current shortcut");
        }
        finally { File.Delete(file); }
    }
    private sealed class ReplacementDropShell(IShellActions inner) : IShellActions
    {
        internal int ShortcutCalls { get; private set; }
        public void Open(string location) => inner.Open(location);
        public void Reveal(string location) => inner.Reveal(location);
        public Task<string> CreateDesktopShortcutAsync(string target) { ShortcutCalls++; return Task.FromResult(target); }
        public Task<OperationResult> ExecuteAsync(FileRequest request, nint owner) => inner.ExecuteAsync(request, owner);
        public bool ShowContextMenu(IReadOnlyList<string> locations, nint owner, int x, int y) => inner.ShowContextMenu(locations, owner, x, y);
        public DesktopMenuCommand ShowDesktopContextMenu(nint owner, int x, int y, bool startupEnabled) => inner.ShowDesktopContextMenu(owner, x, y, startupEnabled);
    }
    private static async Task CheckAvailabilityAsync(WorkspaceViewModel shared, double scale, List<string> cases, string directory)
    {
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException("Availability verification failed: " + name); cases.Add(name); }
        var area = new System.Drawing.Rectangle(0, 0, (int)(1200 * scale), (int)(700 * scale));
        var display = new PhysicalDisplay("AVAILABILITY", area, area, scale);
        var all = Enumerable.Range(0, 180).Select(i => new DesktopItem("available:" + i,
            Path.Combine(directory, "availability-" + i + ".txt"), "项目 " + i, ItemKind.File)).ToArray();
        var catalog = new MutableCatalog { Items = all };
        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), catalog, shared.Shell, shared.Icons);
        workspace.SetDisplays([display]); await workspace.RefreshAsync(); workspace.CreatePanel("有效文件");
        var panel = workspace.Panels.Single();
        workspace.Assign(all.Select(i => i.Id), panel.Active.Id);
        var window = new PanelWindow(workspace, panel, display);
        try
        {
            window.Show(); await Render();
            await CheckVisibleIconLoadingAsync(workspace, panel, window, all, Check);
            var bodyForMarquee = (FrameworkElement)((PanelControl)window.Content).FindName("ItemBody");
            var marqueeControl = (PanelControl)window.Content;
            var firstTile = Children<ItemTile>(bodyForMarquee).First(t => t.DataContext is ItemViewModel vm && vm.Id == all[0].Id);
            var start = firstTile.TranslatePoint(new Point(firstTile.ActualWidth - 4, 3), bodyForMarquee);
            marqueeControl.BeginMarquee(start, false);
            var viewer = Children<ScrollViewer>(bodyForMarquee).First();
            marqueeControl.UpdateMarquee(new Point(10, bodyForMarquee.ActualHeight - 4));
            await AwaitCondition(() => viewer.VerticalOffset > 0);
            Check(viewer.VerticalOffset > 0 && workspace.FindItem(all[0].Id)!.IsSelected,
                "dragging near the lower edge automatically scrolls without losing the starting row");
            viewer.ScrollToVerticalOffset(8); await Render(); await Render();
            marqueeControl.UpdateMarquee(new Point(10, bodyForMarquee.ActualHeight - 30));
            var selectedIndices = workspace.Selected().Select(i => Array.FindIndex(all, x => x.Id == i.Id)).Order().ToArray();
            Check(selectedIndices.Length > 8 && selectedIndices[0] == 0
                && selectedIndices.SequenceEqual(Enumerable.Range(0, selectedIndices.Length)),
                "scrolling while a marquee is active selects a continuous range including virtualized rows above the viewport");
            marqueeControl.EndMarquee(true); workspace.ClearSelection(); viewer.ScrollToVerticalOffset(0); await Render();
            await CheckSingleInsertAsync(workspace, panel, viewer, directory, Check);
            var missing = workspace.FindItem(all[0].Id)!; missing.IsSelected = true;
            var originalMembership = panel.Active.ItemIds.ToArray();
            catalog.Items = all.Skip(150).ToArray();
            await workspace.RefreshAsync(); await Render();
            Check(panel.Rows.SelectMany(row => row.Items).Select(i => i.Id).SequenceEqual(all.Skip(150).Select(i => i.Id))
                && panel.ItemCount == "30 个项目", "unavailable files disappear from rows and counts while remaining files retain order");
            Check(missing.Missing && !missing.IsSelected && missing.Icon is null && workspace.Selected().Length == 0,
                "an unavailable item releases its icon and cannot remain a hidden file-operation selection");
            Check(panel.Active.ItemIds.SequenceEqual(originalMembership), "hiding unavailable files never removes ownership or alters file metadata");
            panel.OpenSearch(); panel.SearchText = "项目"; await Render();
            Check(panel.ItemCount == "匹配 30 / 30 个项目" && panel.Rows.SelectMany(row => row.Items).All(i => !i.Missing),
                "search excludes unavailable items from both matches and total count");
            panel.CloseSearch(); await Render();
            var control = (PanelControl)window.Content;
            Capture(control, Path.Combine(directory, "partition-valid-items.png"));

            var rows = panel.Rows.ToArray(); var notifications = 0;
            foreach (var item in workspace.Items) item.PropertyChanged += (_, _) => notifications++;
            var layoutEvents = 0; var panelNotifications = 0;
            workspace.LayoutChanged += () => layoutEvents++;
            panel.PropertyChanged += (_, _) => panelNotifications++;
            var refreshTimes = new List<double>(); var menuTimes = new List<double>();
            var allocatedBefore = GC.GetTotalAllocatedBytes();
            for (var i = 0; i < 8; i++)
            {
                var watch = Stopwatch.StartNew(); await workspace.RefreshAsync(); await Render();
                refreshTimes.Add(watch.Elapsed.TotalMilliseconds);
                watch.Restart(); var menu = PanelMenu.Build(panel, workspace, control); menu.IsOpen = true; await Render();
                menuTimes.Add(watch.Elapsed.TotalMilliseconds); menu.IsOpen = false; await Render();
            }
            Check(notifications == 0 && rows.SequenceEqual(panel.Rows),
                "unchanged refreshes do not notify every file or rebuild visible rows, including missing metadata");
            Check(layoutEvents == 0 && panelNotifications == 0,
                "unchanged catalog refreshes do not notify partition geometry or queue native layout work");
            File.WriteAllText(Path.Combine(directory, "ui-refresh-menu-timing.json"), JsonSerializer.Serialize(new
            {
                FixtureItems = 180, VisibleItems = 30, RefreshMilliseconds = refreshTimes, MenuOpenMilliseconds = menuTimes,
                AllocatedBytes = GC.GetTotalAllocatedBytes() - allocatedBefore, LayoutEvents = layoutEvents, PanelNotifications = panelNotifications,
                Scope = "Private desktop WPF layout; catalog is in memory; not live Explorer latency"
            }, new JsonSerializerOptions { WriteIndented = true }));

            var errorCount = 0; Exception? diagnostic = null;
            workspace.Error += _ => errorCount++;
            workspace.Diagnostic += error => diagnostic = error;
            var transient = new DesktopCatalogChangedException(new System.Runtime.InteropServices.COMException("changed", unchecked((int)0x8000000B)));
            catalog.Failure = transient;
            await workspace.RefreshAsync();
            Check(errorCount == 0 && ReferenceEquals(diagnostic, transient) && rows.SequenceEqual(panel.Rows)
                && panel.Active.ItemIds.SequenceEqual(originalMembership),
                "an unstable Shell snapshot retains visible rows and ownership without a modal error");
            var failedReads = catalog.Reads; catalog.Failure = null;
            await AwaitCondition(() => catalog.Reads > failedReads);
            Check(rows.SequenceEqual(panel.Rows), "transient Shell enumeration automatically retries without rebuilding unchanged rows");

            catalog.Items = []; await workspace.RefreshAsync(); await Render();
            Check(panel.Rows.Count == 0 && panel.IsEmpty && panel.ItemCount == "0 个项目", "a category with only unavailable records displays the normal empty state");
            var emptyBody = (FrameworkElement)control.FindName("ItemBody");
            var emptyPoint = emptyBody.TranslatePoint(new Point(30, 30), control);
            Check(control.PreviewFileInsertion(new DataObject(DataFormats.FileDrop, new[] { all[0].Location }), emptyPoint)
                == panel.Active.ItemIds.Count && control.HasInsertionPreview,
                "an empty visible category still shows a file insertion line");
            workspace.EndDragFeedback();
            catalog.Items = [all[0] with { Id = "replacement-identity" }]; await workspace.RefreshAsync();
            Check(panel.Rows.Count == 0 && workspace.Service.OwnerOf("replacement-identity") is null,
                "a different file at the same path cannot inherit the missing file's category");
            catalog.Items = [all[0]]; await workspace.RefreshAsync(); await Render();
            Check(!missing.Missing && panel.Rows.Single().Items.Single() == missing && panel.ItemCount == "1 个项目",
                "the same returning file identity reappears in its original category without re-adding it");
        }
        finally { window.CloseForSession(); }
    }

    private static async Task CheckSingleInsertAsync(WorkspaceViewModel workspace, PanelViewModel panel,
        ScrollViewer viewer, string directory, Action<bool, string> check)
    {
        var id = panel.Active.ItemIds[5];
        var events = 0;
        var tabEvents = 0;
        void RowChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args) => events++;
        void TabChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args) => tabEvents++;
        var samples = new List<double>();
        var retained = true;
        panel.Rows.CollectionChanged += RowChanged;
        panel.Tabs.CollectionChanged += TabChanged;
        try
        {
            for (var i = 0; i < 6; i++)
            {
                workspace.Assign([id], null);
                await Render();
                var before = panel.Rows.ToArray();
                var watch = Stopwatch.StartNew();
                workspace.Assign([id], panel.Active.Id, index: 5);
                await Render();
                samples.Add(watch.Elapsed.TotalMilliseconds);
                retained &= panel.Rows[5].Items.Single().Id == id && viewer.VerticalOffset == 0
                    && before.Select((row, index) => ReferenceEquals(row, panel.Rows[index < 5 ? index : index + 1])).All(same => same);
            }
        }
        finally
        {
            panel.Rows.CollectionChanged -= RowChanged;
            panel.Tabs.CollectionChanged -= TabChanged;
        }
        File.WriteAllText(Path.Combine(directory, "ui-single-insert.json"), JsonSerializer.Serialize(new
        {
            Items = panel.Active.ItemIds.Count, RowEvents = events, TabEvents = tabEvents, InsertThroughIdleMs = samples,
            Scope = "Private WPF desktop, six removals and reinsertions. No OLE, Explorer or native handoff."
        }));
        check(events == 12 && tabEvents == 0 && retained,
            "six removals and insertions change only those twelve rows and preserve all untouched rows and tabs");
    }
}
