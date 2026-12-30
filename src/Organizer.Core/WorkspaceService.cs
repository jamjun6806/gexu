namespace Organizer.Core;

/// <summary>Only edits workspace metadata. This assembly cannot access a Shell adapter or move a file.</summary>
public sealed class WorkspaceService(Workspace workspace)
{
    public Workspace State { get; } = workspace;

    public bool UpgradeAppearance()
    {
        if (State.AppearanceVersion >= 2) return false;
        foreach (var panel in State.Panels.Where(p => string.Equals(p.Color, "#183451", StringComparison.OrdinalIgnoreCase) || string.Equals(p.Color, "#1E1E1E", StringComparison.OrdinalIgnoreCase)))
        {
            panel.Color = "#1E1E1E";
            if (Math.Abs(panel.Opacity - 0.84) < 0.001 || Math.Abs(panel.Opacity - 0.60) < 0.001) panel.Opacity = 0.42;
            if (panel.IconSize == 36 && panel.FontSize == 14) { panel.IconSize = 24; panel.FontSize = 13; panel.View = ItemView.List; }
        }
        State.AppearanceVersion = 2;
        return true;
    }

    public Panel CreatePanel(string name, string monitorId, RectD? bounds = null)
    {
        var collection = new Collection { Name = ValidName(name) };
        var panel = new Panel { MonitorId = monitorId, ActiveCollectionId = collection.Id, CollectionIds = [collection.Id] };
        if (bounds is not null) panel.Bounds = bounds;
        State.Collections.Add(collection);
        State.Panels.Add(panel);
        return panel;
    }

    public Collection AddCollection(Guid panelId, string name)
    {
        var panel = GetPanel(panelId);
        var collection = new Collection { Name = ValidName(name) };
        State.Collections.Add(collection);
        panel.CollectionIds.Add(collection.Id);
        panel.ActiveCollectionId = collection.Id;
        return collection;
    }

    public Collection? FindInbox() => State.Collections.FirstOrDefault(c => c.IsInbox);

    public (Panel Panel, Collection Inbox, bool Created) EnsureInbox(string monitorId, RectD? bounds = null)
    {
        if (FindInbox() is { } existing)
        {
            var host = State.Panels.Single(p => p.CollectionIds.Contains(existing.Id));
            host.ActiveCollectionId = existing.Id;
            return (host, existing, false);
        }

        var inbox = new Collection { Name = "待整理", IsInbox = true };
        var panel = new Panel
        {
            MonitorId = monitorId,
            Bounds = bounds ?? new(180, 80, 440, 480),
            ActiveCollectionId = inbox.Id,
            CollectionIds = [inbox.Id]
        };
        State.Collections.Add(inbox);
        State.Panels.Add(panel);
        return (panel, inbox, true);
    }

    public void AddIgnoredAutoCollect(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return;
        if (!State.AutoOrganize.IgnoredItemIds.Contains(itemId, StringComparer.Ordinal))
            State.AutoOrganize.IgnoredItemIds.Add(itemId);
    }

    public void ClearIgnoredAutoCollect() => State.AutoOrganize.IgnoredItemIds.Clear();

    public void RenameCollection(Guid id, string name) => GetCollection(id).Name = ValidName(name);
    public void SetPanelCollapsed(Guid id, bool collapsed, double width, double height)
    {
        var panel = GetPanel(id); panel.IsCollapsed = collapsed;
        panel.Bounds = ClampPanel(panel.Bounds, collapsed, width, height);
    }
    public Collection GetCollection(Guid id) => State.Collections.Single(x => x.Id == id);
    public Panel GetPanel(Guid id) => State.Panels.Single(x => x.Id == id);
    public Guid? OwnerOf(string itemId) => State.Collections.FirstOrDefault(c => c.ItemIds.Contains(itemId))?.Id;

    public void Assign(IEnumerable<string> ids, Guid? collectionId, int? insertIndex = null)
    {
        var target = collectionId.HasValue ? GetCollection(collectionId.Value) : null;
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var items = ids.Where(selected.Add).ToArray();
        var gap = target is null || insertIndex is null ? (int?)null : Math.Clamp(insertIndex.Value, 0, target.ItemIds.Count);
        if (gap is { } original) gap = original - target!.ItemIds.Take(original).Count(selected.Contains);
        foreach (var collection in State.Collections) collection.ItemIds.RemoveAll(selected.Contains);
        if (target is not null) target.ItemIds.InsertRange(Math.Clamp(gap ?? target.ItemIds.Count, 0, target.ItemIds.Count), items);
    }

    public void DeleteCollection(Guid id)
    {
        var collection = GetCollection(id);
        foreach (var panel in State.Panels.ToArray())
        {
            if (!panel.CollectionIds.Remove(id)) continue;
            if (panel.CollectionIds.Count == 0) State.Panels.Remove(panel);
            else if (panel.ActiveCollectionId == id) panel.ActiveCollectionId = panel.CollectionIds[0];
        }
        State.Collections.Remove(collection);
    }

    public void DeletePanel(Guid id)
    {
        var panel = GetPanel(id);
        foreach (var collectionId in panel.CollectionIds.ToArray()) DeleteCollection(collectionId);
    }

    public void MoveCollection(Guid collectionId, Guid targetPanelId, int? index = null)
    {
        var target = GetPanel(targetPanelId);
        var source = State.Panels.Single(p => p.CollectionIds.Contains(collectionId));
        if (source.Id == target.Id)
        {
            source.CollectionIds.Remove(collectionId);
            source.CollectionIds.Insert(Math.Clamp(index ?? source.CollectionIds.Count, 0, source.CollectionIds.Count), collectionId);
            source.ActiveCollectionId = collectionId;
            return;
        }
        source.CollectionIds.Remove(collectionId);
        if (source.CollectionIds.Count == 0) State.Panels.Remove(source);
        else if (source.ActiveCollectionId == collectionId) source.ActiveCollectionId = source.CollectionIds[0];
        target.CollectionIds.Insert(Math.Clamp(index ?? target.CollectionIds.Count, 0, target.CollectionIds.Count), collectionId);
        target.ActiveCollectionId = collectionId;
    }

    public Panel DetachCollection(Guid id, string monitorId, RectD bounds)
    {
        var source = State.Panels.Single(p => p.CollectionIds.Contains(id));
        if (source.CollectionIds.Count == 1)
        {
            source.MonitorId = monitorId; source.Bounds = bounds;
            source.PreferredMonitorId = null; source.PreferredBounds = null;
            return source;
        }
        var panel = new Panel { MonitorId = monitorId, Bounds = bounds, Color = source.Color, Opacity = source.Opacity,
            FontSize = source.FontSize, IconSize = source.IconSize, View = source.View, IsCollapsed = source.IsCollapsed };
        State.Panels.Add(panel);
        MoveCollection(id, panel.Id);
        return panel;
    }

    public void MergePanels(Guid sourceId, Guid targetId)
    {
        if (sourceId == targetId) return;
        var source = GetPanel(sourceId); var target = GetPanel(targetId);
        if (source.Locked || target.Locked) return;
        foreach (var id in source.CollectionIds.ToArray()) MoveCollection(id, targetId);
    }

    public void Reconcile(IEnumerable<DesktopItem> currentItems, IReadOnlyList<DisplayInfo> displays)
    {
        if (displays.Count == 0) return;
        var primary = displays[0];
        var occupied = State.Items.Values.Select(i => (i.MonitorId, i.Position)).ToHashSet();
        foreach (var item in currentItems)
        {
            if (State.Items.TryGetValue(item.Id, out var existing)) { existing.LastLocation = item.Location; continue; }
            var position = item.OriginalPosition;
            if (position is null)
            {
                var count = 0;
                do { position = new PointD(16 + count / 9 * 100, 16 + count % 9 * 102); count++; }
                while (occupied.Contains((primary.Id, position)));
            }
            var display = MatchDisplay(displays, position) ?? primary;
            var local = new PointD(position.X - display.WorkArea.X, position.Y - display.WorkArea.Y);
            State.Items[item.Id] = new ItemState { Id = item.Id, LastLocation = item.Location, MonitorId = display.Id, Position = local };
            occupied.Add((display.Id, local));
        }
        ClampToDisplays(displays);
    }

    public static DisplayInfo? MatchDisplay(IReadOnlyList<DisplayInfo> displays, string? monitorId)
    {
        if (string.IsNullOrWhiteSpace(monitorId)) return null;
        return displays.FirstOrDefault(d => string.Equals(d.Id, monitorId, StringComparison.OrdinalIgnoreCase))
            ?? displays.FirstOrDefault(d => d.Aliases?.Any(a => string.Equals(a, monitorId, StringComparison.OrdinalIgnoreCase)) == true);
    }
    private static DisplayInfo? MatchDisplay(IReadOnlyList<DisplayInfo> displays, PointD position)
        => displays.FirstOrDefault(d => Contains(d.WorkArea, position));

    public void ClampToDisplays(IReadOnlyList<DisplayInfo> displays)
    {
        if (displays.Count == 0) return;
        foreach (var panel in State.Panels)
        {
            var sourceMonitorId = !string.IsNullOrWhiteSpace(panel.PreferredMonitorId) ? panel.PreferredMonitorId : panel.MonitorId;
            var sourceBounds = panel.PreferredBounds ?? panel.Bounds;
            var matched = MatchDisplay(displays, sourceMonitorId);
            var isCloneGroup = matched is not null
                && matched.Aliases?.Any(a => !a.StartsWith(@"\\.\", StringComparison.Ordinal)) == true;
            if (matched is not null
                && !isCloneGroup
                && sourceMonitorId.StartsWith(@"\\.\", StringComparison.Ordinal)
                && !string.Equals(sourceMonitorId, matched.Id, StringComparison.OrdinalIgnoreCase))
            {
                sourceMonitorId = matched.Id;
            }
            var display = matched ?? MatchDisplay(displays, panel.MonitorId) ?? displays[0];
            var clamped = ClampPanel(sourceBounds, panel.IsCollapsed, display.WorkArea.Width, display.WorkArea.Height);
            panel.MonitorId = display.Id;
            panel.Bounds = clamped;
            if (matched is not null && string.Equals(display.Id, sourceMonitorId, StringComparison.OrdinalIgnoreCase) && clamped == sourceBounds)
            {
                panel.PreferredMonitorId = null;
                panel.PreferredBounds = null;
            }
            else
            {
                panel.PreferredMonitorId = sourceMonitorId;
                panel.PreferredBounds = sourceBounds;
            }
        }
        foreach (var item in State.Items.Values)
        {
            var display = MatchDisplay(displays, item.MonitorId) ?? displays[0];
            item.MonitorId = display.Id;
            item.Position = new(Math.Clamp(item.Position.X, 0, Math.Max(0, display.WorkArea.Width - 100)), Math.Clamp(item.Position.Y, 0, Math.Max(0, display.WorkArea.Height - 100)));
        }
    }

    public void Validate()
    {
        if (State.FormatVersion != 1) throw new InvalidDataException("不支持的配置格式。");
        State.AutoOrganize ??= new();
        State.AutoOrganize.IgnoredItemIds ??= [];
        State.AutoOrganize.Habits ??= [];
        if (State.Panels.Select(x => x.Id).Distinct().Count() != State.Panels.Count || State.Collections.Select(x => x.Id).Distinct().Count() != State.Collections.Count)
            throw new InvalidDataException("配置存在重复标识。");
        if (State.Collections.Count(c => c.IsInbox) > 1) throw new InvalidDataException("只能存在一个待整理分类。");
        if (State.AutoOrganize.IntervalHours is < 0 or > 8760
            || State.AutoOrganize.CountThreshold is < 0 or > 10000
            || State.AutoOrganize.RecentFileGraceMinutes is < 0 or > 43200)
            throw new InvalidDataException("自动整理时间或数量阈值无效。");
        if (State.AutoOrganize.Habits.Any(h => h is null || !double.IsFinite(h.Weight)))
            throw new InvalidDataException("归类习惯权重无效。");
        var assignedCollections = State.Panels.SelectMany(p => p.CollectionIds).ToArray();
        if (assignedCollections.Length != State.Collections.Count || assignedCollections.Distinct().Count() != assignedCollections.Length || assignedCollections.Any(id => !State.Collections.Any(c => c.Id == id)))
            throw new InvalidDataException("分类归属不完整。");
        var assignedItems = State.Collections.SelectMany(c => c.ItemIds).ToArray();
        if (assignedItems.Distinct(StringComparer.Ordinal).Count() != assignedItems.Length) throw new InvalidDataException("同一图标不能属于多个分类。");
        foreach (var panel in State.Panels)
        {
            if (panel.CollectionIds.Count == 0 || !panel.CollectionIds.Contains(panel.ActiveCollectionId)) throw new InvalidDataException("分区没有有效的当前分类。");
            var b = panel.Bounds;
            if (!double.IsFinite(b.X + b.Y + b.Width + b.Height) || b.Width <= 0 || b.Height <= 0 || !double.IsFinite(panel.Opacity + panel.FontSize + panel.IconSize) || panel.Opacity is < 0.2 or > 1 || panel.FontSize is < 10 or > 24 || panel.IconSize is < 24 or > 64)
                throw new InvalidDataException("分区外观或尺寸无效。");
            if (panel.PreferredBounds is { } pb && (!double.IsFinite(pb.X + pb.Y + pb.Width + pb.Height) || pb.Width <= 0 || pb.Height <= 0))
                throw new InvalidDataException("分区首选尺寸无效。");
        }
        foreach (var item in State.Items.Values)
            if (!double.IsFinite(item.Position.X + item.Position.Y)) throw new InvalidDataException("图标位置无效。");
        foreach (var collection in State.Collections) _ = ValidName(collection.Name);
    }

    public static RectD Clamp(RectD value, double width, double height)
    {
        var w = Math.Min(Math.Max(260, value.Width), width);
        var h = Math.Min(Math.Max(200, value.Height), height);
        return new(Math.Clamp(value.X, 0, Math.Max(0, width - w)), Math.Clamp(value.Y, 0, Math.Max(0, height - h)), w, h);
    }
    public static RectD ClampPanel(RectD value, bool collapsed, double width, double height)
    {
        var bounded = Clamp(value, width, height);
        return collapsed ? bounded with { Y = Math.Clamp(value.Y, 0, Math.Max(0, height - Panel.CollapsedHeight)) } : bounded;
    }
    private static bool Contains(RectD r, PointD p) => p.X >= r.X && p.X < r.X + r.Width && p.Y >= r.Y && p.Y < r.Y + r.Height;
    private static string ValidName(string name) => string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80 ? throw new ArgumentException("分类名称应为 1–80 个字符。") : name.Trim();
}
