using System.Windows.Threading;
using Organizer.App.ViewModels;

namespace Organizer.App;

// A tab is an additional consumer of its first screen of icons. It shares the
// same requests and frozen images as the tiles, without keeping controls alive.
internal sealed class TabIconBuffer
{
    internal const int Capacity = 128;
    private readonly HashSet<ItemViewModel> _held = [];
    private int _revision;

    internal void Refresh(WorkspaceViewModel workspace) => _ = PrepareAsync(workspace, ++_revision);

    private async Task PrepareAsync(WorkspaceViewModel workspace, int revision)
    {
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        if (revision != _revision || workspace.IsLayoutInteracting) return;

        var wanted = FirstScreens(workspace).Take(Capacity).ToHashSet();
        foreach (var item in _held.Where(i => !wanted.Contains(i)).ToArray())
        {
            _held.Remove(item);
            item.ReleaseIcon();
        }
        foreach (var item in wanted)
        {
            if (_held.Contains(item)) continue;
            // Never enqueue a whole tab on the Shell thread ahead of user input.
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if (revision != _revision || workspace.IsLayoutInteracting) return;
            if (_held.Add(item)) await item.AcquireIconAsync(workspace.Icons);
        }
    }

    private static IEnumerable<ItemViewModel> FirstScreens(WorkspaceViewModel workspace)
    {
        foreach (var panel in workspace.Panels)
        {
            if (panel.IsCollapsed || panel.Tabs.Count < 2) continue;
            var rows = Math.Max(1, (int)Math.Ceiling((panel.Height - 56) / panel.TileHeight));
            var columns = panel.IsList ? 1 : Math.Max(1, (int)((panel.Width - 28) / panel.TileWidth));
            foreach (var tab in panel.Tabs)
            {
                var remaining = rows * columns;
                foreach (var id in tab.Model.ItemIds)
                {
                    if (workspace.FindItem(id) is not { Missing: false } item) continue;
                    yield return item;
                    if (--remaining == 0) break;
                }
            }
        }
    }

    internal void Clear()
    {
        ++_revision;
        foreach (var item in _held) item.ReleaseIcon();
        _held.Clear();
    }
}
