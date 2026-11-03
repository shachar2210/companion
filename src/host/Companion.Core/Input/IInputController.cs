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

    /// <summary>
    /// Presses the paste shortcut (Windows: Ctrl+V) in the focused application, as one atomic batch
    /// that leaves no key held.
    /// </summary>
    TextInputOutcome Paste();

    /// <summary>
    /// Types <paramref name="chunk"/> into the focused application as characters, as one atomic batch:
    /// line breaks (LF) press Enter and tabs press Tab. Chunks are at most 64 UTF-16 units and never
    /// split a surrogate pair. Refused while Ctrl, Alt or Windows is held, which could turn characters
    /// into shortcuts.
    /// </summary>
    TextInputOutcome TypeText(string chunk);
}

public enum TextInputOutcome
{
    Sent,

    /// <summary>Ctrl, Alt or Windows is held down (for example on the PC's own keyboard).</summary>
    ModifierHeld,

    /// <summary>The focused app runs with higher privileges (as administrator); Windows would discard the input.</summary>
    ElevatedTarget,

    /// <summary>No app has the keyboard focus (for example, the PC is locked).</summary>
    NoTarget,

    /// <summary>Windows refused the input, or this session no longer owns input.</summary>
    Failed,
}
