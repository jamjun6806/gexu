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
    private IconProvider? _iconProvider;
    private int _iconConsumers;
    private CancellationTokenSource? _iconRequest;
    private bool? _recycleFull;
    private bool? _displayedRecycleFull;
    private Guid? _suggestedCollectionId;
    private string? _suggestedCollectionName;
    private string? _suggestionReason;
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
    public Guid? SuggestedCollectionId => _suggestedCollectionId;
    public string? SuggestedCollectionName => _suggestedCollectionName;
    public string? SuggestionReason => _suggestionReason;
    public bool HasSuggestion => _suggestedCollectionId.HasValue && !string.IsNullOrEmpty(_suggestedCollectionName);
    public string SuggestionLabel => HasSuggestion ? "→ " + _suggestedCollectionName : "归入 ▾";
    public string SuggestionTooltip => HasSuggestion
        ? $"{_suggestionReason}（点击直接转入「{_suggestedCollectionName}」）"
        : "选择目标分类（系统会记住这次归类习惯）";
    internal void SetSuggestion(ClassificationSuggestion? suggestion)
    {
        var id = suggestion?.CollectionId;
        var name = suggestion?.CollectionName;
        var reason = suggestion?.Reason;
        if (_suggestedCollectionId == id && _suggestedCollectionName == name && _suggestionReason == reason) return;
        _suggestedCollectionId = id;
        _suggestedCollectionName = name;
        _suggestionReason = reason;
        Notify(nameof(SuggestedCollectionId));
        Notify(nameof(SuggestedCollectionName));
        Notify(nameof(SuggestionReason));
        Notify(nameof(HasSuggestion));
        Notify(nameof(SuggestionLabel));
        Notify(nameof(SuggestionTooltip));
    }
    public double X => State.Position.X;
    public double Y => State.Position.Y;
    public string Detail => Missing ? "文件已移走或暂时不可用，可移出分组" : _item.Kind switch { ItemKind.System => "Windows 系统对象", ItemKind.Shortcut => "快捷方式 · " + Location, _ => Location };
    public void Update(DesktopItem item)
    {
        if (!Missing && _item == item) return;
        var identityChanged = _item.Location != item.Location || _item.Kind != item.Kind;
        var reload = Missing || identityChanged;
        _item = item; Missing = false;
        if (identityChanged) _recycleFull = null;
        if (reload) _ = RequestIconAsync();
        Notify(nameof(Name)); Notify(nameof(Location)); Notify(nameof(Missing)); Notify(nameof(Detail));
    }
    public void MarkMissing()
    {
        if (Missing) return;
        Missing = true; IsSelected = false; _recycleFull = null;
        _ = RequestIconAsync();
        Notify(nameof(Name)); Notify(nameof(Missing)); Notify(nameof(Detail));
    }
    public void Move(string monitor, PointD point) { State.MonitorId = monitor; State.Position = point; Notify(nameof(X)); Notify(nameof(Y)); }
    internal Task AcquireIconAsync(IconProvider provider)
    {
        if (++_iconConsumers != 1) return Task.CompletedTask;
        _iconProvider = provider;
        return RequestIconAsync();
    }

    internal void ReleaseIcon()
    {
        if (--_iconConsumers != 0) return;
        _iconProvider = null;
        CancelIconRequest();
        _displayedRecycleFull = null;
        Icon = null;
    }

    internal Task UpdateRecycleIconAsync(bool full)
    {
        if (Missing || !IconProvider.IsRecycleBin(Location)) return Task.CompletedTask;
        var changed = _recycleFull != full;
        _recycleFull = full;
        if (_displayedRecycleFull == full) { CancelIconRequest(); return Task.CompletedTask; }
        if (!changed && _iconRequest is not null) return Task.CompletedTask;
        return RequestIconAsync(keepCurrent: true);
    }

    private void CancelIconRequest()
    {
        var request = _iconRequest;
        _iconRequest = null;
        request?.Cancel();
    }

    private Task RequestIconAsync(bool keepCurrent = false)
    {
        CancelIconRequest();
        if (!keepCurrent) { _displayedRecycleFull = null; Icon = null; }
        if (Missing || _iconProvider is not { } provider) return Task.CompletedTask;
        var recycle = Item.Kind == ItemKind.System && IconProvider.IsRecycleBin(Location);
        if (recycle && !_recycleFull.HasValue) return Task.CompletedTask;
        var request = new CancellationTokenSource();
        _iconRequest = request;
        return LoadIconAsync(provider, Location, Item.Kind, recycle ? _recycleFull : null, request);
    }

    private async Task LoadIconAsync(IconProvider provider, string location, ItemKind kind, bool? recycleFull,
        CancellationTokenSource request)
    {
        var cancellationToken = request.Token;
        try
        {
            var bytes = recycleFull is { } full
                ? await provider.RecycleBinIconAsync(full, cancellationToken)
                : await provider.GetAsync(location, kind, cancellationToken);
            if (bytes is null || cancellationToken.IsCancellationRequested) return;
            var bitmap = await DecodedIconCache.GetAsync(bytes);
            if (cancellationToken.IsCancellationRequested) return;
            _displayedRecycleFull = recycleFull;
            Icon = bitmap;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or System.Runtime.InteropServices.ExternalException or ObjectDisposedException or ArgumentException or NotSupportedException) { }
        finally
        {
            if (ReferenceEquals(_iconRequest, request)) _iconRequest = null;
            request.Dispose();
        }
    }
}
