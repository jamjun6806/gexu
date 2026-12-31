using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Core;
using Organizer.Persistence;
using Organizer.Windows;

namespace Organizer.App;

public partial class App : Application
{
    // Tracing is opt-in. Recovery journals and error reporting are always active.
    internal static bool TraceInteractions { get; } = Environment.GetEnvironmentVariable("GEXU_TRACE") == "1";
    private Mutex? _mutex;
    private EventWaitHandle? _newPanel;
    private RegisteredWaitHandle? _newPanelWait;
    private EventWaitHandle? _quitRequest;
    private RegisteredWaitHandle? _quitWait;
    private SqliteWorkspaceStore? _store;
    private StaExecutor? _sta;
    private StaExecutor? _iconSta;
    private WorkspaceViewModel? _workspace;
    private DesktopSession? _session;
    private TrayIcon? _tray;
    private string _dataDirectory = "";
    private bool _quitting;
    private Channel<string>? _dragTrace;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var preview = e.Args.Contains("--preview") || e.Args.Contains("--demo");
        var smoke = e.Args.Contains("--smoke");
        if (smoke && !e.Args.Contains("--demo")) { Shutdown(2); return; }
        if (smoke && !e.Args.Contains("--default-render")) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var dataIndex = Array.IndexOf(e.Args, "--data-dir");
        var dataRoot = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.mode"))
            ? Path.Combine(AppContext.BaseDirectory, "data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gexu");
        _dataDirectory = dataIndex >= 0 && dataIndex + 1 < e.Args.Length ? Path.GetFullPath(e.Args[dataIndex + 1]) : Path.Combine(dataRoot, e.Args.Contains("--demo") ? "Demo" : preview ? "Preview" : "Desktop");
        var mutexName = "Local\\Gexu.Desktop." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_dataDirectory)))[..16];
        _mutex = new(true, mutexName, out var created);
        if (!created)
        {
            if (e.Args.Contains("--quit"))
                try { using var request = EventWaitHandle.OpenExisting(mutexName + ".Quit"); request.Set(); } catch (WaitHandleCannotBeOpenedException) { }
            if (e.Args.Contains("--new-panel"))
                try { using var request = EventWaitHandle.OpenExisting(mutexName + ".NewPanel"); request.Set(); } catch (WaitHandleCannotBeOpenedException) { }
            _mutex.Dispose(); _mutex = null; Shutdown(); return;
        }
        if (e.Args.Contains("--quit")) { _mutex.ReleaseMutex(); _mutex.Dispose(); _mutex = null; Shutdown(); return; }
        _quitRequest = new(false, EventResetMode.AutoReset, mutexName + ".Quit");
        _quitWait = ThreadPool.RegisterWaitForSingleObject(_quitRequest, (_, _) => Dispatcher.BeginInvoke(Quit), null, Timeout.Infinite, false);
        _newPanel = new(false, EventResetMode.AutoReset, mutexName + ".NewPanel");
        _newPanelWait = ThreadPool.RegisterWaitForSingleObject(_newPanel, (_, _) => Dispatcher.BeginInvoke(CreatePanel), null, Timeout.Infinite, false);
        Directory.CreateDirectory(_dataDirectory);
        DispatcherUnhandledException += async (_, args) =>
        {
            args.Handled = true; Log(args.Exception);
            try { if (_session is not null) await _session.StopAsync(); } catch (Exception error) { Log(error); }
            if (smoke) Quit(1); else if (!_quitting) MessageBox.Show(args.Exception.Message, "桌面分区已停止");
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            // Fatal exceptions can bypass the WPF dispatcher handler. Preserve
            // the actual error before attempting the desktop restoration path.
            try { Log(args.ExceptionObject as Exception ?? new Exception("Unhandled failure: " + args.ExceptionObject)); } catch { }
            try { _session?.Stop(); } catch (Exception error) { try { Log(error); } catch { } }
        };
        try
        {
            _store = new(Path.Combine(_dataDirectory, "workspace.db"));
            _sta = new(); var shell = new ShellActions(_sta);
            var service = new WorkspaceService(_store.Load());
            var nativeItems = preview ? null : new NativeShellItems(_sta, service.State.Collections.SelectMany(c => c.ItemIds));
            IDesktopCatalog catalog = e.Args.Contains("--demo") ? new DemoCatalog() : new DesktopCatalog(_sta, nativeItems);
            if (service.UpgradeAppearance())
            {
                _store.Export(Path.Combine(_dataDirectory, "workspace.before-gray-glass.bak"));
                _store.Save(service.State);
            }
            if (e.Args.Contains("--demo") && service.State.Panels.Count == 0) DemoCatalog.CreateWorkspace(service);
            _iconSta = new();
            _workspace = new(service, _store, catalog, shell, new(_iconSta));
            _workspace.ErrorDetail += Log;
            _workspace.Diagnostic += Log;
            _workspace.Error += message => { if (!smoke && !_quitting) MessageBox.Show(message, "格序"); };
            _session = new(_workspace, _dataDirectory, preview, nativeItems);
            _session.RecoveryExitRequested += () => Quit(1);
            _session.ExitRequested += Quit;
            if (!smoke) _session.SettingsRequested += ShowQuickMenu;
            if (!smoke) _tray = new(() => Dispatcher.BeginInvoke(CreatePanel), () => service.State.RunAtStartup, enabled => Dispatcher.BeginInvoke(() => SetStartup(enabled)), () => Dispatcher.BeginInvoke(Quit), () => Dispatcher.BeginInvoke(Quit), () => Dispatcher.BeginInvoke(OpenInbox), () => Dispatcher.BeginInvoke(SweepInbox), () => Dispatcher.BeginInvoke(SmartPartition));
            await _session.StartAsync();
            if (!preview && e.Args.Contains("--new-panel")) CreatePanel();
            if (smoke) { await SmokeAsync(e.Args); return; }
        }
        catch (Exception error) { Log(error); _session?.Stop(); if (!smoke) MessageBox.Show(error.Message, "格序启动失败"); Quit(1); }
    }
    private void CreatePanel()
    {
        if (_workspace is null || _session?.Active != true) return;
        var point = DesktopDropLocation.ReadIfDesktop();
        var display = point is null ? null : _workspace.Displays.FirstOrDefault(d => d.Bounds.Contains((int)point.X, (int)point.Y));
        _workspace.CreateDefaultPanel(display?.Id, point is not null && display is not null
            ? new((point.X - display.WorkingArea.X) / display.Scale, (point.Y - display.WorkingArea.Y) / display.Scale) : null);
    }
    private void SmartPartition()
    {
        if (_workspace is null || _session?.Active != true) return;
        var point = DesktopDropLocation.ReadIfDesktop();
        var display = point is null ? null : _workspace.Displays.FirstOrDefault(d => d.Bounds.Contains((int)point.X, (int)point.Y));
        _workspace.OpenSmartPartitionPreview(display?.Id, point is not null && display is not null
            ? new((point.X - display.WorkingArea.X) / display.Scale, (point.Y - display.WorkingArea.Y) / display.Scale) : null);
    }
    private void OpenInbox()
    {
        if (_workspace is null || _session?.Active != true) return;
        _workspace.EnsureInboxPanel();
    }
    private void SweepInbox()
    {
        if (_workspace is null || _session?.Active != true) return;
        _workspace.SweepDesktopToInbox(manual: true);
    }
    private void ShowQuickMenu()
    {
        if (_workspace is null) return;
        var menu = new System.Windows.Controls.ContextMenu();
        menu.Items.Add(MenuIcons.CreateItem("新建分区", CreatePanel, MenuIcons.NewPanel()));
        menu.Items.Add(MenuIcons.CreateItem("智能划分桌面", SmartPartition, MenuIcons.SmartPartition()));
        menu.Items.Add(MenuIcons.CreateItem("打开待整理区", OpenInbox, MenuIcons.Inbox()));
        menu.Items.Add(MenuIcons.CreateItem("立即收拢散落文件", SweepInbox, MenuIcons.Sweep()));
        menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(MenuIcons.CreateToggle("开机启动", _workspace.Service.State.RunAtStartup, () => SetStartup(!_workspace.Service.State.RunAtStartup)));
        menu.Items.Add(MenuIcons.CreateItem("退出桌面整理", Quit, MenuIcons.Exit(), danger: true));
        menu.IsOpen = true;
    }
    public void SetStartup(bool enabled)
    {
        if (_workspace is null) return;
        try { UserIntegration.SetStartup(enabled, Environment.ProcessPath!); _workspace.Service.State.RunAtStartup = enabled; _workspace.Changed(); }
        catch (Exception error) { _workspace.Report(error); }
    }
    private async Task SmokeAsync(string[] args)
    {
        var screenshotIndex = Array.IndexOf(args, "--screenshot");
        if (args.Contains("--ui-check")) await UiSmokeChecks.RunAsync(_workspace!, _session!, _store!, _dataDirectory);
        await Task.Delay(1800);
        if (_session?.Surfaces.FirstOrDefault() is not { } surface) throw new InvalidOperationException("展示层未启动。");
        surface.UpdateLayout();
        if (screenshotIndex >= 0 && screenshotIndex + 1 < args.Length)
        {
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bitmap.Render(surface);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.GetFullPath(args[screenshotIndex + 1])); encoder.Save(output);
        }
        var report = new { Success = _session.Active, Preview = _session.Preview, Panels = _workspace!.Panels.Count, Items = _workspace.Items.Count(), SurfaceCount = _session.Surfaces.Count, RenderedWidth = surface.ActualWidth, RenderedHeight = surface.ActualHeight, Checks = _session.UiChecks };
        File.WriteAllText(Path.Combine(_dataDirectory, "smoke.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Quit();
    }
    internal void TraceDrag(string detail)
    {
        if (!TraceInteractions) return;
        _dragTrace ??= StartDragTrace(Path.Combine(_dataDirectory, "drag-feedback.log"));
        _dragTrace.Writer.TryWrite(DateTimeOffset.Now.ToString("o") + " " + detail + Environment.NewLine);
    }
    private static Channel<string> StartDragTrace(string path)
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(128)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _ = Task.Run(async () =>
        {
            await foreach (var line in channel.Reader.ReadAllAsync())
            {
                try { File.AppendAllText(path, line); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        });
        return channel;
    }
    internal void TraceTitle(string detail)
    {
        if (!TraceInteractions) return;
        try { File.AppendAllText(Path.Combine(_dataDirectory, "title-interaction.log"), DateTimeOffset.Now.ToString("o") + " " + detail + Environment.NewLine); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    private void Log(Exception error) { try { File.AppendAllText(Path.Combine(_dataDirectory, "organizer.log"), DateTimeOffset.Now + " " + error + Environment.NewLine); } catch (IOException) { } }
    public void Quit() => Quit(0);
    private async void Quit(int exitCode)
    {
        if (_quitting) return; _quitting = true;
        try { if (_session is not null) await _session.DisposeAsync(); } catch (Exception error) { Log(error); }
        _dragTrace?.Writer.TryComplete();
        _tray?.Dispose(); _workspace?.Dispose(); _store?.Dispose(); _iconSta?.Dispose(); _sta?.Dispose();
        _newPanelWait?.Unregister(null); _newPanel?.Dispose();
        _quitWait?.Unregister(null); _quitRequest?.Dispose();
        _mutex?.ReleaseMutex(); _mutex?.Dispose(); Shutdown(exitCode);
    }
}

internal sealed class DemoCatalog : IDesktopCatalog
{
    public Task<IReadOnlyList<DesktopItem>> ReadAsync(CancellationToken cancellationToken = default)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string[] names = ["回收站", "快速笔记.txt", "本周工作.md", "需求清单.txt", "项目资料", "会议记录.md", "参考资料", "文件管理", "终端", "开发项目", "截图与素材", "临时文件"];
        var items = names.Select((name, i) => new DesktopItem("demo:" + i, i == 0 ? "::{645FF040-5081-101B-9F08-00AA002F954E}" : i % 3 == 0 ? windows : Path.Combine(windows, i % 2 == 0 ? "explorer.exe" : "System32\\notepad.exe"), name, i == 0 ? ItemKind.System : i is 4 or 6 or 9 or 10 ? ItemKind.Folder : ItemKind.Shortcut, new(18, 90 + i * 96))).ToArray();
        return Task.FromResult<IReadOnlyList<DesktopItem>>(items);
    }
    public static void CreateWorkspace(WorkspaceService service)
    {
        var work = service.CreatePanel("工作资料", "PREVIEW", new(165, 95, 445, 450)); work.View = ItemView.List;
        service.Assign(["demo:2", "demo:3", "demo:4", "demo:5", "demo:6"], work.ActiveCollectionId);
        service.AddCollection(work.Id, "常用"); service.AddCollection(work.Id, "归档"); work.ActiveCollectionId = work.CollectionIds[0];
        var tools = service.CreatePanel("开发工具", "PREVIEW", new(650, 95, 395, 330));
        service.Assign(["demo:7", "demo:8", "demo:9"], tools.ActiveCollectionId);
        service.AddCollection(tools.Id, "办公"); tools.ActiveCollectionId = tools.CollectionIds[0];
        var temp = service.CreatePanel("临时收纳", "PREVIEW", new(650, 448, 395, 200));
        service.Assign(["demo:10", "demo:11"], temp.ActiveCollectionId);
        service.State.Items["demo:0"] = new() { Id = "demo:0", MonitorId = "PREVIEW", Position = new(20, 90) };
        service.State.Items["demo:1"] = new() { Id = "demo:1", MonitorId = "PREVIEW", Position = new(20, 205) };
    }
}
