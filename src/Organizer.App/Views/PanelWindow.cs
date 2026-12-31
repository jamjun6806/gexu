using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using Organizer.App.ViewModels;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App.Views;

/// <summary>One partition-sized window. Never contains or redraws scattered desktop items.</summary>
public sealed partial class PanelWindow : ItemWindow
{
    public PanelViewModel Panel { get; }
    private PhysicalDisplay _display;
    private bool _closing;
    private bool _moving;
    private bool _publishingNativeGeometry;
    private bool _syncingBounds;
    private bool _moveCancelled;
    private double _moveInitialScale = 1;
    private RectD? _moveOrigin;
    private RectD? _moveLogicalOrigin;
    private string? _moveOriginalMonitorId;
    private string? _moveOriginalPreferredMonitorId;
    private RectD? _moveOriginalPreferredBounds;
    private System.Drawing.Rectangle _moveInitialPhysical;
    private PointD? _cursorOrigin;
    private readonly Func<PanelViewModel, PhysicalDisplay, PanelWindow>? _createPanel;
    private readonly string? _resizeTracePath;
    private PanelResizeTrace? _resizeTrace;
    public override WorkspaceViewModel Workspace { get; }
    public override string ScreenId => _display.Id;
    public override double SurfaceWidth => _display.Logical.WorkArea.Width;
    public override double SurfaceHeight => _display.Logical.WorkArea.Height;
    public override PanelViewModel? ActivePanel { get; set; }
    public override ItemInteraction Actions { get; }
    public override nint Handle => new WindowInteropHelper(this).Handle;
    internal override bool UsesNativeDesktop => true;
    internal bool HasRendered { get; private set; }
    internal bool HasSolidBackground => ((PanelControl)Content).HasSolidBackground;
    internal bool ItemsPresented { get; private set; } = true;
    internal void SetItemsPresented(bool presented) { ItemsPresented = presented; ((PanelControl)Content).SetItemsPresented(presented); }
    internal void CancelInteraction() { if (IsLayoutInteracting) WindowPlacement.CancelInteraction(Handle); }
    internal event Action<string[], PointD>? UngroupDropped;
    internal event Action? MoveStarted;
    internal event Action? ExitRequested;
    internal event Action? DisplayDpiChanged;
    public PanelWindow(WorkspaceViewModel workspace, PanelViewModel panel, PhysicalDisplay display,
        Func<PanelViewModel, PhysicalDisplay, PanelWindow>? createPanel = null, string? resizeTracePath = null)
    {
        _createPanel = createPanel; _resizeTracePath = resizeTracePath;
        Workspace = workspace; Panel = panel; ActivePanel = panel; _display = display;
        AllowsTransparency = true; WindowStyle = WindowStyle.None;
        Background = System.Windows.Media.Brushes.Transparent;
        SourceInitialized += (_, _) =>
        {
            var source = HwndSource.FromHwnd(Handle); source.AddHook(WindowMessage);
            // Per-pixel presentation is selected before HWND creation and remains
            // unchanged throughout its lifetime. WPF owns the layered surface.
            source.CompositionTarget.RenderMode = RenderMode.Default;
            source.CompositionTarget.BackgroundColor = System.Windows.Media.Colors.Transparent;
            WindowFrame.Refresh(Handle);
        };
        ShowInTaskbar = false; ShowActivated = false;
        UpdateResizeFrame();
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Ink"]; FontFamily = new("Microsoft YaHei UI"); FontSize = 14;
        Actions = new(this); DataContext = panel;
        var control = new PanelControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        control.UseSolidBackground();
        // The HWND client area owns production layout. Model width bindings would
        // move right-anchored buttons before the native left edge has moved.
        System.Windows.Data.BindingOperations.ClearBinding(control, FrameworkElement.WidthProperty);
        System.Windows.Data.BindingOperations.ClearBinding(control, FrameworkElement.HeightProperty);
        HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch;
        Content = control;
        panel.PropertyChanged += OnPanelChanged; UpdateBounds(display);
        ContentRendered += (_, _) => HasRendered = true;
        PreviewKeyDown += OnKeyDown;
        Deactivated += (_, _) => QueueSelectionClearOnDeactivation();
        MouseRightButtonDown += (_, args) => { PanelMenu.Open(panel, workspace, (FrameworkElement)Content); args.Handled = true; };
        Closing += (_, args) =>
        {
            if (_closing) return;
            args.Cancel = true; ExitRequested?.Invoke();
        };
        Closed += (_, _) => panel.PropertyChanged -= OnPanelChanged;
    }
    internal void QueueSelectionClearOnDeactivation()
    {
        var selected = Workspace.Selected();
        if (selected.Length == 0 || Workspace.IsSelectionInteraction || Workspace.IsLayoutInteracting) return;
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () =>
        {
            if (!IsActive && !Workspace.IsSelectionInteraction && !Workspace.IsLayoutInteracting)
                Workspace.ClearSelection(selected);
        });
    }
    private void OnPanelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(PanelViewModel.CanResize) or nameof(PanelViewModel.IsCollapsed)) UpdateResizeFrame();
        if (args.PropertyName == nameof(PanelViewModel.Bounds) && !_moving && !_nativeSizing && !_publishingNativeGeometry) UpdateBounds(_display);
        if (args.PropertyName == nameof(PanelViewModel.Title)) Title = Panel.Title;
    }
    private nint WindowMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        _resizeTrace?.ObserveMessage(message, wParam, lParam);
        if (message == 0x0046 && _nativeSizing && _liveResize is { IsDisposed: false })
        {
            // Let Windows constrain the change without waiting for the invisible WPF surface.
            handled = true;
            return WindowFrame.ApplySizingConstraints(window, wParam, lParam);
        }
        if (message == 0x0005 && wParam == 0 && _nativeSizing && _liveResize is { IsDisposed: false } live)
        {
            // While the WPF root is transparent, the live presenter owns its
            // content layout. Reconcile WPF's normal client-size state once at
            // handoff, rather than wait for an invisible frame on every move.
            try { live.Present(); handled = true; return 0; }
            catch (Exception error) { live.Dispose(); Workspace.Report(error); }
        }
        if (WindowFrame.HandleMessage(window, message, wParam, lParam, Panel.CanResize, out var frameResult))
        {
            handled = true; return frameResult;
        }
        if (message == 0x0047 && IsLayoutInteracting && !_closing && !_syncingBounds)
        { _liveResize?.PositionApplied(); PublishNativeGeometry(); _resizeTrace?.Capture("WindowPositionApplied"); } // WM_WINDOWPOSCHANGED
        if (HandleSizingMessage(message, wParam, lParam)) { handled = true; return 1; }
        if (_moving && ((message == 0x100 && wParam == 0x1B) || message == 0x1F)) _moveCancelled = true;
        if (message != 0x0216 || !_moving || Panel.Locked) return 0; // WM_MOVING, before native positioning.
        var proposed = Marshal.PtrToStructure<MoveRect>(lParam);
        var pointer = WindowPlacement.Cursor();
        var moveWidth = _moveLogicalOrigin?.Width ?? Panel.Width;
        var moveHeight = _moveLogicalOrigin?.Height ?? Panel.Height;
        var previewDisplay = Workspace.Displays.FirstOrDefault(d => d.Bounds.Contains((proposed.Left + proposed.Right) / 2, (proposed.Top + proposed.Bottom) / 2)) ?? _display;
        var currentHwndScale = WindowPlacement.ScaleForWindow(window, _moveInitialScale);
        if (_moveOrigin is { } origin && _cursorOrigin is { } start && pointer is { } cursor)
        {
            var width = proposed.Right - proposed.Left; var height = proposed.Bottom - proposed.Top;
            var grabScale = Math.Abs(currentHwndScale - _moveInitialScale) < 0.01 && Math.Abs(previewDisplay.Scale - _moveInitialScale) < 0.01
                ? _moveInitialScale : previewDisplay.Scale;
            if (Math.Abs(grabScale - _moveInitialScale) < 0.01)
            {
                var intended = PanelSnapping.Drag(origin, start, cursor);
                proposed.Left = (int)Math.Round(intended.X); proposed.Top = (int)Math.Round(intended.Y);
            }
            else
            {
                var grabOffsetX = (start.X - origin.X) / _moveInitialScale;
                var grabOffsetY = (start.Y - origin.Y) / _moveInitialScale;
                proposed.Left = (int)Math.Round(cursor.X - grabOffsetX * grabScale);
                proposed.Top = (int)Math.Round(cursor.Y - grabOffsetY * grabScale);
            }
            proposed.Right = proposed.Left + width; proposed.Bottom = proposed.Top + height;
            previewDisplay = Workspace.Displays.FirstOrDefault(d => d.Bounds.Contains((proposed.Left + proposed.Right) / 2, (proposed.Top + proposed.Bottom) / 2)) ?? previewDisplay;
        }
        var scale = previewDisplay.Scale;
        var logical = new RectD((proposed.Left - previewDisplay.WorkingArea.X) / scale, (proposed.Top - previewDisplay.WorkingArea.Y) / scale,
            moveWidth, moveHeight);
        var snapped = PreviewMove(logical, previewDisplay, pointer);
        var x = previewDisplay.WorkingArea.X + (int)Math.Round(snapped.X * scale); var y = previewDisplay.WorkingArea.Y + (int)Math.Round(snapped.Y * scale);
        proposed.Right += x - proposed.Left; proposed.Bottom += y - proposed.Top; proposed.Left = x; proposed.Top = y;
        Marshal.StructureToPtr(proposed, lParam, false); handled = true; return 1;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MoveRect { internal int Left, Top, Right, Bottom; }
    private void PublishNativeGeometry()
    {
        if (_publishingNativeGeometry) return;
        var actual = WindowPlacement.Read(Handle);
        var display = Workspace.Displays.FirstOrDefault(d => d.Bounds.Contains(actual.Left + actual.Width / 2, actual.Top + actual.Height / 2)) ?? _display;
        _publishingNativeGeometry = true;
        try
        {
            _display = display;
            var preserveSize = _moving && !_nativeSizing;
            var scale = _nativeSizing ? WindowPlacement.ScaleForWindow(Handle, display.Scale) : display.Scale;
            var width = preserveSize ? (_moveLogicalOrigin?.Width ?? Panel.Bounds.Width) : actual.Width / scale;
            var height = preserveSize ? (_moveLogicalOrigin?.Height ?? Panel.Bounds.Height) : (Panel.IsCollapsed ? Panel.Bounds.Height : actual.Height / scale);
            Panel.CommitGeometry(display.Id, new((actual.X - display.WorkingArea.X) / display.Scale,
                (actual.Y - display.WorkingArea.Y) / display.Scale, width, height), SurfaceWidth, SurfaceHeight, preservePreferred: preserveSize);
        }
        finally { _publishingNativeGeometry = false; }
    }
    internal RectD PreviewMove(RectD logical, PhysicalDisplay display, PointD? pointer)
    {
        var target = pointer is null ? null : Workspace.FindMergeTarget(Panel.Id, pointer);
        Workspace.PreviewMerge(target?.Id);
        // Once inside a merge target, follow the pointer instead of competing
        // with that target's edge magnets. Desktop-edge snapping still applies.
        return PanelSnapping.Move(logical, display.Logical.WorkArea.Width, display.Logical.WorkArea.Height,
            target is not null ? [] : Workspace.Panels.Where(p => p.Id != Panel.Id && p.Model.MonitorId == display.Id).Select(p => p.VisibleBounds));
    }
    internal void UpdateBounds(PhysicalDisplay display)
    {
        var previousDisplay = _display;
        _display = display; Title = Panel.Title;
        if (previousDisplay.Id != display.Id || previousDisplay.Logical.WorkArea != display.Logical.WorkArea)
            UpdateResizeFrame();
        if (_moving || _nativeSizing) return;
        if (Handle != 0)
        {
            SyncNativeAndLogicalBounds();
        }
        else
        {
            // WPF SetupInitialState converts Left/Top via the primary monitor's DPI at (0,0).
            var initialScale = Workspace.Displays.FirstOrDefault()?.Scale ?? display.Scale;
            if (initialScale <= 0) initialScale = 1;
            var target = PhysicalBounds;
            Left = target.X / initialScale; Top = target.Y / initialScale;
            Width = Panel.Width; Height = Panel.Height;
        }
    }
    private void SyncNativeAndLogicalBounds(bool forceClientSync = false)
    {
        if (_syncingBounds || _closing || _moving || _nativeSizing || Handle == 0) return;
        _syncingBounds = true;
        try
        {
            var target = PhysicalBounds;
            WindowPlacement.Apply(Handle, target);
            if (Math.Abs(Width - Panel.Width) > 0.01) Width = Panel.Width;
            if (Math.Abs(Height - Panel.Height) > 0.01) Height = Panel.Height;
            if (WindowPlacement.Read(Handle) != target) WindowPlacement.Apply(Handle, target);
            if (forceClientSync || (HasRendered && (Math.Abs(ActualWidth - Panel.Width) > 0.5 || Math.Abs(ActualHeight - Panel.Height) > 0.5)))
            {
                UpdateLayout();
                WindowPlacement.SynchronizeClientSize(Handle);
            }
        }
        finally { _syncingBounds = false; }
    }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_closing || _moving || _nativeSizing || Handle == 0) return;
        if (Math.Abs(newDpi.DpiScaleX - _display.Scale) < 0.01)
        {
            SyncNativeAndLogicalBounds(forceClientSync: true);
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (!_closing && !_moving && !_nativeSizing && Handle != 0)
                    SyncNativeAndLogicalBounds(forceClientSync: true);
            });
        }
        else
        {
            DisplayDpiChanged?.Invoke();
        }
    }
    internal override bool TryMovePanel(PanelViewModel panel)
    {
        if (panel != Panel) return false;
        if (!Panel.Locked && Mouse.LeftButton == MouseButtonState.Pressed) RunNativeMove();
        return true;
    }
    private bool RunNativeMove() => RunMoveGesture(() =>
    {
        DragMove();
        // Esc/capture cancellation can return from the native loop before the
        // physical button is released, even if it consumed the key message.
        if (Mouse.LeftButton == MouseButtonState.Pressed) _moveCancelled = true;
    }, true);
    internal bool RunMoveGesture(Action move, bool allowMerge = false)
    {
        if (Panel.Locked || IsLayoutInteracting) return false;
        _moving = true; Workspace.BeginLayoutInteraction(); SetLayoutInteraction(true);
        _moveCancelled = false;
        _moveInitialScale = WindowPlacement.ScaleForWindow(Handle, _display.Scale);
        _moveLogicalOrigin = Panel.Bounds;
        _moveOriginalMonitorId = Panel.Model.MonitorId;
        _moveOriginalPreferredMonitorId = Panel.Model.PreferredMonitorId;
        _moveOriginalPreferredBounds = Panel.Model.PreferredBounds;
        var initial = WindowPlacement.Read(Handle);
        _moveInitialPhysical = initial;
        _moveOrigin = new(initial.X, initial.Y, initial.Width, initial.Height); _cursorOrigin = WindowPlacement.Cursor();
        try { MoveStarted?.Invoke(); move(); }
        finally
        {
            try
            {
                if (!_closing)
                {
                    var cancelled = _moveCancelled || Keyboard.IsKeyDown(Key.Escape);
                    var bounds = WindowPlacement.Read(Handle);
                    var center = new System.Drawing.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                    var display = Workspace.Displays.FirstOrDefault(d => d.Bounds.Contains(center)) ?? _display;
                    var moved = bounds.Location != _moveInitialPhysical.Location || !string.Equals(display.Id, _moveOriginalMonitorId, StringComparison.OrdinalIgnoreCase);
                    if (cancelled && _moveLogicalOrigin is { } restoredBounds && _moveOriginalMonitorId is { } restoredMonitor)
                    {
                        var restoredDisplay = Workspace.ResolveDisplay(restoredMonitor);
                        var changed = Panel.Model.Bounds != restoredBounds || !string.Equals(Panel.Model.MonitorId, restoredMonitor, StringComparison.OrdinalIgnoreCase);
                        _display = restoredDisplay;
                        Panel.Model.MonitorId = restoredMonitor;
                        Panel.Model.Bounds = restoredBounds;
                        Panel.Model.PreferredMonitorId = _moveOriginalPreferredMonitorId;
                        Panel.Model.PreferredBounds = _moveOriginalPreferredBounds;
                        _moving = false;
                        if (changed) Workspace.RebuildPanels();
                        UpdateBounds(restoredDisplay);
                    }
                    else
                    {
                        _display = display;
                        var merged = allowMerge && !cancelled && WindowPlacement.Cursor() is { } point && MergeTitleAt(point);
                        if (!merged && moved && _moveLogicalOrigin is { } originBounds)
                            Panel.CommitGeometry(display.Id, new((bounds.X - display.WorkingArea.X) / display.Scale,
                                (bounds.Y - display.WorkingArea.Y) / display.Scale, originBounds.Width, originBounds.Height),
                                SurfaceWidth, SurfaceHeight);
                        _moving = false; if (!merged) UpdateBounds(display);
                    }
                }
            }
            finally
            {
                _moving = false; _moveOrigin = null; _moveLogicalOrigin = null; _moveOriginalMonitorId = null;
                _moveOriginalPreferredMonitorId = null; _moveOriginalPreferredBounds = null; _cursorOrigin = null;
                Workspace.EndDragFeedback();
                Workspace.EndLayoutInteraction(); SetLayoutInteraction(false);
            }
        }
        return !_closing && !_moveCancelled && !Keyboard.IsKeyDown(Key.Escape);
    }
    internal override void BeginPanelResize()
    {
        if (IsLayoutInteracting || Panel.Locked) return;
        Workspace.BeginLayoutInteraction(); SetLayoutInteraction(true, resizing: true);
    }
    internal override void EndPanelResize()
    {
        if (!IsLayoutInteracting || _moving) return;
        Workspace.EndLayoutInteraction(); SetLayoutInteraction(false);
    }
    internal System.Drawing.Rectangle PhysicalBounds => new(
        _display.WorkingArea.X + (int)Math.Round(Panel.X * _display.Scale), _display.WorkingArea.Y + (int)Math.Round(Panel.Y * _display.Scale),
        (int)Math.Round(Panel.Width * _display.Scale), (int)Math.Round(Panel.Height * _display.Scale));
    internal void CloseForSession()
    {
        if (_nativeSizing) EndNativeSizing();
        _liveResize?.Dispose(); _liveResize = null;
        if (IsPanelResizing) EndPanelResize();
        _closing = true; Close();
    }
    internal override void FinishItemDrag(string[] ids, bool cancelled)
    {
        if (cancelled) return;
        try { if (DesktopDropLocation.ReadIfDesktop() is { } point) UngroupDropped?.Invoke(ids, point); }
        catch (Exception error) { Workspace.Report(error); }
    }
    internal override void FinishTabDrag(Guid tab, bool cancelled)
    {
        if (cancelled) return;
        try
        {
            if (DesktopDropLocation.ReadIfDesktop() is not { } point) return;
            DetachTabAt(tab, point);
        }
        catch (Exception error) { Workspace.Report(error); }
    }
    internal bool MergeTitleAt(PointD point)
    {
        if (Panel.Locked || Workspace.FindMergeTarget(Panel.Id, point) is not { } target) return false;
        Workspace.MergePanels(Panel.Id, target.Id); return true;
    }
    internal void DetachTabAt(Guid tab, PointD point)
    {
        if (Panel.Locked) return;
        var display = Workspace.Displays.FirstOrDefault(d => d.Bounds.Contains((int)point.X, (int)point.Y)) ?? _display;
        Workspace.Service.DetachCollection(tab, display.Id, DetachedBounds(display, point, new(0, 0)));
        Workspace.RebuildPanels(); Workspace.Changed();
    }
    private async void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && Content is PanelControl { IsTabReordering: true } titleControl)
        { titleControl.EndTabReorder(false); Mouse.Capture(null); args.Handled = true; return; }
        if (args.Key == Key.Escape && Content is PanelControl { IsMarqueeActive: true } control)
        { control.EndMarquee(false); args.Handled = true; return; }
        if (args.Key == Key.F2 && args.OriginalSource is FrameworkElement { DataContext: TabViewModel }) return;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase || (args.Key == Key.Escape && Panel.IsSearchOpen)) return;
        if (Panel.IsSmartPreviewActive)
        {
            if (args.Key == Key.Escape)
            {
                Workspace.CancelSmartPartitionPreview();
                args.Handled = true;
            }
            else if (args.Key is Key.Enter or Key.F2 or Key.Delete
                || (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && args.Key is Key.A or Key.C or Key.V))
            {
                args.Handled = true;
            }
            return;
        }
        try
        {
            var selected = Workspace.Selected();
            var activeIds = Panel.Active.ItemIds.ToHashSet(StringComparer.Ordinal);
            var activeSelected = selected.Where(item => activeIds.Contains(item.Id)).ToArray();
            if (args.Key == Key.Escape) Workspace.ClearSelection();
            else if (args.Key == Key.Enter && activeSelected.Length == 1) Actions.Open(activeSelected[0]);
            else if (args.Key == Key.F2 && activeSelected.Length == 1) await Actions.RenameAsync(activeSelected[0]);
            else if (args.Key == Key.Delete && activeSelected.Length > 0) await Actions.DeleteAsync(activeSelected);
            else if (args.Key == Key.F5) await Workspace.RefreshAsync(); // Refresh this partition only; never refresh/hide Explorer.
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && args.Key == Key.A)
            { Workspace.ClearSelection(); foreach (var item in Panel.Rows.SelectMany(row => row.Items)) item.IsSelected = true; }
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && args.Key == Key.C) Actions.CopyToClipboard(activeSelected);
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && args.Key == Key.V && Clipboard.ContainsFileDropList())
                await Workspace.ImportAsync(Clipboard.GetFileDropList().Cast<string>(), Panel.Active.Id, ScreenId, new(16, 16));
            else return;
            args.Handled = true;
        }
        catch (Exception error) { Workspace.Report(error); }
    }
}
