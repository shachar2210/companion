namespace Companion.Core.Input;

public enum MouseButton
{
    Left,
    Right,
    Middle,
}

public enum ButtonState
{
    Up,
    Down,
}

/// <summary>
/// Platform input sink. Implementations synthesize OS input and report whether the OS accepted it.
/// Callers (the <see cref="InputDispatcher"/>) serialize access, so implementations need not be thread-safe.
/// </summary>
public interface IInputController
{
    /// <summary>Relative pointer motion in pointer units; the OS may apply its own pointer acceleration.</summary>
    bool MoveBy(int dx, int dy);

    bool SetButton(MouseButton button, ButtonState state);

    /// <summary>
    /// Press <paramref name="button"/> to begin a drag that will move roughly along the given direction.
    /// Implementations may place the press a few pixels away from the pointer so that it does not
    /// combine with a click just before it into a double click (a tap followed by a tap-drag).
    /// </summary>
    bool StartDrag(MouseButton button, double directionX, double directionY);

    /// <summary>Wheel motion in wheel units (120 = one notch). Positive vertical scrolls down; positive horizontal scrolls right.</summary>
    bool Scroll(int horizontal, int vertical);

    /// <summary>
    /// Zoom the focused application by whole steps: positive zooms in, negative zooms out. How a step
    /// is expressed is platform-specific (Windows: Ctrl + one wheel notch per step).
    /// </summary>
    bool Zoom(int steps);
}
