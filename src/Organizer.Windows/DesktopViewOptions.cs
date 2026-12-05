using System.Runtime.InteropServices;
using Organizer.Core;

namespace Organizer.Windows;

public sealed record DesktopViewOptions(bool ShowIcons, int IconSize, PointD Spacing)
{
    public static DesktopViewOptions? Read()
    {
        object? view = null;
        try
        {
            view = DesktopCatalog.GetDesktopView();
            if (view is not IFolderView2 folderView) return null;
            folderView.GetCurrentFolderFlags(out var flags);
            folderView.GetViewModeAndIconSize(out _, out var size);
            folderView.GetSpacing(out var spacing);
            return new((flags & 0x1000 /* FWF_NOICONS */) == 0, size, new(spacing.X, spacing.Y));
        }
        catch (COMException) { return null; }
        finally { if (view is not null && Marshal.IsComObject(view)) Marshal.ReleaseComObject(view); }
    }

    // Native order from the Windows SDK IFolderView / IFolderView2 contract.
    // Property-key and variant pointers stay opaque because those methods are not used.
    [ComImport, Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView2
    {
        void GetCurrentViewMode(out uint mode); void SetCurrentViewMode(uint mode);
        void GetFolder(ref Guid iid, out nint folder); void Item(int index, out nint pidl);
        void ItemCount(uint flags, out int count); void Items(uint flags, ref Guid iid, out nint items);
        void GetSelectionMarkedItem(out int index); void GetFocusedItem(out int index);
        void GetItemPosition(nint pidl, out NativeMethods.POINT point); void GetSpacing(out NativeMethods.POINT point);
        void GetDefaultSpacing(out NativeMethods.POINT point); [PreserveSig] int GetAutoArrange();
        void SelectItem(int index, uint flags); void SelectAndPositionItems(uint count, nint pidls, nint positions, uint flags);
        void SetGroupBy(nint key, int ascending); void GetGroupBy(nint key, out int ascending);
        void SetViewProperty(nint pidl, nint key, nint value); void GetViewProperty(nint pidl, nint key, nint value);
        void SetTileViewProperties(nint pidl, nint properties); void SetExtendedTileViewProperties(nint pidl, nint properties);
        void SetText(uint type, nint text); void SetCurrentFolderFlags(uint mask, uint flags); void GetCurrentFolderFlags(out uint flags);
        void GetSortColumnCount(out int count); void SetSortColumns(nint columns, int count); void GetSortColumns(nint columns, int count);
        void GetItem(int index, ref Guid iid, out nint item); void GetVisibleItem(int start, int previous, out int index);
        void GetSelectedItem(int start, out int index); void GetSelection(int noneImpliesFolder, out nint selection);
        void GetSelectionState(nint pidl, out uint flags); void InvokeVerbOnSelection(nint verb);
        void SetViewModeAndIconSize(uint mode, int size); void GetViewModeAndIconSize(out uint mode, out int size);
    }
}
