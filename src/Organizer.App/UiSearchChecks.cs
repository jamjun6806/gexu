using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Organizer.App.Views;

namespace Organizer.App;

internal static partial class UiSmokeChecks
{
    private static async Task CheckPanelSearchAsync(PanelWindow window, string directory, Action<bool, string> check)
    {
        var panel = window.Panel;
        var control = (PanelControl)window.Content;
        var collapse = (Button)control.FindName("CollapseButton");
        var locking = (Button)control.FindName("LockButton");
        var search = (Button)control.FindName("SearchButton");
        var settings = (Button)control.FindName("SettingsButton");
        var tabs = (FrameworkElement)control.FindName("HeaderTabs");
        var editor = (TextBox)control.FindName("SearchEditor");
        var searchBar = (FrameworkElement)control.FindName("SearchBar");
        var noResults = (FrameworkElement)control.FindName("NoSearchResults");
        var original = panel.Rows.SelectMany(row => row.Items).ToArray();
        var originalBounds = panel.Bounds;
        var state = System.Text.Json.JsonSerializer.Serialize(window.Workspace.Service.State);
        double X(FrameworkElement element) => element.TranslatePoint(new(0, 0), control).X;
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool LayoutFits() => X(collapse) < X(locking) && X(locking) + locking.ActualWidth <= X(tabs)
            && X(tabs) + tabs.ActualWidth <= X(search) && X(search) + search.ActualWidth <= X(settings)
            && X(settings) + settings.ActualWidth < control.ActualWidth;
        try
        {
            check(original.Length > 0 && LayoutFits(), "header places collapse and lock before tabs, search and more after tabs without overlap");
            Click(search); await Render();
            check(panel.IsSearchOpen && searchBar.IsVisible && string.IsNullOrEmpty(editor.Text), "search button opens an empty inline search field");
            original[0].IsSelected = true;
            editor.Text = "  " + original[0].Name.ToUpperInvariant() + "  "; await Render();
            var expected = original.Where(item => item.Name.Contains(editor.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            check(panel.Rows.SelectMany(row => row.Items).SequenceEqual(expected) && expected.Length > 0
                && window.Workspace.Selected().Length == 0, "typing filters the active category by name, ignores case and edge spaces, and clears prior selection");
            check(panel.ItemCount == $"匹配 {expected.Length} / {panel.Active.ItemIds.Count} 个项目", "search footer reports matched and total items");
            Capture(control, Path.Combine(directory, "partition-search.png"));
            await window.Workspace.RefreshAsync(); await Render();
            check(panel.Rows.SelectMany(row => row.Items).SequenceEqual(expected) && panel.IsSearchOpen, "catalog refresh preserves the active search");
            editor.Text = Guid.NewGuid().ToString("N"); await Render();
            check(panel.Rows.Count == 0 && noResults.IsVisible && !panel.IsEmpty, "unmatched search displays a result message instead of the empty-category drop prompt");
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(control), 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            editor.RaiseEvent(escape); await Render();
            check(escape.Handled && !panel.IsSearchOpen && !searchBar.IsVisible && panel.Rows.SelectMany(row => row.Items).SequenceEqual(original),
                "Escape closes search and restores the full category in its original order");
            Click(search); editor.Text = original[0].Name; await Render();
            Click((Button)control.FindName("CloseSearchButton")); await Render();
            check(!panel.IsSearchOpen && panel.SearchText.Length == 0 && panel.Rows.SelectMany(row => row.Items).SequenceEqual(original), "close button clears filtering");
            Click(collapse); Click(search); await Render();
            check(!panel.IsCollapsed && panel.IsSearchOpen && searchBar.IsVisible, "search from a folded header expands the category before focusing the field");
            editor.Text = original[0].Name; Click(collapse); await Render();
            check(panel.IsCollapsed && !panel.IsSearchOpen && panel.SearchText.Length == 0 && !searchBar.IsVisible, "folding clears search and retains only the header");
            Click(collapse); Click(locking); Click(search); await Render();
            check(panel.Locked && panel.IsSearchOpen, "locked partitions still allow searching their contents");
            Click(search); Click(locking); await Render();
            panel.CommitGeometry(window.ScreenId, originalBounds with { Width = 260 }, window.SurfaceWidth, window.SurfaceHeight); await Render();
            check(LayoutFits(), "all header actions remain accessible at the minimum partition width");
            Click(search); await Render();
            check(editor.ActualWidth > 150 && searchBar.IsVisible, "minimum-width partition retains a usable search field");
            Capture(control, Path.Combine(directory, "partition-search-narrow.png"));
        }
        finally
        {
            panel.CloseSearch();
            if (panel.Locked) panel.ToggleLocked();
            if (panel.IsCollapsed) panel.ToggleCollapsed(window.SurfaceWidth, window.SurfaceHeight);
            panel.CommitGeometry(window.ScreenId, originalBounds, window.SurfaceWidth, window.SurfaceHeight);
            await Render();
        }
        check(System.Text.Json.JsonSerializer.Serialize(window.Workspace.Service.State) == state,
            "search and closing it preserve all membership, file locations and expanded geometry");
    }
}
