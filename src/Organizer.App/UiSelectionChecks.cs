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
    private static async Task CheckSelectionAsync(WorkspaceViewModel shared, double scale, List<string> cases, string directory)
    {
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException("Selection verification failed: " + name); cases.Add(name); }
        var area = new System.Drawing.Rectangle(0, 0, (int)(1200 * scale), (int)(700 * scale));
        var display = new PhysicalDisplay("SELECTION", area, area, scale);
        var items = Enumerable.Range(0, 4).Select(i => new DesktopItem("selection:" + i,
            Path.Combine(directory, "selection-" + i + ".txt"), "选择 " + i, ItemKind.File)).ToArray();
        var catalog = new MutableCatalog { Items = items };
        var shell = new RecordingShellActions(shared.Shell);
        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), catalog, shell, shared.Icons);
        workspace.SetDisplays([display]); await workspace.RefreshAsync(); workspace.CreatePanel("选择验证");
        var panel = workspace.Panels.Single(); workspace.Assign(items.Select(i => i.Id), panel.Active.Id);
        var window = new PanelWindow(workspace, panel, display);
        var other = new Window { Width = 100, Height = 100, ShowInTaskbar = false };
        try
        {
            window.Show(); await Render();
            var control = (PanelControl)window.Content;
            var tiles = Children<ItemTile>(control).ToDictionary(t => ((ItemViewModel)t.DataContext).Id);
            var a = workspace.FindItem(items[0].Id)!; var b = workspace.FindItem(items[1].Id)!; var c = workspace.FindItem(items[2].Id)!;
            var d = workspace.FindItem(items[3].Id)!;
            a.IsSelected = b.IsSelected = true;
            var tile = tiles[a.Id];
            var body = (FrameworkElement)control.FindName("ItemBody");
            window.Activate(); await Render();
            body.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            if (control.MarqueeCaptureFailed)
                Check(!control.IsMarqueeActive && Mouse.Captured != body && !workspace.IsSelectionInteraction,
                    "when isolated desktop denies mouse capture the selection gesture does not start or leak state");
            else
            {
                Check(control.IsMarqueeActive && Mouse.Captured == body,
                    "a blank-body press enters marquee mode with mouse capture");
                body.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
                Check(!control.IsMarqueeActive && Mouse.Captured != body,
                    "releasing a blank-body click ends marquee mode and releases mouse capture");
            }
            var aOrigin = tile.TranslatePoint(new Point(), body);
            var cOrigin = tiles[c.Id].TranslatePoint(new Point(), body);
            Check(tile.IsMarqueeBackground(new Point(tile.ActualWidth - 4, tile.ActualHeight / 2))
                && !tile.IsMarqueeBackground(new Point(12, tile.ActualHeight / 2)),
                "list whitespace can start a marquee while the file icon remains a draggable item");
            workspace.ClearSelection();
            control.BeginMarquee(new(aOrigin.X + tile.ActualWidth - 4, aOrigin.Y + 3), false);
            control.UpdateMarquee(new(cOrigin.X + 3, cOrigin.Y + tile.ActualHeight - 3));
            Check(control.IsMarqueeVisible && a.IsSelected && b.IsSelected && c.IsSelected && !d.IsSelected,
                "a marquee crossing three list rows selects those files and displays a selection rectangle");
            control.EndMarquee(true);
            Check(!control.IsMarqueeVisible && !workspace.IsSelectionInteraction && workspace.Selected().Length == 3,
                "releasing the marquee keeps the selected files and releases selection protection");
            workspace.ClearSelection(); d.IsSelected = true;
            control.BeginMarquee(new(aOrigin.X + tile.ActualWidth - 4, aOrigin.Y + 3), true);
            var bOrigin = tiles[b.Id].TranslatePoint(new Point(), body);
            control.UpdateMarquee(new(bOrigin.X + 3, bOrigin.Y + tile.ActualHeight - 3));
            control.EndMarquee(true);
            Check(a.IsSelected && b.IsSelected && !c.IsSelected && d.IsSelected,
                "Ctrl-marquee adds visible files without losing the previous selection");
            workspace.ClearSelection(); d.IsSelected = true;
            control.BeginMarquee(new(aOrigin.X + tile.ActualWidth - 4, aOrigin.Y + 3), false);
            control.UpdateMarquee(new(cOrigin.X + 3, cOrigin.Y + tile.ActualHeight - 3));
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
                { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Check(!control.IsMarqueeVisible && !a.IsSelected && !b.IsSelected && !c.IsSelected && d.IsSelected,
                "Escape cancels a marquee and restores the selection that existed before the drag");
            panel.Model.View = ItemView.Icons; panel.RebuildRows(); await Render();
            tiles = Children<ItemTile>(control).ToDictionary(t => ((ItemViewModel)t.DataContext).Id);
            var gridA = tiles[a.Id].TranslatePoint(new Point(), body);
            var gridB = tiles[b.Id].TranslatePoint(new Point(), body);
            control.BeginMarquee(new(gridA.X + 2, gridA.Y + 2), false);
            control.UpdateMarquee(new(gridB.X + tiles[b.Id].ActualWidth - 2, gridB.Y + tiles[b.Id].ActualHeight - 2));
            control.EndMarquee(true);
            Check(a.IsSelected && b.IsSelected && !c.IsSelected && !d.IsSelected,
                "marquee selection covers the correct cells in icon grid view");
            panel.Model.View = ItemView.List; panel.RebuildRows(); await Render();
            tiles = Children<ItemTile>(control).ToDictionary(t => ((ItemViewModel)t.DataContext).Id); tile = tiles[a.Id];
            workspace.ClearSelection(); a.IsSelected = b.IsSelected = true;
            tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Check(a.IsSelected && b.IsSelected, "pressing an already-selected item keeps the batch selected before a possible drag");
            tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
            Check(a.IsSelected && !b.IsSelected && workspace.Selected().Length == 1,
                "releasing a plain click on one selected item clears the other highlights");
            b.IsSelected = true;
            ((UIElement)control.FindName("ItemBody")).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownEvent });
            Check(workspace.Selected().Length == 0, "clicking an empty area of the partition clears every selected item");
            Check(!tile.IsKeyboardFocused, "clicking blank space also removes keyboard focus from the old item");

            a.IsSelected = b.IsSelected = true;
            var rightDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent };
            tile.RaiseEvent(rightDown);
            Check(rightDown.Handled && shell.MenuCalls.Count == 0 && a.IsSelected && b.IsSelected,
                "right-button press preserves the selected batch without opening a custom menu");
            var rightUp = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent };
            var readsBeforeMenu = catalog.Reads;
            tile.RaiseEvent(rightUp);
            Check(rightUp.Handled && shell.MenuCalls.Count == 1 && shell.MenuCalls[0].SequenceEqual([a.Location, b.Location])
                && !workspace.IsSelectionInteraction,
                "one right-button release calls the system menu directly with both selected items");
            shell.DifferentParents = true;
            window.Actions.ShowSystemMenu(a, new Point(120, 240));
            Check(shell.MenuCalls.Count == 3 && shell.MenuCalls[1].SequenceEqual([a.Location, b.Location])
                && shell.MenuCalls[2].SequenceEqual([a.Location]) && a.IsSelected && !b.IsSelected,
                "mixed Shell parents fall back to the clicked item and clear misleading extra highlights");
            shell.DifferentParents = false;
            await Render();
            Check(catalog.Reads == readsBeforeMenu, "closing a system menu without choosing a command skips the desktop catalog read");
            shell.CommandChosen = true;
            window.Actions.ShowSystemMenu(a, new Point(120, 240));
            Check(catalog.Reads == readsBeforeMenu + 1, "choosing a system menu command still refreshes the desktop catalog");
            shell.CommandChosen = false;
            Check(workspace.Service.OwnerOf(a.Id) == panel.Active.Id && workspace.Service.OwnerOf(b.Id) == panel.Active.Id,
                "opening system menus does not change file grouping");
            await Render();

            a.IsSelected = b.IsSelected = true;
            workspace.BeginSelectionInteraction();
            window.QueueSelectionClearOnDeactivation(); await Render();
            Check(a.IsSelected && b.IsSelected, "focus loss does not clear selection during a drag or open item menu");
            workspace.EndSelectionInteraction();
            window.Activate(); await Render();
            Check(window.IsActive, "partition can receive activation before an outside click");
            other.Show(); other.Activate(); await Render();
            Check(!window.IsActive, "another private test window can take activation from the partition");
            Check(!a.IsSelected && !b.IsSelected, "the actual deactivation event clears the previous item selection");

            a.IsSelected = true; window.QueueSelectionClearOnDeactivation();
            workspace.Select(c, false); await Render();
            Check(c.IsSelected, "a deferred focus-loss cleanup cannot clear a later selection in another partition");
        }
        finally { other.Close(); window.CloseForSession(); }
    }
    private sealed class RecordingShellActions(IShellActions inner) : IShellActions
    {
        internal readonly List<string[]> MenuCalls = [];
        internal bool DifferentParents;
        internal bool CommandChosen;
        public bool ShowContextMenu(IReadOnlyList<string> locations, nint owner, int x, int y)
            => ShowContextMenu(locations, owner, x, y, out _);
        public bool ShowContextMenu(IReadOnlyList<string> locations, nint owner, int x, int y, out bool commandChosen)
        {
            MenuCalls.Add(locations.ToArray());
            var shown = !DifferentParents || locations.Count == 1;
            commandChosen = shown && CommandChosen;
            return shown;
        }
        public void Open(string location) => inner.Open(location);
        public void Reveal(string location) => inner.Reveal(location);
        public Task<string> CreateDesktopShortcutAsync(string target) => inner.CreateDesktopShortcutAsync(target);
        public Task<OperationResult> ExecuteAsync(FileRequest request, nint owner) => inner.ExecuteAsync(request, owner);
        public DesktopMenuCommand ShowDesktopContextMenu(nint owner, int x, int y, bool startupEnabled)
            => inner.ShowDesktopContextMenu(owner, x, y, startupEnabled);
    }
}
