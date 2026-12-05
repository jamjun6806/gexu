using System.Collections.Specialized;
using System.Windows;
using Organizer.App.ViewModels;
using Organizer.Core;

namespace Organizer.App.Views;

public sealed class ItemInteraction(ItemWindow surface)
{
    private WorkspaceViewModel Workspace => surface.Workspace;
    public void Open(ItemViewModel item) => Guard(() => { if (item.Missing) throw new IOException("该文件已移走或暂时不可用。"); Workspace.Shell.Open(item.Location); });
    public async Task ExecuteAsync(FileRequest request)
    {
        try
        {
            Workspace.Status = "正在执行文件操作…";
            var result = await Workspace.Shell.ExecuteAsync(request, surface.Handle);
            if (request.Action == FileAction.Delete) _ = Workspace.RefreshRecycleIconAsync();
            if (!result.Success) Workspace.Status = result.Cancelled ? "文件操作已取消；已完成的项目会刷新显示" : result.Error ?? "部分文件操作没有完成";
            if (result.Error is not null) MessageBox.Show(surface, result.Error, "文件操作");
            await Workspace.RefreshAsync();
        }
        catch (Exception error) { Workspace.Report(error); }
    }
    public async Task RenameAsync(ItemViewModel item)
    {
        if (item.Missing || item.Item.Kind == ItemKind.System) return;
        var name = PromptWindow.Ask(surface, "重命名文件", "文件名（包含扩展名）", Path.GetFileName(item.Location));
        if (name is not null) await ExecuteAsync(new(FileAction.Rename, [item.Location], Name: name));
    }
    public Task DeleteAsync(IEnumerable<ItemViewModel> items) => ExecuteAsync(new(FileAction.Delete, items.Where(i => !i.Missing && i.Item.Kind != ItemKind.System).Select(i => i.Location).ToArray()));
    public void CopyToClipboard(IEnumerable<ItemViewModel> items)
    {
        var files = new StringCollection(); foreach (var item in items.Where(i => !i.Missing && i.Item.Kind != ItemKind.System)) files.Add(item.Location);
        if (files.Count > 0) { Clipboard.SetFileDropList(files); Workspace.Status = "已复制文件，可粘贴到资源管理器"; }
    }
    public void ShowSystemMenu(ItemViewModel item, Point screenPoint)
    {
        if (item.Missing) return;
        if (!item.IsSelected) Workspace.SelectOnly(item);
        var selection = Workspace.Selected();
        var locations = new[] { item }.Concat(selection.Where(i => i != item && !i.Missing))
            .Select(i => i.Location).ToArray();
        Workspace.BeginSelectionInteraction();
        try
        {
            if (!Workspace.Shell.ShowContextMenu(locations, surface.Handle, (int)screenPoint.X, (int)screenPoint.Y))
            {
                // IContextMenu requires a shared Shell parent. Avoid showing a
                // single-item menu while other, unrelated items remain highlighted.
                Workspace.SelectOnly(item);
                Workspace.Status = "所选项目来自不同位置，显示当前项目的系统菜单";
                Workspace.Shell.ShowContextMenu([item.Location], surface.Handle, (int)screenPoint.X, (int)screenPoint.Y);
            }
        }
        catch (Exception error) { Workspace.Report(error); }
        finally
        {
            Workspace.EndSelectionInteraction();
            _ = Workspace.RefreshRecycleIconAsync(); // Shell menus can delete or restore items.
            _ = surface.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () =>
            {
                if (!surface.IsActive && !Workspace.IsSelectionInteraction) Workspace.ClearSelection(selection);
            });
            _ = Workspace.RefreshAsync();
        }
    }
    private void Guard(Action action) { try { action(); } catch (Exception error) { Workspace.Report(error); } }
}
