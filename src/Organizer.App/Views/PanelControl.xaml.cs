using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

public partial class PanelControl : UserControl
{
    private Point _tabStart;
    private readonly TitlePressGesture _titlePress = new();
    private Point _tabGrab;
    private ItemWindow? _backdropSurface;
    private PanelViewModel? _backdropPanel;
    private FrostedBackdrop? _appliedBackdrop;
    private Point? _backdropOrigin;
    private Organizer.Core.PointD? _resizeStart;
    private Organizer.Core.RectD? _resizeBounds;
    private string? _resizeEdge;
    private bool _solidBackground;
    private double _blankDragX, _blankDragY;
    private bool _blankDragging;
    private Guid? _renamingCollection;
    internal bool IsEditingTitle => _renamingCollection is not null;
    public PanelControl() => InitializeComponent();
    internal void UseSolidBackground()
    {
        _solidBackground = true; WallpaperLayer.Visibility = Visibility.Collapsed; WallpaperLayer.Background = null;
        PanelFrame.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(PanelViewModel.SurfaceBackground)));
    }
    internal bool HasSolidBackground => _solidBackground && WallpaperLayer.Visibility == Visibility.Collapsed
        && WallpaperLayer.Background is null && PanelFrame.Background is System.Windows.Media.SolidColorBrush { Color.A: PanelViewModel.SurfaceAlpha };
    private PanelViewModel Panel => (PanelViewModel)DataContext;
    private ItemWindow Surface => (ItemWindow)Window.GetWindow(this);
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _backdropSurface = Surface; _backdropPanel = Panel;
        if (!_solidBackground)
        {
            _backdropSurface.BackdropChanged += UpdateBackdrop;
            _backdropSurface.LayoutInteractionChanged += UpdateBackdrop;
            _backdropPanel.PropertyChanged += OnPanelChanged;
        }
        Surface.Workspace.DragFeedbackEnded += ClearDropPreview;
        UpdateBackdrop();
    }
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        EndMarquee(false);
        EndTabReorder(false);
        EndDragTabHover(false);
        _titlePress.Cancel();
        ClearDropPreview();
        if (_backdropSurface is not null) _backdropSurface.Workspace.DragFeedbackEnded -= ClearDropPreview;
        if (_backdropSurface is not null) _backdropSurface.BackdropChanged -= UpdateBackdrop;
        if (_backdropSurface is not null) _backdropSurface.LayoutInteractionChanged -= UpdateBackdrop;
        if (_backdropPanel is not null) _backdropPanel.PropertyChanged -= OnPanelChanged;
        _backdropSurface = null; _backdropPanel = null;
    }
    private void OnPanelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(PanelViewModel.Bounds)) UpdateBackdrop(); }
    private void UpdateBackdrop()
    {
        if (_solidBackground || _backdropSurface is not { } surface) return;
        var origin = new Point(Panel.X, Panel.Y);
        if (ReferenceEquals(_appliedBackdrop, surface.Backdrop) && _backdropOrigin == origin) return;
        _appliedBackdrop = surface.Backdrop; _backdropOrigin = origin;
        WallpaperLayer.Background = surface.Backdrop?.BrushFor(Panel.VisibleBounds);
    }
    internal void SetItemsPresented(bool presented)
    {
        ItemBody.Opacity = ItemFooter.Opacity = presented ? 1 : 0;
        ItemBody.IsHitTestVisible = presented;
    }
    private void OnActivate(object sender, MouseButtonEventArgs e)
    {
        _potentialMarqueeBefore = null;
        Surface.ActivePanel = Panel;
        if (e.ChangedButton != MouseButton.Left) return;
        var node = e.OriginalSource as DependencyObject;
        var inBody = false;
        while (node is not null && node != this)
        {
            if (node is ItemTile or ScrollBar) return;
            if (node == ItemBody) inBody = true;
            node = node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        if (inBody)
        {
            _potentialMarqueeBefore = Surface.Workspace.Selected();
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        }
        Surface.Workspace.ClearSelection();
        if (Keyboard.FocusedElement is ItemTile) Keyboard.ClearFocus();
    }
    private void OnMoveStarted(object sender, DragStartedEventArgs e)
    { _blankDragX = _blankDragY = 0; _blankDragging = false; }
    private void OnMove(object sender, DragDeltaEventArgs e)
    {
        if (Panel.Locked) return;
        if (!_blankDragging)
        {
            _blankDragX += e.HorizontalChange; _blankDragY += e.VerticalChange;
            if (Math.Abs(_blankDragX) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(_blankDragY) < SystemParameters.MinimumVerticalDragDistance) return;
            _blankDragging = true;
            if (Surface.UsesNativeDesktop)
            {
                if (Mouse.Captured == MoveGrip) Mouse.Capture(null);
                Surface.TryMovePanel(Panel); e.Handled = true; return;
            }
            Panel.Move(_blankDragX, _blankDragY, Surface.SurfaceWidth, Surface.SurfaceHeight);
            return;
        }
        Panel.Move(e.HorizontalChange, e.VerticalChange, Surface.SurfaceWidth, Surface.SurfaceHeight);
    }
    private void OnNativeResize(object sender, MouseButtonEventArgs e)
    {
        if (Enum.TryParse<Organizer.Core.PanelEdge>(((FrameworkElement)sender).Tag as string, out var edge) && Surface.TryResizePanel(edge)) e.Handled = true;
    }
    private void OnEdgeStarted(object sender, DragStartedEventArgs e)
    {
        if (Enum.TryParse<Organizer.Core.PanelEdge>(((FrameworkElement)sender).Tag as string, out var edge)
            && Organizer.Windows.WindowPlacement.Cursor() is { } pointer) BeginResize(edge, pointer);
    }
    internal void BeginResize(Organizer.Core.PanelEdge edge, Organizer.Core.PointD pointer)
    {
        if (!Panel.CanResize) return;
        _resizeEdge = edge.ToString(); _resizeStart = pointer; _resizeBounds = Panel.Bounds; Surface.BeginPanelResize();
    }
    private void OnEdgeDelta(object sender, DragDeltaEventArgs e)
    { if (Organizer.Windows.WindowPlacement.Cursor() is { } pointer) ResizeAtCursor(pointer); }
    internal void ResizeAtCursor(Organizer.Core.PointD point)
    {
        if (!Panel.CanResize || _resizeStart is not { } start || _resizeBounds is not { } bounds) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var dx = (point.X - start.X) / dpi.DpiScaleX; var dy = (point.Y - start.Y) / dpi.DpiScaleY;
        var next = bounds;
        if (_resizeEdge == "Left") { var x = Math.Clamp(bounds.X + dx, 0, bounds.X + bounds.Width - 260); next = bounds with { X = x, Width = bounds.X + bounds.Width - x }; }
        if (_resizeEdge == "Right") next = bounds with { Width = Math.Clamp(bounds.Width + dx, 260, Surface.SurfaceWidth - bounds.X) };
        if (_resizeEdge == "Top") { var y = Math.Clamp(bounds.Y + dy, 0, bounds.Y + bounds.Height - 200); next = bounds with { Y = y, Height = bounds.Y + bounds.Height - y }; }
        if (_resizeEdge == "Bottom") next = bounds with { Height = Math.Clamp(bounds.Height + dy, 200, Surface.SurfaceHeight - bounds.Y) };
        if (Enum.TryParse<Organizer.Core.PanelEdge>(_resizeEdge, out var edge))
            next = Organizer.Core.PanelSnapping.Resize(next, edge, Surface.SurfaceWidth, Surface.SurfaceHeight,
                Surface.Workspace.Panels.Where(p => p.Id != Panel.Id && p.Model.MonitorId == Panel.Model.MonitorId).Select(p => p.VisibleBounds));
        Panel.CommitGeometry(Panel.Model.MonitorId, next, Surface.SurfaceWidth, Surface.SurfaceHeight);
    }
    private void OnMoveCompleted(object sender, DragCompletedEventArgs e)
    { _blankDragX = _blankDragY = 0; _blankDragging = false; Surface.Workspace.Changed(); }
    private void OnResizeCompleted(object sender, DragCompletedEventArgs e) => CompleteResize();
    internal void CompleteResize()
    { _resizeStart = null; _resizeBounds = null; _resizeEdge = null; Surface.EndPanelResize(); Surface.Workspace.Changed(); }
    private void OnMenu(object sender, RoutedEventArgs e) => PanelMenu.Open(Panel, Surface.Workspace, (FrameworkElement)sender);
    private void OnCollapse(object sender, RoutedEventArgs e) => Panel.ToggleCollapsed(Surface.SurfaceWidth, Surface.SurfaceHeight);
    private void OnLock(object sender, RoutedEventArgs e) => Panel.ToggleLocked();
    private void OnSearch(object sender, RoutedEventArgs e)
    {
        if (Panel.IsSearchOpen) { CloseSearch(); return; }
        if (IsEditingTitle && !FinishRename(true)) return;
        if (Panel.IsCollapsed) Panel.ToggleCollapsed(Surface.SurfaceWidth, Surface.SurfaceHeight);
        Panel.OpenSearch(); UpdateLayout(); SearchEditor.Focus(); SearchEditor.SelectAll();
    }
    private void OnCloseSearch(object sender, RoutedEventArgs e) => CloseSearch();
    private void CloseSearch() { Panel.CloseSearch(); SearchButton.Focus(); }
    private void OnSearchKey(object sender, KeyEventArgs e)
    { if (e.Key == Key.Escape && Panel.IsSearchOpen && !IsEditingTitle) { CloseSearch(); e.Handled = true; } }
    private void OnTabDown(object sender, MouseButtonEventArgs e)
    {
        // Let ButtonBase capture the press. Enter the native move loop only after
        // movement, so the first tap of a touchpad tap-drag can complete normally.
        _tabStart = ((FrameworkElement)sender).PointToScreen(e.GetPosition((IInputElement)sender));
        BeginTitlePress(e.GetPosition((IInputElement)sender), e.ClickCount);
        if (Application.Current is App app) app.TraceTitle($"down clicks={e.ClickCount} tabs={Panel.Tabs.Count} locked={Panel.Locked} left={e.LeftButton}");
    }
    internal void BeginTitlePress(Point point, int clicks)
    { _tabGrab = point; _titlePress.Press(point, clicks, Panel.Tabs.Count == 1); }
    internal bool CompleteTitlePress(TabViewModel tab)
    {
        if (!_titlePress.Release() || Panel.Tabs.Count != 1) return false;
        BeginRename(tab.Id); return true;
    }
    internal ContextMenu BuildTitleMenu(FrameworkElement anchor, Guid collectionId)
    {
        var menu = new ContextMenu { PlacementTarget = anchor };
        SurfaceWindow.Add(menu, "重命名", () => QueueRename(collectionId));
        return menu;
    }
    private void OnTabRightDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TabViewModel }) return;
        _titlePress.Cancel(); _tabStart = new(double.NaN, double.NaN);
        e.Handled = true;
    }
    private void OnTabRightUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TabViewModel tab } element) return;
        BuildTitleMenu(element, tab.Id).IsOpen = true; e.Handled = true;
    }
    private void OnTabKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2 && sender is FrameworkElement { DataContext: TabViewModel tab })
        { BeginRename(tab.Id); e.Handled = true; }
    }
    internal void QueueRename(Guid collectionId)
    {
        // A ContextMenu owns a separate focus scope; wait for it to close before
        // activating the editor in the partition window.
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () =>
        {
            if (!IsLoaded || !Surface.Workspace.Service.State.Collections.Any(c => c.Id == collectionId)) return;
            Surface.Activate(); BeginRename(collectionId);
        });
    }
    internal void BeginRename(Guid collectionId)
    {
        _tabStart = new(double.NaN, double.NaN);
        _titlePress.Cancel();
        _renamingCollection = collectionId;
        TitleEditor.Text = Surface.Workspace.Service.GetCollection(collectionId).Name;
        TitleEditor.BorderBrush = System.Windows.Media.Brushes.Gray;
        TitleEditor.ToolTip = "Enter 保存，Esc 取消";
        HeaderTabs.Visibility = Visibility.Hidden; TitleEditor.Visibility = Visibility.Visible;
        Mouse.Capture(null); TitleEditor.Focus(); TitleEditor.SelectAll();
        if (Application.Current is App app) app.TraceTitle($"rename-open focused={TitleEditor.IsKeyboardFocused}");
    }
    internal bool FinishRename(bool save)
    {
        if (_renamingCollection is not { } id) return true;
        var text = TitleEditor.Text.Trim();
        if (save && (text.Length == 0 || text.Length > 80))
        { TitleEditor.BorderBrush = System.Windows.Media.Brushes.IndianRed; TitleEditor.ToolTip = "名称需要 1–80 个字符"; return false; }
        _renamingCollection = null; TitleEditor.Visibility = Visibility.Collapsed; HeaderTabs.Visibility = Visibility.Visible;
        if (save && Surface.Workspace.Service.State.Collections.Any(c => c.Id == id))
        {
            Surface.Workspace.Service.RenameCollection(id, text);
            Surface.Workspace.RebuildPanels(); Surface.Workspace.Changed();
        }
        return true;
    }
    private void OnTitleKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        FinishRename(e.Key == Key.Enter); e.Handled = true;
    }
    private void OnTitleLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    { if (!FinishRename(true)) FinishRename(false); }
    private void OnTabUp(object sender, MouseButtonEventArgs e)
    {
        if (Application.Current is App app) app.TraceTitle($"up clicks={e.ClickCount} left={e.LeftButton}");
        _tabStart = new(double.NaN, double.NaN);
        if (IsTabReordering)
        {
            var point = e.GetPosition(this);
            if (IsWithinTabDragStrip(point)) { PreviewTabReorder(point); EndTabReorder(true); }
            else
            {
                var id = _reorderingTab; EndTabReorder(false);
                if (id is { } tabId) Surface.FinishTabDrag(tabId, false);
            }
            e.Handled = true; return;
        }
        if (sender is FrameworkElement { DataContext: TabViewModel tab } && CompleteTitlePress(tab)) e.Handled = true;
        else _titlePress.Cancel();
    }
    private void OnTabCaptureLost(object sender, MouseEventArgs e)
    {
        if (Application.Current is App app) app.TraceTitle("capture-lost");
        EndTabReorder(false);
        _titlePress.Cancel();
    }
    internal static bool CanDetachTitle(int tabs) => tabs > 1;
    private void OnTabMove(object sender, MouseEventArgs e)
    {
        if (IsEditingTitle || Panel.Locked || e.LeftButton != MouseButtonState.Pressed || sender is not FrameworkElement { DataContext: TabViewModel tab } element) return;
        if (double.IsNaN(_tabStart.X)) return;
        var surface = Surface;
        var point = element.PointToScreen(e.GetPosition(element));
        if (!IsTabReordering)
        {
            if (!_titlePress.Move(e.GetPosition(element), SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance)) return;
            if (Application.Current is App app) app.TraceTitle($"move-start tabs={Panel.Tabs.Count} locked={Panel.Locked} left={e.LeftButton} physical-left={Mouse.LeftButton}");
            if (!CanDetachTitle(Panel.Tabs.Count)) { _tabStart = new(double.NaN, double.NaN); return; }
            if (!BeginTabReorder(tab.Id)) { _tabStart = new(double.NaN, double.NaN); return; }
        }
        var local = e.GetPosition(this);
        if (IsWithinTabDragStrip(local))
        { PreviewTabReorder(local); e.Handled = true; return; }
        EndTabReorder(false); // Leaving the header continues through the existing tear-off path.
        if (surface.UsesNativeDesktop)
        {
            _tabStart = new(double.NaN, double.NaN);
            if (Mouse.Captured == element) Mouse.Capture(null);
            try
            {
                // A detached category becomes the first tab in its own header.
                var grab = HeaderTabs.TranslatePoint(_tabGrab, this);
                if (surface.TryDragTab(tab.Id, new(point.X, point.Y), new(grab.X, grab.Y))) { e.Handled = true; return; }
            }
            catch (Exception error) { surface.Workspace.Report(error); e.Handled = true; return; }
        }
        var cancelled = false;
        QueryContinueDragEventHandler trackCancel = (_, args) => cancelled |= args.EscapePressed;
        element.QueryContinueDrag += trackCancel;
        DragDropEffects result;
        try { result = DragDrop.DoDragDrop(element, new DataObject(SurfaceWindow.TabFormat, tab.Id.ToString()), DragDropEffects.Move); }
        finally { element.QueryContinueDrag -= trackCancel; if (Mouse.Captured == element) Mouse.Capture(null); surface.Workspace.EndDragFeedback(); }
        if (result == DragDropEffects.None) surface.FinishTabDrag(tab.Id, cancelled);
        e.Handled = true;
    }
    private void OnDragOver(object sender, DragEventArgs e)
    {
        // The source may be Explorer, so there is no internal DoDragDrop finally to
        // clean another panel's feedback. Each hover owns exactly one target.
        Surface.Workspace.EndDragFeedback();
        e.Effects = FileDropEffect(e.Data, e.AllowedEffects);
        TraceDrag($"over allowed={e.AllowedEffects} accepted={e.Effects} shell={e.Data.GetDataPresent(Organizer.Windows.ShellDropReader.Format)} files={e.Data.GetDataPresent(DataFormats.FileDrop)} internal={e.Data.GetDataPresent(SurfaceWindow.ItemFormat)}");
        if (e.Effects == DragDropEffects.None)
        {
            UpdateDragTabHover(e.Data, e.Effects, null);
            Surface.Workspace.Status = "此项目不支持放入分区";
            e.Handled = true; return;
        }
        if (e.Data.GetDataPresent(SurfaceWindow.TabFormat))
        {
            var point = e.GetPosition(this); var title = !Panel.Locked && WorkspaceViewModel.IsTitleMergeArea(Panel.Width, new(point.X, point.Y));
            e.Effects = title ? DragDropEffects.Move : DragDropEffects.None;
            Surface.Workspace.PreviewMerge(title ? Panel.Id : null); HideInsertion();
        }
        else
        {
            UpdateDragTabHover(e.Data, e.Effects, FindTab(e.OriginalSource as DependencyObject)?.Id);
            PreviewFileInsertion(e.Data, e.GetPosition(this));
        }
        if (e.Data.GetDataPresent(SurfaceWindow.TabFormat)) UpdateDragTabHover(e.Data, e.Effects, null);
        WatchDragFeedback();
        Surface.Workspace.Status = e.Data.GetDataPresent(SurfaceWindow.TabFormat) ? "合并分类标签" : e.Data.GetDataPresent(SurfaceWindow.ItemFormat) ? "加入分类 · 文件位置不变" : "创建桌面快捷方式 · 源文件不动";
        e.Handled = true;
    }
    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var accepted = FileDropEffect(e.Data, e.AllowedEffects);
        TraceDrag($"drop allowed={e.AllowedEffects} accepted={accepted}");
        e.Effects = DragDropEffects.None;
        var committed = false;
        var target = FindTab(e.OriginalSource as DependencyObject)?.Id;
        BeginDragTabDrop();
        Surface.Workspace.EndDragFeedback();
        try
        {
            if (accepted == DragDropEffects.None) return;
            if (accepted == DragDropEffects.Move && !e.Data.GetDataPresent(SurfaceWindow.TabFormat))
            {
                var targetTab = FindTab(e.OriginalSource as DependencyObject);
                var grouped = DropSystemShellItems(e.Data, e.GetPosition(this), targetTab?.Id);
                committed = grouped.Grouped;
                e.Effects = grouped.Effect;
                if (!grouped.Grouped)
                    Surface.Workspace.Status = "此项目无法作为系统图标加入分区";
                return; // Do not authorize source-side deletion, even after successful grouping.
            }
            if (e.Data.GetData(SurfaceWindow.TabFormat) is string value && Guid.TryParse(value, out var id))
            {
                var tab = FindTab(e.OriginalSource as DependencyObject);
                e.Effects = DropCollection(id, e.GetPosition(this), tab is null ? null : Panel.Model.CollectionIds.IndexOf(tab.Id)) ? DragDropEffects.Move : DragDropEffects.None;
            }
            else if (e.Data.GetData(SurfaceWindow.ItemFormat) is string[] ids)
            {
                var tab = FindTab(e.OriginalSource as DependencyObject);
                DropItems(ids, e.GetPosition(this), tab?.Id); e.Effects = accepted;
                committed = ids.Length > 0;
            }
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                var tab = FindTab(e.OriginalSource as DependencyObject);
                // WPF returns the drop result to Explorer when this async event
                // first yields. Link/Copy never authorizes source deletion; set
                // it before the identity check or shortcut creation goes async.
                e.Effects = accepted;
                await DropFilesAsync(files, e.GetPosition(this), tab?.Id);
                committed = files.Length > 0;
            }
            else if (e.Data.GetData(Organizer.Windows.ShellDropReader.Format) is Stream stream)
            {
                var shellIds = Organizer.Windows.ShellDropReader.ReadIds(stream).Where(id => Surface.Workspace.FindItem(id) is not null).ToArray();
                TraceDrag($"shell-drop known={shellIds.Length} spotlight={shellIds.Any(id => id.Contains("2CC5CA98-6485-489A-920E-B3E88A6CCCE3", StringComparison.OrdinalIgnoreCase))}");
                if (shellIds.Length > 0)
                {
                    var tab = FindTab(e.OriginalSource as DependencyObject);
                    DropItems(shellIds, e.GetPosition(this), tab?.Id); e.Effects = accepted;
                    committed = true;
                }
                else e.Effects = DragDropEffects.None;
            }
        }
        catch (Exception error) { Surface.Workspace.Report(error); }
        finally { EndDragTabHover(committed, target); Surface.Workspace.EndDragFeedback(); TraceDrag($"drop-complete effect={e.Effects}"); }
    }
    private static T? AncestorData<T>(DependencyObject? node) where T : class
    {
        while (node is not null) { if (node is FrameworkElement { DataContext: T value }) return value; node = System.Windows.Media.VisualTreeHelper.GetParent(node); }
        return null;
    }
    private static TabViewModel? FindTab(DependencyObject? node) => AncestorData<TabViewModel>(node);
    private static ItemViewModel? FindItem(DependencyObject? node) => AncestorData<ItemViewModel>(node);
}
