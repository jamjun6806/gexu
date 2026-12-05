using System.Windows;

namespace Organizer.App.Views;

/// <summary>Distinguishes a completed single-category double click from a drag.</summary>
internal sealed class TitlePressGesture
{
    private Point? _origin;
    private bool _rename;
    internal void Press(Point point, int clicks = 1, bool singleCategory = false)
    { _origin = point; _rename = singleCategory && clicks == 2; }
    internal bool Move(Point point, double horizontal, double vertical)
    {
        if (_origin is not { } start || Math.Abs(point.X - start.X) < horizontal && Math.Abs(point.Y - start.Y) < vertical) return false;
        Cancel(); return true;
    }
    internal bool Release() { var rename = _origin is not null && _rename; Cancel(); return rename; }
    internal void Cancel() { _origin = null; _rename = false; }
}
