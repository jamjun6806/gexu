using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Organizer.App.Views;

internal static class MenuIcons
{
    private static readonly Brush NormalBrush = Freeze(new SolidColorBrush(Color.FromRgb(216, 222, 233)));
    private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(96, 197, 255)));
    private static readonly Brush DangerBrush = Freeze(new SolidColorBrush(Color.FromRgb(242, 160, 160)));

    private static Brush Freeze(Brush brush) { brush.Freeze(); return brush; }

    private static UIElement Glyph(string data, Brush? stroke = null, double thickness = 1.35) => new System.Windows.Shapes.Path
    {
        Data = Geometry.Parse(data),
        Stroke = stroke ?? NormalBrush,
        StrokeThickness = thickness,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        Width = 14,
        Height = 14,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        SnapsToDevicePixels = true
    };

    internal static UIElement NewPanel() => Glyph("M 2,4 C 2,2.9 2.9,2 4,2 L 12,2 C 13.1,2 14,2.9 14,4 L 14,12 C 14,13.1 13.1,14 12,14 L 4,14 C 2.9,14 2,13.1 2,12 Z M 8,5 L 8,11 M 5,8 L 11,8");
    internal static UIElement AddCategory() => Glyph("M 2,5 L 2,12 C 2,13.1 2.9,14 4,14 L 12,14 C 13.1,14 14,13.1 14,12 L 14,6 C 14,4.9 13.1,4 12,4 L 8,4 L 6.5,2 L 4,2 C 2.9,2 2,2.9 2,4 Z M 8,7 L 8,11 M 6,9 L 10,9");
    internal static UIElement Rename() => Glyph("M 9.8,3.2 L 12.8,6.2 M 3,13 L 3.8,9.2 L 11.1,1.9 C 11.6,1.4 12.4,1.4 12.9,1.9 L 14.1,3.1 C 14.6,3.6 14.6,4.4 14.1,4.9 L 6.8,12.2 Z");
    internal static UIElement Dissolve() => Glyph("M 3,5 L 13,5 M 6,5 L 6,3.2 C 6,2.5 6.5,2 7.2,2 L 8.8,2 C 9.5,2 10,2.5 10,3.2 L 10,5 M 4.5,5 L 5.2,13 C 5.3,13.6 5.8,14 6.4,14 L 9.6,14 C 10.2,14 10.7,13.6 10.8,13 L 11.5,5 M 6.8,7.8 L 6.8,11.2 M 9.2,7.8 L 9.2,11.2", DangerBrush);
    internal static UIElement Inbox() => Glyph("M 2,9 L 4,3 C 4.2,2.4 4.7,2 5.4,2 L 10.6,2 C 11.3,2 11.8,2.4 12,3 L 14,9 L 14,12.5 C 14,13.3 13.3,14 12.5,14 L 3.5,14 C 2.7,14 2,13.3 2,12.5 Z M 2,9 L 5.5,9 L 6.5,11 L 9.5,11 L 10.5,9 L 14,9", AccentBrush);
    internal static UIElement SmartPartition() => Glyph("M 8,1.5 L 9.6,6.4 L 14.5,8 L 9.6,9.6 L 8,14.5 L 6.4,9.6 L 1.5,8 L 6.4,6.4 Z M 13,2 L 13,4.4 M 11.8,3.2 L 14.2,3.2", AccentBrush);
    internal static UIElement Sweep() => Glyph("M 8,2 L 8,10 M 4.8,6.8 L 8,10 L 11.2,6.8 M 2.5,12.5 L 13.5,12.5", AccentBrush);
    internal static UIElement Folder() => Glyph("M 2,4.5 C 2,3.4 2.9,2.5 4,2.5 L 6.6,2.5 L 8.1,4.2 L 12,4.2 C 13.1,4.2 14,5.1 14,6.2 L 14,12 C 14,13.1 13.1,14 12,14 L 4,14 C 2.9,14 2,13.1 2,12 Z");
    internal static UIElement RestoreDesktop() => Glyph("M 6,3 L 2.5,6.5 L 6,10 M 3,6.5 L 10,6.5 C 12,6.5 13.5,8 13.5,10 C 13.5,12 12,13.5 10,13.5 L 6,13.5");
    internal static UIElement Ignore() => Glyph("M 8,2 A 6,6 0 1 0 8,14 A 6,6 0 1 0 8,2 Z M 3.8,3.8 L 12.2,12.2");
    internal static UIElement Clear() => Glyph("M 3,3 L 13,13 M 13,3 L 3,13");
    internal static UIElement Exit() => Glyph("M 6,2.5 L 4,2.5 C 3.2,2.5 2.5,3.2 2.5,4 L 2.5,12 C 2.5,12.8 3.2,13.5 4,13.5 L 6,13.5 M 10.5,5 L 13.5,8 L 10.5,11 M 6.2,8 L 13.2,8", DangerBrush);

    internal static MenuItem CreateItem(string header, Action action, UIElement? icon = null, bool danger = false, string? toolTip = null)
    {
        var item = new MenuItem { Header = header, Icon = icon };
        if (danger) item.Tag = "Danger";
        if (!string.IsNullOrEmpty(toolTip)) item.ToolTip = toolTip;
        item.Click += (_, _) => action();
        return item;
    }

    internal static MenuItem CreateToggle(string header, bool isChecked, Action action, string? toolTip = null)
    {
        var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = isChecked };
        if (!string.IsNullOrEmpty(toolTip)) item.ToolTip = toolTip;
        item.Click += (_, _) => action();
        return item;
    }
}
