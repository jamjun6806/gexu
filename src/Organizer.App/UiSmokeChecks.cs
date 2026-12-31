using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    internal static async Task RunAsync(WorkspaceViewModel workspace, DesktopSession session, IWorkspaceStore store, string dataDirectory)
    {
        var checkedCases = new List<string>();
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException("UI verification failed: " + name); checkedCases.Add(name); }
        var surface = session.Surfaces.First(); var display = workspace.Displays.First();
        var originalLocations = workspace.Items.ToDictionary(i => i.Id, i => i.Location);
        var nativeScale = VisualTreeHelper.GetDpi(surface).DpiScaleX;
        System.Drawing.Rectangle Scaled(System.Drawing.Rectangle area) => new((int)(area.X * nativeScale), (int)(area.Y * nativeScale),
            (int)(area.Width * nativeScale), (int)(area.Height * nativeScale));
        var nativeDisplay = new PhysicalDisplay(display.Id, Scaled(display.Bounds), Scaled(display.WorkingArea), nativeScale);
        var nativePanel = new PanelWindow(workspace, workspace.Panels.First(), nativeDisplay);
        nativePanel.SetBackdrop(surface.Backdrop);
        try
        {
            nativePanel.Show(); await Render(); nativePanel.UpdateLayout();
            DesktopHost.ConfigureSurfaceStyle(nativePanel.Handle);
            nativePanel.Title = "attached-window-title-check"; await Render();
            Check(nativePanel.IsVisible, "production attachment style permits title updates without WindowChrome overflow");
            Check(nativePanel.HasRendered && nativePanel.ActualWidth == nativePanel.Panel.Width && nativePanel.ActualHeight == nativePanel.Panel.Height,
                "production partition window is exactly partition-sized");
            Check(nativePanel.AllowsTransparency, "production window submits one per-pixel layered surface");
            var initialFrame = WindowFrame.Read(nativePanel.Handle);
            File.WriteAllText(Path.Combine(dataDirectory, "native-frame-clipping.json"), System.Text.Json.JsonSerializer.Serialize(initialFrame));
            Check(initialFrame.ClipRegion is null, "native frame has no separately managed application clipping region");
            Check(initialFrame.ClientOrigin == initialFrame.Window.Location && initialFrame.Client.Size == initialFrame.Window.Size,
                "one full client frame shares the native window origin and size");
            var tracking = WindowFrame.MinimumTrackSize(nativePanel.Handle);
            File.WriteAllText(Path.Combine(dataDirectory, "native-minimum-tracking.json"), System.Text.Json.JsonSerializer.Serialize(new
                { Actual = tracking, ExpectedWidth = nativePanel.MinWidth * nativeScale, ExpectedHeight = nativePanel.MinHeight * nativeScale }));
            Check(tracking.Width == nativePanel.MinWidth * nativeScale && tracking.Height == nativePanel.MinHeight * nativeScale,
                "system minimum tracking matches the full client frame without hidden frame insets");
            var nativeTarget = System.Windows.Interop.HwndSource.FromHwnd(nativePanel.Handle).CompositionTarget;
            Check(nativeTarget.RenderMode == System.Windows.Interop.RenderMode.Default && nativeTarget.UsesPerPixelOpacity,
                "production HWND uses WPF layered presentation without a resize-time renderer switch");
            File.WriteAllText(Path.Combine(dataDirectory, "native-surface-contract.json"), System.Text.Json.JsonSerializer.Serialize(new
            { ClearAlpha = nativeTarget.BackgroundColor.A, WindowBrushAlpha = (nativePanel.Background as SolidColorBrush)?.Color.A,
                NativeRenderMode = nativeTarget.RenderMode.ToString(), ProcessRenderMode = RenderOptions.ProcessRenderMode.ToString(), Tier = RenderCapability.Tier >> 16 }));
            Check(nativeTarget.BackgroundColor.A == 0 && nativePanel.Background is SolidColorBrush { Color.A: 0 } && nativePanel.HasSolidBackground,
                "layered frame uses translucent content and fully transparent rounded corners");
            Check(System.Windows.Shell.WindowChrome.GetWindowChrome(nativePanel) is null,
                "production omits WindowChrome region updates and uses one full client frame");
            var nativeBox = WindowPlacement.Read(nativePanel.Handle);
            Check(WindowPlacement.ProbeResizeHit(nativePanel.Handle, new(nativeBox.Left + 2, nativeBox.Top + nativeBox.Height / 2)) == 10
                && WindowPlacement.ProbeResizeHit(nativePanel.Handle, new(nativeBox.Right - 2, nativeBox.Top + nativeBox.Height / 2)) == 11
                && WindowPlacement.ProbeResizeHit(nativePanel.Handle, new(nativeBox.Left + nativeBox.Width / 2, nativeBox.Top + 2)) == 12
                && WindowPlacement.ProbeResizeHit(nativePanel.Handle, new(nativeBox.Left + nativeBox.Width / 2, nativeBox.Bottom - 2)) == 15,
                "real native hit testing routes all four borders into the system resizing loop");
            var edges = Children<System.Windows.Controls.Primitives.Thumb>(nativePanel).Where(t => t.Tag is string).ToArray();
            Check(edges.Select(t => t.Tag).Cast<string>().Order().SequenceEqual(new[] { "Bottom", "Left", "Right", "Top" }),
                "four border grips replace the corner resize handle");
            var scrollbar = new System.Windows.Controls.Primitives.ScrollBar();
            scrollbar.Style = (Style)((PanelControl)nativePanel.Content).FindResource(typeof(System.Windows.Controls.Primitives.ScrollBar));
            scrollbar.ApplyTemplate();
            Check(scrollbar.Width == 4 && scrollbar.Template.FindName("PART_Track", scrollbar) is System.Windows.Controls.Primitives.Track,
                "thin scrollbar uses a custom thumb track");
            var panelControl = (PanelControl)nativePanel.Content;
            Check(nativePanel.HasSolidBackground && ((FrameworkElement)panelControl.FindName("WallpaperLayer")).Visibility == Visibility.Collapsed,
                "production partition uses translucent flat fill with no wallpaper layer");
            var header = (FrameworkElement)panelControl.FindName("HeaderBar");
            Check(header.ActualHeight == 36 && Children<System.Windows.Controls.Button>(header).Count(b => b.DataContext is TabViewModel) == nativePanel.Panel.Tabs.Count,
                "single header row contains category tabs without a repeated title");
            var countBefore = workspace.Panels.Count;
            var menu = PanelMenu.Build(nativePanel.Panel, workspace, panelControl);
            Check(menu.Items.OfType<System.Windows.Controls.MenuItem>().Select(item => item.Header.ToString()).SequenceEqual(["新建分区", "增加分类", "重命名当前分类", "解散分区", "解散分类", "智能划分桌面", "打开待整理区", "收拢散落文件"]),
                "partition menu offers an explicit rename and inbox actions alongside existing actions");
            var titleBefore = nativePanel.Panel.Active.Name;
            var titleGesture = new TitlePressGesture();
            titleGesture.Press(new(10, 10));
            Check(titleGesture.Move(new(30, 10), 4, 4), "category movement crosses the drag threshold");
            titleGesture.Press(new(10, 10));
            Check(!titleGesture.Move(new(11, 11), 4, 4), "small title movement remains a category click");
            titleGesture.Cancel();
            Check(!titleGesture.Move(new(30, 10), 4, 4), "lost capture cancels category drag detection");
            titleGesture.Press(new(10, 10), 2, true);
            Check(titleGesture.Release(), "a completed double click on a single-category title requests rename");
            titleGesture.Press(new(10, 10), 2, false);
            Check(!titleGesture.Release(), "double clicking a merged category never renames or detaches it without a drag");
            titleGesture.Press(new(10, 10), 2, true); titleGesture.Move(new(30, 10), 4, 4);
            Check(!titleGesture.Release(), "movement cancels a pending title rename");
            var moveGrip = (System.Windows.Controls.Primitives.Thumb)panelControl.FindName("MoveGrip");
            var blankPoint = moveGrip.TranslatePoint(new Point(moveGrip.ActualWidth - 20, 18), header);
            var hit = VisualTreeHelper.HitTest(header, blankPoint)?.VisualHit;
            DependencyObject? hitNode = hit;
            while (hitNode is not null && hitNode != moveGrip && hitNode != header) hitNode = VisualTreeHelper.GetParent(hitNode);
            Check(moveGrip.ActualWidth >= 40 && hitNode == moveGrip,
                "the reserved blank header area hits the partition move grip instead of a title or action button");
            var titleButton = Children<System.Windows.Controls.Button>(header).First(b => b.DataContext is TabViewModel);
            for (var press = 0; press < 3; press++)
            {
                var down = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
                titleButton.RaiseEvent(down);
                titleButton.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
                Check(!panelControl.IsEditingTitle,
                    "repeated category title presses and releases never enter rename " + press);
            }
            var titleMenu = panelControl.BuildTitleMenu(titleButton, nativePanel.Panel.Active.Id);
            ((System.Windows.Controls.MenuItem)titleMenu.Items[0]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            await Render();
            Check(panelControl.IsEditingTitle, "title context action enters rename after its menu closes");
            panelControl.FinishRename(false);
            var actionMenu = PanelMenu.Build(nativePanel.Panel, workspace, (FrameworkElement)panelControl.FindName("SettingsButton"));
            actionMenu.IsOpen = true; await Render();
            ((System.Windows.Controls.MenuItem)actionMenu.Items[2]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            actionMenu.IsOpen = false;
            await Render();
            var editorFromMenu = (System.Windows.Controls.TextBox)panelControl.FindName("TitleEditor");
            Check(panelControl.IsEditingTitle && editorFromMenu.IsVisible && editorFromMenu.IsKeyboardFocused,
                "settings menu rename focuses its editor after an open menu releases focus");
            editorFromMenu.Text = "菜单重命名验证";
            Check(panelControl.FinishRename(true) && nativePanel.Panel.Active.Name == "菜单重命名验证", "settings menu rename saves the requested category name");
            panelControl.BeginRename(nativePanel.Panel.Active.Id); editorFromMenu.Text = titleBefore; panelControl.FinishRename(true); await Render();
            titleButton = Children<System.Windows.Controls.Button>(header).First(b => b.DataContext is TabViewModel);
            var selectedBeforeF2 = workspace.Items.First(); selectedBeforeF2.IsSelected = true;
            titleButton.Focus();
            titleButton.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(titleButton)!, Environment.TickCount, System.Windows.Input.Key.F2) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Check(panelControl.IsEditingTitle, "F2 on the category title enters rename explicitly");
            panelControl.FinishRename(false);
            selectedBeforeF2.IsSelected = false;
            panelControl.BeginRename(nativePanel.Panel.Active.Id);
            var titleEditor = (System.Windows.Controls.TextBox)panelControl.FindName("TitleEditor");
            titleEditor.Text = "新的分类名称";
            Check(panelControl.FinishRename(true) && nativePanel.Panel.Active.Name == "新的分类名称", "inline title editing commits the selected category name");
            panelControl.BeginRename(nativePanel.Panel.Active.Id); titleEditor.Text = "";
            Check(!panelControl.FinishRename(true) && panelControl.IsEditingTitle && nativePanel.Panel.Active.Name == "新的分类名称", "empty title remains editable without losing the existing category name");
            panelControl.FinishRename(false);
            Check(!panelControl.IsEditingTitle && nativePanel.Panel.Active.Name == "新的分类名称", "cancelling inline editing preserves the category name");
            panelControl.BeginRename(nativePanel.Panel.Active.Id); titleEditor.Text = titleBefore; panelControl.FinishRename(true);
            Check(menu.Items.OfType<System.Windows.Controls.MenuItem>().All(item => !item.Header.ToString()!.Contains("折叠") && !item.Header.ToString()!.Contains("锁定")),
                "settings omit fold and lock actions now supplied by header buttons");
            var lockButton = (System.Windows.Controls.Button)panelControl.FindName("LockButton");
            var lockGlyph = (System.Windows.Shapes.Path)panelControl.FindName("LockGlyph");
            var unlockedGeometry = lockGlyph.Data.ToString();
            lockButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Render();
            Check(lockGlyph.Data.ToString() != unlockedGeometry, "locking closes the shackle instead of only changing opacity");
            Check(nativePanel.Panel.Locked && !nativePanel.Panel.CanResize, "header lock button prevents movement and edge resizing");
            Check(WindowPlacement.ProbeResizeHit(nativePanel.Handle, new(nativeBox.Left + 2, nativeBox.Top + nativeBox.Height / 2)) == 1,
                "locked partition disables the native border hit test as well as its view-model command");
            lockButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Render();
            Check(lockGlyph.Data.ToString() == unlockedGeometry, "unlocking restores the open shackle");
            ((System.Windows.Controls.MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            var added = workspace.Panels.Last();
            Check(workspace.Panels.Count == countBefore + 1 && added.Title.StartsWith("待命名分区"),
                "partition context menu creates a named placeholder directly without a prompt");
            ((System.Windows.Controls.MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            var addedAgain = workspace.Panels.Last();
            Check(added.Title != addedAgain.Title, "direct partition creation avoids duplicate placeholder names");
            workspace.Service.DeletePanel(added.Id); workspace.Service.DeletePanel(addedAgain.Id); workspace.RebuildPanels();
            ((System.Windows.Controls.Button)panelControl.FindName("CollapseButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); await Render();
            Check(nativePanel.Panel.IsCollapsed && ((FrameworkElement)panelControl.FindName("ItemBody")).Visibility == Visibility.Collapsed
                && ((FrameworkElement)panelControl.FindName("ItemFooter")).Visibility == Visibility.Collapsed && header.IsVisible,
                "collapse button retains only the single header and hides content");
            nativePanel.Panel.ToggleCollapsed(nativePanel.SurfaceWidth, nativePanel.SurfaceHeight); await Render();
            await CheckPanelSearchAsync(nativePanel, dataDirectory, Check);
            Check(nativePanel.Content is PanelControl && Children<PanelControl>(nativePanel).Count() == 1,
                "production window contains one partition and no scattered desktop layer");
            var rows = nativePanel.Panel.Rows.ToArray(); var tabs = nativePanel.Panel.Tabs.ToArray();
            await workspace.RefreshAsync(); await Render();
            Check(rows.SequenceEqual(nativePanel.Panel.Rows) && tabs.SequenceEqual(nativePanel.Panel.Tabs),
                "unchanged refresh retains list rows and tab controls");
            var bitmap = new RenderTargetBitmap((int)nativePanel.ActualWidth, (int)nativePanel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(nativePanel); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(dataDirectory, "partition.png")); png.Save(output);
            var backdropPreview = new DrawingVisual();
            using (var drawing = backdropPreview.RenderOpen())
            {
                drawing.DrawRectangle(new LinearGradientBrush(Color.FromRgb(175, 201, 217), Color.FromRgb(214, 163, 77), 65),
                    null, new Rect(0, 0, bitmap.PixelWidth + 80, bitmap.PixelHeight + 80));
                for (var stripe = -2; stripe < 10; stripe++)
                    drawing.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(65, 255, 255, 255)), 12),
                        new Point(stripe * 100, 0), new Point(stripe * 100 + 160, bitmap.PixelHeight + 80));
                drawing.DrawImage(bitmap, new Rect(40, 40, bitmap.PixelWidth, bitmap.PixelHeight));
            }
            var preview = new RenderTargetBitmap(bitmap.PixelWidth + 80, bitmap.PixelHeight + 80, 96, 96, PixelFormats.Pbgra32);
            preview.Render(backdropPreview);
            var previewPng = new PngBitmapEncoder(); previewPng.Frames.Add(BitmapFrame.Create(preview));
            using var previewOutput = File.Create(Path.Combine(dataDirectory, "partition-clear-preview.png")); previewPng.Save(previewOutput);
        }
        finally { nativePanel.CloseForSession(); }
        var previewPanelControl = Children<PanelControl>(surface).First();
        var previewPanel = (PanelViewModel)previewPanelControl.DataContext;
        var previewGrip = (System.Windows.Controls.Primitives.Thumb)previewPanelControl.FindName("MoveGrip");
        var previewBounds = previewPanel.Bounds;
        previewGrip.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
        previewGrip.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(1, 0)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
        Check(previewPanel.Bounds == previewBounds, "a small blank-header gesture does not move the partition before the threshold");
        previewGrip.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(12, 0)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
        Check(previewPanel.X == previewBounds.X + 13, "dragging the blank header moves the entire partition after the threshold");
        previewGrip.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(13, 0, false)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
        previewPanel.CommitGeometry(previewPanel.Model.MonitorId, previewBounds, surface.SurfaceWidth, surface.SurfaceHeight);
        await Render();
        await CheckInteractiveLayoutAsync(workspace, VisualTreeHelper.GetDpi(surface).DpiScaleX, checkedCases, dataDirectory);
        // Use demo data on the private test desktop, without attaching a native host.
        var desktopSurface = new SurfaceWindow(workspace, display, false);
        desktopSurface.SetBackdrop(surface.Backdrop);
        try
        {
            desktopSurface.Show(); await Render(); desktopSurface.UpdateLayout();
            Check(desktopSurface.HasRendered && desktopSurface.FreeItems.Count > 0, "desktop surface renders scattered icons before takeover");
            Check(((UIElement)desktopSurface.FindName("PreviewToolbar")).Visibility == Visibility.Collapsed,
                "normal desktop has no management toolbar");
            var canvas = (FrameworkElement)desktopSurface.FindName("SurfaceCanvas");
            var bitmap = new RenderTargetBitmap((int)canvas.ActualWidth, (int)canvas.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            var pixel = new byte[4]; bitmap.CopyPixels(new Int32Rect(1150, 660, 1, 1), pixel, 4, 0);
            Check(pixel[3] > 0 && canvas.InputHitTest(new Point(1150, 660)) is not null,
                "empty desktop pixels retain alpha and accept hit testing");
            var panelControl = Children<PanelControl>(desktopSurface).First();
            var panel = (PanelViewModel)panelControl.DataContext;
            var wallpaperLayer = (System.Windows.Controls.Border)panelControl.FindName("WallpaperLayer");
            var wallpaper = wallpaperLayer.Background as ImageBrush;
            Check(wallpaper is { IsFrozen: true, ViewportUnits: BrushMappingMode.Absolute } && Math.Abs(wallpaper.Viewport.X + panel.X) < 0.0001,
                "frosted wallpaper samples the partition's actual desktop position");
            var xBefore = panel.X; panel.Move(20, 0, desktopSurface.SurfaceWidth, desktopSurface.SurfaceHeight); await Render();
            Check(wallpaperLayer.Background is ImageBrush moved && Math.Abs(moved.Viewport.X + panel.X) < 0.0001
                && moved.Viewport.X != wallpaper!.Viewport.X, "moving partition keeps wallpaper aligned");
            panel.Move(xBefore - panel.X, 0, desktopSurface.SurfaceWidth, desktopSurface.SurfaceHeight);
            var tint = ((SolidColorBrush)panel.Background).Color;
            Check(tint.R == tint.G && tint.G == tint.B && tint.A < 255, "default panel tint is neutral gray and translucent");
            desktopSurface.ApplyViewOptions(new(false, 64, new(120, 140)), 1); await Render();
            Check(desktopSurface.IconLayerVisibility == Visibility.Hidden && workspace.Panels.Count > 0,
                "system hide-icons setting hides presentation without deleting metadata");
            desktopSurface.ApplyViewOptions(new(true, 64, new(120, 140)), 2); await Render();
            Check(desktopSurface.IconLayerVisibility == Visibility.Visible && desktopSurface.FreeIconSize == 32,
                "system icon-size selection follows display scale");
            var before = workspace.Panels.Count;
            var menu = desktopSurface.BuildDesktopMenu(new(1100, 40));
            var create = (System.Windows.Controls.MenuItem)menu.Items[0];
            Check((string)create.Header == "新建分区", "desktop menu exposes new partition directly");
            desktopSurface.ApplyDesktopCommand(DesktopMenuCommand.NewPanel, new(1100, 40)); await Render();
            var created = workspace.Panels.Last();
            Check(workspace.Panels.Count == before + 1 && desktopSurface.VisiblePanels.Contains(created),
                "desktop menu creates a visible partition without a management window");
            desktopSurface.ApplyDesktopCommand(DesktopMenuCommand.NewPanel, new(1100, 40)); await Render();
            var secondCreated = workspace.Panels.Last();
            Check(created.Title != secondCreated.Title, "direct creation gives consecutive partitions distinct names");
            workspace.Service.DeletePanel(created.Id); workspace.Service.DeletePanel(secondCreated.Id); workspace.RebuildPanels();
        }
        finally { desktopSurface.Close(); }
        var a = workspace.Service.CreatePanel("验收 · 工作", display.Id, new(170, 90, 390, 400));
        var b = workspace.Service.CreatePanel("验收 · 工具", display.Id, new(600, 90, 390, 400));
        var item = workspace.Items.First(i => i.Item.Kind != ItemKind.System);
        workspace.Assign([item.Id], a.ActiveCollectionId);
        await Render();
        Check(!surface.FreeItems.Contains(item), "grouped icon leaves scattered layer");
        Check(Children<ItemTile>(surface).Count(t => t.DataContext is ItemViewModel vm && vm.Id == item.Id) == 1, "grouped icon is rendered exactly once");
        var aCollection = a.ActiveCollectionId;
        workspace.Service.MoveCollection(aCollection, b.Id); workspace.RebuildPanels(); await Render();
        Check(surface.VisiblePanels.All(p => p.Id != a.Id) && surface.VisiblePanels.Single(p => p.Id == b.Id).Tabs.Count == 2, "merge updates panel and tab presentation");
        workspace.Service.DetachCollection(aCollection, display.Id, new(180, 100, 390, 400)); workspace.RebuildPanels(); await Render();
        Check(surface.VisiblePanels.Count(p => p.Model.CollectionIds.Contains(aCollection)) == 1, "detach renders one collection owner");
        var detached = workspace.Panels.Single(p => p.Model.CollectionIds.Contains(aCollection));
        detached.Model.View = ItemView.List; detached.Model.FontSize = 16; detached.UpdateAppearance(); await Render();
        Check(Children<ItemTile>(surface).Any(t => t.DataContext is ItemViewModel vm && vm.Id == item.Id && t.IsList), "list style reaches item template");
        workspace.Service.DeletePanel(detached.Id); workspace.RebuildPanels(); await Render();
        Check(surface.FreeItems.Contains(item) && workspace.Service.OwnerOf(item.Id) is null, "deleting panel returns icon to scattered view");
        Check(workspace.Items.All(i => originalLocations.GetValueOrDefault(i.Id) == i.Location), "layout changes preserve all source locations");
        workspace.Save();
        Check(store.Load().Panels.Count == workspace.Panels.Count, "UI edits persist through database reload");
        if (workspace.Service.State.Panels.Any(p => p.Id == b.Id)) workspace.Service.DeletePanel(b.Id);
        workspace.RebuildPanels(); workspace.Save();
        var catalog = new MutableCatalog { Items = [new("a", "a.txt", "a", ItemKind.File, new(10, 10)), new("b", "b.txt", "b", ItemKind.File, new(20, 20))] };
        using (var nativeLayout = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), catalog, workspace.Shell, workspace.Icons))
        {
            nativeLayout.SetDisplays(workspace.Displays); await nativeLayout.RefreshAsync();
            var scattered = nativeLayout.FindItem("b")!; scattered.Move(display.Id, new(500, 300));
            await nativeLayout.RefreshAsync(adoptNativeLayout: true);
            Check(scattered.X == 500, "system commands without native layout changes preserve custom positions");
            nativeLayout.CreatePanel("keep grouping"); nativeLayout.Assign(["a"], nativeLayout.Panels[0].Model.ActiveCollectionId);
            catalog.Items = catalog.Items.Select(i => i with { OriginalPosition = new(100, 150) }).ToArray();
            await nativeLayout.RefreshAsync(adoptNativeLayout: true);
            Check(scattered.X == 100 && scattered.Y == 150 && nativeLayout.Service.OwnerOf("a") is not null,
                "system sort positions synchronize scattered items while preserving grouped ownership");
        }
        await CheckSessionLifecycleAsync(workspace, nativeScale, checkedCases, dataDirectory);
        await CheckTabIconsAsync(workspace, nativeScale, dataDirectory, Check);
        await CheckAvailabilityAsync(workspace, nativeScale, checkedCases, dataDirectory);
        await CheckReplacementDropAsync(workspace, nativeScale, checkedCases, dataDirectory);
        await CheckDragTabHoverAsync(workspace, nativeScale, checkedCases, dataDirectory);
        await CheckSelectionAsync(workspace, nativeScale, checkedCases, dataDirectory);
        await CheckPanelMenuReuseAsync(workspace, nativeScale, checkedCases);
        await CheckInboxWorkflowAsync(workspace, nativeScale, checkedCases);
        await CheckTallListResizeAsync(workspace, nativeScale, dataDirectory, Check);
        await CheckTabReorderAsync(workspace, nativeScale, checkedCases, dataDirectory);
        await CheckSystemShellDropAsync(workspace, nativeScale, checkedCases);
        workspace.Status = "界面验收通过 · " + checkedCases.Count + " 项";
        session.UiChecks = checkedCases;
    }
    private sealed class MutableCatalog : IDesktopCatalog
    {
        internal IReadOnlyList<DesktopItem> Items { get; set; } = [];
        internal Exception? Failure { get; set; }
        internal int Reads { get; private set; }
        public Task<IReadOnlyList<DesktopItem>> ReadAsync(CancellationToken cancellationToken = default)
        { Reads++; return Failure is { } error ? Task.FromException<IReadOnlyList<DesktopItem>>(error) : Task.FromResult(Items); }
    }
    private sealed class MemoryStore : IWorkspaceStore
    {
        internal int Saves { get; private set; }
        public Workspace Load() => new(); public void Save(Workspace workspace) { Saves++; }
        public void Export(string path) => throw new NotSupportedException();
        public void Import(string path) => throw new NotSupportedException();
    }
    private static async Task Render() => await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
    private static async Task CheckInteractiveLayoutAsync(WorkspaceViewModel shared, double scale, List<string> checkedCases, string dataDirectory)
    {
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException("Interaction verification failed: " + name); checkedCases.Add(name); }
        var area = new System.Drawing.Rectangle(0, 0, (int)(1200 * scale), (int)(700 * scale));
        var display = new PhysicalDisplay("INTERACTION", area, area, scale);
        var fixturePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
        var fixtureId = DesktopCatalog.Identity(fixturePath, ItemKind.File);
        var catalog = new MutableCatalog { Items = Enumerable.Range(0, 55).Select(i => new DesktopItem(i == 0 ? fixtureId : "drag:" + i,
            fixturePath,
            "拖动验证 " + i, ItemKind.Shortcut, new(20, 20))).ToArray() };
        var store = new MemoryStore();
        var dropShell = new ReplacementDropShell(shared.Shell);
        using var workspace = new WorkspaceViewModel(new(new Workspace()), store, catalog, dropShell, shared.Icons);
        workspace.SetDisplays([display]); await workspace.RefreshAsync(); workspace.CreatePanel("拖动验证");
        var panel = workspace.Panels[0]; panel.CommitGeometry(display.Id, new(80, 80, 760, 540), 1200, 700);
        workspace.Assign(catalog.Items.Select(i => i.Id), panel.Active.Id);
        var window = new PanelWindow(workspace, panel, display, resizeTracePath: Path.Combine(dataDirectory, "resize-runtime-trace.json"));
        window.SetBackdrop(FrostedBackdrop.Demo(1200, 700));
        try
        {
            window.Show(); await Render();
            var control = (PanelControl)window.Content;
            var singleTitle = Children<System.Windows.Controls.Button>(control).Single(b => b.DataContext is TabViewModel);
            control.BeginTitlePress(new Point(10, 10), 2);
            Check(!control.IsEditingTitle, "single title double-press does not rename before release");
            Check(control.CompleteTitlePress((TabViewModel)singleTitle.DataContext) && control.IsEditingTitle,
                "single-category title double click opens inline rename on release");
            var editor = (System.Windows.Controls.TextBox)control.FindName("TitleEditor");
            editor.Text = "双击改名验证";
            Check(control.FinishRename(true) && panel.Active.Name == "双击改名验证", "single-title double-click rename saves its new name");
            await Task.Delay(100);
            using (var presented = WindowPixels.ReadClient(window.Handle, new(0, 0, WindowPlacement.ReadClient(window.Handle).Width, 100)))
                presented.Save(Path.Combine(dataDirectory, "native-client-readback.png"));
            await CheckLivePresentationAsync(window, dataDirectory, Check);
            var minimumOrigin = panel.Bounds;
            WindowPlacement.SetInteractiveResize(window.Handle, true);
            try
            {
                Check(window.IsPanelResizing && workspace.IsLayoutInteracting,
                    "pixel preservation probe runs inside the native resize lifecycle");
                var priorPixels = WindowPlacement.Read(window.Handle);
                var preserve = WindowFrame.ProbeClientPreservation(window.Handle,
                    new(priorPixels.X + 80, priorPixels.Y, priorPixels.Width - 80, priorPixels.Height), priorPixels);
                File.WriteAllText(Path.Combine(dataDirectory, "client-pixel-preservation.json"), System.Text.Json.JsonSerializer.Serialize(preserve));
                Check(preserve.Result == 0,
                    "layered resize leaves pixel placement to the whole-frame presentation path");
                var minimum = window.ConstrainNativeResize(1, minimumOrigin with { X = minimumOrigin.X + minimumOrigin.Width - 100, Width = 100 });
                Check(minimum.X + minimum.Width == minimumOrigin.X + minimumOrigin.Width && minimum.Width == 260,
                    "left resize reaching minimum width never pushes the fixed right edge");
                var minimumFrames = new List<object>(); var rightEdge = WindowPlacement.Read(window.Handle).Right;
                var action = (FrameworkElement)control.FindName("SettingsButton");
                var actionX = action.PointToScreen(new(0, 0)).X;
                foreach (var width in new[] { 400, 260, 250, 100, 390, 40, 300, 260 })
                {
                    var constrained = window.ConstrainNativeResize(1, minimumOrigin with
                        { X = minimumOrigin.X + minimumOrigin.Width - width, Width = width });
                    WindowPlacement.Apply(window.Handle, new((int)(constrained.X * scale), (int)(constrained.Y * scale),
                        (int)(constrained.Width * scale), (int)(constrained.Height * scale)));
                    var immediateFrame = WindowFrame.Read(window.Handle); var immediateButtonX = action.PointToScreen(new(0, 0)).X;
                    Check(immediateFrame.ClipRegion is null && immediateFrame.ClientOrigin == immediateFrame.Window.Location
                        && immediateFrame.Window.Right == rightEdge && Math.Abs(immediateButtonX - actionX) <= 1,
                        "native resize return already has one matching frame and anchored button for width " + width);
                    await Render();
                    var actual = WindowPlacement.Read(window.Handle); var buttonX = action.PointToScreen(new(0, 0)).X;
                    minimumFrames.Add(new { RequestedWidth = width, Actual = actual, ButtonX = buttonX, ButtonError = buttonX - actionX,
                        ImmediateButtonError = immediateButtonX - actionX, ImmediateClip = immediateFrame.ClipRegion });
                    Check(actual.Right == rightEdge && Math.Abs(buttonX - actionX) <= 1,
                        "left minimum-size frame preserves screen-space right border and settings button for width " + width);
                }
                File.WriteAllText(Path.Combine(dataDirectory, "minimum-resize-frames.json"), System.Text.Json.JsonSerializer.Serialize(minimumFrames));
            }
            finally
            {
                WindowPlacement.Apply(window.Handle, new((int)(minimumOrigin.X * scale), (int)(minimumOrigin.Y * scale),
                    (int)(minimumOrigin.Width * scale), (int)(minimumOrigin.Height * scale)));
                WindowPlacement.SetInteractiveResize(window.Handle, false); await Render();
            }
            var actualBar = Children<System.Windows.Controls.Primitives.ScrollBar>(control).First(b => b.Orientation == System.Windows.Controls.Orientation.Vertical && b.IsVisible);
            Check(Math.Abs(actualBar.ActualWidth - 4) < 0.01,
                $"long-list scrollbar actually reserves four logical pixels (actual {actualBar.ActualWidth})");
            var longList = new RenderTargetBitmap((int)control.ActualWidth, (int)control.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            longList.Render(control); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(longList));
            using (var image = File.Create(Path.Combine(dataDirectory, "partition-long-list.png"))) encoder.Save(image);
            var background = (System.Windows.Controls.Border)control.FindName("PanelFrame");
            var brush = background.Background; var rows = panel.Rows.ToArray();
            var firstIds = panel.Active.ItemIds.ToArray();
            var thirdTile = Children<ItemTile>(control).First(tile => tile.DataContext is ItemViewModel item && item.Id == firstIds[2]);
            var insertionPoint = thirdTile.TranslatePoint(new(30, thirdTile.ActualHeight - 2), control);
            Check(control.PreviewInsertion(insertionPoint) == 3 && control.HasInsertionPreview,
                "file drag shows an insertion line at the exact lower-half gap");
            await Render(); Capture(control, Path.Combine(dataDirectory, "partition-insertion.png"));
            control.DropItems([firstIds[0]], insertionPoint); await Render();
            Check(panel.Active.ItemIds.Take(3).SequenceEqual([firstIds[1], firstIds[2], firstIds[0]]) && !control.HasInsertionPreview,
                "drop uses the insertion preview gap and clears its line");
            var topTile = Children<ItemTile>(control).First(tile => tile.DataContext is ItemViewModel item && item.Id == panel.Active.ItemIds[0]);
            var topPoint = topTile.TranslatePoint(new(30, 2), control);
            Check(control.PreviewInsertion(topPoint) == 0, "upper-half drag previews insertion before the first item");
            workspace.EndDragFeedback();
            Check(!control.HasInsertionPreview, "drag completion or cancellation clears feedback across windows");
            var fileData = new DataObject(DataFormats.FileDrop, new[] { catalog.Items[0].Location });
            Check(control.PreviewFileInsertion(fileData, topPoint) == 0 && control.HasInsertionPreview,
                "native Explorer file drops preview the same insertion line as internal drags");
            await Render(); Capture(control, Path.Combine(dataDirectory, "partition-native-file-insertion.png"));
            var readsBeforeDrop = catalog.Reads;
            await control.DropFilesAsync([catalog.Items[0].Location], topPoint); await Render();
            Check(panel.Active.ItemIds[0] == firstIds[0] && !control.HasInsertionPreview && catalog.Reads == readsBeforeDrop && dropShell.ShortcutCalls == 0,
                "known desktop file drops use the previewed gap without rescanning or creating a shortcut");
            var shellData = new DataObject(Organizer.Windows.ShellDropReader.Format, new MemoryStream([0, 0, 0, 0]));
            Check(control.PreviewFileInsertion(shellData, topPoint) == 0 && control.HasInsertionPreview,
                "Shell IDList drag hover shows insertion feedback without reading Shell payloads");
            Check(control.PreviewFileInsertion(new DataObject(DataFormats.Text, "unsupported"), topPoint) is null && !control.HasInsertionPreview,
                "unsupported drag formats clear the insertion line");
            Check(PanelControl.FileDropEffect(shellData, DragDropEffects.None) == DragDropEffects.None
                && PanelControl.FileDropEffect(fileData, DragDropEffects.Move) == DragDropEffects.None,
                "non-transferable drags and move-only external files remain rejected");
            Check(PanelControl.FileDropEffect(shellData, DragDropEffects.Move) == DragDropEffects.Move
                && !control.DropSystemShellItems(shellData, topPoint).Grouped,
                "move-only Shell hover permits identity validation on drop but rejects malformed payloads");
            Check(PanelControl.FileDropEffect(shellData, DragDropEffects.Copy | DragDropEffects.Move) == DragDropEffects.Copy
                && PanelControl.FileDropEffect(fileData, DragDropEffects.Link | DragDropEffects.Copy) == DragDropEffects.Link,
                "file drop feedback negotiates a non-destructive operation actually allowed by the source");
            control.PreviewFileInsertion(fileData, topPoint);
            control.CheckDragFeedback(true, false, topPoint);
            Check(control.HasInsertionPreview, "an ongoing in-bounds drag retains its insertion feedback");
            control.CheckDragFeedback(false, false, topPoint);
            Check(!control.HasInsertionPreview, "mouse release clears external feedback even without a Drop callback");
            control.PreviewFileInsertion(fileData, topPoint); control.CheckDragFeedback(true, true, topPoint);
            Check(!control.HasInsertionPreview, "Escape clears external feedback without an internal source finally");
            control.PreviewFileInsertion(fileData, topPoint); control.CheckDragFeedback(true, false, new Point(-1, -1));
            Check(!control.HasInsertionPreview, "leaving the panel clears feedback even when OLE last reported an inside point");
            control.PreviewFileInsertion(fileData, topPoint); control.WatchDragFeedback();
            await AwaitCondition(() => !control.HasInsertionPreview);
            Check(!control.HasInsertionPreview, "feedback watchdog clears a released external drag in the private desktop");
            workspace.Service.Assign(firstIds, panel.Active.Id); workspace.RebuildPanels(); await Render(); rows = panel.Rows.ToArray(); brush = background.Background;
            var origin = panel.Bounds; var saved = store.Saves; var reads = catalog.Reads; var boundsNotifications = 0;
            var liveWallpaper = true;
            byte[] MovingWallpaperPixel()
            {
                var image = new RenderTargetBitmap((int)background.ActualWidth, (int)background.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(background); var pixel = new byte[4];
                image.CopyPixels(new Int32Rect(4, 100, 1, 1), pixel, 4, 0); return pixel;
            }
            var fixedDesktopPixel = MovingWallpaperPixel(); var movingPixelsStable = true; var movingFrames = new List<object>();
            panel.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(PanelViewModel.Bounds)) boundsNotifications++; };
            window.RunMoveGesture(() =>
            {
                Check(control.CacheMode is null, "moving never caches the entire partition and its wallpaper into one stale bitmap");
                for (var i = 0; i < 120; i++)
                {
                    WindowPlacement.Apply(window.Handle, new((int)((81 + i) * scale), (int)(90 * scale), (int)(760 * scale), (int)(540 * scale)));
                    var actual = WindowPlacement.Read(window.Handle);
                    liveWallpaper &= window.HasSolidBackground && background.Background is SolidColorBrush { Color.A: PanelViewModel.SurfaceAlpha }
                        && ReferenceEquals(background.Background, brush);
                    if (i % 10 == 9)
                    {
                        var renderFrame = new DispatcherFrame();
                        Application.Current.Dispatcher.BeginInvoke(() => renderFrame.Continue = false, DispatcherPriority.ContextIdle);
                        Dispatcher.PushFrame(renderFrame);
                        var pixel = MovingWallpaperPixel();
                        movingPixelsStable &= pixel.Zip(fixedDesktopPixel).All(pair => Math.Abs(pair.First - pair.Second) <= 1);
                        movingFrames.Add(new { Actual = actual, Model = panel.Bounds, SolidAlpha = ((SolidColorBrush)background.Background).Color.A, Pixel = pixel });
                    }
                }
                _ = workspace.RefreshAsync();
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
                timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; }; timer.Start(); Dispatcher.PushFrame(frame);
                Check(panel.X == 200 && panel.Y == 90 && boundsNotifications == 120, "each applied native movement publishes its actual geometry once during the gesture");
                Check(liveWallpaper && ReferenceEquals(brush, background.Background), "solid production background never swaps wallpaper textures or fill brushes while moving");
                Check(movingPixelsStable && movingFrames.Count == 12, "translucent fill stays unchanged through twelve in-gesture rendering frames");
                Check(rows.SequenceEqual(panel.Rows) && catalog.Reads == reads && store.Saves == saved,
                    "55-item drag defers catalog reads and saves without rebuilding rows");
            });
            var releasedBrush = background.Background;
            Check(panel.X == 200 && panel.Y == 90 && boundsNotifications == 120 && !workspace.IsLayoutInteracting,
                "release does not jump or republish the already presented geometry");
            await Render();
            Check(ReferenceEquals(releasedBrush, background.Background), "release retains the same solid fill brush");
            Check(MovingWallpaperPixel().Zip(fixedDesktopPixel).All(pair => Math.Abs(pair.First - pair.Second) <= 1),
                "solid fill pixels remain unchanged after release");
            File.WriteAllText(Path.Combine(dataDirectory, "live-moving-background.json"), System.Text.Json.JsonSerializer.Serialize(movingFrames));
            Check(catalog.Reads == reads + 1 && rows.SequenceEqual(panel.Rows), "release reconciles deferred refresh once and retains list rows");
            var after = WindowPlacement.Read(window.Handle);
            Check(after.X == (int)(200 * scale) && after.Y == (int)(90 * scale) && after.Width == (int)(760 * scale) && after.Height == (int)(540 * scale),
                "native window and saved geometry agree after movement");
            window.BeginPanelResize();
            var resizeBrush = background.Background;
            for (var i = 0; i < 30; i++) panel.Resize(1, 0, 1200, 700);
            Check(rows.SequenceEqual(panel.Rows) && ReferenceEquals(resizeBrush, background.Background),
                "list resize retains existing row controls");
            window.EndPanelResize(); await Render();
            var resized = WindowPlacement.Read(window.Handle);
            Check(resized.Width == (int)(790 * scale) && Math.Abs(window.ActualWidth - 790) < 0.01,
                $"resize updates native and WPF dimensions together (model {panel.Width}, native {resized.Width}, WPF {window.ActualWidth}, property {window.Width})");
            var geometryBefore = panel.Bounds; var nativeBefore = WindowPlacement.Read(window.Handle);
            var positions = new List<System.Drawing.Rectangle>();
            var headerFrames = new List<object>(); var headerFrameError = 0.0;
            var resizeMessages = new List<int>();
            var headerLock = (FrameworkElement)control.FindName("SearchButton");
            var firstTile = Children<ItemTile>(control).First();
            var firstIcon = (FrameworkElement)firstTile.FindName("Icon");
            var lockInset = control.ActualWidth - headerLock.TranslatePoint(new(0, 0), control).X;
            var headerButtons = new[] { "CollapseButton", "LockButton", "SearchButton", "SettingsButton" }.Select(name => (FrameworkElement)control.FindName(name)).ToArray();
            var leftAnchored = headerButtons.Select(button => button.Name is "CollapseButton" or "LockButton").ToArray();
            var buttonInsets = headerButtons.Select((button, index) => leftAnchored[index]
                ? button.TranslatePoint(new(0, 0), control).X : control.ActualWidth - button.TranslatePoint(new(0, 0), control).X).ToArray();
            double ButtonError(FrameworkElement button, int index, double width)
                => button.TranslatePoint(new(0, 0), control).X - (leftAnchored[index] ? buttonInsets[index] : width - buttonInsets[index]);
            var resizePhase = "Left";
            void TrackHeader(object? sender, EventArgs args)
            {
                if (!window.IsPanelResizing) return;
                var native = WindowPlacement.Read(window.Handle); var local = headerLock.TranslatePoint(new(0, 0), control);
                var errors = headerButtons.Select((button, index) => ButtonError(button, index, native.Width / scale)).ToArray();
                var error = errors.Select(Math.Abs).Max(); headerFrameError = Math.Max(headerFrameError, error);
                headerFrames.Add(new { Gesture = resizePhase, Phase = ReferenceEquals(sender, control) ? "Layout" : "Render", NativeWidth = native.Width / scale,
                    ControlWidth = control.ActualWidth, ButtonX = local.X, Error = error, ButtonErrors = errors });
            }
            EventHandler layoutHeader = (_, args) => TrackHeader(control, args);
            control.LayoutUpdated += layoutHeader; CompositionTarget.Rendering += TrackHeader;
            var iconInset = firstIcon.TranslatePoint(new(0, 0), control);
            var samplePoints = new[] { new Point(4, 100), new Point(4, 120), new Point(4, 150) };
            byte[] SampleBackground()
            {
                var image = new RenderTargetBitmap((int)background.ActualWidth, (int)background.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(background);
                return samplePoints.SelectMany(point =>
                {
                    var pixel = new byte[4]; image.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0); return pixel;
                }).ToArray();
            }
            var wallpaperPixels = SampleBackground(); var wallpaperStable = true; var anchorsStable = true;
            var hwndSource = System.Windows.Interop.HwndSource.FromHwnd(window.Handle);
            nint ObservePosition(nint handle, int message, nint w, nint l, ref bool handled)
            {
                if (message is 0x231 or 0x232) resizeMessages.Add(message);
                if (message == 0x47)
                {
                    positions.Add(WindowPlacement.Read(handle));
                }
                return 0;
            }
            hwndSource.AddHook(ObservePosition);
            try
            {
                control.BeginResize(PanelEdge.Left, new(500, 500));
                for (var step = 1; step <= 12; step++)
                {
                    control.ResizeAtCursor(new(500 + step * 2 * scale, 500)); await Render();
                    wallpaperStable &= SampleBackground().Zip(wallpaperPixels).All(pair => Math.Abs(pair.First - pair.Second) <= 1);
                    var lockPosition = headerLock.TranslatePoint(new(0, 0), control);
                    var iconPosition = firstIcon.TranslatePoint(new(0, 0), control);
                    anchorsStable &= Math.Abs(control.ActualWidth - lockPosition.X - lockInset) <= 1 / scale && iconPosition == iconInset;
                }
                Capture(control, Path.Combine(dataDirectory, "partition-left-resizing.png"));
                control.CompleteResize();
                Check(positions.Count > 0 && positions.All(position => position.Right == nativeBefore.Right) && rows.SequenceEqual(panel.Rows),
                    "every left-resize native position preserves the right edge and list rows");
                Check(resizeMessages.Count == 0, "programmatic geometry checks never imitate the native sizing-loop lifecycle");
                Check(double.IsNaN(control.Width) && double.IsNaN(control.Height), "production content stretches from the HWND client area without independent model size bindings");
                Check(anchorsStable, "left resize keeps header buttons right-anchored and item icons at their fixed inset");
                File.WriteAllText(Path.Combine(dataDirectory, "header-resize-frames.json"), System.Text.Json.JsonSerializer.Serialize(headerFrames));
                Check(headerFrameError <= 1 / scale, $"header buttons never visit an intermediate old-window position (maximum error {headerFrameError})");
                Check(wallpaperStable, "translucent fill pixels stay unchanged during left resize");
                await Render();
                Check(SampleBackground().Zip(wallpaperPixels).All(pair => Math.Abs(pair.First - pair.Second) <= 1),
                    "ending resize does not replace the solid background");
                resizePhase = "Right"; resizeMessages.Clear(); var rightOrigin = panel.Bounds; var rightPixels = SampleBackground(); var rightBrush = background.Background;
                control.BeginResize(PanelEdge.Right, new(500, 500));
                for (var step = 1; step <= 12; step++) { control.ResizeAtCursor(new(500 - step * 2 * scale, 500)); await Render(); }
                control.CompleteResize(); await Render();
                Check(ReferenceEquals(rightBrush, background.Background) && SampleBackground().SequenceEqual(rightPixels) && panel.X == rightOrigin.X,
                    "right resize retains the same translucent fill without a secondary image surface");
                Check(resizeMessages.Count == 0 && !window.IsPanelResizing && !workspace.IsLayoutInteracting,
                    "completed resize releases renderer synchronization and deferred work");
                foreach (var edge in new[] { PanelEdge.Left, PanelEdge.Right })
                {
                    resizePhase = "Rapid" + edge; control.BeginResize(edge, new(500, 500));
                    for (var step = 0; step < 20; step++) control.ResizeAtCursor(new(500 + (step % 2 == 0 ? 50 : -40) * scale, 500));
                    control.CompleteResize(); await Render();
                }
                File.WriteAllText(Path.Combine(dataDirectory, "header-resize-frames.json"), System.Text.Json.JsonSerializer.Serialize(headerFrames));
                Check(headerFrameError <= 1 / scale && headerFrames.Count >= 64,
                    $"left and right header buttons retain their respective anchors through slow and rapid bidirectional resize frames (maximum error {headerFrameError})");
                File.WriteAllText(Path.Combine(dataDirectory, "header-resize-summary.json"), System.Text.Json.JsonSerializer.Serialize(new
                    { Buttons = headerButtons.Length, Frames = headerFrames.Count, MaximumError = headerFrameError, NativeScale = scale }));
            }
            finally { hwndSource.RemoveHook(ObservePosition); control.LayoutUpdated -= layoutHeader; CompositionTarget.Rendering -= TrackHeader; }
            panel.CommitGeometry(display.Id, geometryBefore, 1200, 700); await Render();
            var nativeFrames = new List<object>(); var nativeEcho = false; var nativeMetadataEcho = false; var nativeDimensions = true; var nativeAnchors = true;
            var nativePixels = SampleBackground(); var nativeBackgroundStable = true; var nativeResizes = 0;
            var sizingOrigin = panel.Bounds;
            foreach (var side in new[] { 1, 2, 3, 6 })
            {
                var previousRenderer = hwndSource.CompositionTarget.RenderMode;
                WindowPlacement.SetInteractiveResize(window.Handle, true);
                Check(window.IsPanelResizing && workspace.IsLayoutInteracting, $"native sizing-loop entry pauses work for edge {side}");
                Check(hwndSource.CompositionTarget.RenderMode == previousRenderer,
                    $"native sizing never switches the window renderer on entry for edge {side}");
                try
                {
                    for (var step = 1; step <= 12; step++)
                    {
                        var delta = step % 2 == 0 ? 30 : -20;
                        var raw = side switch
                        {
                            1 => sizingOrigin with { X = sizingOrigin.X + delta, Width = sizingOrigin.Width - delta },
                            2 => sizingOrigin with { Width = sizingOrigin.Width + delta },
                            3 => sizingOrigin with { Y = sizingOrigin.Y + delta, Height = sizingOrigin.Height - delta },
                            _ => sizingOrigin with { Height = sizingOrigin.Height + delta }
                        };
                        var beforeConstraint = WindowPlacement.Read(window.Handle);
                        var modelBeforeConstraint = panel.Bounds; var brushBeforeConstraint = background.Background;
                        var proposed = new System.Drawing.Rectangle((int)Math.Round(raw.X * scale), (int)Math.Round(raw.Y * scale),
                            (int)Math.Round(raw.Width * scale), (int)Math.Round(raw.Height * scale));
                        var requested = WindowPlacement.ReplaySizing(window.Handle, side, proposed);
                        nativeEcho |= WindowPlacement.Read(window.Handle) != beforeConstraint;
                        nativeMetadataEcho |= panel.Bounds != modelBeforeConstraint || !ReferenceEquals(brushBeforeConstraint, background.Background);
                        WindowPlacement.Apply(window.Handle, requested); await Render(); nativeResizes++;
                        var nativeRect = WindowPlacement.Read(window.Handle); var client = WindowPlacement.ReadClient(window.Handle);
                        var error = headerButtons.Select((button, index) => ButtonError(button, index, client.Width / scale)).Select(Math.Abs).Max();
                        nativeDimensions &= nativeRect == requested && client.Size == nativeRect.Size
                            && Math.Abs(control.ActualWidth - client.Width / scale) <= 1 / scale
                            && Math.Abs(control.ActualHeight - client.Height / scale) <= 1 / scale;
                        nativeAnchors &= error <= 1 / scale;
                        nativeBackgroundStable &= SampleBackground().Zip(nativePixels).All(pair => Math.Abs(pair.First - pair.Second) <= 1);
                        nativeFrames.Add(new { Side = side, Native = nativeRect, Client = client, ContentWidth = control.ActualWidth,
                            ContentHeight = control.ActualHeight, HeaderError = error, ClearAlpha = hwndSource.CompositionTarget.BackgroundColor.A });
                    }
                }
                finally { WindowPlacement.SetInteractiveResize(window.Handle, false); }
                Check(hwndSource.CompositionTarget.RenderMode == previousRenderer,
                    $"native sizing never switches the window renderer on exit for edge {side}");
                panel.CommitGeometry(display.Id, sizingOrigin, 1200, 700); await Render();
            }
            File.WriteAllText(Path.Combine(dataDirectory, "native-sizing-frames.json"), System.Text.Json.JsonSerializer.Serialize(nativeFrames));
            Check(!nativeEcho, "WM_SIZING constrains metadata without recursively repositioning its own native window");
            Check(!nativeMetadataEcho, "WM_SIZING never publishes future content dimensions or wallpaper before Windows applies them");
            Check(nativeDimensions && nativeResizes == 48, "native frame client area background and content keep identical extents on all four edges");
            Check(nativeAnchors && nativeBackgroundStable, "native resizing keeps all header buttons aligned and solid fill unchanged");
            WindowPlacement.SetInteractiveResize(window.Handle, true);
            var temporary = window.ConstrainNativeResize(1, sizingOrigin with { X = sizingOrigin.X + 50, Width = sizingOrigin.Width - 50 });
            WindowPlacement.Apply(window.Handle, new((int)(temporary.X * scale), (int)(temporary.Y * scale), (int)(temporary.Width * scale), (int)(temporary.Height * scale)));
            WindowPlacement.Apply(window.Handle, new((int)(sizingOrigin.X * scale), (int)(sizingOrigin.Y * scale), (int)(sizingOrigin.Width * scale), (int)(sizingOrigin.Height * scale)));
            WindowPlacement.SetInteractiveResize(window.Handle, false); await Render();
            Check(panel.Bounds == sizingOrigin && !window.IsPanelResizing && !workspace.IsLayoutInteracting, "cancelled native resizing commits the restored original rectangle and releases work");
            workspace.CreatePanel("对齐参考", display.Id, new(920, 80));
            var neighbor = workspace.Panels.Last(); neighbor.CommitGeometry(display.Id, new(920, 80, 260, 540), 1200, 700);
            control.BeginResize(PanelEdge.Bottom, new(100, 100)); control.ResizeAtCursor(new(100, 100 - 4 * scale));
            Check(panel.Y == 90 && panel.Y + panel.Height == 620, "bottom border gesture aligns with the neighboring panel");
            control.ResizeAtCursor(new(100, 100 - 40 * scale)); control.CompleteResize(); await Render();
            Check(panel.Height == 500 && !workspace.IsLayoutInteracting, "resize gesture pulls away from alignment using its fixed origin");
            workspace.Service.DeletePanel(neighbor.Id); workspace.RebuildPanels();
            var expanded = panel.Bounds; var membership = panel.Active.ItemIds.ToArray();
            panel.ToggleCollapsed(1200, 700); await Render();
            Check(WindowPlacement.Read(window.Handle).Height == (int)(Panel.CollapsedHeight * scale) && !panel.CanResize,
                "collapsed native window shrinks to its header without edge resizing");
            window.RunMoveGesture(() => WindowPlacement.Apply(window.Handle, new((int)(panel.X * scale), (int)(640 * scale),
                (int)(panel.Width * scale), (int)(Panel.CollapsedHeight * scale))));
            await workspace.RefreshAsync();
            Check(panel.Y == 640 && panel.Bounds.Height == expanded.Height && membership.SequenceEqual(panel.Active.ItemIds),
                "moving and refreshing a folded partition preserve full height and grouped ownership");
            panel.ToggleCollapsed(1200, 700); await Render();
            Check(panel.Height == expanded.Height && WindowPlacement.Read(window.Handle).Height == (int)(expanded.Height * scale)
                && rows.SequenceEqual(panel.Rows), "expansion restores native geometry and existing list rows");
            window.RunMoveGesture(() => { });
            Check(!workspace.IsLayoutInteracting && !window.IsLayoutInteracting, "cancelled movement releases interaction state");
            var failed = false;
            try { window.RunMoveGesture(() => throw new IOException("test failure")); } catch (IOException) { failed = true; }
            Check(failed && !workspace.IsLayoutInteracting && !window.IsLayoutInteracting && control.CacheMode is null,
                "failed movement releases pause without leaving a bitmap cache");
            workspace.CreatePanel("合并目标", display.Id, new(900, 50)); var target = workspace.Panels.Last();
            workspace.CreatePanel("拖动标题", display.Id, new(40, 40)); var source = workspace.Panels.Last();
            var sourceTab = source.Active.Id; var sourceWindow = new PanelWindow(workspace, source, display);
            try
            {
                sourceWindow.Show(); await Render();
                var mergePoint = new PointD((target.X + 90) * scale, (target.Y + 20) * scale);
                var rejectedPoints = new[] { new PointD(target.X + 30, target.Y + 80), new(target.X + 1, target.Y + 20),
                    new(target.X + 30, target.Y + 1), new(target.X + 20, target.Y + 20), new(target.X + 46, target.Y + 20),
                    new(target.X + target.Width - 35, target.Y + 20) };
                Check(rejectedPoints.All(point => !sourceWindow.MergeTitleAt(new(point.X * scale, point.Y * scale)))
                    && workspace.Panels.Contains(source), "content edges and header action buttons never trigger partition merging");
                target.ToggleLocked();
                Check(!sourceWindow.MergeTitleAt(mergePoint), "locked target refuses title merging"); target.ToggleLocked();
                workspace.PreviewMerge(target.Id);
                Check(target.IsMergeTarget && !source.IsMergeTarget, "title drag highlights only its merge target");
                Check(sourceWindow.MergeTitleAt(mergePoint) && target.Model.CollectionIds.Contains(sourceTab)
                    && workspace.Panels.All(p => p.Id != source.Id), "single partition title drop merges only inside the target title strip");
            }
            finally { sourceWindow.CloseForSession(); workspace.EndDragFeedback(); }
            var floatingWindows = new List<PanelWindow>();
            PanelWindow OpenFloating(PanelViewModel model, PhysicalDisplay screen)
            {
                var floating = new PanelWindow(workspace, model, screen, OpenFloating);
                floating.SetBackdrop(window.Backdrop); floating.Show(); floating.UpdateLayout(); floatingWindows.Add(floating); return floating;
            }
            var targetWindow = new PanelWindow(workspace, target, display, OpenFloating);
            try
            {
                targetWindow.Show(); await Render();
                targetWindow.DetachTabAt(sourceTab, new(80 * scale, 80 * scale)); await Render();
                var detached = workspace.Panels.Single(p => p.Model.CollectionIds.Contains(sourceTab));
                Check(detached.Id != target.Id && detached.Model.CollectionIds.Count == 1, "merged title tab detaches to an independent partition");
                Check(!((PanelControl)targetWindow.Content).DropCollection(sourceTab, new(30, 100)), "OLE tab drops in the content area refuse merging");
                Check(((PanelControl)targetWindow.Content).DropCollection(sourceTab, new(90, 20)) && target.Model.CollectionIds.Contains(sourceTab),
                    "detached tab merges only when released in another partition title area");
                target.CommitGeometry(display.Id, new(0, 0, 700, 700), 1200, 700);
                var fullHeightBounds = target.Bounds;
                var edgePointer = new PointD(1100 * scale, 680 * scale); var edgeGrab = new PointD(80, 18);
                var anchored = false; var compact = false;
                Check(PanelWindow.DetachedTitleGrab(new(580, 18), 420).X == 315
                    && PanelWindow.DetachedTitleGrab(edgeGrab, 420) == edgeGrab,
                    "long title grabs stay in the compact title viewport without changing normal grabs");
                Check(targetWindow.RunTabGesture(sourceTab, edgePointer, edgeGrab, floating =>
                {
                    compact = floating.Panel.Width == 420 && floating.Panel.Bounds.Height == 440;
                    floating.AlignDetachedTitle(edgePointer, edgeGrab);
                    var rectangle = WindowPlacement.Read(floating.Handle);
                    anchored = Math.Abs(rectangle.X + edgeGrab.X * scale - edgePointer.X) <= 1
                        && Math.Abs(rectangle.Y + edgeGrab.Y * scale - edgePointer.Y) <= 1;
                    return floating.RunMoveGesture(() => { });
                }), "a full-height merged partition detaches its category successfully near the screen edge");
                var edgeWindow = floatingWindows.Last();
                Check(compact && anchored && target.Bounds == fullHeightBounds,
                    "detached window is compact and holds its title under the pointer during the move");
                Check(edgeWindow.Panel.Y + edgeWindow.Panel.Height <= display.Logical.WorkArea.Height
                    && edgeWindow.Panel.X + edgeWindow.Panel.Width <= display.Logical.WorkArea.Width,
                    "detached window returns inside the work area after release");
                workspace.Service.MoveCollection(sourceTab, target.Id); workspace.RebuildPanels(); edgeWindow.CloseForSession();
                target.CommitGeometry(display.Id, new(700, 50, 420, 440), 1200, 700);
                var targetBounds = target.Bounds; var collection = workspace.Service.GetCollection(sourceTab);
                var tabItems = collection.ItemIds.ToArray(); var beforeReads = catalog.Reads; var beforeSaves = store.Saves;
                var createdBeforeRelease = false;
                Check(targetWindow.RunTabGesture(sourceTab, new(480 * scale, 240 * scale), new(36, 18), floating =>
                {
                    createdBeforeRelease = floating.IsVisible && floating.Panel.Model.CollectionIds.SequenceEqual([sourceTab])
                        && !target.Model.CollectionIds.Contains(sourceTab) && workspace.IsLayoutInteracting;
                    return floating.RunMoveGesture(() => WindowPlacement.Apply(floating.Handle,
                        new((int)(300 * scale), (int)(120 * scale), (int)(floating.Panel.Width * scale), (int)(floating.Panel.Height * scale))));
                }), "dragging one merged title starts a real partition gesture without waiting for a desktop drop");
                var freeWindow = floatingWindows.Last();
                Check(createdBeforeRelease && workspace.Panels.Contains(freeWindow.Panel) && target.Bounds == targetBounds
                    && freeWindow.Panel.X == 300 && freeWindow.Panel.Y == 120,
                    "releasing a detached title in desktop space keeps the new partition at its final location");
                Check(ReferenceEquals(collection, workspace.Service.GetCollection(sourceTab)) && collection.ItemIds.SequenceEqual(tabItems)
                    && catalog.Reads == beforeReads && store.Saves == beforeSaves && !workspace.IsLayoutInteracting,
                    "tab tear-off retains identity and membership without catalog or database work during the gesture");
                workspace.Service.MoveCollection(sourceTab, target.Id); workspace.RebuildPanels(); freeWindow.CloseForSession();
                var mergeCursor = new PointD((target.X + 90) * scale, (target.Y + 20) * scale);
                Check(targetWindow.RunTabGesture(sourceTab, new(480 * scale, 240 * scale), new(36, 18), floating =>
                {
                    var overlapping = new RectD(target.X + 5, target.Y + 5, floating.Panel.Width, floating.Panel.Height);
                    Check(floating.PreviewMove(overlapping, display, mergeCursor) == overlapping && target.IsMergeTarget,
                        "inside a merge target the partition follows the pointer without competing edge snapping");
                    return floating.MergeTitleAt(mergeCursor);
                }) && target.Model.CollectionIds.Contains(sourceTab) && !floatingWindows.Last().IsVisible,
                    "dragged title merges on release and immediately closes its temporary independent window");
                var order = target.Model.CollectionIds.ToArray(); var activeTab = target.Model.ActiveCollectionId;
                Check(!targetWindow.RunTabGesture(sourceTab, new(480 * scale, 240 * scale), new(36, 18), _ => false)
                    && target.Model.CollectionIds.SequenceEqual(order) && target.Model.ActiveCollectionId == activeTab
                    && !floatingWindows.Last().IsVisible && !workspace.IsLayoutInteracting,
                    "cancelled title drag restores the exact original tab order and selected category");
                var errorHandled = false;
                try { targetWindow.RunTabGesture(sourceTab, new(480 * scale, 240 * scale), new(36, 18), _ => throw new IOException("test drag failure")); }
                catch (IOException) { errorHandled = true; }
                Check(errorHandled && target.Model.CollectionIds.SequenceEqual(order) && !workspace.IsLayoutInteracting
                    && !floatingWindows.Last().IsVisible, "failed title drag rolls back metadata and closes the floating partition");
                var failedFactory = new PanelWindow(workspace, target, display, (_, _) => throw new IOException("test window creation failure"));
                try
                {
                    var refused = false;
                    try { failedFactory.RunTabGesture(sourceTab, new(480 * scale, 240 * scale), new(36, 18), _ => true); }
                    catch (IOException) { refused = true; }
                    Check(refused && target.Model.CollectionIds.SequenceEqual(order) && !workspace.IsLayoutInteracting
                        && workspace.Panels.All(p => p.Id == target.Id || !p.Model.CollectionIds.Contains(sourceTab)),
                        "failed floating-window creation restores tab ownership without leaving an empty partition");
                }
                finally { failedFactory.CloseForSession(); }
            }
            finally { foreach (var floating in floatingWindows) floating.CloseForSession(); targetWindow.CloseForSession(); }
            workspace.Service.DeletePanel(target.Id); workspace.RebuildPanels();
            var interruptedWindow = new PanelWindow(workspace, panel, display);
            try
            {
                interruptedWindow.Show(); await Render(); WindowPlacement.SetInteractiveResize(interruptedWindow.Handle, true);
                var interruptedPresentation = interruptedWindow.LiveResize;
                interruptedWindow.CloseForSession();
                Check(!interruptedWindow.IsPanelResizing && !workspace.IsLayoutInteracting
                    && interruptedPresentation is { IsDisposed: true, Handle: 0 },
                    "closing a partition during resize releases renderer and workspace interaction state");
            }
            finally { interruptedWindow.CloseForSession(); }
        }
        finally { window.CloseForSession(); }
    }
    private static void Capture(FrameworkElement control, string path)
    {
        var image = new RenderTargetBitmap((int)control.ActualWidth, (int)control.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(control); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path); encoder.Save(file);
    }
    private static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); if (child is T match) yield return match;
            foreach (var descendant in Children<T>(child)) yield return descendant;
        }
    }
}
