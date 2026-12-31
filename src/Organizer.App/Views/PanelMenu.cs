using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

internal static class PanelMenu
{
    private sealed record CachedMenu(PanelViewModel Panel, WorkspaceViewModel Workspace, ContextMenu Menu);
    private static readonly ConditionalWeakTable<FrameworkElement, CachedMenu> Menus = new();

    internal static void Open(PanelViewModel panel, WorkspaceViewModel workspace, FrameworkElement anchor)
        => Build(panel, workspace, anchor).IsOpen = true;

    internal static ContextMenu Build(PanelViewModel panel, WorkspaceViewModel workspace, FrameworkElement anchor)
    {
        var owner = (FrameworkElement?)FindPanel(anchor) ?? anchor;
        if (!Menus.TryGetValue(owner, out var cached) || cached.Panel != panel || cached.Workspace != workspace)
        {
            Release(owner);
            cached = new(panel, workspace, Create(panel, workspace));
            Menus.Add(owner, cached);
            owner.Unloaded += OnUnloaded;
            owner.DataContextChanged += OnDataContextChanged;
        }
        if (cached.Menu.PlacementTarget != anchor)
        {
            cached.Menu.IsOpen = false;
            cached.Menu.PlacementTarget = anchor;
        }
        return cached.Menu;
    }

    private static ContextMenu Create(PanelViewModel panel, WorkspaceViewModel workspace)
    {
        var menu = new ContextMenu();
        void Add(string title, Action action, UIElement? icon = null, bool danger = false, string? toolTip = null)
            => menu.Items.Add(MenuIcons.CreateItem(title, () =>
            {
                if (menu.PlacementTarget is not null) action();
            }, icon, danger, toolTip));
        void Edit(Action action) { try { action(); workspace.RebuildPanels(); workspace.Changed(); } catch (Exception e) { workspace.Report(e); } }
        Add("新建分区", () => workspace.CreateDefaultPanel(panel.Model.MonitorId, new(panel.X + 32, panel.Y + 32)), MenuIcons.NewPanel());
        Add("增加分类", () => Edit(() =>
        {
            var names = panel.Tabs.Select(t => t.Name).ToHashSet();
            var name = "待命名分类";
            for (var i = 2; names.Contains(name); i++) name = "待命名分类 " + i;
            workspace.Service.AddCollection(panel.Id, name);
        }), MenuIcons.AddCategory());
        Add("重命名当前分类", () =>
        {
            if (FindPanel(menu.PlacementTarget) is { } control) control.QueueRename(panel.Active.Id);
        }, MenuIcons.Rename());
        Add("解散分区", () => Edit(() => workspace.Service.DeletePanel(panel.Id)), MenuIcons.Dissolve(), danger: true, toolTip: "文件回到桌面，原文件保留");
        Add("解散分类", () => Edit(() => workspace.Service.DeleteCollection(panel.Model.ActiveCollectionId)), MenuIcons.Dissolve(), danger: true, toolTip: "文件回到桌面，原文件保留");
        menu.Items.Add(new Separator());
        Add("智能划分桌面", () => workspace.OpenSmartPartitionPreview(panel.Model.MonitorId, new(panel.X + 32, panel.Y + 32)), MenuIcons.SmartPartition(), toolTip: "先预览每个图标的建议去向，确认后再归入系统/开发/软件/文件或待整理");
        Add("打开待整理区", () => workspace.EnsureInboxPanel(panel.Model.MonitorId, new(panel.X + 32, panel.Y + 32)), MenuIcons.Inbox());
        Add("收拢散落文件", () => workspace.SweepDesktopToInbox(manual: true), MenuIcons.Sweep());
        return menu;
    }

    private static PanelControl? FindPanel(DependencyObject? element)
    {
        while (element is not null && element is not PanelControl) element = VisualTreeHelper.GetParent(element);
        return element as PanelControl;
    }

    private static void OnUnloaded(object sender, RoutedEventArgs _) => Release((FrameworkElement)sender);

    private static void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs change)
    {
        var owner = (FrameworkElement)sender;
        if (Menus.TryGetValue(owner, out var cached) && !ReferenceEquals(change.NewValue, cached.Panel)) Release(owner);
    }

    private static void Release(FrameworkElement owner)
    {
        if (!Menus.TryGetValue(owner, out var cached)) return;
        Menus.Remove(owner);
        owner.Unloaded -= OnUnloaded;
        owner.DataContextChanged -= OnDataContextChanged;
        cached.Menu.IsOpen = false;
        cached.Menu.PlacementTarget = null;
    }
}
