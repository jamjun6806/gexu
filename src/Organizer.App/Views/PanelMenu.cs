using System.Windows;
using System.Windows.Controls;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

internal static class PanelMenu
{
    internal static void Open(PanelViewModel panel, WorkspaceViewModel workspace, FrameworkElement anchor)
        => Build(panel, workspace, anchor).IsOpen = true;
    internal static ContextMenu Build(PanelViewModel panel, WorkspaceViewModel workspace, FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor };
        void Edit(Action action) { try { action(); workspace.RebuildPanels(); workspace.Changed(); } catch (Exception e) { workspace.Report(e); } }
        SurfaceWindow.Add(menu, "新建分区", () => workspace.CreateDefaultPanel(panel.Model.MonitorId, new(panel.X + 32, panel.Y + 32)));
        SurfaceWindow.Add(menu, "增加分类", () => Edit(() =>
        {
            var names = panel.Tabs.Select(t => t.Name).ToHashSet();
            var name = "待命名分类";
            for (var i = 2; names.Contains(name); i++) name = "待命名分类 " + i;
            workspace.Service.AddCollection(panel.Id, name);
        }));
        SurfaceWindow.Add(menu, "重命名当前分类", () =>
        {
            DependencyObject? current = anchor;
            while (current is not null && current is not PanelControl)
                current = System.Windows.Media.VisualTreeHelper.GetParent(current);
            if (current is PanelControl control) control.QueueRename(panel.Active.Id);
        });
        SurfaceWindow.Add(menu, "解散分区", () => Edit(() => workspace.Service.DeletePanel(panel.Id)));
        SurfaceWindow.Add(menu, "解散分类", () => Edit(() => workspace.Service.DeleteCollection(panel.Model.ActiveCollectionId)));
        foreach (var item in menu.Items.OfType<MenuItem>().Skip(3)) item.ToolTip = "文件回到桌面，原文件保留";
        return menu;
    }
}
