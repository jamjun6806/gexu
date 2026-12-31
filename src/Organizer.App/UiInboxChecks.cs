using System.Windows;
using Organizer.App.ViewModels;
using Organizer.App.Views;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static async Task CheckInboxWorkflowAsync(WorkspaceViewModel shared, double scale, List<string> cases)
    {
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException("Inbox verification failed: " + name); cases.Add(name); }

        var area = new System.Drawing.Rectangle(0, 0, (int)(1280 * scale), (int)(760 * scale));
        var display = new PhysicalDisplay("INBOX-UI", area, area, scale);
        var catalog = new MutableCatalog
        {
            Items =
            [
                new("doc1", @"C:\Desktop\季度报告.pdf", "季度报告.pdf", ItemKind.File),
                new("doc2", @"C:\Desktop\合同.pdf", "合同.pdf", ItemKind.File),
                new("loosePdf", @"C:\Desktop\报价单.pdf", "报价单.pdf", ItemKind.File),
                new("looseMisc", @"C:\Desktop\随便记一下.dat", "随便记一下.dat", ItemKind.File),
                new("sysBin", "::{645FF040-5081-101B-9F08-00AA002F954E}", "回收站", ItemKind.System),
            ]
        };

        using var workspace = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), catalog, shared.Shell, shared.Icons);
        workspace.SetDisplays([display]);
        await workspace.RefreshAsync();

        workspace.CreatePanel("文件", display.Id, new(20, 20));
        var docsPanel = workspace.Panels[0];
        var docsCol = docsPanel.Active.Id;
        workspace.Assign(["doc1"], docsCol, recordHabit: false);

        workspace.CreatePanel("项目", display.Id, new(360, 20));
        var projCol = workspace.Panels[1].Active.Id;

        var inboxPanel = workspace.EnsureInboxPanel(display.Id, new(720, 20));
        var inboxCol = inboxPanel.Active.Id;
        var window = new PanelWindow(workspace, inboxPanel, display);
        try
        {
            window.Show(); await Render();
            var control = (PanelControl)window.Content;
            var inboxBar = (FrameworkElement)control.FindName("InboxBar");
            var emptyTitle = (System.Windows.Controls.TextBlock)control.FindName("EmptyTitleText");
            Check(inboxPanel.IsActiveInbox && inboxBar.Visibility == Visibility.Visible,
                "inbox panel shows its quick-organize bar");
            Check(emptyTitle.HorizontalAlignment == HorizontalAlignment.Center && inboxPanel.AcceptAllButtonText.StartsWith("按建议分入", StringComparison.Ordinal),
                "inbox empty title is centered and batch accept label avoids ambiguity");

            // Sweep ungrouped files into inbox, skipping System item.
            var swept = workspace.SweepDesktopToInbox(manual: true);
            await Render();
            Check(swept == 3 && !inboxPanel.Active.ItemIds.Contains("sysBin") && inboxPanel.Active.ItemIds.Contains("loosePdf"),
                "manual sweep collects ungrouped files into inbox and skips system items");

            var pdfVm = workspace.FindItem("loosePdf")!;
            Check(pdfVm.HasSuggestion && pdfVm.SuggestedCollectionId == docsCol,
                "inbox row suggests target collection from existing desktop groups");

            // Merge inbox tab into normal panel and verify bar toggles with tab selection.
            workspace.MergePanels(inboxPanel.Id, docsPanel.Id);
            var mergedWindow = new PanelWindow(workspace, docsPanel, display);
            try
            {
                mergedWindow.Show(); await Render();
                var mergedControl = (PanelControl)mergedWindow.Content;
                var mergedBar = (FrameworkElement)mergedControl.FindName("InboxBar");
                Check(docsPanel.IsActiveInbox && mergedBar.Visibility == Visibility.Visible,
                    "merging inbox into an existing panel shows the inbox bar when the inbox tab is active");

                docsPanel.Tabs.Single(t => t.Id == docsCol).Select.Execute(null);
                await Render();
                Check(!docsPanel.IsActiveInbox && mergedBar.Visibility == Visibility.Collapsed,
                    "switching from inbox tab to a normal tab hides the inbox bar");

                docsPanel.Tabs.Single(t => t.Id == inboxCol).Select.Execute(null);
                await Render();
                Check(docsPanel.IsActiveInbox && mergedBar.Visibility == Visibility.Visible,
                    "switching back to inbox tab restores the inbox bar");
            }
            finally { mergedWindow.CloseForSession(); }

            // P1: Moving an item out of inbox must clear its selection so Delete cannot hit hidden moved items.
            var miscVm = workspace.FindItem("looseMisc")!;
            pdfVm.IsSelected = true;
            miscVm.IsSelected = true;
            var moved = workspace.MoveInboxItemToCollection(pdfVm, projCol);
            Check(moved && !pdfVm.IsSelected && miscVm.IsSelected && workspace.Service.OwnerOf("loosePdf") == projCol && workspace.CanUndoAutoOrganize,
                "moving an inbox item clears its selection while keeping other selected items intact");
            workspace.UndoLastAutoOrganize();
            Check(workspace.Service.OwnerOf("loosePdf") == inboxCol,
                "undo restores the item back to inbox");

            // P2: Undo skips items that were subsequently moved by the user.
            workspace.MoveInboxItemToCollection(pdfVm, projCol);
            workspace.Assign(["loosePdf"], docsCol, recordHabit: false);
            var undoResult = workspace.UndoLastAutoOrganize();
            Check(!undoResult && workspace.Service.OwnerOf("loosePdf") == docsCol,
                "undo does not overwrite an item that was manually moved after the recorded action");

            // P2: Same-collection reorder and duplicate IDs must not inflate habit weights.
            var weightBefore = workspace.AutoOrganize.Habits.Sum(h => h.Weight);
            workspace.Assign(["doc1", "doc1"], docsCol);
            Check(Math.Abs(workspace.AutoOrganize.Habits.Sum(h => h.Weight) - weightBefore) < 0.0001,
                "re-assigning duplicate IDs within the same collection does not inflate habits");

            // Move pdf back to inbox for accept-all check.
            workspace.Assign(["loosePdf"], inboxCol, recordHabit: false);

            // P2: Deleting a suggested target collection clears stale suggestions.
            workspace.Service.DeleteCollection(docsCol);
            workspace.RebuildPanels();
            Check(pdfVm.SuggestedCollectionId != docsCol,
                "deleting a target collection clears stale inbox suggestions");

            // Re-create docs collection so accept-all can be verified.
            workspace.CreatePanel("文件", display.Id, new(20, 20));
            var newDocsCol = workspace.Panels.Single(p => p.Active.Name == "文件").Active.Id;
            workspace.Assign(["doc1"], newDocsCol, recordHabit: false);
            workspace.Assign(["loosePdf"], inboxCol, recordHabit: false);

            // Accept all suggestions.
            var accepted = workspace.AcceptAllInboxSuggestions();
            Check(accepted >= 1 && workspace.Service.OwnerOf("loosePdf") != inboxCol,
                "accept-all moves suggested inbox items into their target categories");
            workspace.UndoLastAutoOrganize();
            Check(workspace.Service.OwnerOf("loosePdf") == inboxCol,
                "undoing accept-all restores moved items back to inbox");

            // P2: Reopening a collapsed inbox expands it through the ViewModel path.
            docsPanel.ToggleCollapsed(display.Logical.WorkArea.Width, display.Logical.WorkArea.Height);
            Check(docsPanel.IsCollapsed, "merged inbox host panel collapses cleanly");
            var reopened = workspace.EnsureInboxPanel(display.Id);
            Check(reopened.Id == docsPanel.Id && !reopened.IsCollapsed && reopened.IsActiveInbox,
                "reopening a collapsed inbox expands it cleanly with notifications");

            // Restore all inbox items to desktop and verify undo restores them to inbox.
            var restoredAll = workspace.RestoreAllInboxToDesktop();
            Check(restoredAll >= 1 && workspace.Service.OwnerOf("loosePdf") is null && workspace.Service.OwnerOf("looseMisc") is null,
                "restore-all moves inbox items back to desktop without deleting them");
            workspace.UndoLastAutoOrganize();
            Check(workspace.Service.OwnerOf("loosePdf") == inboxCol && workspace.Service.OwnerOf("looseMisc") == inboxCol,
                "undoing restore-all puts items back into inbox");

            // Restore and mark ignore future auto-collect.
            workspace.RestoreFromInboxToDesktop(miscVm, ignoreFutureAutoCollect: true);
            Check(workspace.Service.OwnerOf("looseMisc") is null && workspace.AutoOrganize.IgnoredItemIds.Contains("looseMisc"),
                "restore with ignore releases item back to desktop and excludes it from future sweeps");
            var sweptAgain = workspace.SweepDesktopToInbox(manual: true);
            Check(sweptAgain == 0 && workspace.Service.OwnerOf("looseMisc") is null,
                "ignored item is skipped by subsequent sweeps");
        }
        finally { window.CloseForSession(); }

        // End-to-end SmartPartitionDesktop() with System / Development / Software / Document + Inbox + Undo.
        var smartCatalog = new MutableCatalog
        {
            Items =
            [
                new("keepDev", @"C:\Desktop\Existing.cs", "Existing.cs", ItemKind.File),
                new("sPc", "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "此电脑", ItemKind.System),
                new("sBin", "::{645FF040-5081-101B-9F08-00AA002F954E}", "回收站", ItemKind.System),
                new("sAg", @"C:\Desktop\Antigravity.lnk", "Antigravity", ItemKind.Shortcut),
                new("sWx", @"C:\Desktop\微信.lnk", "微信", ItemKind.Shortcut),
                new("sDoc", @"C:\Desktop\季度总结.pdf", "季度总结.pdf", ItemKind.File),
                new("sUnknown", @"C:\Desktop\未知工具.lnk", "未知工具", ItemKind.Shortcut),
            ]
        };
        using var smartWs = new WorkspaceViewModel(new(new Workspace()), new MemoryStore(), smartCatalog, shared.Shell, shared.Icons);
        smartWs.SetDisplays([display]);
        await smartWs.RefreshAsync();
        var sSys = smartWs.Panels.Count == 0 ? null : smartWs.Panels[0];
        smartWs.CreatePanel("系统", display.Id, new(20, 20));
        smartWs.CreatePanel("开发", display.Id, new(260, 20));
        smartWs.CreatePanel("软件", display.Id, new(500, 20));
        smartWs.CreatePanel("文件", display.Id, new(740, 20));
        sSys = smartWs.Panels[0];
        var sysId = sSys.Active.Id;
        var devId = smartWs.Panels[1].Active.Id;
        var appId = smartWs.Panels[2].Active.Id;
        var docId = smartWs.Panels[3].Active.Id;
        smartWs.Assign(["keepDev"], devId, recordHabit: false);

        var (autoCount, inboxCount) = smartWs.SmartPartitionDesktop();
        var sInbox = smartWs.Service.FindInbox();
        Check(autoCount == 5 && inboxCount == 1 && sInbox is not null
            && smartWs.Service.OwnerOf("keepDev") == devId
            && smartWs.Service.OwnerOf("sPc") == sysId
            && smartWs.Service.OwnerOf("sBin") == sysId
            && smartWs.Service.OwnerOf("sAg") == devId
            && smartWs.Service.OwnerOf("sWx") == appId
            && smartWs.Service.OwnerOf("sDoc") == docId
            && smartWs.Service.OwnerOf("sUnknown") == sInbox.Id,
            "smart partition assigns high-confidence items to matching categories and routes uncertain items to inbox");

        var undone = smartWs.UndoLastAutoOrganize();
        Check(undone && smartWs.Service.FindInbox() is null
            && smartWs.Service.OwnerOf("keepDev") == devId
            && smartWs.Service.OwnerOf("sPc") is null
            && smartWs.Service.OwnerOf("sBin") is null
            && smartWs.Service.OwnerOf("sAg") is null
            && smartWs.Service.OwnerOf("sWx") is null
            && smartWs.Service.OwnerOf("sDoc") is null
            && smartWs.Service.OwnerOf("sUnknown") is null,
            "one-step undo restores all smart-partitioned items and removes auto-created empty inbox");
    }
}
