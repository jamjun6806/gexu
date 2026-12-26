namespace Organizer.Core;

public enum ItemKind { File, Folder, Shortcut, System }
public enum ItemView { Icons, List }
public sealed record PointD(double X, double Y);
public sealed record RectD(double X, double Y, double Width, double Height);
public sealed record DisplayInfo(string Id, RectD WorkArea, double Scale);
public sealed record DesktopItem(string Id, string Location, string Name, ItemKind Kind, PointD? OriginalPosition = null);

public sealed class Panel
{
    public const double CollapsedHeight = 38;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string MonitorId { get; set; } = "";
    public RectD Bounds { get; set; } = new(180, 80, 420, 440);
    public List<Guid> CollectionIds { get; set; } = [];
    public Guid ActiveCollectionId { get; set; }
    public string Color { get; set; } = "#1E1E1E";
    public double Opacity { get; set; } = 0.42;
    public double FontSize { get; set; } = 13;
    public double IconSize { get; set; } = 24;
    public bool Locked { get; set; }
    public bool IsCollapsed { get; set; }
    public ItemView View { get; set; } = ItemView.List;
}

public sealed class Collection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "新分类";
    public List<string> ItemIds { get; set; } = [];
}

public sealed class ItemState
{
    public string Id { get; set; } = "";
    public string LastLocation { get; set; } = "";
    public PointD Position { get; set; } = new(16, 16);
    public string MonitorId { get; set; } = "";
}

public sealed class Workspace
{
    public int FormatVersion { get; set; } = 1;
    public int AppearanceVersion { get; set; }
    public List<Panel> Panels { get; set; } = [];
    public List<Collection> Collections { get; set; } = [];
    public Dictionary<string, ItemState> Items { get; set; } = new(StringComparer.Ordinal);
    public bool RunAtStartup { get; set; }
}

public enum FileAction { Copy, Move, Rename, Delete, NewFolder }
public sealed record FileRequest(FileAction Action, IReadOnlyList<string> Sources, string? Destination = null, string? Name = null);
public sealed record OperationResult(bool Success, bool Cancelled, string? Error = null);
public enum DesktopMenuCommand { None, SystemCommand, NewPanel, ToggleStartup, Exit }

public interface IWorkspaceStore { Workspace Load(); void Save(Workspace workspace); void Export(string path); void Import(string path); }
public interface IDesktopCatalog { Task<IReadOnlyList<DesktopItem>> ReadAsync(CancellationToken cancellationToken = default); }
public interface IShellActions
{
    void Open(string location);
    void Reveal(string location);
    Task<string> CreateDesktopShortcutAsync(string target);
    Task<OperationResult> ExecuteAsync(FileRequest request, nint owner);
    // Returns false without showing a menu if the selected objects have different Shell parents.
    bool ShowContextMenu(IReadOnlyList<string> locations, nint owner, int x, int y);
    // Implementations that cannot report cancellation conservatively request a refresh after showing a menu.
    bool ShowContextMenu(IReadOnlyList<string> locations, nint owner, int x, int y, out bool commandChosen)
    {
        var shown = ShowContextMenu(locations, owner, x, y);
        commandChosen = shown;
        return shown;
    }
    DesktopMenuCommand ShowDesktopContextMenu(nint owner, int x, int y, bool startupEnabled);
}
