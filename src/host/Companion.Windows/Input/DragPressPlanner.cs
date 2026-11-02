namespace Companion.Windows.Input;

internal readonly record struct ScreenPoint(int X, int Y);

internal readonly record struct PressRecord(ScreenPoint At, long Tick);

/// <summary>
/// Decides where to press for a gesture drag so that Windows does not merge the press with a click
/// just before it into a double click. Windows treats a press as the second click of a double click
/// when it comes within the double-click time and inside a rectangle (SM_CXDOUBLECLK × SM_CYDOUBLECLK,
/// 4 × 4 px by default) centered on the previous press. Then a title bar would maximize instead of
/// moving, and text would be selected word by word.
/// </summary>
internal static class DragPressPlanner
{
    /// <summary>Extra pixels beyond the double-click rectangle, for rounding and DPI scaling.</summary>
    private const int Margin = 2;

    /// <summary>
    /// Our clock and Windows' input timestamps are read at slightly different moments (and tick in ~16 ms
    /// steps), so treat a press just past the double-click time as still inside it: an unneeded step
    /// aside is harmless, a missed one is a double click.
    /// </summary>
    private const long TimeToleranceMs = 50;

    /// <summary>
    /// Returns where to press (and a mirrored alternative in case the first is clamped at a screen edge),
    /// or null when a press at the pointer cannot form a double click. The step is sideways to the drag
    /// direction: a horizontal drag (text selection, a vertical splitter) presses a few pixels above or
    /// below, which keeps it on the same text line or splitter, and the pointer then moves straight back.
    /// </summary>
    public static (ScreenPoint Primary, ScreenPoint Alternate)? Plan(
        ScreenPoint cursor,
        PressRecord? previous,
        long nowTick,
        uint doubleClickTimeMs,
        int rectWidth,
        int rectHeight,
        double directionX,
        double directionY)
    {
        if (previous is not { } last
            || nowTick - last.Tick > doubleClickTimeMs + TimeToleranceMs
            || !IsInsideDoubleClickArea(cursor, last.At, rectWidth, rectHeight))
        {
            return null;
        }

        var halfWidth = Math.Max(rectWidth, 2) / 2;
        var halfHeight = Math.Max(rectHeight, 2) / 2;
        if (Math.Abs(directionX) >= Math.Abs(directionY))
        {
            var below = new ScreenPoint(cursor.X, last.At.Y + halfHeight + Margin);
            var above = new ScreenPoint(cursor.X, last.At.Y - halfHeight - Margin);
            return cursor.Y >= last.At.Y ? (below, above) : (above, below);
        }

        var right = new ScreenPoint(last.At.X + halfWidth + Margin, cursor.Y);
        var left = new ScreenPoint(last.At.X - halfWidth - Margin, cursor.Y);
        return cursor.X >= last.At.X ? (right, left) : (left, right);
    }

    public static bool IsInsideDoubleClickArea(ScreenPoint point, ScreenPoint previousPress, int rectWidth, int rectHeight) =>
        Math.Abs(point.X - previousPress.X) <= Math.Max(rectWidth, 2) / 2
        && Math.Abs(point.Y - previousPress.Y) <= Math.Max(rectHeight, 2) / 2;
}
