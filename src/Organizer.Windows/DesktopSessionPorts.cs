using Organizer.Core;

namespace Organizer.Windows;

public interface INativeDesktopItems
{
    Task EnsureSupportedAsync(string directory);
    void SetJournal(Action<IReadOnlyList<NativeDesktopEntry>> journal);
    Task ApplyAsync(IEnumerable<string> groups);
    Task RestoreAsync();
    Task PlaceAsync(IEnumerable<string> ids, PointD point);
    Task<bool> RestoreLeaseAsync(string path);
}
public interface IDesktopSurfaceHost : IDisposable
{
    void Prepare(string path);
    void RecordNativeItems(IReadOnlyList<NativeDesktopEntry> items);
    void Attach(nint window, System.Drawing.Rectangle bounds);
    void RemoveSurface(nint window);
    void PromoteSurface(nint window);
    void MaintainDesktopOrder();
    bool IsHealthy();
    void Commit();
    void Release(bool restored);
}
public interface IRecoveryWatch : IDisposable
{
    bool IsAlive { get; }
    void Detach();
}
