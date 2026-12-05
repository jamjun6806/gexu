using System.Windows;
using System.Windows.Threading;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Windows;

namespace Organizer.App;

/// <summary>Normal sessions use native desktop plus panel windows. Full surfaces are preview-only.</summary>
public sealed class DesktopSession : IDisposable, IAsyncDisposable
{
    private readonly List<SurfaceWindow> _surfaces = [];
    private readonly NativePanelSession? _native;
    private bool _disposed;
    public WorkspaceViewModel Workspace { get; }
    public bool Preview { get; }
    public bool Active => Preview ? _surfaces.Count > 0 : _native?.Active == true;
    public IReadOnlyList<SurfaceWindow> Surfaces => _surfaces;
    internal IReadOnlyList<string> UiChecks { get; set; } = [];
    public event Action? SettingsRequested;
    public event Action? ModeChanged;
    internal event Action? RecoveryExitRequested;
    internal event Action? ExitRequested;
    public DesktopSession(WorkspaceViewModel workspace, string dataDirectory, bool preview, NativeShellItems? nativeItems = null)
    {
        Workspace = workspace; Preview = preview;
        if (!preview) _native = new(workspace, dataDirectory, nativeItems ?? throw new ArgumentNullException(nameof(nativeItems)));
        if (_native is not null) _native.RecoveryExitRequested += () => RecoveryExitRequested?.Invoke();
        if (_native is not null) _native.ExitRequested += () => ExitRequested?.Invoke();
    }
    public async Task StartAsync()
    {
        if (_disposed || Active) return;
        if (_native is not null) { await _native.StartAsync(); ModeChanged?.Invoke(); return; }
        var display = new PhysicalDisplay("PREVIEW", new(0, 0, 1200, 700), new(0, 0, 1200, 700), 1);
        Workspace.SetDisplays([display]); await Workspace.RefreshAsync();
        if (_disposed) return;
        var surface = new SurfaceWindow(Workspace, display, true);
        surface.SettingsRequested += () => SettingsRequested?.Invoke();
        surface.RestoreRequested += () => { Stop(); SettingsRequested?.Invoke(); };
        _surfaces.Add(surface); surface.Show(); surface.SetBackdrop(FrostedBackdrop.Demo(surface.SurfaceWidth, surface.SurfaceHeight));
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        ModeChanged?.Invoke();
    }
    public void Stop() => _ = StopAsync();
    public async Task StopAsync()
    {
        if (_native is not null) await _native.StopAsync();
        foreach (var surface in _surfaces.ToArray()) surface.Close(); _surfaces.Clear();
        Workspace.Save(); ModeChanged?.Invoke();
    }
    public void Dispose() => _ = DisposeAsync();
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return; _disposed = true;
        if (_native is not null) await _native.DisposeAsync(); else await StopAsync();
    }
}
