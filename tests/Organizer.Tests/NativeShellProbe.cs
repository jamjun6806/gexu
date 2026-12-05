using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Organizer.Windows;

internal static class NativeShellProbe
{
    private static readonly List<int> PaintedCounts = [];
    private static readonly Subclass PaintObserver = ObservePaint;
    private static readonly Subclass MenuObserver = ObserveMenu;
    private static Action? PrivateMenuWork;
    internal static int Run(string dataDirectory)
    {
        var source = Path.Combine(dataDirectory, "files"); Directory.CreateDirectory(source);
        for (var i = 0; i < 3; i++) File.WriteAllText(Path.Combine(source, $"keep-{i}.txt"), "unchanged-" + i);
        var report = new List<string>();
        var refreshPaints = new List<int>();
        long menuQueryMilliseconds = 0;
        var handoffMilliseconds = new List<double>();
        var batchTimings = new List<object>();
        var renameTimings = new List<object>();
        void Check(bool value, string name) { if (!value) throw new IOException(name); report.Add(name); }
        using var form = new System.Windows.Forms.Form { ShowInTaskbar = false, Width = 800, Height = 600 };
        form.Show();
        object? view = null;
        try
        {
        using (var upper = new System.Windows.Forms.Form { ShowInTaskbar = false, Width = 500, Height = 400 })
        using (var lower = new System.Windows.Forms.Form { ShowInTaskbar = false, Width = 500, Height = 400 })
        {
            upper.Show(); lower.Show();
            // Match production's unowned top-level surfaces, rather than WinForms'
            // hidden ShowInTaskbar=false owner windows which constrain Z-order.
            foreach (var handle in new[] { form.Handle, upper.Handle, lower.Handle }) NativeMethods.SetWindowLongPtr(handle, -8, 0);
            var flags = 0x0010U | 0x0001U | 0x0002U;
            NativeMethods.SetWindowPos(upper.Handle, 0, 0, 0, 0, 0, flags);
            NativeMethods.SetWindowPos(lower.Handle, upper.Handle, 0, 0, 0, 0, flags);
            NativeMethods.SetWindowPos(form.Handle, lower.Handle, 0, 0, 0, 0, flags);
            var surfaces = new[] { upper.Handle, lower.Handle };
            var firstPass = DesktopSurfaceOrder.Maintain(form.Handle, surfaces, false);
            var passes = Enumerable.Range(0, 500).Select(_ => DesktopSurfaceOrder.Maintain(form.Handle, surfaces, false)).ToArray();
            File.WriteAllText(Path.Combine(dataDirectory, "surface-order.txt"), $"root={form.Handle},upper={upper.Handle},lower={lower.Handle},above-root={NativeMethods.GetWindow(form.Handle, 3)},above-lower={NativeMethods.GetWindow(lower.Handle, 3)},first={firstPass},changes={string.Join(',', passes.Take(20))}");
            Check(passes.All(changes => changes == 0)
                && NativeMethods.GetWindow(form.Handle, 3) == lower.Handle && NativeMethods.GetWindow(lower.Handle, 3) == upper.Handle,
                "five hundred maintenance passes never reorder overlapping partition windows");
            DesktopSurfaceOrder.Promote(form.Handle, lower.Handle, surfaces);
            Check(NativeMethods.GetWindow(form.Handle, 3) == upper.Handle && NativeMethods.GetWindow(upper.Handle, 3) == lower.Handle
                && Enumerable.Range(0, 100).All(_ => DesktopSurfaceOrder.Maintain(form.Handle, surfaces, false) == 0),
                "dragging promotes one partition and subsequent maintenance preserves its order");
            NativeMethods.SetWindowPos(form.Handle, lower.Handle, 0, 0, 0, 0, flags);
            var repaired = DesktopSurfaceOrder.Maintain(form.Handle, surfaces, false);
            Check(repaired > 0 && DesktopSurfaceOrder.Maintain(form.Handle, surfaces, false) == 0,
                "a displaced partition block is repaired once without continuous z-order cycling");
        }
            using var classic = new ClassicShellView(form.Handle, source);
            view = classic.View;
            Wait(() =>
            {
                if (view is not IFolderView folder) return false;
                folder.ItemCount(2, out var count); return count == 3;
            });
            var shell = (IShellView)view!; var folderView = (IFolderView)view!;
            shell.GetWindow(out var viewWindow);
            var list = FindListView(viewWindow);
            Check(list != 0, "private Shell view exposes a native ListView");
            Check(SetWindowSubclass(list, PaintObserver, 99, 0), "private paint observer attaches before the native filter");
            var ownerData = (NativeMethods.GetWindowLongPtr(list, -16).ToInt64() & 0x1000) != 0;
            Check(view is INativeShellFolderView, "per-item Shell interface is available inside owning process");
            Check(NativeMethods.IsWindowVisible(list), "native view stays visible before removal");
            folderView.Item(0, out var removed);
            try
            {
                var removedLocation = NativeMethods.PidlName(removed, 0x80028000);
                ((INativeShellFolderView)view).RemoveObject(removed, out _);
                Check(true, "single native item removed through its owning Shell view");
                folderView.ItemCount(2, out var count);
                Check(count == 2 && SendMessage(list, 0x1004, 0, 0) == 2, "Shell model and native view agree on remaining count");
                var present = new List<string>();
                for (var i = 0; i < count; i++)
                {
                    folderView.Item(i, out var item);
                    try { present.Add(NativeMethods.PidlName(item, 0x80028000)); }
                    finally { Marshal.FreeCoTaskMem(item); }
                    folderView.SelectItem(i, 1);
                }
                folderView.ItemCount(1, out var selected);
                Check(!present.Contains(removedLocation), "removed native item is absent from Shell item enumeration");
                Check(selected == 2, $"native selection contains only remaining items (actual {selected})");
                Check(Directory.GetFiles(source).Length == 3 && Enumerable.Range(0, 3).All(i => File.Exists(Path.Combine(source, $"keep-{i}.txt"))), "view removal leaves all source files in place");
                shell.Refresh(); Wait(() => { folderView.ItemCount(2, out var restored); return restored == 3; });
                Check(NativeMethods.IsWindowVisible(list), "native refresh restores items without hiding native window");
                Check(Enumerable.Range(0, 3).All(i => File.ReadAllText(Path.Combine(source, $"keep-{i}.txt")) == "unchanged-" + i), "native lifecycle preserves source file bytes");
            }
            finally { Marshal.FreeCoTaskMem(removed); }
            var production = NativeLibrary.Load(Path.Combine(FindRoot(), "artifacts", "native", "Organizer.NativeBridge.dll"));
            try
            {
                var initialize = Marshal.GetDelegateForFunctionPointer<InitializeDesktop>(NativeLibrary.GetExport(production, "OrganizerInitializeDesktop"));
                Check(initialize(form.Handle, out _) < 0, "production bootstrap rejects a non-desktop window without installing a hook");
                Check(NativeLibrary.TryGetExport(production, "DllGetClassObject", out _) &&
                    !NativeLibrary.TryGetExport(production, "OrganizerBindPrivateView", out _) &&
                    !NativeLibrary.TryGetExport(production, "OrganizerPendingViewBindings", out _) &&
                    !NativeLibrary.TryGetExport(production, "OrganizerInitializePrivateView", out _) &&
                    !NativeLibrary.TryGetExport(production, "OrganizerProjectionScans", out _) &&
                    !NativeLibrary.TryGetExport(production, "OrganizerSetMutationProbe", out _) &&
                    !NativeLibrary.TryGetExport(production, "OrganizerRetirePrivateBroker", out _),
                    "production DLL exports COM entry and excludes private test binding");
            }
            finally { NativeLibrary.Free(production); }
            var bridgePath = Path.Combine(FindRoot(), "artifacts", "native", "Organizer.NativeBridge.Test.dll");
            var unknown = Marshal.GetIUnknownForObject(view);
            nint viewPointer = 0;
            try
            {
                var iid = typeof(IShellView).GUID; Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in iid, out viewPointer));
                Check(SetProp(viewWindow, "Gexu.PrivateTest.View", viewPointer), "private view publishes its test-only binding on its own UI thread");
                try
                {
                    var output = Path.Combine(dataDirectory, "bootstrap-result.json");
                    var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                    foreach (var value in new[] { "--initialize-private-view", viewWindow.ToInt64().ToString(), output }) info.ArgumentList.Add(value);
                    using (var blocked = Process.Start(info)!)
                    {
                        Check(WaitForSingleObject(blocked.Handle, 4000) == 0 && blocked.ExitCode == 1,
                            "cross-process hook times out while the private view stops dispatching");
                    }
                    System.Windows.Forms.Application.DoEvents();
                    Check(FindWindowEx(new nint(-3), 0, "Gexu.NativeDesktop.Broker.v10", null) == 0,
                        "expired cross-process initialization cannot bind from a late message");
                    using var initializer = Process.Start(info)!;
                    Wait(() => initializer.HasExited);
                    Check(initializer.ExitCode == 0, "separate process loads bridge into the exact private view thread without a menu");
                    using var result = JsonDocument.Parse(File.ReadAllText(output));
                    var initialized = (nint)result.RootElement.GetProperty("Broker").GetInt64();
                    Check(initialized != 0 && GetWindowThreadProcessId(initialized, out _) == GetWindowThreadProcessId(list, out _),
                        "cross-process bootstrap creates broker on the private Shell thread");
                    new NativeBridgeClient(initialized, Environment.ProcessId).Restore(true);
                }
                finally { RemoveProp(viewWindow, "Gexu.PrivateTest.View"); }
                var module = NativeLibrary.Load(bridgePath);
                var bind = Marshal.GetDelegateForFunctionPointer<BindPrivate>(NativeLibrary.GetExport(module, "OrganizerBindPrivateView"));
                var pending = Marshal.GetDelegateForFunctionPointer<PendingBindings>(NativeLibrary.GetExport(module, "OrganizerPendingViewBindings"));
                var pause = Marshal.GetDelegateForFunctionPointer<PauseBinding>(NativeLibrary.GetExport(module, "OrganizerPauseViewBinding"));
                var scans = Marshal.GetDelegateForFunctionPointer<PendingBindings>(NativeLibrary.GetExport(module, "OrganizerProjectionScans"));
                var queryMenu = Marshal.GetDelegateForFunctionPointer<PendingBindings>(NativeLibrary.GetExport(module, "OrganizerQueryPrivateMenu"));
                var setMutation = Marshal.GetDelegateForFunctionPointer<SetMutationProbe>(NativeLibrary.GetExport(module, "OrganizerSetMutationProbe"));
                var retire = Marshal.GetDelegateForFunctionPointer<RetireProbe>(NativeLibrary.GetExport(module, "OrganizerRetirePrivateBroker"));
                var menuWatch = Stopwatch.StartNew();
                for (var query = 0; query < 200; query++) if (queryMenu() != 1) throw new IOException("Private menu query failed.");
                menuWatch.Stop(); menuQueryMilliseconds = menuWatch.ElapsedMilliseconds;
                Check(FindWindowEx(new nint(-3), 0, "Gexu.NativeDesktop.Broker.v10", null) == 0,
                    "two hundred menu queries add commands without desktop initialization or file scanning");
                Check(BindFromWorker(bind, viewPointer, pending, pause) == 0 && pending() == 0,
                    "unresponsive private view times out and removes the temporary hook request");
                System.Windows.Forms.Application.DoEvents(); folderView.ItemCount(2, out var untouched);
                Check(untouched == 3, "expired thread initialization leaves the native model untouched");
                Check(SetWindowSubclass(viewWindow, MenuObserver, 91, 0), "private menu observer is installed before the native Shell guard");
                var broker = BindFromWorker(bind, viewPointer);
                Check(broker != 0, "native broker marshals from a different apartment to the private view thread");
                Check(GetWindowThreadProcessId(broker, out _) == GetWindowThreadProcessId(list, out _), "broker and native filter belong to the Shell view thread");
                var client = new NativeBridgeClient(broker, Environment.ProcessId);
                var id = DesktopCatalog.Identity(Path.Combine(source, "keep-0.txt"), Organizer.Core.ItemKind.File);
                var busyRejected = false; var closeIgnored = false; Exception? callbackError = null;
                MutationProbe nested = window =>
                {
                    try
                    {
                        try { client.Restore(true); } catch (NativeDesktopBusyException) { busyRejected = true; }
                        SendMessage(window, 0x10, 0, 0); closeIgnored = NativeMethods.IsWindow(window);
                    }
                    catch (Exception error) { callbackError = error; }
                };
                setMutation(Marshal.GetFunctionPointerForDelegate(nested));
                PaintedCounts.Clear();
                client.Reconcile([id]);
                Check(PaintedCounts.Count > 0 && PaintedCounts[^1] == 2 && !PaintedCounts.Contains(3),
                    "native handoff paints the filtered view before acknowledging newly grouped items");
                setMutation(0); GC.KeepAlive(nested);
                Check(callbackError is null && busyRejected && closeIgnored && NativeMethods.IsWindow(broker),
                    "nested shutdown and close messages cannot restore or delete a broker during Shell mutation");
                folderView.ItemCount(2, out var remaining);
                Check(remaining == 2 && NativeMethods.IsWindowVisible(list), "ID-only bridge removes one item and keeps native view visible");
                System.Windows.Forms.Application.DoEvents();
                var initialSettle = Stopwatch.StartNew(); Wait(() => initialSettle.ElapsedMilliseconds >= 600);
                var idleScans = scans();
                for (var signal = 0; signal < 100; signal++)
                    foreach (var kind in new uint[] { 0x8005, 0x8006, 0x800A, 0x800B }) NotifyWinEvent(kind, list, -4, 1);
                System.Windows.Forms.Application.DoEvents(); RedrawWindow(list, 0, 0, 0x101); System.Windows.Forms.Application.DoEvents();
                Check(scans() == idleScans, "focus selection state and location notifications never scan desktop files");
                client.Reconcile([id]);
                Check(scans() == idleScans, "identical group reconciliation skips scanning an unchanged view");
                var settle = Stopwatch.StartNew(); Wait(() => settle.ElapsedMilliseconds >= 600);
                var renameScans = scans();
                for (var notification = 0; notification < 100; notification++) NotifyWinEvent(0x800C, list, -4, 1);
                var nameEvents = Stopwatch.StartNew(); Wait(() => nameEvents.ElapsedMilliseconds >= 150);
                RedrawWindow(list, 0, 0, 0x101);
                Check(scans() == renameScans, "name-only changes with the same icon count never scan or mutate the native desktop model (before " + renameScans + ", after " + scans() + ")");
                var menuBusy = false; var menuUnchanged = false; Exception? menuError = null; var menuScans = scans();
                PrivateMenuWork = () =>
                {
                    try
                    {
                        try { client.Reconcile([id]); } catch (NativeDesktopBusyException) { menuBusy = true; }
                        NotifyWinEvent(0x8004, list, -4, 1);
                        System.Windows.Forms.Application.DoEvents();
                        RedrawWindow(list, 0, 0, 0x101);
                        menuUnchanged = scans() == menuScans;
                    }
                    catch (Exception error) { menuError = error; }
                };
                var notice = Marshal.AllocHGlobal(Marshal.SizeOf<MenuNotice>());
                try
                {
                    Marshal.StructureToPtr(new MenuNotice { Window = list, Code = unchecked((uint)-5) }, notice, false); // NM_RCLICK
                    SendMessage(viewWindow, 0x4E, 0, notice);
                }
                finally { Marshal.FreeHGlobal(notice); PrivateMenuWork = null; }
                Check(menuError is null && menuUnchanged, "native right-click notification keeps filtering out of the nested Shell menu loop");
                Check(menuBusy, "native right-click menu rejects reentrant grouping until its Shell callback returns");
                System.Windows.Forms.Application.DoEvents();
                var unchangedScans = scans();
                for (var notification = 0; notification < 100; notification++) NotifyWinEvent(0x8004, list, -4, 1);
                var reorderSettle = Stopwatch.StartNew(); Wait(() => reorderSettle.ElapsedMilliseconds >= 150);
                Check(scans() == unchangedScans, "unchanged exact visible PIDLs skip file scans after structural notification bursts");
                PaintedCounts.Clear(); shell.Refresh();
                Wait(() => { folderView.ItemCount(2, out var current); return current == 2; });
                RedrawWindow(list, 0, 0, 0x101);
                Check(true, "native refresh re-applies only the grouped ID");
                Check(PaintedCounts.Count > 0 && !PaintedCounts.Contains(3), "every native paint after refresh excludes the grouped item");
                for (var refresh = 0; refresh < 10; refresh++)
                {
                    shell.Refresh(); Wait(() => { folderView.ItemCount(2, out var current); return current == 2; });
                    RedrawWindow(list, 0, 0, 0x101);
                }
                Check(!PaintedCounts.Contains(3), "ten repeated refreshes never paint the grouped item");
                Check(scans() - idleScans <= 44, "refresh notifications coalesce instead of scanning once per icon event");
                refreshPaints.AddRange(PaintedCounts);
                KillTimer(broker, 1); // Completion must be event driven, independent of the 500 ms recovery watchdog.
                folderView.SelectItem(0, 0x13); // SVSI_EDIT | SVSI_FOCUSED
                System.Windows.Forms.Application.DoEvents();
                var edit = SendMessage(list, 0x1018, 0, 0); // LVM_GETEDITCONTROL
                Check(edit != 0 && SendMessage(list, 0x1018, 0, 0) == edit, "private Shell view starts inline rename of an ungrouped item");
                folderView.Item(0, out var editedPidl);
                string editedPath;
                try { editedPath = Path.Combine(source, Path.GetFileName(NativeMethods.PidlName(editedPidl, 0x80028000))); }
                finally { Marshal.FreeCoTaskMem(editedPidl); }
                var refreshFolderId = typeof(IShellFolder).GUID; folderView.GetFolder(ref refreshFolderId, out var refreshFolderPointer);
                var refreshFolder = (IShellFolder)Marshal.GetObjectForIUnknown(refreshFolderPointer); Marshal.Release(refreshFolderPointer);
                uint refreshEaten = 0, refreshAttributes = 0;
                nint reintroduced = 0;
                PaintedCounts.Clear();
                try
                {
                    Marshal.ThrowExceptionForHR(refreshFolder.ParseDisplayName(viewWindow, 0, "keep-0.txt", ref refreshEaten, out reintroduced, ref refreshAttributes));
                    ((INativeShellFolderView)view).AddObject(reintroduced, out _);
                }
                finally { if (reintroduced != 0) Marshal.FreeCoTaskMem(reintroduced); Marshal.ReleaseComObject(refreshFolder); }
                var editingScans = scans(); var renameBusy = false;
                try { client.Reconcile([id]); } catch (NativeDesktopBusyException) { renameBusy = true; }
                NotifyWinEvent(0x800C, list, -4, 1); RedrawWindow(list, 0, 0, 0x101);
                System.Windows.Forms.Application.DoEvents();
                Check(renameBusy && scans() == editingScans && NativeMethods.IsWindow(edit) && !PaintedCounts.Contains(3),
                    "inline rename rejects bridge mutations and never paints reintroduced grouped icons over the active editor");
                var editText = new System.Text.StringBuilder(260); GetWindowText(edit, editText, editText.Capacity);
                var newLabel = editText.ToString().EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? "inline-renamed.txt" : "inline-renamed";
                PaintedCounts.Clear();
                SetWindowText(edit, newLabel);
                var commitWatch = Stopwatch.StartNew();
                SendMessage(edit, 0x100, 0x0D, 0); // Enter sent only to the private edit control.
                SendMessage(edit, 0x101, 0x0D, 0);
                var submitMilliseconds = commitWatch.Elapsed.TotalMilliseconds;
                Wait(() => SendMessage(list, 0x1018, 0, 0) == 0);
                var inlinePath = Path.Combine(source, "inline-renamed.txt");
                Wait(() => File.Exists(inlinePath));
                var fileMilliseconds = commitWatch.Elapsed.TotalMilliseconds;
                RedrawWindow(list, 0, 0, 0x101);
                Wait(() => { folderView.ItemCount(2, out var count); return count == 2 && PaintedCounts.Contains(2); });
                renameTimings.Add(new { SubmitMilliseconds = submitMilliseconds, FileMilliseconds = fileMilliseconds,
                    PaintedMilliseconds = commitWatch.Elapsed.TotalMilliseconds, Scans = scans() - editingScans });
                Check(File.ReadAllText(inlinePath) == (editedPath.EndsWith("keep-1.txt") ? "unchanged-1" : "unchanged-2")
                    && !PaintedCounts.Contains(3), "inline rename commits the typed name without painting grouped icons on the desktop");
                Check(SetTimer(broker, 1, 500, 0) != 0, "inline rename repaints without waiting for the recovery watchdog");
                File.WriteAllText(Path.Combine(dataDirectory, "inline-rename-trace.json"), JsonSerializer.Serialize(new { editedPath, inlinePath, Label = editText.ToString(), NewLabel = newLabel }));
                var commitSettle = Stopwatch.StartNew(); Wait(() => commitSettle.ElapsedMilliseconds >= 250);
                File.Move(inlinePath, editedPath); shell.Refresh();
                Wait(() => { folderView.ItemCount(2, out var current); return current == 2; });
                client.Reconcile([id]);

                var folderId = typeof(IShellFolder).GUID; folderView.GetFolder(ref folderId, out var renameFolderPointer);
                var renameFolder = (IShellFolder)Marshal.GetObjectForIUnknown(renameFolderPointer); Marshal.Release(renameFolderPointer);
                try
                {
                    var name = "keep-1.txt";
                    for (var rename = 0; rename < 8; rename++)
                    {
                        uint eaten = 0, attributes = 0;
                        Marshal.ThrowExceptionForHR(renameFolder.ParseDisplayName(viewWindow, 0, name, ref eaten, out var oldPidl, ref attributes));
                        var nextName = rename % 2 == 0 ? "renamed-ungrouped.txt" : "keep-1.txt";
                        nint newPidl = 0;
                        try { Marshal.ThrowExceptionForHR(renameFolder.SetNameOf(viewWindow, oldPidl, nextName, 0, out newPidl)); }
                        finally { Marshal.FreeCoTaskMem(oldPidl); if (newPidl != 0) Marshal.FreeCoTaskMem(newPidl); }
                        name = nextName;
                        NotifyWinEvent(0x800C, list, -4, 1);
                        if (rename == 0)
                        {
                            var beforeRename = scans(); NotifyWinEvent(0x8004, list, -4, 1);
                            Wait(() => scans() > beforeRename);
                            Check(true, "same-count rename changes the exact PIDL snapshot and still verifies file identities");
                        }
                        var renameWait = Stopwatch.StartNew(); Wait(() => renameWait.ElapsedMilliseconds >= 50);
                        folderView.ItemCount(2, out var visibleCount);
                        Check(visibleCount == 2 && File.ReadAllText(Path.Combine(source, name)) == "unchanged-1",
                            "ungrouped Shell rename completes with grouped icons filtered and file contents unchanged " + rename);
                    }
                }
                finally { Marshal.ReleaseComObject(renameFolder); }
                var renamed = Path.Combine(source, "renamed.txt"); File.Move(Path.Combine(source, "keep-0.txt"), renamed);
                shell.Refresh(); Wait(() => { folderView.ItemCount(2, out var current); return current == 2; });
                client.Restore(); Wait(() => { folderView.ItemCount(2, out var current); return current == 3; });
                Check(true, "bridge ungroup restores native item without changing files");
                Check(File.ReadAllText(renamed) == "unchanged-0", "grouped rename retains identity and restores the renamed file");
                File.Move(renamed, Path.Combine(source, "keep-0.txt")); shell.Refresh();
                Wait(() => { folderView.ItemCount(2, out var current); return current == 3; });
                client.Restore(true);
                Check(!NativeMethods.IsWindow(broker), "shutdown removes broker and subclass before replying to reconnect");
                var stressSucceeded = true;
                for (var cycle = 0; cycle < 40; cycle++)
                {
                    broker = bind(viewPointer); client = new NativeBridgeClient(broker, Environment.ProcessId);
                    client.Reconcile([id]); client.Restore(true);
                    stressSucceeded &= !NativeMethods.IsWindow(broker);
                }
                Check(stressSucceeded, "forty native reconcile shutdown and reconnect cycles leave no stale broker callbacks");
                broker = bind(viewPointer); client = new NativeBridgeClient(broker, Environment.ProcessId);
                MutationProbe destroyDuringCall = _ => retire();
                setMutation(Marshal.GetFunctionPointerForDelegate(destroyDuringCall));
                var retiredSafely = false;
                try { client.Reconcile([id]); } catch (IOException) { retiredSafely = true; }
                setMutation(0); GC.KeepAlive(destroyDuringCall);
                Check(retiredSafely && !NativeMethods.IsWindow(broker), "nested window destruction defers broker deletion until the active native call unwinds");
                broker = bind(viewPointer); client = new NativeBridgeClient(broker, Environment.ProcessId);
                using var owner = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, Arguments = "--native-test-owner" })!;
                client.Reconcile([id], owner.Id); folderView.ItemCount(2, out remaining);
                Check(remaining == 2, "bridge tracks the specific organizer process owner");
                owner.Kill(); owner.WaitForExit();
                Wait(() => { folderView.ItemCount(2, out var current); return current == 3; });
                Check(true, "organizer termination restores native item automatically");
                Check(Enumerable.Range(0, 3).All(i => File.ReadAllText(Path.Combine(source, $"keep-{i}.txt")) == "unchanged-" + i), "bridge and crash recovery preserve source bytes");
                if (NativeMethods.IsWindow(broker)) client.Restore(true);
                for (var i = 3; i < 203; i++) File.WriteAllText(Path.Combine(source, $"keep-{i}.txt"), "performance-fixture");
                shell.Refresh(); Wait(() => { folderView.ItemCount(2, out var count); return count == 203; });
                broker = bind(viewPointer); client = new NativeBridgeClient(broker, Environment.ProcessId);
                client.Reconcile([]);
                var bulkScans = scans();
                var selectedIds = new List<string>();
                for (var i = 0; i < 12; i++)
                {
                    selectedIds.Add(DesktopCatalog.Identity(Path.Combine(source, $"keep-{i}.txt"), Organizer.Core.ItemKind.File));
                    var elapsed = Stopwatch.StartNew(); client.Reconcile(selectedIds); elapsed.Stop();
                    handoffMilliseconds.Add(elapsed.Elapsed.TotalMilliseconds);
                    folderView.ItemCount(2, out var count);
                    Check(count == 203 - selectedIds.Count, "incremental handoff retains exact native count " + i);
                }
                Check(scans() == bulkScans, "twelve additions reuse the stable native snapshot without scanning 203 files again");
                var renameSource = Path.Combine(source, "keep-20.txt");
                var renameId = DesktopCatalog.Identity(renameSource, Organizer.Core.ItemKind.File);
                File.Move(renameSource, Path.Combine(source, "renamed-20.txt"));
                selectedIds.Add(renameId); client.Reconcile(selectedIds);
                Check(scans() > bulkScans, "a stale cached path falls back to identity scanning instead of using the stale PIDL");
                shell.Refresh(); Wait(() => { folderView.ItemCount(2, out var count); return count == 190; });
                Check(true, "the renamed file is grouped once Shell publishes its new PIDL");
                client.Restore(true);
                folderView.ItemCount(2, out var finalCount);
                Check(finalCount == 203 && Directory.GetFiles(source).Length == 203, "bulk handoff restores all fixture files without moving them");
                // Compare identical native view contents, including unavailable saved IDs.
                // Every sample restores the private view before the next policy runs.
                var batchIds = Enumerable.Range(30, 34).Select(i => DesktopCatalog.Identity(Path.Combine(source, $"keep-{i}.txt"), Organizer.Core.ItemKind.File)).ToArray();
                for (var round = 0; round < 3; round++)
                foreach (var policy in new[] { "single-with-missing", "single", "batch" })
                {
                    broker = bind(viewPointer); client = new NativeBridgeClient(broker, Environment.ProcessId);
                    client.Reconcile([]);
                    var scansBefore = scans();
                    var desired = policy == "single-with-missing" ? new List<string> { "file:00000000:0000000000000000:0000000000000000" } : [];
                    var elapsed = Stopwatch.StartNew();
                    if (policy == "batch") client.Reconcile(batchIds);
                    else foreach (var batchId in batchIds) { desired.Add(batchId); client.Reconcile(desired); }
                    elapsed.Stop();
                    batchTimings.Add(new { Round = round, Policy = policy, Items = batchIds.Length, Calls = policy == "batch" ? 1 : batchIds.Length,
                        Milliseconds = elapsed.Elapsed.TotalMilliseconds, Scans = scans() - scansBefore });
                    folderView.ItemCount(2, out var batchCount);
                    Check(batchCount == 203 - batchIds.Length, "batch benchmark preserves exact native ownership " + policy + " " + round);
                    client.Restore(true);
                    folderView.ItemCount(2, out batchCount);
                    Check(batchCount == 203, "batch benchmark restores every private fixture " + policy + " " + round);
                }
            }
            finally { if (viewPointer != 0) Marshal.Release(viewPointer); Marshal.Release(unknown); }
            File.WriteAllText(Path.Combine(dataDirectory, "native-probe.json"), JsonSerializer.Serialize(new { Success = true, UserDesktopTouched = false, OwnerData = ownerData, MenuQueryMilliseconds = menuQueryMilliseconds, HandoffMilliseconds = handoffMilliseconds, BatchTimings = batchTimings, RenameTimings = renameTimings, RefreshPaintedCounts = refreshPaints, Checks = report }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(dataDirectory, "native-probe.json"), JsonSerializer.Serialize(new { Success = false, Error = e.ToString(), Checks = report }, new JsonSerializerOptions { WriteIndented = true }));
            throw;
        }
    }
    internal static int InitializePrivateView(string target, string output)
    {
        var module = NativeLibrary.Load(Path.Combine(FindRoot(), "artifacts", "native", "Organizer.NativeBridge.Test.dll"));
        try
        {
            var initialize = Marshal.GetDelegateForFunctionPointer<InitializeView>(NativeLibrary.GetExport(module, "OrganizerInitializePrivateView"));
            var result = initialize((nint)long.Parse(target));
            var broker = FindWindowEx(new nint(-3), 0, "Gexu.NativeDesktop.Broker.v10", null);
            File.WriteAllText(output, JsonSerializer.Serialize(new { Result = result, Broker = broker.ToInt64() }));
            return result < 0 ? 1 : 0;
        }
        finally { NativeLibrary.Free(module); }
    }
    private static nint BindFromWorker(BindPrivate bind, nint view, PendingBindings? pending = null, PauseBinding? pause = null)
    {
        var iid = typeof(IShellView).GUID;
        Marshal.ThrowExceptionForHR(CoMarshalInterThreadInterfaceInStream(in iid, view, out var stream));
        nint result = 0; Exception? error = null;
        using var finished = new ManualResetEvent(false);
        var worker = new Thread(() =>
        {
            CoInitializeEx(0, 2);
            nint pointer = 0;
            try
            {
                Marshal.ThrowExceptionForHR(CoGetInterfaceAndReleaseStream(stream, in iid, out pointer));
                result = bind(pointer);
                finished.Set();
            }
            catch (Exception e) { error = e; finished.Set(); }
            finally { if (pointer != 0) Marshal.Release(pointer); CoUninitialize(); finished.Set(); }
        }) { IsBackground = true };
        pause?.Invoke(true);
        worker.SetApartmentState(ApartmentState.STA); worker.Start();
        if (pending is not null)
        {
            Wait(() => pending() > 0 || !worker.IsAlive);
            pause!.Invoke(false);
            // Only the private view stops dispatching; no desktop or office window is involved.
            // Thread.Join/managed STA waits pump sent messages, so use a non-pumping kernel wait.
            if (WaitForSingleObject(finished.SafeWaitHandle.DangerousGetHandle(), 4000) != 0)
                throw new TimeoutException("View-thread binding did not respect its timeout.");
        }
        Wait(() => !worker.IsAlive); worker.Join();
        if (error is not null) throw error;
        return result;
    }
    private static nint ObservePaint(nint window, uint message, nint w, nint l, nuint id, nuint data)
    {
        if (message == 0xF) PaintedCounts.Add((int)SendMessage(window, 0x1004, 0, 0));
        if (message == 0x82) RemoveWindowSubclass(window, PaintObserver, id);
        return DefSubclassProc(window, message, w, l);
    }
    private static nint ObserveMenu(nint window, uint message, nint w, nint l, nuint id, nuint data)
    {
        if (message == 0x4E && l != 0 && Marshal.PtrToStructure<MenuNotice>(l).Code == unchecked((uint)-5) && PrivateMenuWork is { } work)
        { work(); return 0; }
        if (message == 0x82) RemoveWindowSubclass(window, MenuObserver, id);
        return DefSubclassProc(window, message, w, l);
    }
    [StructLayout(LayoutKind.Sequential)] private struct MenuNotice { public nint Window; public nuint Id; public uint Code; }
    private static nint FindListView(nint parent)
    {
        var found = NativeMethods.FindWindowEx(parent, 0, "SysListView32", null);
        if (found != 0) return found;
        for (var child = NativeMethods.FindWindowEx(parent, 0, null, null); child != 0; child = NativeMethods.FindWindowEx(parent, child, null, null))
        { found = FindListView(child); if (found != 0) return found; }
        return 0;
    }
    private static void Wait(Func<bool> ready)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 8000)
        {
            System.Windows.Forms.Application.DoEvents(); if (ready()) return; Thread.Sleep(20);
        }
        throw new TimeoutException("Private Shell view did not become ready.");
    }
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "SetWindowTextW", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(nint window, string text);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, System.Text.StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint kind, nint window, int objectId, int child);
    [DllImport("user32.dll", EntryPoint = "SetPropW", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint window, string key, nint value);
    [DllImport("user32.dll", EntryPoint = "RemovePropW", CharSet = CharSet.Unicode)] private static extern nint RemoveProp(nint window, string key);
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint child, string name, string? text);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(nint window, nint rect, nint region, uint flags);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint window, nuint id);
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint window, nuint id, uint milliseconds, nint callback);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, Subclass callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, Subclass callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nint w, nint l);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("ole32.dll")] private static extern int CoMarshalInterThreadInterfaceInStream(in Guid iid, nint view, out nint stream);
    [DllImport("ole32.dll")] private static extern int CoGetInterfaceAndReleaseStream(nint stream, in Guid iid, out nint view);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate nint Subclass(nint window, uint message, nint w, nint l, nuint id, nuint data);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate nint BindPrivate(nint view);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void SetMutationProbe(nint callback);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void MutationProbe(nint window);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void RetireProbe();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int InitializeView(nint view);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int InitializeDesktop(nint view, out uint stage);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint PendingBindings();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void PauseBinding([MarshalAs(UnmanagedType.Bool)] bool pause);
    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Organizer.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("Test project root not found.");
    }
}
