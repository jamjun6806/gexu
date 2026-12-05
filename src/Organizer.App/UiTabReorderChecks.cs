using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static async Task CheckTabReorderAsync(WorkspaceViewModel shared, double scale, List<string> cases, string directory)
    {
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException("Tab reorder verification failed: " + name); cases.Add(name); }
        var area = new System.Drawing.Rectangle(0, 0, (int)(1200 * scale), (int)(700 * scale));
        var display = new PhysicalDisplay("TAB-REORDER", area, area, scale);
        var items = Enumerable.Range(0, 3).Select(i => new DesktopItem("tab-order:" + i,
            Path.Combine(directory, "tab-order-" + i + ".txt"), "项目 " + i, ItemKind.File)).ToArray();
        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), new MutableCatalog { Items = items }, shared.Shell, shared.Icons);
        workspace.SetDisplays([display]); await workspace.RefreshAsync(); workspace.CreatePanel("甲");
        var panel = workspace.Panels.Single();
        var one = panel.Active.Id; var two = workspace.Service.AddCollection(panel.Id, "乙").Id;
        var three = workspace.Service.AddCollection(panel.Id, "丙").Id;
        workspace.Assign([items[0].Id], one); workspace.Assign([items[1].Id], two); workspace.Assign([items[2].Id], three);
        panel.Model.ActiveCollectionId = two; workspace.RebuildPanels();
        var initialMembership = workspace.Service.State.Collections.ToDictionary(c => c.Id, c => c.ItemIds.ToArray());
        var window = new PanelWindow(workspace, panel, display);
        try
        {
            window.Show(); await Render();
            var control = (PanelControl)window.Content;
            Button ButtonFor(Guid id) => Children<Button>(control).Single(b => b.DataContext is TabViewModel tab && tab.Id == id);
            Point Before(Guid id) { var button = ButtonFor(id); return button.TranslatePoint(new Point(1, button.ActualHeight / 2), control); }
            Point After(Guid id) { var button = ButtonFor(id); return button.TranslatePoint(new Point(button.ActualWidth - 1, button.ActualHeight / 2), control); }
            Check(control.BeginTabReorder(one), "a category in an unlocked merged partition can start reordering");
            Check(control.PreviewTabReorder(After(three)) == 3 && control.IsTabInsertionVisible,
                "dragging to the right shows the insertion marker after the last category");
            control.EndTabReorder(true); await Render();
            Check(panel.Model.CollectionIds.SequenceEqual([two, three, one]) && panel.Model.ActiveCollectionId == two,
                "dropping to the right reorders the title while keeping the active category");
            Check(initialMembership.All(pair => workspace.Service.GetCollection(pair.Key).ItemIds.SequenceEqual(pair.Value)),
                "reordering categories does not change file ownership");
            control.BeginTabReorder(one); Check(control.PreviewTabReorder(Before(two)) == 0, "leftmost insertion gap is detected");
            control.EndTabReorder(true); await Render();
            Check(panel.Model.CollectionIds.SequenceEqual([one, two, three]), "dragging the last category left places it first");
            control.BeginTabReorder(one); control.PreviewTabReorder(After(two)); control.EndTabReorder(true); await Render();
            Check(panel.Model.CollectionIds.SequenceEqual([two, one, three]), "moving right by one compensates for removing the source tab");
            var beforeCancel = panel.Model.CollectionIds.ToArray();
            control.BeginTabReorder(one); control.PreviewTabReorder(After(three));
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
                { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Check(!control.IsTabReordering && !control.IsTabInsertionVisible && !workspace.IsLayoutInteracting
                && panel.Model.CollectionIds.SequenceEqual(beforeCancel), "Escape cancels reorder and clears the marker without changing order");
            control.BeginTabReorder(one); control.PreviewTabReorder(Before(two)); control.EndTabReorder(false);
            Check(panel.Model.CollectionIds.SequenceEqual(beforeCancel) && !workspace.IsLayoutInteracting,
                "lost capture cancels reorder and releases the layout interaction");
            Check(control.IsWithinTabDragStrip(After(three)) && !control.IsWithinTabDragStrip(new Point(100, 100)),
                "movement inside the header reorders; leaving it is reserved for category tear-off");
            panel.ToggleLocked();
            Check(!control.BeginTabReorder(one) && !control.IsTabInsertionVisible, "a locked partition refuses category reorder");
            panel.ToggleLocked();
            for (var i = 0; i < 7; i++) workspace.Service.AddCollection(panel.Id, "较长分类标题" + i);
            workspace.RebuildPanels(); await Render();
            var tabs = (ScrollViewer)control.FindName("HeaderTabs");
            Check(tabs.ScrollableWidth > 0, "long category titles overflow into a horizontally scrollable header");
            var scrollBefore = panel.Model.CollectionIds.ToArray();
            control.BeginTabReorder(two);
            var edge = tabs.TranslatePoint(new Point(tabs.ActualWidth - 2, 12), control);
            control.PreviewTabReorder(edge);
            await AwaitCondition(() => tabs.HorizontalOffset > 0);
            Check(tabs.HorizontalOffset > 0 && control.IsTabInsertionVisible,
                "dragging near the header edge scrolls hidden categories into view");
            control.EndTabReorder(false);
            Check(panel.Model.CollectionIds.SequenceEqual(scrollBefore), "cancelling after header autoscroll preserves the original order");
        }
        finally { window.CloseForSession(); }
    }
}
