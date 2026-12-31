using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Organizer.App.ViewModels;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App.Views;

public partial class SurfaceWindow : ItemWindow, System.ComponentModel.INotifyPropertyChanged
{
    public const string ItemFormat = "DesktopOrganizer.Items.v1";
    public const string TabFormat = "DesktopOrganizer.Tab.v1";
    private Point? _selectionStart;
    private HashSet<string> _initialSelection = [];
    public bool HasRendered { get; private set; }
    public override WorkspaceViewModel Workspace { get; }
    public override string ScreenId { get; }
    public bool Preview { get; }
    public override double SurfaceWidth { get; }
    public override double SurfaceHeight { get; }
    public double FreeTileWidth { get; private set; }
    public double FreeTileHeight { get; private set; }
    public double FreeIconSize { get; private set; } = 32;
    public Visibility IconLayerVisibility { get; private set; } = Visibility.Visible;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    internal void ApplyViewOptions(DesktopViewOptions options, double scale)
    {
        FreeIconSize = Math.Clamp(options.IconSize / scale, 16, 256);
        FreeTileWidth = Math.Max(FreeIconSize + 20, options.Spacing.X / scale);
        FreeTileHeight = Math.Max(FreeIconSize + 42, options.Spacing.Y / scale);
        IconLayerVisibility = options.ShowIcons ? Visibility.Visible : Visibility.Hidden;
        foreach (var property in new[] { nameof(FreeIconSize), nameof(FreeTileWidth), nameof(FreeTileHeight), nameof(IconLayerVisibility) })
            PropertyChanged?.Invoke(this, new(property));
        if (!options.ShowIcons) Workspace.ClearSelection();
    }
    public override PanelViewModel? ActivePanel { get; set; }
    public ObservableCollection<ItemViewModel> FreeItems { get; } = [];
    public ObservableCollection<PanelViewModel> VisiblePanels { get; } = [];
    public override ItemInteraction Actions { get; }
    protected override void OnBackdropChanged()
    {
        if (Preview && Backdrop is not null) PreviewBackdrop.Background = Backdrop.BrushFor(new(0, 0, SurfaceWidth, SurfaceHeight));
    }
    public event Action? SettingsRequested;
    public event Action? RestoreRequested;
    public event Action? SystemMenuInvoked;
    public SurfaceWindow(WorkspaceViewModel workspace, PhysicalDisplay display, bool preview)
    {
        Workspace = workspace; ScreenId = display.Id; Preview = preview;
        SurfaceWidth = display.Logical.WorkArea.Width; SurfaceHeight = display.Logical.WorkArea.Height;
        var spacing = DisplayService.IconSpacing(display.Scale); FreeTileWidth = Math.Max(60, spacing.X); FreeTileHeight = Math.Max(78, spacing.Y);
        Actions = new(this); InitializeComponent(); DataContext = this;
        var initialScale = workspace.Displays.FirstOrDefault()?.Scale ?? display.Scale;
        if (initialScale <= 0) initialScale = 1;
        Width = SurfaceWidth; Height = SurfaceHeight; Left = display.WorkingArea.X / initialScale; Top = display.WorkingArea.Y / initialScale;
        if (preview)
        {
            ShowInTaskbar = true; ShowActivated = true; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            PreviewBackdrop.Visibility = PreviewHeader.Visibility = PreviewToolbar.Visibility = Visibility.Visible;
            SurfaceCanvas.Margin = new(0, 60, 0, 0); Height += 60;
        }
        workspace.LayoutChanged += SyncItems; SyncItems();
        ContentRendered += (_, _) => HasRendered = true;
    }
    public void SyncItems()
    {
        Sync(FreeItems, Workspace.Items.Where(i => !i.Missing && Workspace.Service.OwnerOf(i.Id) is null && i.State.MonitorId == ScreenId));
        Sync(VisiblePanels, Workspace.Panels.Where(p => p.Model.MonitorId == ScreenId));
    }
    private static void Sync<T>(ObservableCollection<T> target, IEnumerable<T> values)
    {
        var desired = values.ToArray();
        foreach (var old in target.Where(x => !desired.Contains(x)).ToArray()) target.Remove(old);
        foreach (var value in desired) if (!target.Contains(value)) target.Add(value);
    }
    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(TabFormat) ? DragDropEffects.Move : e.Data.GetDataPresent(ItemFormat) || e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        Workspace.Status = e.Data.GetDataPresent(TabFormat) ? "拆出为独立分区" : e.Data.GetDataPresent(ItemFormat) ? "放回桌面 · 文件位置不变" : "创建桌面快捷方式";
        e.Handled = true;
    }
    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true; var point = e.GetPosition(SurfaceCanvas);
        try
        {
            if (e.Data.GetData(TabFormat) is string value && Guid.TryParse(value, out var tab))
            {
                var source = Workspace.Service.State.Panels.Single(p => p.CollectionIds.Contains(tab));
                if (source.Locked) return;
                Workspace.Service.DetachCollection(tab, ScreenId, WorkspaceService.Clamp(new(point.X, point.Y, 420, 440), SurfaceWidth, SurfaceHeight));
                Workspace.RebuildPanels(); Workspace.Changed(); e.Effects = DragDropEffects.Move;
            }
            else if (e.Data.GetData(ItemFormat) is string[] ids)
            { Workspace.Assign(ids, null, ScreenId, new(point.X - 32, point.Y - 20)); e.Effects = DragDropEffects.Link; }
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            { await Workspace.ImportAsync(paths, null, ScreenId, new(point.X, point.Y)); e.Effects = DragDropEffects.Link; }
        }
        catch (Exception error) { Workspace.Report(error); }
    }
    private void OnNewPanel(object sender, RoutedEventArgs e) => CreatePanel(new(160, 100));
    private void CreatePanel(Point point)
    {
        Workspace.CreateDefaultPanel(ScreenId, new(point.X, point.Y));
    }
    private void OnSettings(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void OnRestore(object sender, RoutedEventArgs e) => RestoreRequested?.Invoke();
    private void OnClosePreview(object sender, RoutedEventArgs e) => RestoreRequested?.Invoke();
    private void OnHeaderDown(object sender, MouseButtonEventArgs e) { if (Preview && e.LeftButton == MouseButtonState.Pressed) DragMove(); }
    private async void OnBackgroundMenu(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled) return;
        if (FindPanel(e.OriginalSource as DependencyObject) is { } panelControl) { PanelMenu.Open((PanelViewModel)panelControl.DataContext, Workspace, panelControl); e.Handled = true; return; }
        var point = e.GetPosition(SurfaceCanvas); e.Handled = true;
        if (Preview) { BuildDesktopMenu(point).IsOpen = true; return; }
        try
        {
            var screen = SurfaceCanvas.PointToScreen(point);
            var command = Workspace.Shell.ShowDesktopContextMenu(Handle, (int)screen.X, (int)screen.Y, Workspace.Service.State.RunAtStartup);
            ApplyDesktopCommand(command, point);
            if (command == DesktopMenuCommand.SystemCommand)
            {
                await Workspace.RefreshAsync(adoptNativeLayout: true);
                SystemMenuInvoked?.Invoke();
            }
        }
        catch (Exception error) { Workspace.Report(error); }
    }
    internal void ApplyDesktopCommand(DesktopMenuCommand command, Point point)
    {
        switch (command)
        {
            case DesktopMenuCommand.NewPanel: CreatePanel(point); break;
            case DesktopMenuCommand.ToggleStartup: ((App)Application.Current).SetStartup(!Workspace.Service.State.RunAtStartup); break;
            case DesktopMenuCommand.Exit: ((App)Application.Current).Quit(); break;
        }
    }
    internal System.Windows.Controls.ContextMenu BuildDesktopMenu(Point point)
    {
        var menu = new System.Windows.Controls.ContextMenu();
        Add(menu, "新建分区", () => CreatePanel(point)); Add(menu, "刷新桌面", () => _ = Workspace.RefreshAsync());
        var startup = new System.Windows.Controls.MenuItem { Header = "开机启动", IsCheckable = true, IsChecked = Workspace.Service.State.RunAtStartup };
        startup.Click += (_, _) => ((App)Application.Current).SetStartup(startup.IsChecked); menu.Items.Add(startup);
        Add(menu, "退出桌面整理（恢复系统图标）", () => ((App)Application.Current).Quit());
        return menu;
    }
    internal static void Add(System.Windows.Controls.ContextMenu menu, string title, Action action)
        => menu.Items.Add(MenuIcons.CreateItem(title, action));
    private void OnBackgroundDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || FindPanel(e.OriginalSource as DependencyObject) is not null) return;
        ActivePanel = null; _selectionStart = e.GetPosition(SurfaceCanvas);
        _initialSelection = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? Workspace.Selected().Select(i => i.Id).ToHashSet() : [];
        if (_initialSelection.Count == 0) Workspace.ClearSelection();
        SelectionBox.Width = SelectionBox.Height = 0; SelectionBox.Visibility = Visibility.Visible;
        System.Windows.Controls.Canvas.SetLeft(SelectionBox, _selectionStart.Value.X); System.Windows.Controls.Canvas.SetTop(SelectionBox, _selectionStart.Value.Y);
        Mouse.Capture(SurfaceCanvas); e.Handled = true;
    }
    private void OnBackgroundMove(object sender, MouseEventArgs e)
    {
        if (_selectionStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var current = e.GetPosition(SurfaceCanvas); var rect = new Rect(start, current);
        System.Windows.Controls.Canvas.SetLeft(SelectionBox, rect.X); System.Windows.Controls.Canvas.SetTop(SelectionBox, rect.Y); SelectionBox.Width = rect.Width; SelectionBox.Height = rect.Height;
        foreach (var item in FreeItems) item.IsSelected = _initialSelection.Contains(item.Id) || rect.IntersectsWith(new(item.X, item.Y, FreeTileWidth, FreeTileHeight));
    }
    private void OnBackgroundUp(object sender, MouseButtonEventArgs e) { _selectionStart = null; SelectionBox.Visibility = Visibility.Collapsed; if (Mouse.Captured == SurfaceCanvas) Mouse.Capture(null); }
    private async void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && FindPanel(Mouse.Captured as DependencyObject) is PanelControl { IsTabReordering: true } titleControl)
        { titleControl.EndTabReorder(false); Mouse.Capture(null); e.Handled = true; return; }
        if (e.Key == Key.Escape && FindPanel(Mouse.Captured as DependencyObject) is PanelControl { IsMarqueeActive: true } control)
        { control.EndMarquee(false); e.Handled = true; return; }
        if (e.Key == Key.F2 && e.OriginalSource is FrameworkElement { DataContext: TabViewModel }) return;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase || (e.Key == Key.Escape && ActivePanel is { IsSearchOpen: true })) return;
        if (ActivePanel is { IsSmartPreviewActive: true })
        {
            if (e.Key == Key.Escape)
            {
                Workspace.CancelSmartPartitionPreview();
                e.Handled = true;
            }
            else if (e.Key is Key.Enter or Key.F2 or Key.Delete
                || (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key is Key.A or Key.C or Key.V))
            {
                e.Handled = true;
            }
            return;
        }
        try
        {
            var selected = Workspace.Selected();
            if (e.Key == Key.Escape) { Workspace.ClearSelection(); e.Handled = true; }
            else if (e.Key == Key.F5) { await Workspace.RefreshAsync(); e.Handled = true; }
            else if (e.Key == Key.Enter && selected.Length == 1) { Actions.Open(selected[0]); e.Handled = true; }
            else if (e.Key == Key.F2 && selected.Length == 1) { await Actions.RenameAsync(selected[0]); e.Handled = true; }
            else if (e.Key == Key.Delete) { await Actions.DeleteAsync(selected); e.Handled = true; }
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                if (e.Key == Key.A)
                {
                    Workspace.ClearSelection();
                    var ids = ActivePanel?.Rows.SelectMany(row => row.Items).Select(item => item.Id).ToHashSet();
                    foreach (var item in Workspace.Items) if (ids?.Contains(item.Id) ?? FreeItems.Contains(item)) item.IsSelected = true;
                    e.Handled = true;
                }
                else if (e.Key == Key.C) { Actions.CopyToClipboard(selected); e.Handled = true; }
                else if (e.Key == Key.V && Clipboard.ContainsFileDropList())
                { await Workspace.ImportAsync(Clipboard.GetFileDropList().Cast<string>(), ActivePanel?.Model.ActiveCollectionId, ScreenId, new(16, 16)); e.Handled = true; }
            }
        }
        catch (Exception error) { Workspace.Report(error); }
    }
    public override nint Handle => new WindowInteropHelper(this).Handle;
    private static PanelControl? FindPanel(DependencyObject? node)
    { while (node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D) { if (node is PanelControl panel) return panel; node = System.Windows.Media.VisualTreeHelper.GetParent(node); } return null; }
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e) { Workspace.LayoutChanged -= SyncItems; }
}
