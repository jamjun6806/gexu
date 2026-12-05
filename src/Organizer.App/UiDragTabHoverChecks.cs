using System.Windows;
using System.Windows.Controls;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static async Task CheckDragTabHoverAsync(WorkspaceViewModel shared, double scale, List<string> checks, string directory)
    {
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException(name); checks.Add(name); }
        var items = Enumerable.Range(0, 3).Select(i => new DesktopItem("hover:" + i,
            Path.Combine(directory, "hover-" + i + ".txt"), "项目 " + i, ItemKind.File)).ToArray();
        var area = new System.Drawing.Rectangle(0, 0, (int)(1000 * scale), (int)(700 * scale));
        var display = new PhysicalDisplay("TAB-HOVER", area, area, scale);
        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), new MutableCatalog { Items = items }, shared.Shell, shared.Icons);
        workspace.SetDisplays([display]); await workspace.RefreshAsync(); workspace.CreatePanel("甲");
        var panel = workspace.Panels.Single(); var first = panel.Active.Id;
        var second = workspace.Service.AddCollection(panel.Id, "乙").Id;
        var third = workspace.Service.AddCollection(panel.Id, "丙").Id;
        workspace.Assign([items[0].Id], first); workspace.Assign([items[1].Id], second); workspace.Assign([items[2].Id], third);
        panel.Model.ActiveCollectionId = first; workspace.RebuildPanels();
        var before = workspace.Service.State.Collections.ToDictionary(c => c.Id, c => c.ItemIds.ToArray());
        var window = new PanelWindow(workspace, panel, display);
        try
        {
            window.Show(); await Render();
            var control = (PanelControl)window.Content;
            var data = new DataObject(SurfaceWindow.ItemFormat, new[] { items[0].Id });
            var title = Children<Button>(control).Single(b => b.DataContext is TabViewModel t && t.Id == second);
            var titlePoint = title.TranslatePoint(new Point(title.ActualWidth / 2, title.ActualHeight / 2), control);
            control.UpdateDragTabHover(data, DragDropEffects.Link, second);
            Check(panel.Active.Id == first, "hover delay does not immediately change the visible category");
            control.TryActivateDragTabHover(false, false, titlePoint);
            Check(panel.Active.Id == first, "released input cannot trigger a delayed hover switch");
            control.TryActivateDragTabHover(true, false, titlePoint); await Render();
            Check(panel.Active.Id == second && panel.Model.ActiveCollectionId == first
                && panel.Rows.SelectMany(r => r.Items).Single().Id == items[1].Id
                && ((TabViewModel)title.DataContext).IsActive && Children<Button>(control).Contains(title),
                "hover previews the category and updates its title without changing saved selection or recreating tabs");
            Check(before.All(pair => workspace.Service.GetCollection(pair.Key).ItemIds.SequenceEqual(pair.Value)),
                "hover preview alone never changes file ownership");
            control.UpdateDragTabHover(data, DragDropEffects.Link, third); control.ActivateDragTabHover(third);
            Check(panel.Active.Id == third && panel.Model.ActiveCollectionId == first,
                "hover can switch repeatedly while retaining the original category");
            control.CheckDragTabHover(true, false, new Point(30, 30), 1000);
            Check(panel.Active.Id == third, "moving between elements inside the panel preserves the preview");
            control.CheckDragTabHover(false, false, new Point(30, 30), 1100);
            control.CheckDragTabHover(false, false, new Point(30, 30), 1400);
            Check(panel.Active.Id == first && panel.Model.ActiveCollectionId == first,
                "a cancelled or released drag restores the original category");
            control.UpdateDragTabHover(data, DragDropEffects.Link, second);
            control.UpdateDragTabHover(data, DragDropEffects.Link, null); control.ActivateDragTabHover(second);
            Check(panel.Active.Id == first, "leaving a title before the hover delay does not switch category");
            control.UpdateDragTabHover(new DataObject(SurfaceWindow.TabFormat, second.ToString()), DragDropEffects.Move, third);
            control.ActivateDragTabHover(third);
            Check(panel.Active.Id == first, "dragging category titles does not trigger file hover preview");
            control.UpdateDragTabHover(data, DragDropEffects.Link, second); control.ActivateDragTabHover(second);
            control.BeginDragTabDrop(); control.CheckDragTabHover(false, true, null, 2000);
            Check(panel.Active.Id == second, "a pending asynchronous drop does not revert the category before completion");
            control.EndDragTabHover(false);
            Check(panel.Active.Id == first, "a failed drop restores the previous category");
            control.UpdateDragTabHover(data, DragDropEffects.Link, second); control.ActivateDragTabHover(second);
            var body = (FrameworkElement)control.FindName("ItemBody");
            var point = body.TranslatePoint(new Point(30, 20), control);
            control.BeginDragTabDrop(); control.DropItems([items[0].Id], point); control.EndDragTabHover(true);
            Check(panel.Active.Id == second && panel.Model.ActiveCollectionId == second
                && workspace.Service.OwnerOf(items[0].Id) == second,
                "successful drop commits the previewed category and places the item there");
            control.UpdateDragTabHover(data, DragDropEffects.Link, third); control.ActivateDragTabHover(third);
            control.CheckDragTabHover(true, false, new Point(-2, 20), 3000);
            Check(panel.Active.Id == second && panel.Model.ActiveCollectionId == second,
                "leaving the partition without dropping restores its original category");
        }
        finally { window.CloseForSession(); }
    }
}
