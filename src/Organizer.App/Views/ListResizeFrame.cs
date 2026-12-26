using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Organizer.App.ViewModels;
using Organizer.Windows;

namespace Organizer.App.Views;

// A single gesture can reuse a list's left-aligned contents and right-aligned controls.
// When labels change, render the occupied area and extend only verified blank space.
internal sealed class ListResizeFrame
{
    private readonly record struct Row(ItemTile Tile, ItemViewModel Item, string Name, ImageSource? Icon,
        bool Selected, bool Pending, double Top);

    private readonly List<Row> _rows = [];
    private int _width, _height, _headerHeight, _headerRight, _bodyRight, _minimumWidth;
    private int _footerHeight, _minimumHeight;
    private RenderTargetBitmap? _upper;
    private int _upperHeight;
    private double _offset;
    private Guid _active;
    private double _tabOffset;
    private string _count = "";
    private DpiScale _dpi;
    private ScrollViewer? _viewer;

    internal void Clear()
    {
        _rows.Clear();
        _viewer = null;
        _upper = null;
        _upperHeight = 0;
    }

    private static bool Eligible(PanelControl control, PanelViewModel panel) =>
        panel.IsList && !panel.IsActiveInbox && !panel.IsEmpty && !panel.IsSearchOpen && !control.IsEditingTitle &&
        !panel.IsMergeTarget && control.ItemBody.Opacity == 1 && !control.ItemBody.IsMouseOver &&
        !control.HeaderBar.IsMouseOver && !control.TabInsertionMarker.IsVisible &&
        control.InsertionMarker.Visibility != Visibility.Visible && control.MarqueeBox.Visibility != Visibility.Visible;

    internal void Capture(PanelControl control, PanelViewModel panel, int width, int height, DpiScale dpi)
    {
        Clear();
        if (!Eligible(control, panel)) return;
        _viewer = PanelControl.Descendants<ScrollViewer>(control.ItemBody).FirstOrDefault();
        if (_viewer is null) return;
        _offset = _viewer.VerticalOffset;
        _width = width; _height = height; _dpi = dpi;
        _active = panel.Active.Id;
        _count = panel.ItemCount;
        _headerHeight = (int)Math.Round(control.ItemBody.TranslatePoint(default, control).Y * dpi.DpiScaleY);
        _headerRight = width - (int)Math.Round(control.HeaderActions.TranslatePoint(default, control).X * dpi.DpiScaleX);
        _bodyRight = (int)Math.Ceiling(24 * dpi.DpiScaleX);
        _footerHeight = height - (int)Math.Round(control.ItemFooter.TranslatePoint(default, control).Y * dpi.DpiScaleY);
        _minimumHeight = 0;
        var tabs = control.HeaderTabs;
        _tabOffset = tabs.HorizontalOffset;
        _minimumWidth = _headerRight + (int)Math.Ceiling((tabs.TranslatePoint(default, control).X + tabs.ActualWidth + 40) * dpi.DpiScaleX);
        if (_minimumWidth > width || tabs.ScrollableWidth > 0 || _tabOffset != 0) _minimumWidth = int.MaxValue;
        foreach (var tile in PanelControl.Descendants<ItemTile>(control.ItemBody))
        {
            if (tile.DataContext is not ItemViewModel item || !tile.IsVisible) continue;
            var top = tile.TranslatePoint(default, control).Y;
            if (top + tile.ActualHeight <= 0 || top * dpi.DpiScaleY >= height) continue;
            var label = tile.Label;
            var end = label.TranslatePoint(default, control).X + label.DesiredSize.Width + 4;
            var textEnd = _bodyRight + (int)Math.Ceiling(end * dpi.DpiScaleX);
            _minimumWidth = Math.Max(_minimumWidth, textEnd);
            _minimumHeight = Math.Max(_minimumHeight, _footerHeight + (int)Math.Ceiling((top + tile.ActualHeight + 4) * dpi.DpiScaleY));
            _rows.Add(new(tile, item, item.Name, item.Icon, item.IsSelected, item.IsNativePending, top));
        }
        // An ellipsis depends on the width. A scrollbar depends on the height.
        if (_minimumHeight > height || _rows.Count != panel.Rows.Count || _viewer.ScrollableHeight > 0)
            _minimumHeight = int.MaxValue;
    }

    internal bool Prepare(PanelControl control, PanelViewModel panel, int width, int height, DpiScale dpi)
    {
        _upperHeight = 0;
        if (_rows.Count == 0 || !_dpi.Equals(dpi) ||
            !Eligible(control, panel) || _viewer!.VerticalOffset != _offset || panel.Active.Id != _active ||
            panel.ItemCount != _count || control.HeaderTabs.HorizontalOffset != _tabOffset ||
            width - (int)Math.Round(control.HeaderActions.TranslatePoint(default, control).X * dpi.DpiScaleX) != _headerRight)
            return false;
        if (height != _height && (width != _width || height < _minimumHeight || _viewer.ScrollableHeight > 0 ||
            height - (int)Math.Round(control.ItemFooter.TranslatePoint(default, control).Y * dpi.DpiScaleY) != _footerHeight))
            return false;
        foreach (var row in _rows)
        {
            if (!row.Tile.IsVisible || row.Tile.DataContext != row.Item || row.Item.Icon != row.Icon ||
                row.Item.IsSelected != row.Selected || row.Item.IsNativePending != row.Pending ||
                row.Item.Name != row.Name || row.Tile.TranslatePoint(default, control).Y != row.Top)
                return false;
        }
        if (height == _height && (Math.Min(width, _width) < _minimumWidth || control.HeaderTabs.ScrollableWidth > 0))
        {
            // Trimming and tab overflow need fresh pixels at the new width.
            // In a tall list only the occupied area needs to be rasterized.
            if (_minimumHeight > height * 3 / 4 || _viewer.ScrollableHeight > 0 ||
                _rows.Count != panel.Rows.Count || !control.HasSolidBackground) return false;
            // VirtualizingStackPanel can leave the row widths one layout pass
            // behind. Flush only when we actually need fresh, trimmed text.
            control.UpdateLayout();
            if (_viewer.ScrollableHeight > 0 || _viewer.VerticalOffset != _offset) return false;
            _upperHeight = _minimumHeight - _footerHeight;
            if (_upper is null || _upper.PixelWidth < width)
                _upper = new RenderTargetBitmap((width + 255) / 256 * 256, _upperHeight,
                    dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            else _upper.Clear();
            _upper.Render(control);
        }
        return true;
    }

    internal void Compose(BitmapSource bitmap, NativeFrameBuffer buffer, int width, int height)
    {
        if (height != _height)
        {
            var top = Math.Min(_height, height) - _footerHeight;
            bitmap.CopyPixels(new(0, 0, width, top), buffer.Address, buffer.Length, buffer.Stride);
            if (height > _height) buffer.ExtendRow(top, width, height - _height);
            var offset = (height - _footerHeight) * buffer.Stride;
            bitmap.CopyPixels(new(0, _height - _footerHeight, width, _footerHeight),
                buffer.Address + offset, buffer.Length - offset, buffer.Stride);
            return;
        }
        if (_upperHeight > 0)
        {
            _upper!.CopyPixels(new(0, 0, width, _upperHeight), buffer.Address, buffer.Length, buffer.Stride);
            var footer = height - _footerHeight;
            buffer.ExtendRow(_upperHeight, width, footer - _upperHeight);
            CopyBand(footer, _footerHeight, _bodyRight);
            return;
        }
        CopyBand(0, _headerHeight, _headerRight);
        CopyBand(_headerHeight, _height - _headerHeight, _bodyRight);

        void CopyBand(int y, int height, int right)
        {
            var left = Math.Min(_width, width) - right;
            var start = y * buffer.Stride;
            bitmap.CopyPixels(new(0, y, left, height), buffer.Address + start, buffer.Length - start, buffer.Stride);
            if (width > _width) buffer.ExtendColumn(left, y, width - _width, height);
            start += (width - right) * 4;
            bitmap.CopyPixels(new(_width - right, y, right, height), buffer.Address + start, buffer.Length - start, buffer.Stride);
        }
    }
}
