using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static async Task CheckSystemShellDropAsync(WorkspaceViewModel shared, double scale, List<string> checks)
    {
        void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); checks.Add(name); }
        const string spotlight = "::{2CC5CA98-6485-489A-920E-B3E88A6CCCE3}";
        const string recycle = "::{645FF040-5081-101B-9F08-00AA002F954E}";
        var recycleItem = new ItemViewModel(new("recycle-test", recycle, "回收站", ItemKind.System), new ItemState { Id = "recycle-test" });
        await recycleItem.UpdateRecycleIconAsync(shared.Icons, false); var emptyIcon = recycleItem.Icon;
        await recycleItem.UpdateRecycleIconAsync(shared.Icons, true); var fullIcon = recycleItem.Icon;
        await recycleItem.UpdateRecycleIconAsync(shared.Icons, false);
        Check(emptyIcon is not null && fullIcon is not null && !ReferenceEquals(emptyIcon, fullIcon) && ReferenceEquals(emptyIcon, recycleItem.Icon),
            "Recycle Bin icon follows empty full and empty states without changing files");
        var id = DesktopCatalog.Identity(spotlight, ItemKind.System);
        var item = new DesktopItem(id, spotlight, "了解有关此图片的信息", ItemKind.System);
        var catalog = new MutableCatalog { Items = [item] };
        var area = new System.Drawing.Rectangle(0, 0, (int)(1000 * scale), (int)(700 * scale));
        var display = new PhysicalDisplay("SHELL-DROP", area, area, scale);
        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), catalog, shared.Shell, shared.Icons);
        workspace.SetDisplays([display]); await workspace.RefreshAsync(); workspace.CreatePanel("系统图标");
        var panel = workspace.Panels.Single();
        var window = new PanelWindow(workspace, panel, display);
        try
        {
            window.Show(); await Render();
            var control = (PanelControl)window.Content;
            var point = ((FrameworkElement)control.FindName("ItemBody")).TranslatePoint(new(20, 20), control);
            using var native = new ShellDropFixture(spotlight);
            var data = new DataObject(native.Raw);
            Check(PanelControl.FileDropEffect(data, DragDropEffects.Move) == DragDropEffects.Move,
                "native Spotlight Shell data with Move-only permissions reaches drop validation");
            var reads = catalog.Reads;
            var result = control.DropSystemShellItems(data, point);
            Check(result.Grouped && workspace.Service.OwnerOf(id) == panel.Active.Id
                && catalog.Reads == reads && workspace.FindItem(id)!.Location == spotlight,
                "native Spotlight payload groups by stable identity without moving data or rescanning the desktop");
            Check(result.Effect == DragDropEffects.None,
                "completed system grouping returns no Shell move effect to authorize source-side deletion");
            await Render();
            Check(panel.Rows.SelectMany(r => r.Items).Single().Id == id && !control.HasInsertionPreview,
                "accepted system object appears in the partition and clears insertion feedback");
            workspace.Assign([id], null);
            using var mixed = new ShellDropFixture(spotlight, recycle);
            Check(!control.DropSystemShellItems(new DataObject(mixed.Raw), point).Grouped && workspace.Service.OwnerOf(id) is null,
                "a Shell payload containing an unknown item is rejected without partial grouping");
            catalog.Items = [item with { Kind = ItemKind.File }]; await workspace.RefreshAsync();
            Check(!control.DropSystemShellItems(data, point).Grouped && workspace.Service.OwnerOf(id) is null,
                "Move-only metadata admission rejects filesystem items even when they advertise Shell IDList");
            catalog.Items = []; await workspace.RefreshAsync();
            Check(!control.DropSystemShellItems(data, point).Grouped, "missing system items cannot be accepted using a stale Shell payload");
        }
        finally { window.CloseForSession(); }
    }

    // A native, temporary Shell data object; does not touch the clipboard or desktop view.
    private sealed class ShellDropFixture : IDisposable
    {
        internal object Raw { get; }
        internal ShellDropFixture(params string[] locations)
        {
            var children = new List<nint>(); var root = Marshal.AllocCoTaskMem(2); Marshal.WriteInt16(root, 0);
            nint pointer = 0;
            try
            {
                foreach (var location in locations)
                { Marshal.ThrowExceptionForHR(SHParseDisplayName(location, 0, out var pidl, 0, out _)); children.Add(pidl); }
                var iid = typeof(System.Runtime.InteropServices.ComTypes.IDataObject).GUID;
                Marshal.ThrowExceptionForHR(SHCreateDataObject(root, (uint)children.Count, children.ToArray(), 0, ref iid, out pointer));
                Raw = Marshal.GetObjectForIUnknown(pointer);
            }
            finally
            {
                if (pointer != 0) Marshal.Release(pointer);
                foreach (var child in children) Marshal.FreeCoTaskMem(child);
                Marshal.FreeCoTaskMem(root);
            }
        }
        public void Dispose() { if (Marshal.IsComObject(Raw)) Marshal.ReleaseComObject(Raw); }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, nint context, out nint pidl, uint requested, out uint attributes);
        [DllImport("shell32.dll")] private static extern int SHCreateDataObject(nint root, uint count, nint[] children, nint inner, ref Guid iid, out nint data);
    }
}
