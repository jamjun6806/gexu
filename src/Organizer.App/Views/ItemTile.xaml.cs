using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Organizer.App.ViewModels;
using Organizer.Core;

namespace Organizer.App.Views;

public partial class ItemTile : UserControl
{
    private Point _start;
    private ItemViewModel? _iconItem;
    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(nameof(IconSize), typeof(double), typeof(ItemTile), new PropertyMetadata(36.0));
    public static readonly DependencyProperty IsListProperty = DependencyProperty.Register(nameof(IsList), typeof(bool), typeof(ItemTile), new PropertyMetadata(false, LayoutChanged));
    public double IconSize { get => (double)GetValue(IconSizeProperty); set => SetValue(IconSizeProperty, value); }
    public bool IsList { get => (bool)GetValue(IsListProperty); set => SetValue(IsListProperty, value); }
    public ItemTile()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => UpdateIconView();
        IsVisibleChanged += (_, _) => UpdateIconView();
        Unloaded += (_, _) => SetIconView(null, null);
    }
    private static void LayoutChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var tile = (ItemTile)sender;
        Grid.SetColumn(tile.Label, tile.IsList ? 1 : 0); Grid.SetRow(tile.Label, tile.IsList ? 0 : 1); Grid.SetColumnSpan(tile.Label, tile.IsList ? 1 : 2);
        Grid.SetColumnSpan(tile.Icon, tile.IsList ? 1 : 2);
        tile.Label.TextAlignment = tile.IsList ? TextAlignment.Left : TextAlignment.Center;
        tile.Label.VerticalAlignment = tile.IsList ? VerticalAlignment.Center : VerticalAlignment.Top;
        tile.Label.Margin = tile.IsList ? new(8, 0, 4, 0) : new(0);
        tile.Label.TextWrapping = tile.IsList ? TextWrapping.NoWrap : TextWrapping.Wrap;
        tile.Chrome.Margin = tile.IsList ? new(1, 0, 1, 0) : new(3);
        tile.Chrome.Padding = tile.IsList ? new(6, 3, 6, 3) : new(5);
    }
    private ItemWindow? Surface => Window.GetWindow(this) as ItemWindow;
    private ItemViewModel? Item => DataContext as ItemViewModel;
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LayoutChanged(this, new());
        if (Surface is { UsesNativeDesktop: true }) Label.Effect = null; // Solid panels need no per-row blurred shadow.
        UpdateIconView();
    }
    private void UpdateIconView()
    {
        if (IsLoaded && IsVisible && Item is { } item && Surface is { } surface)
            SetIconView(item, surface);
        else SetIconView(null, null);
    }
    private void SetIconView(ItemViewModel? item, ItemWindow? surface)
    {
        if (ReferenceEquals(_iconItem, item)) return;
        _iconItem?.ReleaseIcon();
        _iconItem = item;
        if (item is not null && surface is not null) _ = item.AcquireIconAsync(surface.Workspace.Icons);
    }
    internal bool IsMarqueeBackground(Point point)
    {
        if (!IsList || Label.ActualWidth <= 0 || point.X < 0 || point.X >= ActualWidth) return false;
        var origin = Label.TranslatePoint(new Point(), this);
        var text = new System.Windows.Media.FormattedText(Label.Text ?? "", System.Globalization.CultureInfo.CurrentUICulture,
            Label.FlowDirection, new System.Windows.Media.Typeface(Label.FontFamily, Label.FontStyle, Label.FontWeight, Label.FontStretch),
            Label.FontSize, System.Windows.Media.Brushes.Black, System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var end = origin.X + Math.Min(Label.ActualWidth, text.WidthIncludingTrailingWhitespace) + 8;
        return point.X > end;
    }
    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Item is not { } item || Surface is not { } surface) return;
        var additive = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        _collapseSelectionOnUp = !additive && item.IsSelected && surface.Workspace.Selected().Length > 1;
        _start = e.GetPosition(this); surface.Workspace.Select(item, additive);
        surface.ActivePanel = FindPanel(); Focus(); CaptureMouse(); e.Handled = true;
        if (e.ClickCount == 2) surface.Actions.Open(item);
    }
    private void OnDoubleClick(object sender, MouseButtonEventArgs e) { e.Handled = true; }
    private bool _collapseSelectionOnUp;
    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_collapseSelectionOnUp && Item is { } item && Surface is { } surface) surface.Workspace.SelectOnly(item);
        _collapseSelectionOnUp = false;
        if (IsMouseCaptured) ReleaseMouseCapture(); e.Handled = true;
    }
    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed || Item is not { IsSelected: true } || Surface is not { } surface) return;
        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(current.Y - _start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _collapseSelectionOnUp = false;
        var selected = surface.Workspace.Selected();
        if (FindPanel() is { } sourcePanel)
            selected = selected.OrderBy(item => sourcePanel.Active.ItemIds.IndexOf(item.Id) is var index && index >= 0 ? index : int.MaxValue).ToArray();
        var data = new DataObject(); data.SetData(SurfaceWindow.ItemFormat, selected.Select(i => i.Id).ToArray());
        var files = selected.Where(i => !i.Missing && i.Item.Kind != ItemKind.System).Select(i => i.Location).ToArray();
        var externalCopy = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (files.Length > 0 && (!surface.UsesNativeDesktop || externalCopy)) data.SetData(DataFormats.FileDrop, files);
        surface.Workspace.Status = "拖入分区以分组；拖到桌面空白处可移出分组";
        ReleaseMouseCapture();
        var cancelled = false;
        QueryContinueDragEventHandler trackCancel = (_, args) => cancelled |= args.EscapePressed;
        QueryContinueDrag += trackCancel;
        DragDropEffects result;
        surface.Workspace.BeginSelectionInteraction();
        try { result = DragDrop.DoDragDrop(this, data, surface.UsesNativeDesktop && !externalCopy ? DragDropEffects.Link : DragDropEffects.Link | DragDropEffects.Copy | DragDropEffects.Move); }
        finally { surface.Workspace.EndSelectionInteraction(); QueryContinueDrag -= trackCancel; surface.Workspace.EndDragFeedback(); }
        if (result == DragDropEffects.None) surface.FinishItemDrag(selected.Select(i => i.Id).ToArray(), cancelled);
        if (!surface.UsesNativeDesktop || externalCopy) _ = surface.Workspace.RefreshAsync();
        e.Handled = true;
    }
    private PanelViewModel? FindPanel()
    {
        DependencyObject? node = this;
        while (node is not null) { if (node is PanelControl panel) return panel.DataContext as PanelViewModel; node = System.Windows.Media.VisualTreeHelper.GetParent(node); }
        return null;
    }
    private void OnRightDown(object sender, MouseButtonEventArgs e)
    {
        if (Item is { } item && Surface is { } surface) { surface.Workspace.Select(item, false); surface.ActivePanel = FindPanel(); e.Handled = true; }
    }
    private void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        if (Item is not { } item || Surface is not { } surface) return;
        e.Handled = true;
        surface.Actions.ShowSystemMenu(item, PointToScreen(e.GetPosition(this)));
    }
    private bool IsRecycleBin => Item?.Location.Contains("645FF040-5081-101B-9F08-00AA002F954E", StringComparison.OrdinalIgnoreCase) == true;
    private void OnDragOver(object sender, DragEventArgs e)
    { if (IsRecycleBin && e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Move; e.Handled = true; } }
    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (IsRecycleBin && e.Data.GetData(DataFormats.FileDrop) is string[] paths && Surface is { } surface)
        { e.Handled = true; e.Effects = DragDropEffects.Move; await surface.Actions.ExecuteAsync(new(FileAction.Delete, paths)); }
    }
}
