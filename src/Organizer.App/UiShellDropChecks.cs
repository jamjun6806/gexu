using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Controls;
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
        await recycleItem.UpdateRecycleIconAsync(false);
        Check(recycleItem.Icon is null, "an unmounted Recycle Bin retains its state without decoding an icon");
        await recycleItem.AcquireIconAsync(shared.Icons);
        try
        {
            await AwaitCondition(() => recycleItem.Icon is not null);
            var emptyIcon = recycleItem.Icon;
            await recycleItem.UpdateRecycleIconAsync(true); var fullIcon = recycleItem.Icon;
            await recycleItem.UpdateRecycleIconAsync(false);
            Check(emptyIcon is not null && fullIcon is not null && !ReferenceEquals(emptyIcon, fullIcon) && ReferenceEquals(emptyIcon, recycleItem.Icon),
                "Recycle Bin icon follows empty full and empty states without changing files");
        }
        finally { recycleItem.ReleaseIcon(); }
        Check(recycleItem.Icon is null, "unmounting the Recycle Bin releases its image");
        // Some Windows installations do not register the optional Spotlight object.
        // Exercise the same native Shell IDList path with This PC on those machines.
        using var registration = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"CLSID\" + spotlight[2..]);
        var (location, label, source) = registration is not null
            ? (spotlight, "了解有关此图片的信息", "Spotlight")
            : ("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "此电脑", "This PC");
        var id = DesktopCatalog.Identity(location, ItemKind.System);
        var item = new DesktopItem(id, location, label, ItemKind.System);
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
            var files = new CountingDropData(DataFormats.FileDrop, new[] { "test-path" });
            var feedbackResets = 0;
            workspace.DragFeedbackEnded += () => feedbackResets++;
            var marker = (Border)control.FindName("InsertionMarker");
            var visibilityChanges = 0;
            marker.IsVisibleChanged += (_, _) => visibilityChanges++;
            for (var i = 0; i < 32; i++)
            {
                if (control.UpdateDropFeedback(files, DragDropEffects.Link, point, null) != DragDropEffects.Link)
                    throw new InvalidOperationException("Repeated file hover must continue to offer Link.");
            }
            Check(files.FormatQueries == 4 && files.PayloadReads == 0 && feedbackResets == 1,
                "file hover probes the advertised formats once and never reads payload data or repeatedly clears feedback");
            Check(control.HasInsertionPreview && visibilityChanges == 1,
                "repeated hover over the same gap leaves the existing insertion marker visible");
            Check(control.UpdateDropFeedback(files, DragDropEffects.Move, point, null) == DragDropEffects.None
                && !control.HasInsertionPreview && files.FormatQueries == 4,
                "the current AllowedEffects controls feedback even when advertised formats are cached");
            workspace.EndDragFeedback();
            Check(control.UpdateDropFeedback(files, DragDropEffects.Copy, point, null) == DragDropEffects.Copy
                && control.HasInsertionPreview && files.FormatQueries == 8,
                "a new hover after feedback cleanup probes formats again and displays the correct effect");
            workspace.EndDragFeedback();
            using var native = new ShellDropFixture(location);
            var data = new DataObject(native.Raw);
            Check(PanelControl.FileDropEffect(data, DragDropEffects.Move) == DragDropEffects.Move,
                $"native {source} Shell data with Move-only permissions reaches drop validation");
            var reads = catalog.Reads;
            var result = control.DropSystemShellItems(data, point);
            Check(result.Grouped && workspace.Service.OwnerOf(id) == panel.Active.Id
                && catalog.Reads == reads && workspace.FindItem(id)!.Location == location,
                $"native {source} payload groups by stable identity without moving data or rescanning the desktop");
            Check(result.Effect == DragDropEffects.None,
                "completed system grouping returns no Shell move effect to authorize source-side deletion");
            await Render();
            Check(panel.Rows.SelectMany(r => r.Items).Single().Id == id && !control.HasInsertionPreview,
                "accepted system object appears in the partition and clears insertion feedback");
            var tile = Children<ItemTile>(control).Single();
            var tilePoint = tile.TranslatePoint(new Point(tile.ActualWidth / 4, tile.ActualHeight / 4), control);
            Check(control.PreviewInsertion(tilePoint) == 0, "the first item retains its upper insertion position");
            var markerTop = Canvas.GetTop(marker);
            var markerLeft = Canvas.GetLeft(marker);
            control.ClearDropPreview();
            Check(control.UpdateDropFeedback(files, DragDropEffects.Copy, tilePoint, tile) == DragDropEffects.Copy
                && control.HasInsertionPreview && Canvas.GetTop(marker) == markerTop && Canvas.GetLeft(marker) == markerLeft,
                "hover over a realized tile uses the same marker position as drop insertion");
            workspace.EndDragFeedback();
            workspace.Assign([id], null);
            using var mixed = new ShellDropFixture(location, recycle);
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

    private sealed class CountingDropData(string format, object payload) : System.Windows.IDataObject
    {
        private readonly DataObject _data = new(format, payload);
        internal int FormatQueries { get; private set; }
        internal int PayloadReads { get; private set; }

        public bool GetDataPresent(string name) => GetDataPresent(name, true);
        public bool GetDataPresent(string name, bool autoConvert)
        {
            FormatQueries++;
            return _data.GetDataPresent(name, autoConvert);
        }
        public object GetData(string name) => GetData(name, true);
        public object GetData(string name, bool autoConvert)
        {
            PayloadReads++;
            return _data.GetData(name, autoConvert)!;
        }
        public bool GetDataPresent(Type type) => GetDataPresent(type.FullName!);
        public object GetData(Type type) => GetData(type.FullName!);
        public string[] GetFormats() => GetFormats(true);
        public string[] GetFormats(bool autoConvert) => _data.GetFormats(autoConvert);
        public void SetData(string name, object value, bool autoConvert) => _data.SetData(name, value, autoConvert);
        public void SetData(string name, object value) => _data.SetData(name, value);
        public void SetData(Type type, object value) => _data.SetData(type, value);
        public void SetData(object value) => _data.SetData(value);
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
