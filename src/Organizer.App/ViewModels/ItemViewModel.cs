using System.Windows.Media;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App.ViewModels;

public sealed class ItemViewModel : ObservableObject
{
    private DesktopItem _item;
    private bool _selected;
    private bool _nativePending;
    private ImageSource? _icon;
    private Task? _loading;
    private string? _loadedLocation;
    private bool? _recycleIconState;
    private bool? _recycleDesired;
    private int _recycleVersion;
    public ItemViewModel(DesktopItem item, ItemState state, bool missing = false) { _item = item; State = state; Missing = missing; }
    public DesktopItem Item => _item;
    public ItemState State { get; }
    public string Id => _item.Id;
    public string Name => Missing ? _item.Name + "（已失效）" : _item.Name;
    public string Location => _item.Location;
    public bool Missing { get; private set; }
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public bool IsNativePending { get => _nativePending; internal set => Set(ref _nativePending, value); }
    public ImageSource? Icon { get => _icon; private set => Set(ref _icon, value); }
    public double X => State.Position.X;
    public double Y => State.Position.Y;
    public string Detail => Missing ? "文件已移走或暂时不可用，可移出分组" : _item.Kind switch { ItemKind.System => "Windows 系统对象", ItemKind.Shortcut => "快捷方式 · " + Location, _ => Location };
    public void Update(DesktopItem item)
    {
        if (!Missing && _item == item) return;
        _item = item; Missing = false;
        if (_loadedLocation != item.Location) Icon = null;
        Notify(nameof(Name)); Notify(nameof(Location)); Notify(nameof(Missing)); Notify(nameof(Detail));
    }
    public void MarkMissing()
    {
        if (Missing) return;
        Missing = true; IsSelected = false; Icon = null; _loadedLocation = null;
        Notify(nameof(Name)); Notify(nameof(Missing)); Notify(nameof(Detail));
    }
    public void Move(string monitor, PointD point) { State.MonitorId = monitor; State.Position = point; Notify(nameof(X)); Notify(nameof(Y)); }
    public Task LoadIconAsync(IconProvider provider)
    {
        if (Item.Kind == ItemKind.System && IconProvider.IsRecycleBin(Location)) return Task.CompletedTask;
        if (Missing || _loadedLocation == Location && Icon is not null) return Task.CompletedTask;
        return _loading is { IsCompleted: false } ? _loading : _loading = LoadAsync(provider);
    }
    internal async Task UpdateRecycleIconAsync(IconProvider provider, bool full)
    {
        if (Missing || !IconProvider.IsRecycleBin(Location) || _recycleDesired == full) return;
        if (_recycleIconState == full && Icon is not null)
        {
            if (_recycleDesired.HasValue) { _recycleVersion++; _recycleDesired = null; }
            return;
        }
        _recycleDesired = full; var version = ++_recycleVersion;
        try
        {
            var bytes = await provider.RecycleBinIconAsync(full);
            if (bytes is null) return;
            var bitmap = await DecodedIconCache.GetAsync(bytes);
            if (Missing || version != _recycleVersion || !IconProvider.IsRecycleBin(Location)) return;
            Icon = bitmap; _recycleIconState = full;
        }
        catch (Exception e) when (e is IOException or System.Runtime.InteropServices.ExternalException or ObjectDisposedException or ArgumentException or NotSupportedException) { }
        finally { if (version == _recycleVersion) _recycleDesired = null; }
    }
    private async Task LoadAsync(IconProvider provider)
    {
        var location = Location;
        try
        {
            var bytes = await provider.GetAsync(location, Item.Kind);
            if (bytes is null || Missing || location != Location) return;
            var bitmap = await DecodedIconCache.GetAsync(bytes);
            if (Missing || location != Location) return;
            Icon = bitmap; _loadedLocation = location;
        }
        catch (Exception e) when (e is IOException or System.Runtime.InteropServices.ExternalException or ObjectDisposedException or ArgumentException or NotSupportedException) { }
    }
}
