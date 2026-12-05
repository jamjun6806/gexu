using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Organizer.Core;
using Organizer.Windows;

namespace Organizer.App;

/// <summary>One frozen, blurred wallpaper texture shared by all panels on a display.</summary>
internal sealed class FrostedBackdrop(BitmapSource image, double width, double height)
{
    internal Brush BrushFor(RectD bounds)
    {
        var brush = new ImageBrush(image)
        {
            // Keep the wallpaper at its display size. Changing the panel size only
            // reveals/crops pixels; it must never stretch a previously sampled patch.
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new(-bounds.X, -bounds.Y, width, height),
            TileMode = TileMode.None,
            Stretch = Stretch.Fill
        };
        brush.Freeze(); return brush;
    }
    internal static FrostedBackdrop From(WallpaperFrame frame, double width, double height)
    {
        var image = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Pbgra32, null, frame.Pixels, frame.Width * 4);
        image.Freeze(); return new(image, width, height);
    }
    internal static FrostedBackdrop Demo(double width, double height)
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(new LinearGradientBrush(Color.FromRgb(94, 97, 103), Color.FromRgb(34, 35, 38), 35), null, new(0, 0, width, height));
            drawing.DrawEllipse(new SolidColorBrush(Color.FromRgb(116, 116, 110)), null, new(width * 0.8, height * 0.75), width * 0.42, height * 0.7);
        }
        visual.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 36 };
        var image = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32); image.Render(visual); image.Freeze();
        return new(image, width, height);
    }
}
