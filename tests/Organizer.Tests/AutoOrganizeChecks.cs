using System.Text.Json;
using Organizer.Core;
using Organizer.Persistence;

internal static class AutoOrganizeChecks
{
    public static void Run(Action<bool, string> check)
    {
        var service = new WorkspaceService(new Workspace());
        var docs = service.CreatePanel("文件", "main", new(20, 20, 320, 400));
        var projects = service.CreatePanel("项目方案", "main", new(360, 20, 320, 400));
        var apps = service.CreatePanel("软件", "main", new(700, 20, 320, 400));

        var (inboxPanel, inbox, created) = service.EnsureInbox("main", new(1040, 20, 420, 460));
        check(created && inbox.IsInbox && inboxPanel.ActiveCollectionId == inbox.Id, "ensure inbox creates a dedicated inbox panel once");

        service.SetPanelCollapsed(inboxPanel.Id, true, 1600, 900);
        var (samePanel, sameInbox, createdAgain) = service.EnsureInbox("main");
        check(!createdAgain && samePanel.Id == inboxPanel.Id && sameInbox.Id == inbox.Id && samePanel.IsCollapsed,
            "core ensure inbox reuses the existing inbox without silently mutating collapse state");

        var duplicateCheck = new WorkspaceService(new Workspace());
        duplicateCheck.EnsureInbox("main");
        duplicateCheck.State.Collections.Add(new Collection { Name = "第二个待整理", IsInbox = true });
        var dupPanel = duplicateCheck.State.Panels[0];
        dupPanel.CollectionIds.Add(duplicateCheck.State.Collections[^1].Id);
        var rejected = false;
        try { duplicateCheck.Validate(); } catch (InvalidDataException) { rejected = true; }
        check(rejected, "workspace validation rejects more than one inbox collection");

        var catalog = new Dictionary<string, DesktopItem>(StringComparer.Ordinal)
        {
            ["d1"] = new("d1", @"C:\Desktop\季度报告.pdf", "季度报告.pdf", ItemKind.File),
            ["d2"] = new("d2", @"C:\Desktop\会议纪要.pdf", "会议纪要.pdf", ItemKind.File),
            ["p1"] = new("p1", @"C:\Desktop\和平精英运营计划.docx", "和平精英运营计划.docx", ItemKind.File),
            ["p2"] = new("p2", @"C:\Desktop\和平精英活动复盘.pptx", "和平精英活动复盘.pptx", ItemKind.File),
            ["a1"] = new("a1", @"C:\Desktop\VSCode.lnk", "VSCode", ItemKind.Shortcut),
            ["a2"] = new("a2", @"C:\Desktop\Chrome.lnk", "Chrome", ItemKind.Shortcut),
            ["newPdf"] = new("newPdf", @"C:\Desktop\合同扫描件.pdf", "合同扫描件.pdf", ItemKind.File),
            ["newProj"] = new("newProj", @"C:\Desktop\和平精英排期表.xlsx", "和平精英排期表.xlsx", ItemKind.File),
            ["sysBin"] = new("sysBin", "::{645FF040-5081-101B-9F08-00AA002F954E}", "回收站", ItemKind.System),
            ["unknown"] = new("unknown", @"C:\Desktop\xyz12345.dat", "xyz12345.dat", ItemKind.File),
            ["recent"] = new("recent", @"C:\Desktop\刚下载.zip", "刚下载.zip", ItemKind.File),
            ["ignored"] = new("ignored", @"C:\Desktop\常驻图标.lnk", "常驻图标", ItemKind.Shortcut),
        };
        service.Assign(["d1", "d2"], docs.ActiveCollectionId);
        service.Assign(["p1", "p2"], projects.ActiveCollectionId);
        service.Assign(["a1", "a2"], apps.ActiveCollectionId);

        var pdfSuggest = AutoOrganizeEngine.Suggest(catalog["newPdf"], service.State, catalog);
        check(pdfSuggest?.CollectionId == docs.ActiveCollectionId, "cold-start suggests docs collection for matching extension");

        var projSuggest = AutoOrganizeEngine.Suggest(catalog["newProj"], service.State, catalog);
        check(projSuggest?.CollectionId == projects.ActiveCollectionId, "cold-start suggests project collection for matching keywords");

        check(AutoOrganizeEngine.Suggest(catalog["sysBin"], service.State, catalog) is null,
            "system items never receive auto-classification suggestions");
        check(AutoOrganizeEngine.Suggest(catalog["unknown"], service.State, catalog) is null,
            "ambiguous or unseen items do not receive forced guesses");

        // User overrides suggestion for newPdf to projects -> explicit habit should flip future suggestion.
        AutoOrganizeEngine.RecordFeedback(service.State, catalog["newPdf"], projects.ActiveCollectionId, docs.ActiveCollectionId);
        AutoOrganizeEngine.RecordFeedback(service.State, catalog["newPdf"], projects.ActiveCollectionId, docs.ActiveCollectionId);
        var afterOverride = AutoOrganizeEngine.Suggest(catalog["newPdf"], service.State, catalog);
        check(afterOverride?.CollectionId == projects.ActiveCollectionId,
            "explicit user override reinforces chosen habit and flips recommendation");

        // Never learn inbox or system items.
        var habitCountBefore = service.State.AutoOrganize.Habits.Count;
        AutoOrganizeEngine.RecordFeedback(service.State, catalog["sysBin"], docs.ActiveCollectionId);
        AutoOrganizeEngine.RecordFeedback(service.State, catalog["newPdf"], inbox.Id);
        check(service.State.AutoOrganize.Habits.Count == habitCountBefore,
            "habit engine ignores system objects and inbox targets");

        // Habit list stays bounded.
        for (var i = 0; i < 650; i++)
        {
            var fake = new DesktopItem($"h{i}", $@"C:\Desktop\unique{i}item.f{i}", $"unique{i}item.f{i}", ItemKind.File);
            AutoOrganizeEngine.RecordFeedback(service.State, fake, docs.ActiveCollectionId);
        }
        check(service.State.AutoOrganize.Habits.Count <= 500, "habit storage is bounded at 500 entries");

        // Sweep filtering: skips grouped, system, ignored, and recent items (in auto mode).
        service.AddIgnoredAutoCollect("ignored");
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset? FakeTime(string path) => path.Contains("刚下载") ? now.AddMinutes(-15) : now.AddHours(-10);

        var autoCandidates = AutoOrganizeEngine.SelectSweepCandidates(service.State, catalog.Values, FakeTime, now, manual: false);
        check(autoCandidates.Select(i => i.Id).OrderBy(x => x).SequenceEqual(["newPdf", "newProj", "unknown"]),
            "auto sweep skips grouped, system, ignored, and recent files");

        var manualCandidates = AutoOrganizeEngine.SelectSweepCandidates(service.State, catalog.Values, FakeTime, now, manual: true);
        check(manualCandidates.Select(i => i.Id).Contains("recent")
            && !manualCandidates.Any(i => i.Id is "sysBin" or "ignored" or "d1"),
            "manual sweep includes recent ungrouped files while still skipping system, ignored, and grouped items");

        service.State.AutoOrganize.LastSweepUtc = now.AddHours(-2);
        service.State.AutoOrganize.IntervalHours = 24;
        service.State.AutoOrganize.CountThreshold = 8;
        check(!AutoOrganizeEngine.ShouldAutoSweep(service.State, 3, now), "auto sweep waits when neither interval nor count threshold is met");
        check(AutoOrganizeEngine.ShouldAutoSweep(service.State, 8, now), "auto sweep triggers when ungrouped count reaches threshold");
        service.State.AutoOrganize.LastSweepUtc = now.AddHours(-25);
        check(AutoOrganizeEngine.ShouldAutoSweep(service.State, 1, now), "auto sweep triggers when scheduled interval has elapsed");
        service.State.AutoOrganize.Enabled = false;
        check(!AutoOrganizeEngine.ShouldAutoSweep(service.State, 20, now), "disabled auto sweep never triggers automatically");

        // Persistence round-trip + backward compatibility.
        var dbPath = Path.Combine(Path.GetTempPath(), "gexu-inbox-test-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var store = new SqliteWorkspaceStore(dbPath))
            {
                service.State.AutoOrganize.Enabled = true;
                store.Save(service.State);
                var reloaded = store.Load();
                check(reloaded.Collections.Count(c => c.IsInbox) == 1
                    && reloaded.AutoOrganize.IgnoredItemIds.Contains("ignored")
                    && reloaded.AutoOrganize.Habits.Count > 0,
                    "SQLite store persists inbox flag, ignored list, and learned habits");
            }

            // Simulate legacy JSON without IsInbox or AutoOrganize fields.
            var legacy = JsonSerializer.Deserialize<Workspace>("""{"FormatVersion":1,"Panels":[],"Collections":[],"Items":{}}""")!;
            new WorkspaceService(legacy).Validate();
            check(legacy.AutoOrganize is not null && legacy.AutoOrganize.Enabled,
                "legacy workspace JSON without AutoOrganize loads with safe defaults");

            // Explicit null, NaN/Infinity weight, and overflow thresholds validation.
            var nullSettings = JsonSerializer.Deserialize<Workspace>("""{"FormatVersion":1,"Panels":[],"Collections":[],"Items":{},"AutoOrganize":null}""")!;
            new WorkspaceService(nullSettings).Validate();
            check(nullSettings.AutoOrganize is not null, "explicit null AutoOrganize is normalized safely");

            bool Rejects(Action<WorkspaceService> mutate)
            {
                var bad = new WorkspaceService(new Workspace());
                mutate(bad);
                try { bad.Validate(); return false; } catch (InvalidDataException) { return true; }
            }
            check(Rejects(ws => ws.State.AutoOrganize.Habits.Add(new HabitEntry { Weight = double.NaN })),
                "validation rejects NaN habit weight");
            check(Rejects(ws => ws.State.AutoOrganize.Habits.Add(new HabitEntry { Weight = double.PositiveInfinity })),
                "validation rejects Infinity habit weight");
            check(Rejects(ws => ws.State.AutoOrganize.IntervalHours = int.MaxValue),
                "validation rejects extreme IntervalHours overflow value");
            check(Rejects(ws => ws.State.AutoOrganize.RecentFileGraceMinutes = int.MaxValue),
                "validation rejects extreme RecentFileGraceMinutes overflow value");
        }
        finally
        {
            try { File.Delete(dbPath); } catch { }
        }
    }
}
