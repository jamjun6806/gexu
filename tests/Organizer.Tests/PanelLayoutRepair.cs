using System.Text.Json;
using Organizer.Core;
using Organizer.Persistence;
using Organizer.Windows;

// Explicit offline recovery tool. Only window geometry changes; file and group metadata is verified byte-for-byte.
internal static class PanelLayoutRepair
{
    internal static int Run(string path, string? report)
    {
        if (report is not null && File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "desktop-lease.json")))
            throw new IOException("Exit Organizer normally before repairing the layout.");
        using var store = new SqliteWorkspaceStore(path, readOnly: report is null);
        var state = store.Load();
        var before = JsonSerializer.Serialize(state);
        var original = state.Panels.ToDictionary(p => p.Id, p => (p.Bounds, p.MonitorId, p.PreferredBounds, p.PreferredMonitorId));
        var displays = DisplayService.Read();
        var logicalDisplays = displays.Select(d => d.Logical).ToArray();
        foreach (var group in state.Panels.GroupBy(p => WorkspaceService.MatchDisplay(logicalDisplays, p.MonitorId) is { } matched
            ? displays.First(d => d.Id == matched.Id) : displays[0]))
        {
            var panels = group.OrderBy(p => p.Bounds.Y).ThenBy(p => p.Bounds.X).ToArray();
            var area = group.Key.Logical.WorkArea;
            const double margin = 12, gap = 10;
            var columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(panels.Length * area.Width / area.Height)), 1,
                Math.Max(1, (int)((area.Width - 2 * margin + gap) / (260 + gap))));
            var rows = (int)Math.Ceiling((double)panels.Length / columns);
            var width = Math.Min(panels.Max(p => p.Bounds.Width), (area.Width - 2 * margin - gap * (columns - 1)) / columns);
            var height = Math.Min(panels.Max(p => p.Bounds.Height), (area.Height - 2 * margin - gap * (rows - 1)) / rows);
            if (width < 260 || height < 200) throw new IOException("Not enough screen space for a non-overlapping layout.");
            var left = area.Width - margin - (columns * width + (columns - 1) * gap);
            for (var i = 0; i < panels.Length; i++)
            {
                panels[i].MonitorId = group.Key.Id;
                panels[i].Bounds = new(left + (i % columns) * (width + gap), margin + (i / columns) * (height + gap),
                    Math.Min(panels[i].Bounds.Width, width), Math.Min(panels[i].Bounds.Height, height));
                panels[i].PreferredMonitorId = null;
                panels[i].PreferredBounds = null;
            }
        }
        new WorkspaceService(state).Validate();
        foreach (var panel in state.Panels)
        {
            var area = displays.Single(d => d.Id == panel.MonitorId).Logical.WorkArea;
            var a = panel.Bounds;
            if (a.X < 0 || a.Y < 0 || a.X + a.Width > area.Width || a.Y + a.Height > area.Height)
                throw new InvalidDataException("Repair would place a panel outside the work area.");
            foreach (var other in state.Panels.Where(p => p.Id != panel.Id && p.MonitorId == panel.MonitorId))
            {
                var b = other.Bounds;
                if (a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height)
                    throw new InvalidDataException("Repair would leave overlapping panels.");
            }
        }
        var repaired = JsonSerializer.Serialize(state);
        foreach (var p in state.Panels) { p.Bounds = original[p.Id].Bounds; p.MonitorId = original[p.Id].MonitorId; p.PreferredBounds = original[p.Id].PreferredBounds; p.PreferredMonitorId = original[p.Id].PreferredMonitorId; }
        if (JsonSerializer.Serialize(state) != before) throw new InvalidDataException("Repair changed metadata outside window geometry.");
        state = JsonSerializer.Deserialize<Workspace>(repaired)!;
        var backup = report is null ? null : Path.GetFullPath(report) + ".before.db";
        if (report is not null)
        {
            if (File.Exists(backup)) throw new IOException("Backup already exists.");
            store.Export(backup!); store.Save(state);
            if (JsonSerializer.Serialize(store.Load()) != repaired) throw new IOException("Repair readback mismatch.");
        }
        var result = JsonSerializer.Serialize(new { Applied = report is not null, MetadataPreserved = true, Backup = backup,
            Displays = displays, Panels = state.Panels.Select(p => new { p.Id, Names = p.CollectionIds.Select(id => state.Collections.Single(c => c.Id == id).Name),
                Before = original[p.Id].Bounds, After = p.Bounds, p.Locked }), Collections = state.Collections.Count,
            GroupedItems = state.Collections.Sum(c => c.ItemIds.Count) }, new JsonSerializerOptions { WriteIndented = true });
        if (report is not null) File.WriteAllText(report, result);
        Console.WriteLine(result); return 0;
    }
}
