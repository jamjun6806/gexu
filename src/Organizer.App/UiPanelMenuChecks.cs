using System.Windows;
using System.Windows.Controls;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static async Task CheckPanelMenuReuseAsync(WorkspaceViewModel shared, double scale, List<string> cases)
    {
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException("Partition menu verification failed: " + name); cases.Add(name); }
        static void Invoke(ContextMenu menu, int index)
            => ((MenuItem)menu.Items[index]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        var area = new System.Drawing.Rectangle(0, 0, (int)(1200 * scale), (int)(700 * scale));
        var display = new PhysicalDisplay("PARTITION-MENU", area, area, scale);
        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), new MutableCatalog(), shared.Shell, shared.Icons);
        workspace.SetDisplays([display]);
        workspace.CreatePanel("第一分区");
        workspace.CreatePanel("第二分区");
        var panel = workspace.Panels[0];
        var replacement = workspace.Panels[1];
        var firstCollection = panel.Active.Id;
        var otherCollection = workspace.Service.AddCollection(panel.Id, "第二分类").Id;
        workspace.RebuildPanels();
        var window = new PanelWindow(workspace, panel, display);
        var closed = false;
        try
        {
            window.Show(); await Render();
            var control = (PanelControl)window.Content;
            var settings = (FrameworkElement)control.FindName("SettingsButton");
            var menu = PanelMenu.Build(panel, workspace, control);
            var firstItem = menu.Items[0];
            var menuItems = menu.Items.OfType<MenuItem>().ToArray();
            Check(menu.OverridesDefaultStyle && menuItems.Length == 7 && menuItems.All(item => item.OverridesDefaultStyle && item.Icon is not null)
                && Equals(menuItems[3].Tag, "Danger") && Equals(menuItems[4].Tag, "Danger"),
                "all partition menu items use custom style with vector icons and mark dissolve actions as danger");
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Gexu.ico");
            var icoBytes = File.Exists(icoPath) ? File.ReadAllBytes(icoPath) : [];
            Check(icoBytes.Length > 22 && BitConverter.ToUInt16(icoBytes, 0) == 0 && BitConverter.ToUInt16(icoBytes, 2) == 1 && BitConverter.ToUInt16(icoBytes, 4) >= 5,
                "packaged Gexu.ico is a valid multi-size Windows icon");
            Check(menu.PlacementTarget == control, "partition background anchors its operation menu to the partition");
            PanelMenu.Open(panel, workspace, settings);
            var settingsMenu = PanelMenu.Build(panel, workspace, settings);
            await Render();
            Check(!settingsMenu.HasDropShadow,
                "opened partition context menu omits the legacy system drop shadow");
            Check(ReferenceEquals(menu, settingsMenu) && ReferenceEquals(firstItem, settingsMenu.Items[0])
                && menu.PlacementTarget == settings && menu.IsOpen,
                "partition background and settings button share their menu items and use the latest anchor");
            menu.IsOpen = false; await Render();

            panel.Tabs.Single(t => t.Id == otherCollection).Select.Execute(null);
            var reopened = PanelMenu.Build(panel, workspace, control);
            Invoke(reopened, 4);
            Check(ReferenceEquals(menu, reopened) && reopened.PlacementTarget == control && panel.Model.CollectionIds.SequenceEqual([firstCollection]),
                "reopening from the background reuses the menu and dissolves the current category after a tab change");

            PanelMenu.Open(panel, workspace, settings);
            control.DataContext = replacement;
            var rebound = PanelMenu.Build(replacement, workspace, settings);
            Invoke(menu, 1);
            Invoke(rebound, 1);
            Check(!ReferenceEquals(menu, rebound) && !menu.IsOpen && menu.PlacementTarget is null
                && panel.Model.CollectionIds.Count == 1 && replacement.Model.CollectionIds.Count == 2,
                "rebinding the control releases the previous menu and routes actions to the new partition only");

            rebound.IsOpen = true;
            window.CloseForSession(); closed = true;
            await Render();
            Check(!rebound.IsOpen && rebound.PlacementTarget is null, "unloading a partition releases its open operation menu and anchor");
        }
        finally { if (!closed) window.CloseForSession(); }
    }
}
