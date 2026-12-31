using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

public partial class PanelControl : UserControl
{
    // During native sizing the transparent WPF root retains its entry size.
    // The live surface clips to the current client bounds instead.
    internal bool UsesLiveSize { get; set; }
    protected override System.Windows.Media.Geometry? GetLayoutClip(Size layoutSlotSize) =>
        UsesLiveSize ? null : base.GetLayoutClip(layoutSlotSize);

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
        InboxBar.Opacity = SmartPreviewBar.Opacity = ItemBody.Opacity = SmartPreviewBody.Opacity = ItemFooter.Opacity = presented ? 1 : 0;
        InboxBar.IsHitTestVisible = SmartPreviewBar.IsHitTestVisible = ItemBody.IsHitTestVisible = SmartPreviewBody.IsHitTestVisible = presented;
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
        if (Panel.IsSmartPreviewActive) return;
        if (Panel.IsSearchOpen) { CloseSearch(); return; }
        if (IsEditingTitle && !FinishRename(true)) return;
        if (Panel.IsCollapsed) Panel.ToggleCollapsed(Surface.SurfaceWidth, Surface.SurfaceHeight);
        Panel.OpenSearch(); UpdateLayout(); SearchEditor.Focus(); SearchEditor.SelectAll();
    }
    private void OnCloseSearch(object sender, RoutedEventArgs e) => CloseSearch();
    private void CloseSearch() { Panel.CloseSearch(); SearchButton.Focus(); }
    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Panel.IsSmartPreviewActive && !IsEditingTitle)
        {
            Surface.Workspace.CancelSmartPartitionPreview();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && Panel.IsSearchOpen && !IsEditingTitle) { CloseSearch(); e.Handled = true; return; }
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && !IsEditingTitle && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase && Surface.Workspace.CanUndoAutoOrganize)
        {
            Surface.Workspace.UndoLastAutoOrganize();
            e.Handled = true;
        }
    }
    private void OnSmartPartition(object sender, RoutedEventArgs e)
        => Surface.Workspace.OpenSmartPartitionPreview(Panel.Model.MonitorId, new(Panel.X + 32, Panel.Y + 32));
    private void OnConfirmSmartPreview(object sender, RoutedEventArgs e) => Surface.Workspace.ConfirmSmartPartitionPreview();
    private void OnCancelSmartPreview(object sender, RoutedEventArgs e) => Surface.Workspace.CancelSmartPartitionPreview();
    private void OnPreviewRowDestClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: SmartPreviewRowViewModel row } anchor)
            BuildPreviewTargetPicker(row, anchor).IsOpen = true;
    }
    internal ContextMenu BuildPreviewTargetPicker(SmartPreviewRowViewModel row, FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor };
        var preview = Surface.Workspace.SmartPartitionPreview;
        var targets = Surface.Workspace.TargetCollections;
        if (preview is null) return menu;

        if (targets.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "请先新建一个正式分区", IsEnabled = false });
        }
        else
        {
            foreach (var (collectionId, displayName, _) in targets)
            {
                var isRecommended = row.InitialSuggestion?.CollectionId == collectionId;
                var isSelected = row.DestinationKind == SmartPreviewDestinationKind.Collection && row.TargetCollectionId == collectionId;
                var header = isRecommended ? $"★ {displayName}（推荐）" : displayName;
                menu.Items.Add(MenuIcons.CreateToggle(header, isSelected,
                    () => preview.SetRowDestination(row, SmartPreviewDestinationKind.Collection, collectionId)));
            }
        }
        menu.Items.Add(new Separator());
        if (!row.IsSystemOrUserProfile)
        {
            menu.Items.Add(MenuIcons.CreateToggle("留在「待整理」", row.DestinationKind == SmartPreviewDestinationKind.Inbox,
                () => preview.SetRowDestination(row, SmartPreviewDestinationKind.Inbox, null)));
        }
        menu.Items.Add(MenuIcons.CreateToggle("保持原位（本次不移动）", row.DestinationKind == SmartPreviewDestinationKind.Skip,
            () => preview.SetRowDestination(row, SmartPreviewDestinationKind.Skip, null)));
        return menu;
    }
    private void OnSweepDesktop(object sender, RoutedEventArgs e) => Surface.Workspace.SweepDesktopToInbox(manual: true);
    private void OnAcceptAllSuggestions(object sender, RoutedEventArgs e) => Surface.Workspace.AcceptAllInboxSuggestions();
    private void OnUndoAutoOrganize(object sender, RoutedEventArgs e) => Surface.Workspace.UndoLastAutoOrganize();
    private void OnScheduleMenu(object sender, RoutedEventArgs e)
    {
        var workspace = Surface.Workspace;
        var settings = workspace.AutoOrganize;
        var menu = new ContextMenu { PlacementTarget = (FrameworkElement)sender };
        void AddToggle(string header, bool isChecked, Action action)
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = isChecked };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        AddToggle("开启定时自动收拢", settings.Enabled, () => workspace.UpdateAutoOrganizeSchedule(enabled: !settings.Enabled));
        AddToggle("定时收拢时直分高把握项", settings.SmartAssignOnSweep, () => workspace.UpdateAutoOrganizeSchedule(smartAssignOnSweep: !settings.SmartAssignOnSweep));
        menu.Items.Add(new Separator());
        AddToggle("每 6 小时收拢一次", settings.Enabled && settings.IntervalHours == 6, () => workspace.UpdateAutoOrganizeSchedule(enabled: true, intervalHours: 6));
        AddToggle("每天收拢一次（推荐）", settings.Enabled && settings.IntervalHours == 24, () => workspace.UpdateAutoOrganizeSchedule(enabled: true, intervalHours: 24));
        AddToggle("每 3 天收拢一次", settings.Enabled && settings.IntervalHours == 72, () => workspace.UpdateAutoOrganizeSchedule(enabled: true, intervalHours: 72));
        AddToggle("仅手动收拢", !settings.Enabled || settings.IntervalHours == 0 && settings.CountThreshold == 0, () => workspace.UpdateAutoOrganizeSchedule(enabled: false));
        menu.Items.Add(new Separator());
        AddToggle("散落满 8 个自动收拢", settings.CountThreshold > 0, () => workspace.UpdateAutoOrganizeSchedule(countThreshold: settings.CountThreshold > 0 ? 0 : 8));
        var ignoredCount = settings.IgnoredItemIds.Count;
        var clearItem = MenuIcons.CreateItem($"清除“永不收拢”名单 ({ignoredCount})", () => workspace.UpdateAutoOrganizeSchedule(clearIgnored: true), MenuIcons.Clear());
        clearItem.IsEnabled = ignoredCount > 0;
        menu.Items.Add(clearItem);
        menu.Items.Add(new Separator());
        var restoreAllItem = MenuIcons.CreateItem(
            $"将待整理项目全部放回桌面 ({Panel.AvailableItemCount})",
            () => workspace.RestoreAllInboxToDesktop(),
            MenuIcons.RestoreDesktop(),
            toolTip: "不删除文件，把待整理里的项目全部退回原生桌面");
        restoreAllItem.IsEnabled = Panel.AvailableItemCount > 0;
        menu.Items.Add(restoreAllItem);
        menu.IsOpen = true;
    }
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
        menu.Items.Add(MenuIcons.CreateItem("重命名", () => QueueRename(collectionId), MenuIcons.Rename()));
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
        e.Effects = UpdateDropFeedback(e.Data, e.AllowedEffects, e.GetPosition(this), e.OriginalSource as DependencyObject);
        e.Handled = true;
    }
    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        var workspace = Surface.Workspace;
        var committed = false;
        var target = FindTab(e.OriginalSource as DependencyObject)?.Id;
        var point = e.GetPosition(this);
        BeginDragTabDrop();
        workspace.EndDragFeedback();
        try
        {
            // Read the current payload on Drop; hover only caches advertised formats.
            var formats = DropFormats.Read(e.Data);
            var accepted = FileDropEffect(formats, e.AllowedEffects);
            TraceDrag($"drop allowed={e.AllowedEffects} accepted={accepted}");
            if (accepted == DragDropEffects.None) return;
            if (Panel.IsSmartPreviewActive && formats.IsFileDrag && (target is null || target == Panel.Active.Id))
            {
                workspace.Status = "智能划分预览中，请先确认或取消后再拖入文件";
                return;
            }

            if (formats.Tab)
            {
                if (e.Data.GetData(SurfaceWindow.TabFormat) is string value && Guid.TryParse(value, out var id)
                    && DropCollection(id, point, target is { } tab ? Panel.Model.CollectionIds.IndexOf(tab) : null))
                    e.Effects = DragDropEffects.Move;
                return;
            }
            if (accepted == DragDropEffects.Move)
            {
                var grouped = e.Data.GetData(Organizer.Windows.ShellDropReader.Format) is Stream systemStream
                    ? DropSystemShellItems(systemStream, point, target) : (Grouped: false, Effect: DragDropEffects.None);
                committed = grouped.Grouped;
                e.Effects = grouped.Effect;
                if (!grouped.Grouped) workspace.Status = "此项目无法作为系统图标加入分区";
                return;
            }
            if (formats.Internal && e.Data.GetData(SurfaceWindow.ItemFormat) is string[] ids)
            {
                DropItems(ids, point, target);
                e.Effects = accepted;
                committed = ids.Length > 0;
            }
            else if (formats.Files && e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                // WPF returns the result on the first async yield. Link/Copy
                // can be acknowledged immediately without authorizing removal.
                e.Effects = accepted;
                await DropFilesAsync(files, point, target);
                committed = files.Length > 0;
            }
            else if (formats.Shell && e.Data.GetData(Organizer.Windows.ShellDropReader.Format) is Stream stream)
            {
                var shellIds = Organizer.Windows.ShellDropReader.ReadIds(stream).Where(id => workspace.FindItem(id) is not null).ToArray();
                if (App.TraceInteractions) TraceDrag($"shell-drop known={shellIds.Length} spotlight={shellIds.Any(id => id.Contains("2CC5CA98-6485-489A-920E-B3E88A6CCCE3", StringComparison.OrdinalIgnoreCase))}");
                if (shellIds.Length > 0)
                {
                    DropItems(shellIds, point, target);
                    e.Effects = accepted;
                    committed = true;
                }
            }
        }
        catch (Exception error) { workspace.Report(error); }
        finally { EndDragTabHover(committed, target); workspace.EndDragFeedback(); TraceDrag($"drop-complete effect={e.Effects}"); }
    }
    private static T? AncestorData<T>(DependencyObject? node) where T : class
    {
        while (node is not null) { if (node is FrameworkElement { DataContext: T value }) return value; node = System.Windows.Media.VisualTreeHelper.GetParent(node); }
        return null;
    }
    private static TabViewModel? FindTab(DependencyObject? node) => AncestorData<TabViewModel>(node);
    private static ItemViewModel? FindItem(DependencyObject? node) => AncestorData<ItemViewModel>(node);
}
