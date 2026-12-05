namespace Organizer.Core;

public enum PanelEdge { Left, Right, Top, Bottom }

public static class PanelSnapping
{
    // Always use the gesture origin, never the previous snapped frame.
    public static RectD Drag(RectD origin, PointD start, PointD cursor) => origin with
        { X = origin.X + cursor.X - start.X, Y = origin.Y + cursor.Y - start.Y };

    public static RectD ResizeFromOrigin(RectD origin, RectD proposed, PanelEdge edge, double width, double height, IEnumerable<RectD> others)
    {
        var right = origin.X + origin.Width; var bottom = origin.Y + origin.Height;
        var minWidth = Math.Min(260, width); var minHeight = Math.Min(200, height);
        var bounds = edge switch
        {
            PanelEdge.Left => origin with { X = Math.Clamp(proposed.X, 0, right - minWidth), Width = right - Math.Clamp(proposed.X, 0, right - minWidth) },
            PanelEdge.Right => origin with { Width = Math.Clamp(proposed.X + proposed.Width, origin.X + minWidth, width) - origin.X },
            PanelEdge.Top => origin with { Y = Math.Clamp(proposed.Y, 0, bottom - minHeight), Height = bottom - Math.Clamp(proposed.Y, 0, bottom - minHeight) },
            _ => origin with { Height = Math.Clamp(proposed.Y + proposed.Height, origin.Y + minHeight, height) - origin.Y }
        };
        return Resize(bounds, edge, width, height, others);
    }

    public static RectD Resize(RectD bounds, PanelEdge edge, double width, double height, IEnumerable<RectD> others, double distance = 8)
    {
        var horizontal = edge is PanelEdge.Left or PanelEdge.Right;
        var far = edge is PanelEdge.Right or PanelEdge.Bottom;
        var nearEdge = horizontal ? bounds.X : bounds.Y;
        var farEdge = horizontal ? bounds.X + bounds.Width : bounds.Y + bounds.Height;
        var raw = far ? farEdge : nearEdge; var best = distance + 0.001; var snapped = raw;
        var min = horizontal ? Math.Min(260, width) : Math.Min(200, height);
        void Candidate(double value)
        {
            if (value < 0 || value > (horizontal ? width : height) || (far ? value - nearEdge : farEdge - value) < min) return;
            var delta = Math.Abs(value - raw);
            if (delta <= distance && delta < best) { best = delta; snapped = value; }
        }
        Candidate(0); Candidate(horizontal ? width : height);
        foreach (var other in others)
        {
            Candidate(horizontal ? other.X : other.Y);
            Candidate(horizontal ? other.X + other.Width : other.Y + other.Height);
        }
        return edge switch
        {
            PanelEdge.Left => bounds with { X = snapped, Width = farEdge - snapped },
            PanelEdge.Right => bounds with { Width = snapped - nearEdge },
            PanelEdge.Top => bounds with { Y = snapped, Height = farEdge - snapped },
            _ => bounds with { Height = snapped - nearEdge }
        };
    }
    public static RectD Move(RectD moving, double width, double height, IEnumerable<RectD> others, double distance = 12)
    {
        var x = moving.X; var y = moving.Y; var bestX = distance + 0.001; var bestY = bestX;
        void X(double target) { var d = Math.Abs(target - moving.X); if (d <= distance && d < bestX) { bestX = d; x = target; } }
        void Y(double target) { var d = Math.Abs(target - moving.Y); if (d <= distance && d < bestY) { bestY = d; y = target; } }
        X(0); X(width - moving.Width); Y(0); Y(height - moving.Height);
        foreach (var other in others)
        {
            if (moving.Y < other.Y + other.Height + distance && moving.Y + moving.Height > other.Y - distance)
            { X(other.X - moving.Width); X(other.X + other.Width); X(other.X); X(other.X + other.Width - moving.Width); }
            if (moving.X < other.X + other.Width + distance && moving.X + moving.Width > other.X - distance)
            { Y(other.Y - moving.Height); Y(other.Y + other.Height); Y(other.Y); Y(other.Y + other.Height - moving.Height); }
        }
        return moving with { X = x, Y = y };
    }
}
