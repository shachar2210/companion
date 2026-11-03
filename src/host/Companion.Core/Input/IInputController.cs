using Companion.Core.Keyboard;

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

    /// <summary>
    /// Presses Backspace <paramref name="back"/> times, then types <paramref name="chunk"/> exactly like
    /// <see cref="TypeText"/>, as one atomic batch (the phone's keyboard: an autocorrect replaces a word
    /// in one step). <paramref name="chunk"/> may be empty. Refused like <see cref="TypeText"/>.
    /// </summary>
    TextInputOutcome Edit(int back, string chunk);

    /// <summary>
    /// Presses each chord in order as one atomic batch: its modifiers down (Ctrl, Alt, Shift, Win), its key
    /// down and up <see cref="KeyChord.Repeat"/> times, its modifiers up in reverse order, so no key stays
    /// down afterwards. Modifiers in <paramref name="held"/> are already down (held by the session) and are
    /// neither pressed nor released; other modifiers already down on the PC combine with the chord.
    /// </summary>
    TextInputOutcome SendChords(IReadOnlyList<KeyChord> chords, Modifiers held);

    /// <summary>
    /// Presses (<see cref="ButtonState.Down"/>) or releases modifiers that stay down across calls, as one
    /// batch. A <paramref name="masked"/> release first taps a key that does nothing, so that a Win or Alt
    /// pressed and released alone doesn't open Start or the app's menu: for releases nobody asked for,
    /// such as a session ending. Returns false if the OS refused the input.
    /// </summary>
    bool SetModifiers(Modifiers modifiers, ButtonState state, bool masked);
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
