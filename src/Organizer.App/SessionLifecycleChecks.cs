using System.Windows;
using Organizer.App.ViewModels;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static async Task CheckSessionLifecycleAsync(WorkspaceViewModel shared, double scale, List<string> cases, string root)
    {
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException("Lifecycle verification failed: " + name); cases.Add(name); }
        var area = new System.Drawing.Rectangle(0, 0, (int)(1200 * scale), (int)(700 * scale));
        var display = new PhysicalDisplay("LIFECYCLE", area, area, scale);
        var dropPath = Path.Combine(root, "lifecycle-item-3.txt"); File.WriteAllText(dropPath, "lifecycle fixture");
        var dropId = DesktopCatalog.Identity(dropPath, ItemKind.File);
        var catalog = new MutableCatalog { Items = Enumerable.Range(0, 7).Select(i => new DesktopItem(i == 3 ? dropId : "life:" + i,
            Path.Combine(root, "lifecycle-item-" + i + ".txt"), "Lifecycle " + i, ItemKind.File)).ToArray() };
        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), catalog, new ReplacementDropShell(shared.Shell), shared.Icons);
        workspace.SetDisplays([display]); await workspace.RefreshAsync();
        Check(workspace.Items.All(i => i.Icon is null), "catalog refresh leaves icons unloaded before partition views are created");
        workspace.CreatePanel("A"); workspace.CreatePanel("B");
        var target = workspace.Panels[0]; var tab = workspace.Panels[1].Active.Id;
        workspace.Assign(["life:0", "life:1"], target.Active.Id); workspace.Assign(["life:2"], tab);
        workspace.Service.MoveCollection(tab, target.Id); workspace.RebuildPanels();
        var projection = new ControlledProjection { PendingSupport = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var hosts = new List<SessionTestHost>(); var guards = new List<SessionTestGuard>();
        NativeSessionDependencies Dependencies() => new()
        {
            Displays = () => [display], ObserveChanges = false, Heartbeat = false,
            Host = () => { var host = new SessionTestHost(); hosts.Add(host); return host; },
            Recovery = (_, _) => { var guard = new SessionTestGuard(); guards.Add(guard); return guard; }
        };
        var directory = Path.Combine(root, "lifecycle");
        await using var session = new NativePanelSession(workspace, directory, projection, Dependencies());
        projection.BeforeApply = () => Check(session.Windows.Count > 0 && session.Windows.All(w => w.HasSolidBackground && w.Backdrop is null && w.HasRendered && !w.ItemsPresented),
            "projection waits for solid first frames without wallpaper while grouped bodies remain hidden");
        var start = session.StartAsync(); await Render();
        Check(!start.IsCompleted && session.Windows.Count == 0 && projection.Applies == 0, "pending native compatibility never exposes partition windows or hides native icons");
        projection.PendingSupport.SetResult(); await start;
        Check(session.Active && session.Windows.All(w => w.ItemsPresented) && hosts[0].Commits == 1 && File.Exists(Path.Combine(directory, "session-ready.json")),
            "startup commits readiness only after native projection and visible partition items");
        projection.BeforeApply = null;
        var first = session.Windows.Single();
        Check(!Organizer.App.Views.PanelControl.CanDetachTitle(1) && Organizer.App.Views.PanelControl.CanDetachTitle(2),
            "a title can be detached only when its partition contains multiple categories");
        var originalBounds = WindowPlacement.Read(first.Handle);
        var originalX = target.X;
        var originalCollectionIds = target.Model.CollectionIds.ToArray();
        var originalMembership = workspace.Service.State.Collections.ToDictionary(c => c.Id, c => c.ItemIds.ToArray());
        first.RunMoveGesture(() => WindowPlacement.Apply(first.Handle, new(originalBounds.X + (int)(35 * scale),
            originalBounds.Y, originalBounds.Width, originalBounds.Height)));
        Check(target.X > originalX && session.Windows.Count == 1 && target.Model.CollectionIds.SequenceEqual(originalCollectionIds)
            && originalMembership.All(pair => workspace.Service.GetCollection(pair.Key).ItemIds.SequenceEqual(pair.Value))
            && projection.Applies == 1,
            "moving a merged native panel preserves both categories and their item ownership without another Shell handoff");
        var closeRequested = false; session.ExitRequested += () => closeRequested = true;
        first.Close(); await Render();
        Check(closeRequested && first.IsVisible && workspace.Panels.Count == 1 && workspace.Service.State.Collections.Count == 2
            && workspace.Service.State.Collections.Sum(c => c.ItemIds.Count) == 3,
            "ordinary window close requests application exit without deleting partitions categories or grouped membership");
        Check(!first.ShowInTaskbar, "production partition windows never appear in the taskbar");
        for (var i = 0; i < 20; i++)
        {
            first.Title = "Attached title " + i;
            Check(first.RunTabGesture(tab, new(500 * scale, 250 * scale), new(30, 18), floating => true), "attached tab tears off without title-style overflow " + i);
            await session.PulseAsync();
            var floatingWindow = session.Windows.Single(w => w.Panel.Id != target.Id);
            Check(floatingWindow.MergeTitleAt(new((target.X + 90) * scale, (target.Y + 18) * scale)), "attached tab merges into the title strip " + i);
            await session.PulseAsync();
        }
        Check(projection.Applies == 1 && session.Windows.Count == 1 && workspace.Service.GetCollection(tab).ItemIds.SequenceEqual(["life:2"]),
            "forty detach and merge operations preserve membership without reentering Explorer projection");
        workspace.CreatePanel("Independent"); await session.PulseAsync();
        var second = workspace.Panels.Single(p => p.Id != target.Id);
        workspace.Assign(["life:1"], second.Active.Id); await session.PulseAsync();
        Check(session.Windows.Count == 2 && session.Windows.All(w => w.ItemsPresented) && projection.Applies == 1
            && workspace.Items.All(i => !i.IsNativePending), "transferring an acknowledged file leaves both partitions visible without a native scan");
        var firstHandoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        projection.PendingApply = firstHandoff;
        var reads = catalog.Reads;
        await workspace.ImportAsync([catalog.Items[3].Location], second.Active.Id, display.Id, new(0, 0));
        Check(catalog.Reads == reads && workspace.FindItem(dropId)!.IsNativePending,
            "dropping a known desktop file skips catalog scanning and gates only the new item");
        await Render();
        Check(projection.Applies == 2 && session.Windows.All(w => w.ItemsPresented)
            && !workspace.FindItem("life:0")!.IsNativePending && !workspace.FindItem("life:1")!.IsNativePending,
            "drop queues handoff immediately without heartbeat while both existing bodies remain visible");
        var secondWindow = session.Windows.Single(w => w.Panel.Id == second.Id);
        var tiles = Children<Organizer.App.Views.ItemTile>(secondWindow).ToArray();
        Check(tiles.Any(t => t.DataContext is ItemViewModel i && i.Id == "life:1" && t.Opacity == 1 && t.IsHitTestVisible)
            && tiles.Any(t => t.DataContext is ItemViewModel i && i.Id == dropId && t.Opacity == 0 && !t.IsHitTestVisible),
            "item template keeps existing tiles interactive and hides only the pending arrival");
        workspace.Assign(["life:4"], target.Active.Id);
        var secondHandoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        projection.PendingApply = secondHandoff; firstHandoff.SetResult();
        await AwaitCondition(() => projection.Applies == 3);
        Check(!workspace.FindItem(dropId)!.IsNativePending && workspace.FindItem("life:4")!.IsNativePending
            && session.Windows.All(w => w.ItemsPresented), "an earlier acknowledgement cannot reveal a later pending arrival or blank another partition");
        secondHandoff.SetResult(); await AwaitCondition(() => !workspace.FindItem("life:4")!.IsNativePending);
        projection.PendingApply = null;
        Check(session.Windows.All(w => w.ItemsPresented) && workspace.Items.All(i => !i.IsNativePending),
            "each new item becomes visible after its own native handoff completes");
        var batchFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        projection.PendingApply = batchFirst;
        var beforeBatch = projection.Applies;
        workspace.Assign(["life:5", "life:6"], second.Active.Id); await Render();
        Check(projection.Applies == beforeBatch + 1 && workspace.FindItem("life:5")!.IsNativePending && workspace.FindItem("life:6")!.IsNativePending,
            "a batch drop begins handoff while its source icons remain native");
        batchFirst.SetResult(); await AwaitCondition(() => !workspace.FindItem("life:5")!.IsNativePending && !workspace.FindItem("life:6")!.IsNativePending);
        Check(projection.Applies == beforeBatch + 1 && session.Windows.All(w => w.ItemsPresented),
            "one batch drop uses one acknowledged native transaction while existing contents remain visible");
        projection.PendingApply = null;
        var beforeMissing = projection.Applies;
        var presentCatalog = catalog.Items;
        catalog.Items = catalog.Items.Where(item => item.Id != "life:6").ToArray();
        await workspace.RefreshAsync(); await session.PulseAsync();
        Check(workspace.FindItem("life:6")!.Missing && !projection.LastGroups.Contains("life:6")
            && workspace.Service.OwnerOf("life:6") == second.Active.Id && projection.Applies == beforeMissing + 1,
            "unavailable saved items stay out of native handoff without deleting their metadata");
        catalog.Items = presentCatalog; await workspace.RefreshAsync(); await session.PulseAsync();
        Check(projection.LastGroups.Contains("life:6") && !workspace.FindItem("life:6")!.Missing,
            "the same returning file identity resumes native handoff and its prior category");
        // Smart partition preview follows the single-presentation invariant: previewed loose desktop items
        // are withdrawn from native desktop while preview is open, and restored on cancel or skip.
        workspace.Assign(["life:2"], null); await session.PulseAsync();
        Check(!projection.LastGroups.Contains("life:2") && workspace.Service.OwnerOf("life:2") is null,
            "ungrouped item returns to native desktop before smart preview opens");
        var previewHandoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        projection.PendingApply = previewHandoff;
        workspace.OpenSmartPartitionPreview(display.Id);
        await Render();
        Check(workspace.FindItem("life:2")!.IsNativePending && workspace.Service.OwnerOf("life:2") is null,
            "smart preview gates newly withdrawn desktop items behind IsNativePending before native acknowledgement");
        previewHandoff.SetResult();
        await AwaitCondition(() => !workspace.FindItem("life:2")!.IsNativePending && projection.LastGroups.Contains("life:2"));
        projection.PendingApply = null;
        Check(projection.LastGroups.Contains("life:2") && workspace.Service.OwnerOf("life:2") is null,
            "open smart preview hides previewed loose items from native desktop without committing group ownership");

        workspace.CancelSmartPartitionPreview();
        await session.PulseAsync();
        Check(!projection.LastGroups.Contains("life:2") && workspace.Service.FindInbox() is null && workspace.Service.OwnerOf("life:2") is null,
            "cancelling smart preview restores loose desktop items to native desktop and cleans up temporary inbox");

        workspace.OpenSmartPartitionPreview(display.Id);
        await session.PulseAsync();
        var life2Row = workspace.SmartPartitionPreview!.AllRows.Single(r => r.Id == "life:2");
        workspace.SmartPartitionPreview.SetRowDestination(life2Row, SmartPreviewDestinationKind.Skip, null);
        workspace.ConfirmSmartPartitionPreview();
        await session.PulseAsync();
        Check(!projection.LastGroups.Contains("life:2") && workspace.Service.OwnerOf("life:2") is null,
            "confirming smart preview restores items marked as keep-in-place back to native desktop");

        // Drag-hover commit switching away from a merged inbox tab must cancel smart preview and restore desktop items.
        var tempInbox = workspace.EnsureInboxPanel(display.Id);
        workspace.MergePanels(tempInbox.Id, target.Id);
        await session.PulseAsync();
        workspace.OpenSmartPartitionPreview(display.Id);
        await session.PulseAsync();
        Check(workspace.HasSmartPartitionPreview && projection.LastGroups.Contains("life:2"),
            "merged inbox preview withdraws loose desktop items");
        var normalTabId = target.Model.CollectionIds.First(id => id != workspace.Service.FindInbox()!.Id);
        target.PreviewDragCollection(normalTabId);
        target.FinishDragCollection(commit: true, normalTabId);
        await session.PulseAsync();
        Check(!workspace.HasSmartPartitionPreview && !projection.LastGroups.Contains("life:2"),
            "committing a drag-hover tab switch off the inbox cancels smart preview and restores desktop items");
        workspace.Service.DeleteCollection(workspace.Service.FindInbox()!.Id);
        workspace.RebuildPanels();
        await session.PulseAsync();

        // Collapsing the preview host panel cancels smart preview and restores loose desktop items.
        workspace.OpenSmartPartitionPreview(display.Id);
        await session.PulseAsync();
        var collapseHost = workspace.Panels.Single(p => p.IsActiveInbox);
        Check(workspace.HasSmartPartitionPreview && projection.LastGroups.Contains("life:2"),
            "standalone inbox preview withdraws loose desktop items before collapse");
        collapseHost.ToggleCollapsed(display.Logical.WorkArea.Width, display.Logical.WorkArea.Height);
        await session.PulseAsync();
        Check(!workspace.HasSmartPartitionPreview && !projection.LastGroups.Contains("life:2") && workspace.Service.FindInbox() is null,
            "collapsing the preview host panel cancels smart preview and restores loose desktop items");

        // Restore life:2 to its original category before checking stop-while-in-flight below.
        workspace.Assign(["life:2"], tab); await session.PulseAsync();
        projection.PendingApply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.Assign(["life:2"], null); var update = session.PulseAsync(); await Render();
        Check(session.Windows.All(w => w.ItemsPresented), "ungrouping one item never conceals other partition contents");
        var stop = session.StopAsync(); Check(ReferenceEquals(stop, session.StopAsync()), "concurrent stop callers share one cleanup operation");
        await Render();
        Check(!stop.IsCompleted && projection.Restores == 0, "stop waits for the in-flight projection before restoring native desktop");
        projection.PendingApply.SetResult(); await update; await stop;
        Check(!session.Active && session.Windows.Count == 0 && projection.Restores == 1 && guards[0].Disposed && hosts[0].Released == true
            && !File.Exists(Path.Combine(directory, "session-ready.json")), "stopped generation cannot resurrect windows or publish stale readiness");

        var cancelledItems = new ControlledProjection { PendingSupport = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using (var cancelled = new NativePanelSession(workspace, Path.Combine(root, "cancelled-start"), cancelledItems, new()
        {
            Displays = () => [display], ObserveChanges = false, Heartbeat = false,
            Host = () => new SessionTestHost(), Recovery = (_, _) => new SessionTestGuard()
        }))
        {
            var pending = cancelled.StartAsync(); await Render(); await cancelled.StopAsync(); cancelledItems.PendingSupport.SetResult(); await pending; await Render();
            Check(!cancelled.Active && cancelled.Windows.Count == 0 && cancelledItems.Applies == 0,
                "cancelling startup during native compatibility never creates late desktop windows");
        }
        var failures = new List<string>(); workspace.Error += failures.Add;
        var temporaryTimeout = new NativeDesktopInitializationException(unchecked((int)0x800705B4), 0);
        var recoveredItems = new ControlledProjection { SupportFailures = new Queue<Exception>([temporaryTimeout, temporaryTimeout]) };
        var recoveredHost = new SessionTestHost(); var recoveredGuard = new SessionTestGuard();
        await using (var recovered = new NativePanelSession(workspace, Path.Combine(root, "timeout-recovery"), recoveredItems, new()
        {
            Displays = () => [display], ObserveChanges = false, Heartbeat = false,
            InitializationRetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
            Host = () => recoveredHost, Recovery = (_, _) => recoveredGuard
        }))
        {
            await recovered.StartAsync();
            Check(recovered.Active && recoveredItems.SupportCalls == 3 && recoveredItems.Applies == 1 && failures.Count == 0,
                "transient desktop thread timeouts retry before handoff and recover without an error dialog");
        }
        var timedOutItems = new ControlledProjection { SupportFailures = new Queue<Exception>(Enumerable.Repeat(temporaryTimeout, 4)) };
        var neverPrepared = new SessionTestHost();
        await using (var timedOut = new NativePanelSession(workspace, Path.Combine(root, "timeout-exhausted"), timedOutItems, new()
        {
            Displays = () => [display], ObserveChanges = false, Heartbeat = false,
            InitializationRetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
            Host = () => neverPrepared, Recovery = (_, _) => new SessionTestGuard()
        }))
        {
            await timedOut.StartAsync();
            Check(!timedOut.Active && timedOutItems.SupportCalls == 4 && timedOutItems.Applies == 0
                && timedOut.Windows.Count == 0 && neverPrepared.Released is null && failures.Count == 1,
                "persistent timeout is bounded and reports failure while preserving the native desktop");
        }
        failures.Clear();
        var otherFailure = new ControlledProjection { SupportFailures = new Queue<Exception>([new NativeDesktopInitializationException(unchecked((int)0x80004002), 4)]) };
        await using (var failedSupport = new NativePanelSession(workspace, Path.Combine(root, "non-timeout"), otherFailure, new()
        {
            Displays = () => [display], ObserveChanges = false, Heartbeat = false,
            InitializationRetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
            Host = () => new SessionTestHost(), Recovery = (_, _) => new SessionTestGuard()
        }))
        {
            await failedSupport.StartAsync();
            Check(!failedSupport.Active && otherFailure.SupportCalls == 1 && failures.Count == 1,
                "non-timeout initialization failure is reported immediately without retry");
        }
        failures.Clear();
        var cancelledRetryItems = new ControlledProjection { SupportFailures = new Queue<Exception>([temporaryTimeout]) };
        await using (var cancelledRetry = new NativePanelSession(workspace, Path.Combine(root, "cancelled-retry"), cancelledRetryItems, new()
        {
            Displays = () => [display], ObserveChanges = false, Heartbeat = false,
            InitializationRetryDelays = [TimeSpan.FromMinutes(1)],
            Host = () => new SessionTestHost(), Recovery = (_, _) => new SessionTestGuard()
        }))
        {
            var pending = cancelledRetry.StartAsync(); await Render(); await cancelledRetry.StopAsync(); await pending;
            Check(!cancelledRetry.Active && cancelledRetryItems.SupportCalls == 1 && cancelledRetryItems.Applies == 0 && failures.Count == 0,
                "stopping during the retry delay prevents late initialization or native handoff");
        }
        var failedItems = new ControlledProjection { FailApply = true }; var failedHost = new SessionTestHost(); var failedGuard = new SessionTestGuard();
        await using (var failed = new NativePanelSession(workspace, Path.Combine(root, "failed-start"), failedItems, new()
        {
            Displays = () => [display], ObserveChanges = false, Heartbeat = false,
            Host = () => failedHost, Recovery = (_, _) => failedGuard
        }))
        {
            await failed.StartAsync();
            Check(!failed.Active && failed.Windows.Count == 0 && failedItems.Restores == 1 && failedHost.Released == true && failedGuard.Disposed && failures.Count == 1,
                "projection failure rolls back windows and native ownership before reporting the error");
        }
        var brokenRestore = new ControlledProjection { FailRestore = true }; var retainedGuard = new SessionTestGuard();
        var retainedHost = new SessionTestHost();
        await using (var recovery = new NativePanelSession(workspace, Path.Combine(root, "failed-restore"), brokenRestore, new()
        {
            Displays = () => [display], ObserveChanges = false, Heartbeat = false,
            Host = () => retainedHost, Recovery = (_, _) => retainedGuard
        }))
        {
            var exit = false; recovery.RecoveryExitRequested += () => exit = true;
            await recovery.StartAsync(); await recovery.StopAsync();
            Check(exit && retainedGuard.Detached && !retainedGuard.Disposed && retainedHost.Released == false && recovery.Windows.Count == 0,
                "failed restoration retains the recovery lease and watchdog and requests owner exit");
        }
        await CheckMixedDpiDisplaysAsync(shared, cases, root);
        File.Delete(dropPath);
    }
    private static async Task CheckMixedDpiDisplaysAsync(WorkspaceViewModel shared, List<string> cases, string root)
    {
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException("Lifecycle verification failed: " + name); cases.Add(name); }
        var ext = new PhysicalDisplay(@"MONITOR\TEST_EXT\1", new(0, 0, 1920, 1080), new(0, 0, 1920, 1032), 1.0, [@"\\.\DISPLAY2"]);
        var main = new PhysicalDisplay(@"MONITOR\TEST_MAIN\2", new(1920, 0, 2880, 1800), new(1920, 0, 2880, 1704), 2.0, [@"\\.\DISPLAY1"]);
        var cloneLow = new PhysicalDisplay(@"MONITOR\TEST_EXT\1", new(0, 0, 1920, 1080), new(0, 0, 1920, 1032), 2.0, [main.Id, @"\\.\DISPLAY1"]);
        var currentDisplays = new[] { ext, main };

        var catalog = new MutableCatalog { Items = [new DesktopItem("dpi:0", Path.Combine(root, "dpi-0.txt"), "Dpi Item", ItemKind.File)] };
        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), catalog, shared.Shell, shared.Icons);
        workspace.SetDisplays(currentDisplays);
        await workspace.RefreshAsync();
        workspace.Service.CreatePanel("待整理", @"\\.\DISPLAY1", new(550, 0, 440, 480));
        workspace.Service.CreatePanel("文件", @"\\.\DISPLAY1", new(990, 0, 450, 852));
        workspace.SetDisplays(currentDisplays);

        var projection = new ControlledProjection();
        var host = new SessionTestHost();
        var guard = new SessionTestGuard();
        await using var session = new NativePanelSession(workspace, Path.Combine(root, "mixed-dpi"), projection, new()
        {
            Displays = () => currentDisplays, ObserveChanges = false, Heartbeat = false,
            Host = () => host, Recovery = (_, _) => guard
        });
        await session.StartAsync();
        await Render();

        var inboxWindow = session.Windows.Single(w => w.Panel.Title == "待整理");
        var filesWindow = session.Windows.Single(w => w.Panel.Title == "文件");
        Check(inboxWindow.Panel.Model.MonitorId == main.Id && filesWindow.Panel.Model.MonitorId == main.Id,
            "mixed-DPI session upgrades legacy GDI MonitorId to hardware ID");
        Check(inboxWindow.Panel.Width == 440 && inboxWindow.Panel.Height == 480
            && filesWindow.Panel.Width == 450 && filesWindow.Panel.Height == 852,
            "mixed-DPI session preserves logical dimensions on 200% secondary monitor");
        Check(WindowPlacement.Read(inboxWindow.Handle) == inboxWindow.PhysicalBounds
            && WindowPlacement.Read(filesWindow.Handle) == filesWindow.PhysicalBounds,
            "mixed-DPI windows match exact PhysicalBounds after initial creation");

        // Moving across a mixed-DPI boundary must preserve logical width and height.
        var origBounds = WindowPlacement.Read(inboxWindow.Handle);
        inboxWindow.RunMoveGesture(() => WindowPlacement.Apply(inboxWindow.Handle, new(400, 100, origBounds.Width, origBounds.Height)));
        Check(inboxWindow.Panel.Model.MonitorId == ext.Id
            && inboxWindow.Panel.Width == 440 && inboxWindow.Panel.Height == 480,
            "moving a panel across mixed-DPI screens preserves logical width and height");

        // Move back to main before testing clone/restore hot refresh.
        var movedBounds = WindowPlacement.Read(inboxWindow.Handle);
        inboxWindow.RunMoveGesture(() => WindowPlacement.Apply(inboxWindow.Handle, new(3020, 0, movedBounds.Width, movedBounds.Height)));
        Check(inboxWindow.Panel.Model.MonitorId == main.Id
            && inboxWindow.Panel.Width == 440 && inboxWindow.Panel.Height == 480,
            "moving back to 200% screen preserves logical width and height");

        // Passing through a smaller monitor and returning in one gesture must preserve original logical size.
        var smallDisplay = new PhysicalDisplay(@"MONITOR\TEST_SMALL\3", new(0, 1080, 1280, 720), new(0, 1080, 1280, 672), 1.5, [@"\\.\DISPLAY3"]);
        currentDisplays = [ext, main, smallDisplay];
        workspace.SetDisplays(currentDisplays);
        var filesOrig = WindowPlacement.Read(filesWindow.Handle);
        filesWindow.RunMoveGesture(() =>
        {
            WindowPlacement.Apply(filesWindow.Handle, new(100, 1100, filesOrig.Width, filesOrig.Height));
            WindowPlacement.Apply(filesWindow.Handle, new(3900, 0, filesOrig.Width, filesOrig.Height));
        });
        Check(filesWindow.Panel.Width == 450 && filesWindow.Panel.Height == 852,
            "passing through a smaller monitor in a single move gesture preserves original logical dimensions");

        currentDisplays = [ext, main];
        workspace.SetDisplays(currentDisplays);
        var appliesBefore = projection.Applies;
        currentDisplays = [cloneLow];
        await session.RefreshDisplaysAsync();
        await Render();
        Check(filesWindow.Panel.Height <= 516 && filesWindow.Panel.Model.PreferredBounds == new RectD(990, 0, 450, 852),
            "hot display shrink clamps active window while preserving preferred layout");

        currentDisplays = [ext, main];
        await session.RefreshDisplaysAsync();
        await Render();
        Check(filesWindow.Panel.Model.MonitorId == main.Id && filesWindow.Panel.Width == 450 && filesWindow.Panel.Height == 852
            && inboxWindow.Panel.Width == 440 && inboxWindow.Panel.Height == 480
            && projection.Applies == appliesBefore,
            "hot display restore recovers exact original sizes without reentering native Explorer projection");
    }
    private static async Task AwaitCondition(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Queued native handoff did not complete.");
            await Task.Delay(10);
        }
    }
    private sealed class ControlledProjection : INativeDesktopItems
    {
        internal int Applies, Restores, SupportCalls;
        internal Queue<Exception> SupportFailures = new();
        internal HashSet<string> LastGroups = [];
        internal bool FailApply, FailRestore;
        internal Action? BeforeApply;
        internal TaskCompletionSource? PendingApply;
        internal TaskCompletionSource? PendingSupport;
        public Task EnsureSupportedAsync(string directory)
        {
            SupportCalls++;
            return SupportFailures.Count > 0 ? Task.FromException(SupportFailures.Dequeue()) : PendingSupport?.Task ?? Task.CompletedTask;
        }
        public void SetJournal(Action<IReadOnlyList<NativeDesktopEntry>> journal) { }
        public async Task ApplyAsync(IEnumerable<string> groups)
        { Applies++; LastGroups = groups.ToHashSet(StringComparer.Ordinal); BeforeApply?.Invoke(); if (FailApply) throw new IOException("Injected projection failure"); if (PendingApply is not null) await PendingApply.Task; }
        public Task RestoreAsync() { Restores++; return FailRestore ? Task.FromException(new IOException("Injected restore failure")) : Task.CompletedTask; }
        public Task PlaceAsync(IEnumerable<string> ids, PointD point) => Task.CompletedTask;
        public Task<bool> RestoreLeaseAsync(string path) => Task.FromResult(true);
    }
    private sealed class SessionTestGuard : IRecoveryWatch
    {
        public bool IsAlive => !Disposed && !Detached;
        internal bool Disposed, Detached;
        public void Dispose() => Disposed = true;
        public void Detach() => Detached = true;
    }
    private sealed class SessionTestHost : IDesktopSurfaceHost
    {
        internal int Commits;
        internal bool? Released;
        public void Prepare(string path) { }
        public void RecordNativeItems(IReadOnlyList<NativeDesktopEntry> items) { }
        public void Attach(nint window, System.Drawing.Rectangle bounds) { DesktopHost.ConfigureSurfaceStyle(window); WindowPlacement.Apply(window, bounds); }
        public void RemoveSurface(nint window) { }
        public void PromoteSurface(nint window) { }
        public void MaintainDesktopOrder() { }
        public bool IsHealthy() => Released is null;
        public void Commit() => Commits++;
        public void Release(bool restored) => Released = restored;
        public void Dispose() { }
    }
}
