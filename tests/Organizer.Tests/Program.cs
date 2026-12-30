using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Organizer.Core;
using Organizer.Persistence;
using Organizer.Windows;

internal static class Program
{
    private static int _passed;
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length >= 2 && args[0] == "--layout-readonly") return PanelLayoutRepair.Run(args[1], null);
            if (args.Length == 3 && args[0] == "--repair-panel-layout") return PanelLayoutRepair.Run(args[1], args[2]);
            if (args.Length == 2 && args[0] == "--shell-drag-readonly") return ShellDragProbe.Run(args[1]);
            if (args.Length == 2 && args[0] == "--catalog-timing-readonly") return CatalogTimingProbe.Run(args[1]);
            if (args.Length == 3 && args[0] == "--isolated-ui") return IsolatedUi.Run(args[1], args[2]);
            if (args.Length == 3 && args[0] == "--isolated-ui-default") return IsolatedUi.Run(args[1], args[2], defaultRenderer: true);
            if (args.Length == 2 && args[0] == "--isolated-native") return IsolatedUi.Run(Environment.ProcessPath!, args[1], "--native-shell-child");
            if (args.Length == 2 && args[0] == "--native-shell-child") return NativeShellProbe.Run(args[1]);
            if (args.Length == 3 && args[0] == "--initialize-private-view") return NativeShellProbe.InitializePrivateView(args[1], args[2]);
            if (args.Contains("--native-test-owner")) { Thread.Sleep(30000); return 0; }
            if (args.Contains("--menu-readonly")) return MenuChecks.ReadOnlyDesktopProbe(args.Contains("--timing") ? 7 : 1);
            if (args.Contains("--recycle-menu-readonly"))
            {
                var result = ShellActions.ProbeRecycleMenuRepair();
                Console.WriteLine(JsonSerializer.Serialize(new { ReadOnly = true, result.Count, result.Repaired })); return 0;
            }
            if (args.Contains("--native-capability-readonly"))
            {
                var supported = NativeShellItems.IsSupported();
                using var sta = new StaExecutor(); var watch = Stopwatch.StartNew();
                var items = new DesktopCatalog(sta).ReadAsync().GetAwaiter().GetResult(); watch.Stop();
                Console.WriteLine(JsonSerializer.Serialize(new { ReadOnly = true, DesktopChanged = false, NativeItemProjectionAvailable = supported,
                    CatalogItems = items.Count, CatalogElapsedMs = watch.ElapsedMilliseconds }));
                return supported ? 0 : 3;
            }
            if (args.Contains("--wallpaper-readonly"))
            {
                using var wallpaper = new WallpaperService();
                var displays = DisplayService.Read();
                var frames = wallpaper.ReadAsync(displays).GetAwaiter().GetResult();
                Console.WriteLine(JsonSerializer.Serialize(new { ReadOnly = true, ScreenCaptured = false,
                    DisplayCount = displays.Count, wallpaper.WallpaperFilesFound, wallpaper.LastError,
                    Frames = frames.Select(f => new { f.Width, f.Height, Opaque = Enumerable.Range(0, f.Width * f.Height).All(i => f.Pixels[i * 4 + 3] == 255) }) }));
                if (frames.Count != displays.Count) throw new IOException("Wallpaper snapshot unavailable for one or more displays.");
                return 0;
            }
            if (args.Contains("--probe")) return Probe();
            if (args.Contains("--host-test")) return HostTest(args);
            if (args.Contains("--host-child")) return HostChild(args);
            if (args.Contains("--shell-test")) return ShellTest();
            RunCoreTests(); RunPersistenceTests(); MenuChecks.Run(Check); RunMaterialTests(); RunShellDropTests(); RunSnapTests(); IconChecks.Run(Check);
            CatalogRetryChecks.Run(Check);
            ItemMenuChecks.Run(Check);
            AutoOrganizeChecks.Run(Check);
            RunMultiMonitorTests();
            Console.WriteLine($"PASS: {_passed} checks"); return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
    private static void Check(bool condition, string name)
    { if (!condition) throw new Exception("FAIL: " + name); _passed++; Console.WriteLine("PASS " + name); }
    private static WorkspaceService NewService() => new(new Workspace());
    private static void RunMultiMonitorTests()
    {
        var extId = @"MONITOR\AOC2401\{4d36e96e-e325-11ce-bfc1-08002be10318}\0002";
        var mainId = @"MONITOR\LEN9123\{4d36e96e-e325-11ce-bfc1-08002be10318}\0001";
        var extDisplay = new DisplayInfo(extId, new(0, 0, 1920, 1032), 1.0, [@"\\.\DISPLAY2"]);
        var mainDisplay = new DisplayInfo(mainId, new(960, 0, 1440, 852), 2.0, [@"\\.\DISPLAY1"]);

        var service = NewService();
        var inbox = service.CreatePanel("待整理", @"\\.\DISPLAY1", new(550, 0, 440, 480));
        var files = service.CreatePanel("文件", @"\\.\DISPLAY1", new(990, 0, 450, 852));
        service.State.Items["item:1"] = new() { Id = "item:1", MonitorId = @"\\.\DISPLAY1", Position = new(20, 40) };

        // Legacy GDI MonitorId upgrades smoothly to hardware ID via Aliases without changing geometry.
        service.ClampToDisplays([extDisplay, mainDisplay]);
        Check(inbox.MonitorId == mainId && inbox.Bounds == new RectD(550, 0, 440, 480)
            && files.MonitorId == mainId && files.Bounds == new RectD(990, 0, 450, 852)
            && inbox.PreferredBounds is null && files.PreferredBounds is null
            && service.State.Items["item:1"].MonitorId == mainId,
            "legacy GDI MonitorId upgrades to stable hardware ID preserving exact panel bounds");

        // Swapping GDI device numbers keeps panels anchored to their real hardware screens.
        var extSwapped = extDisplay with { Aliases = [@"\\.\DISPLAY1"] };
        var mainSwapped = mainDisplay with { Aliases = [@"\\.\DISPLAY2"] };
        service.ClampToDisplays([extSwapped, mainSwapped]);
        Check(inbox.MonitorId == mainId && inbox.Bounds == new RectD(550, 0, 440, 480)
            && files.MonitorId == mainId && files.Bounds == new RectD(990, 0, 450, 852),
            "swapped GDI device numbers keep panels anchored with unchanged sizes");

        // Temporary low-resolution clone mode shrinks active bounds but remembers preferred layout.
        var cloneLow = new DisplayInfo(extId, new(0, 0, 960, 516), 2.0, [mainId, @"\\.\DISPLAY1"]);
        service.ClampToDisplays([cloneLow]);
        Check(files.Bounds.Width == 450 && files.Bounds.Height == 516 && files.Bounds.X == 510
            && files.PreferredMonitorId == mainId && files.PreferredBounds == new RectD(990, 0, 450, 852),
            "temporary low-resolution mode clamps active size while preserving preferred monitor and bounds");

        // Returning to extended displays restores the original panel sizes and coordinates.
        service.ClampToDisplays([extDisplay, mainDisplay]);
        Check(inbox.MonitorId == mainId && inbox.Bounds == new RectD(550, 0, 440, 480)
            && files.MonitorId == mainId && files.Bounds == new RectD(990, 0, 450, 852)
            && files.PreferredMonitorId is null && files.PreferredBounds is null,
            "returning from clone mode restores exact original panel sizes and clears fallback memory");

        // Disconnecting the external screen moves an external-only panel onto main and restores on reconnect.
        var onExt = service.CreatePanel("拓展区", extId, new(1200, 300, 500, 600));
        service.ClampToDisplays([mainDisplay]);
        Check(onExt.MonitorId == mainId && onExt.PreferredMonitorId == extId && onExt.PreferredBounds == new RectD(1200, 300, 500, 600),
            "disconnecting external monitor borrows main screen while remembering preferred placement");
        service.ClampToDisplays([extDisplay, mainDisplay]);
        Check(onExt.MonitorId == extId && onExt.Bounds == new RectD(1200, 300, 500, 600)
            && onExt.PreferredMonitorId is null && onExt.PreferredBounds is null,
            "reconnecting external monitor restores panel to its original screen and size");

        // Explicit user geometry change while borrowed supersedes the remembered fallback.
        service.ClampToDisplays([mainDisplay]);
        service.DetachCollection(onExt.ActiveCollectionId, mainId, new(100, 100, 320, 320));
        service.ClampToDisplays([extDisplay, mainDisplay]);
        Check(onExt.MonitorId == mainId && onExt.Bounds == new RectD(100, 100, 320, 320),
            "explicit user geometry edit while borrowed supersedes remembered placement");

        // Validate rejects invalid PreferredBounds.
        var bad = new WorkspaceService(JsonSerializer.Deserialize<Workspace>(JsonSerializer.Serialize(service.State))!);
        bad.State.Panels[0].PreferredBounds = new(0, 0, -10, 200);
        Throws(bad.Validate, "reject non-positive PreferredBounds");

        // First boot in clone mode must defer permanent migration of legacy GDI MonitorId.
        var cloneFirst = NewService();
        var clonePanel = cloneFirst.CreatePanel("旧配置", @"\\.\DISPLAY1", new(990, 0, 450, 852));
        cloneFirst.ClampToDisplays([cloneLow]);
        Check(clonePanel.PreferredMonitorId == @"\\.\DISPLAY1" && clonePanel.PreferredBounds == new RectD(990, 0, 450, 852),
            "first launch in clone mode defers permanent legacy GDI ID migration");
        cloneFirst.ClampToDisplays([extDisplay, mainDisplay]);
        Check(clonePanel.MonitorId == mainId && clonePanel.Bounds == new RectD(990, 0, 450, 852) && clonePanel.PreferredMonitorId is null,
            "switching from initial clone mode to extended mode migrates legacy GDI ID to correct screen");

        // Collapse and expand during temporary low-resolution mode must not overwrite PreferredBounds.
        cloneFirst.ClampToDisplays([cloneLow]);
        cloneFirst.SetPanelCollapsed(clonePanel.Id, true, cloneLow.WorkArea.Width, cloneLow.WorkArea.Height);
        cloneFirst.SetPanelCollapsed(clonePanel.Id, false, cloneLow.WorkArea.Width, cloneLow.WorkArea.Height);
        cloneFirst.ClampToDisplays([extDisplay, mainDisplay]);
        Check(clonePanel.MonitorId == mainId && clonePanel.Bounds == new RectD(990, 0, 450, 852),
            "collapse and expand during temporary shrink preserve original preferred bounds");
    }
    private static void RunSnapTests()
    {
        Check(PanelSnapping.Move(new(7, 9, 300, 250), 1200, 700, []) == new RectD(0, 0, 300, 250), "snap to work-area top and left");
        Check(PanelSnapping.Move(new(890, 445, 300, 250), 1200, 700, []) == new RectD(900, 450, 300, 250), "snap to work-area right and bottom");
        Check(PanelSnapping.Move(new(390, 110, 300, 250), 1200, 700, [new(80, 100, 300, 250)]) == new RectD(380, 100, 300, 250), "snap adjacent panel edges and align tops");
        Check(PanelSnapping.Move(new(400, 400, 300, 250), 1200, 700, [new(80, 100, 300, 250)]) == new RectD(400, 400, 300, 250), "distant panel does not attract movement");
        var origin = new RectD(100, 100, 300, 250); var pointer = new PointD(150, 120);
        Check(PanelSnapping.ResizeFromOrigin(origin, new(350, 100, 50, 250), PanelEdge.Left, 1200, 700, []) == new RectD(140, 100, 260, 250),
            "left resize beyond minimum preserves the original right edge");
        Check(PanelSnapping.ResizeFromOrigin(origin, new(100, 100, 50, 250), PanelEdge.Right, 1200, 700, []) == new RectD(100, 100, 260, 250),
            "right resize beyond minimum preserves the original left edge");
        Check(PanelSnapping.ResizeFromOrigin(origin, new(100, 320, 300, 30), PanelEdge.Top, 1200, 700, []) == new RectD(100, 150, 300, 200),
            "top resize beyond minimum preserves the original bottom edge");
        Check(PanelSnapping.ResizeFromOrigin(origin, new(100, 100, 300, 30), PanelEdge.Bottom, 1200, 700, []) == new RectD(100, 100, 300, 200),
            "bottom resize beyond minimum preserves the original top edge");
        var neighbor = new RectD(0, 100, 100, 250);
        Check(PanelSnapping.Move(PanelSnapping.Drag(origin, pointer, new(154, 120)), 1200, 700, [neighbor]).X == 100
            && PanelSnapping.Move(PanelSnapping.Drag(origin, pointer, new(190, 120)), 1200, 700, [neighbor]).X == 140,
            "fixed drag origin releases a snapped neighbor without accumulating snapped feedback");
        Check(PanelSnapping.Move(PanelSnapping.Drag(origin with { X = 0 }, pointer, new(180, 120)), 1200, 700, []).X == 30,
            "desktop edge snap releases when cursor leaves its range");
        Check(PanelSnapping.Resize(new(100, 100, 300, 294), PanelEdge.Bottom, 1200, 700, [new(700, 50, 300, 350)]) == new RectD(100, 100, 300, 300),
            "bottom resize aligns with a distant panel without moving the top");
        Check(PanelSnapping.Resize(new(100, 106, 300, 294), PanelEdge.Top, 1200, 700, [new(700, 100, 300, 350)]) == new RectD(100, 100, 300, 300),
            "top resize aligns while preserving the bottom");
        Check(PanelSnapping.Resize(new(208, 100, 300, 250), PanelEdge.Left, 1200, 700, [new(200, 450, 300, 200)]) == new RectD(200, 100, 308, 250)
            && PanelSnapping.Resize(new(100, 100, 294, 250), PanelEdge.Right, 1200, 700, [new(400, 450, 300, 200)]).Width == 300,
            "left and right resize align across panels while anchoring the opposite edge");
        Check(PanelSnapping.Resize(new(100, 100, 300, 323), PanelEdge.Bottom, 1200, 700, [new(700, 50, 300, 350)]).Height == 323,
            "resizing releases alignment outside the snap range");
        Check(PanelSnapping.Resize(new(100, 100, 300, 200), PanelEdge.Bottom, 1200, 700, [new(700, 95, 300, 200)]).Height == 200,
            "resize alignment never crosses the minimum size");
        var service = NewService(); var panel = service.CreatePanel("fold", "main", new(100, 100, 300, 400)); service.Assign(["kept"], panel.ActiveCollectionId);
        service.SetPanelCollapsed(panel.Id, true, 1200, 700); panel.Bounds = panel.Bounds with { Y = 650 }; service.ClampToDisplays([new("main", new(0, 0, 1200, 700), 1)]);
        Check(panel.IsCollapsed && panel.Bounds.Y == 650 && panel.Bounds.Height == 400 && service.OwnerOf("kept") == panel.ActiveCollectionId,
            "collapsed panel preserves expanded height and ownership near the work-area edge");
        service.SetPanelCollapsed(panel.Id, false, 1200, 700);
        Check(!panel.IsCollapsed && panel.Bounds == new RectD(100, 300, 300, 400), "expansion restores height and clamps the panel into view");
    }
    private static void RunShellDropTests()
    {
        Check(ShellDropReader.ReadIds(new MemoryStream(new byte[7])).Count == 0, "reject truncated Shell drag data");
        var invalid = new byte[12]; BitConverter.GetBytes(uint.MaxValue).CopyTo(invalid, 0);
        Check(ShellDropReader.ReadIds(new MemoryStream(invalid)).Count == 0, "bound Shell drag item count before allocating offsets");
        var source = Path.Combine(Path.GetTempPath(), "gexu-drop-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(source, "unchanged");
        nint pidl = 0;
        try
        {
            Marshal.ThrowExceptionForHR(NativeMethods.SHParseDisplayName(source, 0, out pidl, 0, out _));
            var length = (int)ILGetSize(pidl); var bytes = new byte[14 + length];
            BitConverter.GetBytes(1u).CopyTo(bytes, 0); BitConverter.GetBytes(12u).CopyTo(bytes, 4); BitConverter.GetBytes(14u).CopyTo(bytes, 8);
            Marshal.Copy(pidl, bytes, 14, length);
            Check(ShellDropReader.ReadIds(new MemoryStream(bytes)).SequenceEqual([DesktopCatalog.Identity(source, ItemKind.File)]), "Shell drag resolves stable file identity without moving source");
            bytes[^1] = 1; bytes[^2] = 1;
            Check(ShellDropReader.ReadIds(new MemoryStream(bytes)).Count == 0 && File.ReadAllText(source) == "unchanged", "reject unterminated Shell PIDL and preserve source bytes");
        }
        finally { if (pidl != 0) Marshal.FreeCoTaskMem(pidl); File.Delete(source); }
    }
    [DllImport("shell32.dll")] private static extern uint ILGetSize(nint pidl);
    private static void Throws(Action action, string name)
    { try { action(); } catch (Exception) { Check(true, name); return; } throw new Exception("Expected exception: " + name); }
    private static void RunCoreTests()
    {
        var ordering = NewService(); var ordered = ordering.CreatePanel("排序", "main");
        ordering.Assign(["a", "b", "c", "d"], ordered.ActiveCollectionId);
        ordering.Assign(["a"], ordered.ActiveCollectionId, 3);
        Check(ordering.GetCollection(ordered.ActiveCollectionId).ItemIds.SequenceEqual(["b", "c", "a", "d"]), "downward insertion adjusts the gap after removing the dragged item");
        ordering.Assign(["d"], ordered.ActiveCollectionId, 0);
        Check(ordering.GetCollection(ordered.ActiveCollectionId).ItemIds.SequenceEqual(["d", "b", "c", "a"]), "upward insertion uses the exact preview gap");
        ordering.Assign(["d", "b"], ordered.ActiveCollectionId, 4);
        Check(ordering.GetCollection(ordered.ActiveCollectionId).ItemIds.SequenceEqual(["c", "a", "d", "b"]), "multi-item insertion preserves order and compensates all removed items");
        var service = NewService();
        var a = service.CreatePanel("工作", "main"); var b = service.CreatePanel("工具", "main");
        var first = a.ActiveCollectionId; var second = b.ActiveCollectionId;
        service.Assign(["a", "b", "a"], first);
        Check(service.GetCollection(first).ItemIds.SequenceEqual(["a", "b"]), "deduplicate assignment");
        service.Assign(["a"], second);
        Check(service.OwnerOf("a") == second && !service.GetCollection(first).ItemIds.Contains("a"), "single owner between collections");
        service.Assign(["a"], null); Check(service.OwnerOf("a") is null, "ungroup without deleting item");
        service.MoveCollection(first, b.Id);
        Check(service.State.Panels.Count == 1 && b.CollectionIds.Count == 2, "merge removes empty source panel");
        var detached = service.DetachCollection(first, "other", new(30, 40, 300, 300));
        Check(service.State.Panels.Count == 2 && detached.ActiveCollectionId == first, "detach preserves collection id");
        var third = service.AddCollection(detached.Id, "资料");
        service.MoveCollection(third.Id, detached.Id, 0);
        Check(detached.CollectionIds[0] == third.Id, "reorder tab");
        service.RenameCollection(third.Id, "  常用  "); Check(third.Name == "常用", "rename trims whitespace");
        Throws(() => service.RenameCollection(third.Id, " "), "reject empty name");
        var before = service.State.Items.Count;
        service.DeletePanel(detached.Id); Check(service.OwnerOf("b") is null && service.State.Items.Count == before, "delete panel releases icons only");
        service.Validate();
        var clone = new WorkspaceService(JsonSerializer.Deserialize<Workspace>(JsonSerializer.Serialize(service.State))!);
        clone.State.Collections[0].ItemIds.AddRange(["dup", "dup"]);
        Throws(clone.Validate, "reject duplicate persisted ownership");
        service.GetPanel(b.Id).Bounds = new(9999, -20, 1000, 900);
        service.ClampToDisplays([new("new-monitor", new(0, 0, 800, 600), 1)]);
        Check(b.MonitorId == "new-monitor" && b.Bounds == new RectD(0, 0, 800, 600), "clamp removed monitor and oversized panel");
        service.Reconcile([new("stable", "C:\\Desktop\\before.txt", "before", ItemKind.File, new(20, 30))], [new("new-monitor", new(0, 0, 800, 600), 1)]);
        service.Assign(["stable"], second);
        service.Reconcile([new("stable", "C:\\Desktop\\after.txt", "after", ItemKind.File)], [new("new-monitor", new(0, 0, 800, 600), 1)]);
        Check(service.OwnerOf("stable") == second && service.State.Items["stable"].LastLocation.EndsWith("after.txt"), "rename preserves identity and ownership");
        service.Reconcile([], [new("new-monitor", new(0, 0, 800, 600), 1)]);
        Check(service.OwnerOf("stable") == second, "temporarily missing item retains metadata");
        var root = Path.Combine(Path.GetTempPath(), "OrganizerCore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "keep.txt"); File.WriteAllText(path, "unchanged");
            var id = DesktopCatalog.Identity(path, ItemKind.File);
            service.Assign([id], second); service.Assign([id], null); service.DeletePanel(b.Id);
            Check(File.ReadAllText(path) == "unchanged" && Directory.GetFiles(root).Length == 1, "grouping leaves file bytes and path unchanged");
        }
        finally { Directory.Delete(root, true); }
        var assemblyRefs = typeof(Workspace).Assembly.GetReferencedAssemblies().Select(x => x.Name).ToArray();
        Check(!assemblyRefs.Any(x => x!.Contains("Windows") || x.Contains("Persistence") || x.Contains("Presentation")), "core dependency boundary");
    }
    private static void RunPersistenceTests()
    {
        var root = Path.Combine(Path.GetTempPath(), "OrganizerSqlite-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "workspace.db"); var backup = Path.Combine(root, "backup.db");
            using (var store = new SqliteWorkspaceStore(file))
            {
                Check(store.Load().Panels.Count == 0, "empty first run");
                var service = NewService(); var panel = service.CreatePanel("中文 ' quotation", "main"); service.Assign(["item"], panel.ActiveCollectionId);
                panel.IsCollapsed = true; store.Save(service.State); store.Export(backup);
                Check(store.Load().Collections[0].Name == "中文 ' quotation", "SQLite UTF8 parameterized roundtrip");
                Check(store.Load().Panels[0].IsCollapsed && store.Load().Panels[0].Bounds.Height == panel.Bounds.Height,
                    "collapsed state and expanded geometry survive SQLite reload");
                service.DeletePanel(panel.Id); store.Save(service.State); store.Import(backup);
                Check(store.Load().Panels.Count == 1 && File.Exists(file + ".before-import.bak"), "import validates and backs up existing workspace");
                var invalid = store.Load(); invalid.FormatVersion = 999;
                Throws(() => store.Save(invalid), "reject newer document before write");
                Check(store.Load().FormatVersion == 1, "failed save preserves previous state");
            }
            using var reopened = new SqliteWorkspaceStore(file);
            Check(reopened.Load().Collections[0].ItemIds.Single() == "item", "restart keeps ownership");
        }
        finally { Directory.Delete(root, true); }
    }
    private static void RunMaterialTests()
    {
        var service = NewService(); var legacy = service.CreatePanel("existing", "main");
        legacy.Color = "#183451"; legacy.Opacity = 0.84; service.Assign(["keep"], legacy.ActiveCollectionId);
        var custom = service.CreatePanel("custom", "main"); custom.Color = "#885533"; custom.Opacity = 0.42;
        Check(service.UpgradeAppearance() && legacy.Color == "#1E1E1E" && legacy.Opacity == 0.42,
            "legacy default blue panels upgrade to neutral glass tint");
        Check(custom.Color == "#885533" && custom.Opacity == 0.42 && service.OwnerOf("keep") == legacy.ActiveCollectionId,
            "appearance upgrade preserves custom colors and item ownership");
        Check(!service.UpgradeAppearance(), "appearance upgrade runs once");
        var pixels = new byte[33 * 4];
        for (var i = 0; i < 33; i++) { pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = (byte)(i < 16 ? 0 : 255); pixels[i * 4 + 3] = 255; }
        WallpaperService.Blur(pixels, 33, 1, 3);
        Check(pixels[15 * 4] > 0 && pixels[16 * 4] < 255 && pixels[15 * 4] < pixels[16 * 4],
            "wallpaper blur smooths a sharp edge without moving it");
        Check(Enumerable.Range(0, 33).All(i => pixels[i * 4 + 3] == 255), "wallpaper blur remains opaque so scattered icons do not bleed through panels");
    }
    private static int Probe()
    {
        var native = DesktopHost.FindDesktop(); Console.WriteLine(JsonSerializer.Serialize(new { native.ExplorerPid, native.IconsVisible, View = native.ViewWindow.ToInt64(), Icons = native.IconWindow.ToInt64() }));
        using var sta = new StaExecutor(); var items = new DesktopCatalog(sta).ReadAsync().GetAwaiter().GetResult();
        Console.WriteLine(JsonSerializer.Serialize(new { Count = items.Count, Positioned = items.Count(x => x.OriginalPosition is not null), SystemItems = items.Count(x => x.Kind == ItemKind.System), DuplicateIds = items.GroupBy(x => x.Id).Count(x => x.Count() > 1) }));
        return 0;
    }
    private static int HostChild(string[] args)
    {
        var lease = args[1]; var recovery = args[2];
        using var form = new System.Windows.Forms.Form { Text = "Organizer native host probe", ShowInTaskbar = false, FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, BackColor = System.Drawing.Color.FromArgb(24, 52, 81) };
        form.Show();
        using var host = new DesktopHost(); host.Prepare(lease);
        using var guard = new RecoveryGuard(recovery, lease);
        host.Attach(form.Handle, new(20, 20, 320, 160)); host.Commit();
        File.WriteAllText(lease + ".ready", "ready");
        System.Windows.Forms.Application.Run(form); return 0;
    }
    private static int HostTest(string[] args)
    {
        var recovery = Path.GetFullPath(args[1]);
        var root = Path.Combine(Path.GetTempPath(), "OrganizerHost-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var lease = Path.Combine(root, "lease.json");
        try
        {
            var before = DesktopHost.FindDesktop(); Check(before.IconsVisible, "native desktop starts visible");
            using (var form = new System.Windows.Forms.Form { ShowInTaskbar = false, FormBorderStyle = System.Windows.Forms.FormBorderStyle.None })
            using (var host = new DesktopHost())
            {
                form.Show(); host.Prepare(lease); using var guard = new RecoveryGuard(recovery, lease);
                host.Attach(form.Handle, new(20, 20, 320, 160)); host.Commit();
                Check(host.IsHealthy() && DesktopHost.FindDesktop().IconsVisible, "partition host keeps native icon window visible");
                object? shell = null;
                try
                {
                    shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
                    ((dynamic)shell!).ToggleDesktop();
                    try { Thread.Sleep(350); System.Windows.Forms.Application.DoEvents(); Check(host.SurfacesVisible, "Win+D desktop surface stays visible"); }
                    finally { ((dynamic)shell).ToggleDesktop(); Thread.Sleep(200); }
                }
                finally { if (shell is not null) Marshal.ReleaseComObject(shell); }
                host.Dispose(); Check(DesktopHost.FindDesktop().IconsVisible, "normal dispose restores native icons");
            }
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            info.ArgumentList.Add("--host-child"); info.ArgumentList.Add(lease); info.ArgumentList.Add(recovery);
            using var child = Process.Start(info)!;
            if (!SpinWait.SpinUntil(() => File.Exists(lease + ".ready") || child.HasExited, TimeSpan.FromSeconds(10)) || child.HasExited) throw new Exception("Probe child did not become ready");
            Check(DesktopHost.FindDesktop().IconsVisible, "child partition host preserves original icon layer");
            child.Kill(); child.WaitForExit();
            Check(SpinWait.SpinUntil(() => !File.Exists(lease), TimeSpan.FromSeconds(8)) && DesktopHost.FindDesktop().IconsVisible,
                "watchdog releases partition-only lease without hiding native icons");
            return 0;
        }
        finally { DesktopHost.RestoreLease(lease); Directory.Delete(root, true); }
    }
    private static int ShellTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "OrganizerShell-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var a = Path.Combine(root, "a"); var b = Path.Combine(root, "b"); Directory.CreateDirectory(a); Directory.CreateDirectory(b);
            var source = Path.Combine(a, "中文.txt"); File.WriteAllText(source, "hello");
            using var sta = new StaExecutor(); var shell = new ShellActions(sta);
            Check(shell.ExecuteAsync(new(FileAction.Copy, [source], b), 0).GetAwaiter().GetResult().Success && File.Exists(source) && File.Exists(Path.Combine(b, "中文.txt")), "Shell copy leaves source");
            Check(shell.ExecuteAsync(new(FileAction.Rename, [source], Name: "renamed.txt"), 0).GetAwaiter().GetResult().Success, "Shell rename");
            source = Path.Combine(a, "renamed.txt"); var id = DesktopCatalog.Identity(source, ItemKind.File);
            Check(shell.ExecuteAsync(new(FileAction.Move, [source], b), 0).GetAwaiter().GetResult().Success && !File.Exists(source) && File.Exists(Path.Combine(b, "renamed.txt")), "Shell move");
            Check(DesktopCatalog.Identity(Path.Combine(b, "renamed.txt"), ItemKind.File) == id, "file identity survives rename and same-volume move");
            Check(shell.ExecuteAsync(new(FileAction.NewFolder, [], b, "new"), 0).GetAwaiter().GetResult().Success && Directory.Exists(Path.Combine(b, "new")), "Shell creates folder");
            var shortcutSource = Path.Combine(a, "OrganizerShortcut-" + Guid.NewGuid().ToString("N") + ".txt"); File.WriteAllText(shortcutSource, "shortcut-source");
            var shortcut = shell.CreateDesktopShortcutAsync(shortcutSource).GetAwaiter().GetResult();
            try { Check(File.Exists(shortcut) && File.ReadAllText(shortcutSource) == "shortcut-source", "external shortcut import preserves source"); }
            finally { File.Delete(shortcut); }
            return 0;
        }
        finally { Directory.Delete(root, true); }
    }
}
