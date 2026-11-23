using Companion.Core.Keyboard;
using Companion.Core.Transfers;

namespace Companion.Core.Input;

/// <summary>
/// Serializes all synthesized input and enforces a single active controller. Input is accepted
/// only through the current <see cref="InputLease"/>; acquiring a new lease or disposing the
/// current one releases every button and modifier held through it, so no session can leave a button
/// or a key stuck down, and a superseded session can never press or release anything again.
/// </summary>
public sealed class InputDispatcher(IInputController controller, TimeProvider? time = null)
{
    /// <summary>OS input calls slower than this are reported through <see cref="SlowCall"/>.</summary>
    public static readonly TimeSpan SlowCallThreshold = TimeSpan.FromMilliseconds(20);

    private static readonly MouseButton[] AllButtons = Enum.GetValues<MouseButton>();

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly bool[] _held = new bool[AllButtons.Length];
    private Modifiers _heldModifiers;
    private InputLease? _owner;
    private long _lastLeaseId;
    private TimeSpan _slowestCall;

    // Sub-unit remainders, so slow finger motion is not truncated away.
    private double _pointerX, _pointerY, _wheelX, _wheelY;

    // The phone's edit context (input.text): bound to the focus target of its first edit, and closed by
    // anything that can move the PC's caret or change text outside it. Contexts only increase within a
    // lease; a new lease starts with none.
    private int _context;
    private bool _contextOpen;
    private FocusTarget _contextTarget;

    /// <summary>
    /// Raised outside the dispatcher lock after an OS input call took at least <see cref="SlowCallThreshold"/>
    /// (diagnostics: a slow SendInput points at Windows, e.g. a slow low-level input hook).
    /// </summary>
    public event Action<TimeSpan>? SlowCall;

    /// <summary>Makes a new lease the only one allowed to inject input, releasing anything the previous lease held.</summary>
    public InputLease Acquire()
    {
        lock (_gate)
        {
            ReleaseHeld();
            _pointerX = _pointerY = _wheelX = _wheelY = 0;
            _slowestCall = TimeSpan.Zero;
            _context = 0;
            _contextOpen = false;
            _owner = new InputLease(this, ++_lastLeaseId);
            return _owner;
        }
    }

    /// <summary>Releases every held button and modifier regardless of owner, e.g. at shutdown. Safe to call repeatedly.</summary>
    public void ReleaseAll()
    {
        lock (_gate)
        {
            ReleaseHeld();
        }
    }

    /// <summary>True when any button pressed through this dispatcher is still held down.</summary>
    public bool AnyButtonHeld
    {
        get
        {
            lock (_gate)
            {
                return _held.Contains(true);
            }
        }
    }

    /// <summary>Modifiers held down through <see cref="InputLease.SetModifier"/> and not yet released.</summary>
    public Modifiers HeldModifiers
    {
        get
        {
            lock (_gate)
            {
                return _heldModifiers;
            }
        }
    }

    internal bool IsOwner(InputLease lease)
    {
        lock (_gate)
        {
            return ReferenceEquals(_owner, lease);
        }
    }

    internal void Move(InputLease lease, double dx, double dy)
    {
        TimeSpan? slow = null;
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                _pointerX += dx;
                _pointerY += dy;
                var x = (int)_pointerX;
                var y = (int)_pointerY;
                if (x != 0 || y != 0)
                {
                    _pointerX -= x;
                    _pointerY -= y;
                    var start = _time.GetTimestamp();
                    controller.MoveBy(x, y);
                    slow = Measure(start);
                }
            }
        }

        Report(slow);
    }

    /// <summary>
    /// Puts the pointer at a desktop pixel (M2.1, pointing from the picture). Refused (<see cref="PointOutcome.ButtonHeld"/>)
    /// while this dispatcher holds a mouse button, since moving then would drag something across the screen. Relative
    /// motion's remainders start over. Doesn't close the phone's edit context: moving the pointer doesn't move the caret.
    /// </summary>
    internal PointOutcome MoveTo(InputLease lease, int x, int y)
    {
        TimeSpan? slow = null;
        var outcome = PointOutcome.Failed;
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                if (_held.Contains(true))
                {
                    outcome = PointOutcome.ButtonHeld;
                }
                else
                {
                    _pointerX = _pointerY = 0;
                    var start = _time.GetTimestamp();
                    outcome = controller.MoveTo(x, y) ? PointOutcome.Moved : PointOutcome.Failed;
                    slow = Measure(start);
                }
            }
        }

        Report(slow);
        return outcome;
    }

    /// <summary>
    /// M2.2, a tap on Screen Preview's picture: the pointer to a desktop pixel, then <paramref name="clicks"/> left clicks
    /// there (1, or 2 for a double tap), under one hold of the input lock (nothing comes between, so two are always a
    /// double click: same pixel, well within Windows' double-click time). Refused while a mouse button is held. Closes the
    /// phone's edit context, like any click.
    /// </summary>
    internal PointOutcome ClickAt(InputLease lease, int x, int y, int clicks = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(clicks, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(clicks, 2);
        TimeSpan? slow = null;
        var outcome = PointOutcome.Failed;
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                _contextOpen = false;
                if (_held.Contains(true))
                {
                    outcome = PointOutcome.ButtonHeld;
                }
                else
                {
                    _pointerX = _pointerY = 0;
                    var start = _time.GetTimestamp();
                    var left = (int)MouseButton.Left;
                    if (controller.MoveTo(x, y))
                    {
                        outcome = PointOutcome.Moved;
                        for (var i = 0; i < clicks && outcome == PointOutcome.Moved; i++)
                        {
                            outcome = PointOutcome.Failed;
                            if (controller.SetButton(MouseButton.Left, ButtonState.Down))
                            {
                                // Held until its release went out: a failed release stays held for the lease to release.
                                _held[left] = true;
                                if (controller.SetButton(MouseButton.Left, ButtonState.Up))
                                {
                                    _held[left] = false;
                                    outcome = PointOutcome.Moved;
                                }
                            }
                        }
                    }

                    slow = Measure(start);
                }
            }
        }

        Report(slow);
        return outcome;
    }

    internal void Scroll(InputLease lease, double dx, double dy)
    {
        TimeSpan? slow = null;
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                _wheelX += dx;
                _wheelY += dy;
                var x = (int)_wheelX;
                var y = (int)_wheelY;
                if (x != 0 || y != 0)
                {
                    _wheelX -= x;
                    _wheelY -= y;
                    var start = _time.GetTimestamp();
                    controller.Scroll(x, y);
                    slow = Measure(start);
                }
            }
        }

        Report(slow);
    }

    internal void Zoom(InputLease lease, int steps)
    {
        TimeSpan? slow = null;
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease) && steps != 0)
            {
                var start = _time.GetTimestamp();
                controller.Zoom(steps);
                slow = Measure(start);
            }
        }

        Report(slow);
    }

    internal void SetButton(InputLease lease, MouseButton button, ButtonState state)
    {
        TimeSpan? slow = null;
        lock (_gate)
        {
            var index = (int)button;
            var wantDown = state == ButtonState.Down;

            if (ReferenceEquals(_owner, lease))
            {
                _contextOpen = false; // A click can move the caret: the phone's edits start over.
            }

            // Ignore other sessions and duplicate transitions: never send a second down or an unmatched up.
            if (ReferenceEquals(_owner, lease) && _held[index] != wantDown)
            {
                // Only record the new state if the OS accepted it. A failed release stays "held" so
                // the next release attempt (session end, new lease, shutdown) retries it.
                var start = _time.GetTimestamp();
                if (controller.SetButton(button, state))
                {
                    _held[index] = wantDown;
                }

                slow = Measure(start);
            }
        }

        Report(slow);
    }

    /// <summary>
    /// Holds or releases one modifier across messages, tracked exactly like a mouse button: duplicate
    /// transitions are ignored, a press the OS refused is not recorded, and a release the OS refused
    /// stays held so every later release path retries it.
    /// </summary>
    internal void SetModifier(InputLease lease, Modifiers modifier, ButtonState state)
    {
        if (!KeyTable.ModifierOrder.Contains(modifier))
        {
            throw new ArgumentOutOfRangeException(nameof(modifier), "one modifier expected");
        }

        TimeSpan? slow = null;
        lock (_gate)
        {
            var wantDown = state == ButtonState.Down;
            if (ReferenceEquals(_owner, lease))
            {
                _contextOpen = false;
            }

            if (ReferenceEquals(_owner, lease) && ((_heldModifiers & modifier) != 0) != wantDown)
            {
                // The user's own release is plain, like a real key: Win pressed and released opens Start.
                var start = _time.GetTimestamp();
                if (controller.SetModifiers(modifier, state, masked: false))
                {
                    _heldModifiers = wantDown ? _heldModifiers | modifier : _heldModifiers & ~modifier;
                }

                slow = Measure(start);
            }
        }

        Report(slow);
    }

    /// <summary>
    /// Shortcuts and special keys: each chord is pressed and released in one atomic batch, so none of
    /// its modifiers stays down afterwards. Modifiers this session holds stay held. With
    /// <paramref name="appInFront"/> (an action meant for one app, M1.5), it is checked under the input
    /// lock right before the batch: when it says no, nothing is pressed (<see cref="TextInputOutcome.WrongApp"/>).
    /// </summary>
    internal TextInputOutcome SendChords(InputLease lease, IReadOnlyList<KeyChord> chords, Func<bool>? appInFront = null)
    {
        TimeSpan? slow = null;
        var outcome = TextInputOutcome.Failed;
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                _contextOpen = false; // Keys and shortcuts move the caret or change text; a refusal closes it too.
                if (appInFront is not null && !appInFront())
                {
                    return TextInputOutcome.WrongApp;
                }

                var start = _time.GetTimestamp();
                outcome = controller.SendChords(chords, _heldModifiers);
                slow = Measure(start);
            }
        }

        Report(slow);
        return outcome;
    }

    /// <summary>
    /// Typing from the phone's keyboard: Backspace <paramref name="back"/> times, then <paramref name="text"/>,
    /// in batches of at most <see cref="TypingPlan.MaxChunk"/> characters (the Backspaces go with the
    /// first), within the phone's edit context <paramref name="context"/>:
    /// <list type="bullet">
    /// <item>A new context must be greater than every earlier one and start with <c>back</c> 0 (the phone's
    /// line is empty then); it is bound to the focus target of its first edit.</item>
    /// <item>An edit of a closed context, or after the focus target changed, is refused with
    /// <see cref="TextInputOutcome.ContextChanged"/>: its Backspaces could hit text the phone never typed.</item>
    /// <item>Any refusal closes the context, so no later edit computed against the lost one applies.</item>
    /// </list>
    /// Refused while this session holds a modifier: Ctrl with text would be shortcuts.
    /// </summary>
    internal TextInputOutcome Edit(InputLease lease, int context, int back, string text)
    {
        TimeSpan? slow = null;
        var outcome = TextInputOutcome.Failed;
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                if (!EnterContext(context, back))
                {
                    outcome = TextInputOutcome.ContextChanged;
                }
                else if (_heldModifiers != Modifiers.None)
                {
                    _contextOpen = false;
                    outcome = TextInputOutcome.ModifierHeld;
                }
                else
                {
                    var start = _time.GetTimestamp();
                    outcome = TextInputOutcome.Sent;
                    var pending = back;
                    IReadOnlyList<string> chunks = text.Length == 0 ? [string.Empty] : TypingPlan.Chunks(text);
                    foreach (var chunk in chunks)
                    {
                        outcome = controller.Edit(pending, chunk);
                        pending = 0;
                        if (outcome != TextInputOutcome.Sent)
                        {
                            _contextOpen = false;
                            break;
                        }
                    }

                    slow = Measure(start);
                }
            }
        }

        Report(slow);
        return outcome;
    }

    /// <summary>True when an edit of <paramref name="context"/> may apply now; opens a new context if valid. Under the lock.</summary>
    private bool EnterContext(int context, int back)
    {
        if (context != _context)
        {
            if (context < _context)
            {
                return false; // An older context: it ended when a newer one began.
            }

            _context = context;
            _contextOpen = back == 0; // A new context starts on an empty line.
            _contextTarget = controller.CurrentFocus();
            return _contextOpen;
        }

        if (_contextOpen && controller.CurrentFocus() != _contextTarget)
        {
            _contextOpen = false; // Another window or control has the focus now.
        }

        return _contextOpen;
    }

    /// <summary>Ctrl+V in the focused app, for Paste in PC app. Nothing stays held afterwards.</summary>
    internal TextInputOutcome Paste(InputLease lease)
    {
        TimeSpan? slow = null;
        var outcome = TextInputOutcome.Failed;
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                _contextOpen = false; // Pasted text lands before the caret, outside the phone's line.
                if (_heldModifiers != Modifiers.None)
                {
                    outcome = TextInputOutcome.ModifierHeld; // Ctrl+V would become another shortcut.
                }
                else
                {
                    var start = _time.GetTimestamp();
                    outcome = controller.Paste();
                    slow = Measure(start);
                }
            }
        }

        Report(slow);
        return outcome;
    }

    /// <summary>
    /// One chunk of Type it. The lock is held for one chunk only, so pointer motion and buttons from the
    /// same session interleave between chunks instead of waiting for the whole text.
    /// </summary>
    internal TextInputOutcome TypeText(InputLease lease, string chunk)
    {
        TimeSpan? slow = null;
        var outcome = TextInputOutcome.Failed;
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                _contextOpen = false; // Type it lands before the caret, outside the phone's line.
                if (_heldModifiers != Modifiers.None)
                {
                    outcome = TextInputOutcome.ModifierHeld;
                }
                else
                {
                    var start = _time.GetTimestamp();
                    outcome = controller.TypeText(chunk);
                    slow = Measure(start);
                }
            }
        }

        Report(slow);
        return outcome;
    }

    /// <summary>Presses the left button for a gesture drag; tracked and released exactly like any other press.</summary>
    internal void StartDrag(InputLease lease, double directionX, double directionY)
    {
        TimeSpan? slow = null;
        lock (_gate)
        {
            var index = (int)MouseButton.Left;
            if (ReferenceEquals(_owner, lease))
            {
                _contextOpen = false;
            }

            if (ReferenceEquals(_owner, lease) && !_held[index])
            {
                var start = _time.GetTimestamp();
                if (controller.StartDrag(MouseButton.Left, directionX, directionY))
                {
                    _held[index] = true;
                }

                slow = Measure(start);
            }
        }

        Report(slow);
    }

    /// <summary>The slowest OS input call made through this lease since the last call; resets the measurement.</summary>
    internal TimeSpan TakeSlowestCall(InputLease lease)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_owner, lease))
            {
                return TimeSpan.Zero;
            }

            var slowest = _slowestCall;
            _slowestCall = TimeSpan.Zero;
            return slowest;
        }
    }

    internal void ReleaseHeld(InputLease lease)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                _contextOpen = false;
                ReleaseHeld();
            }
        }
    }

    internal void End(InputLease lease)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                _contextOpen = false;
                ReleaseHeld();
                _owner = null;
            }
        }
    }

    private TimeSpan? Measure(long start)
    {
        var elapsed = _time.GetElapsedTime(start);
        if (elapsed > _slowestCall)
        {
            _slowestCall = elapsed;
        }

        return elapsed >= SlowCallThreshold ? elapsed : null;
    }

    private void Report(TimeSpan? slow)
    {
        if (slow is { } duration)
        {
            SlowCall?.Invoke(duration);
        }
    }

    /// <summary>
    /// Buttons first, then modifiers (as a person lets go of the mouse, then the key). The modifiers go
    /// up in one masked batch: nobody asked for this release, so a lone Win or Alt must not open Start or
    /// a menu. Anything the OS refused stays held, to be retried by the next release path.
    /// </summary>
    private void ReleaseHeld()
    {
        foreach (var button in AllButtons)
        {
            if (_held[(int)button] && controller.SetButton(button, ButtonState.Up))
            {
                _held[(int)button] = false;
            }
        }

        if (_heldModifiers != Modifiers.None && controller.SetModifiers(_heldModifiers, ButtonState.Up, masked: true))
        {
            _heldModifiers = Modifiers.None;
        }
    }
}

/// <summary>
/// Exclusive right to inject input, held by one session at a time. Calls on a lease that has been
/// superseded or disposed are ignored. Disposing releases all buttons and modifiers held through the lease.
/// </summary>
public sealed class InputLease : IDisposable
{
    private readonly InputDispatcher _dispatcher;

    internal InputLease(InputDispatcher dispatcher, long id)
    {
        _dispatcher = dispatcher;
        Id = id;
    }

    public long Id { get; }

    public bool IsActive => _dispatcher.IsOwner(this);

    public void Move(double dx, double dy) => _dispatcher.Move(this, dx, dy);

    /// <summary>M2.1: the pointer to a desktop pixel (pointing from Screen Preview's picture); never clicks.</summary>
    public PointOutcome MoveTo(int x, int y) => _dispatcher.MoveTo(this, x, y);

    /// <summary>
    /// M2.2: the pointer to a desktop pixel and a left click there (a tap on Screen Preview's picture), or a double click
    /// (<paramref name="clicks"/> 2, a double tap).
    /// </summary>
    public PointOutcome ClickAt(int x, int y, int clicks = 1) => _dispatcher.ClickAt(this, x, y, clicks);

    public void Scroll(double dx, double dy) => _dispatcher.Scroll(this, dx, dy);

    /// <summary>Zoom the focused application in (positive) or out (negative) by whole steps.</summary>
    public void Zoom(int steps) => _dispatcher.Zoom(this, steps);

    public void SetButton(MouseButton button, ButtonState state) => _dispatcher.SetButton(this, button, state);

    /// <summary>Holds (down) or releases (up) one modifier across messages; released at the latest when the lease ends.</summary>
    public void SetModifier(Modifiers modifier, ButtonState state) => _dispatcher.SetModifier(this, modifier, state);

    /// <summary>Presses the chords as one atomic batch (see <see cref="IInputController.SendChords"/>).</summary>
    public TextInputOutcome SendChords(IReadOnlyList<KeyChord> chords, Func<bool>? appInFront = null) => _dispatcher.SendChords(this, chords, appInFront);

    /// <summary>
    /// Backspace <paramref name="back"/> times, then types <paramref name="text"/> (at most 256 UTF-16 units),
    /// within the phone's edit context <paramref name="context"/> (see <see cref="InputDispatcher"/>).
    /// </summary>
    public TextInputOutcome Edit(int context, int back, string text) => _dispatcher.Edit(this, context, back, text);

    /// <summary>Ctrl+V in the focused app; <see cref="TextInputOutcome.Failed"/> if this lease no longer owns input.</summary>
    public TextInputOutcome Paste() => _dispatcher.Paste(this);

    /// <summary>Types one chunk (see <see cref="IInputController.TypeText"/>); <see cref="TextInputOutcome.Failed"/> if this lease no longer owns input.</summary>
    public TextInputOutcome TypeText(string chunk) => _dispatcher.TypeText(this, chunk);

    /// <summary>Left press that starts a gesture drag moving roughly along (dx, dy); released with SetButton(Left, Up).</summary>
    public void StartDrag(double directionX, double directionY) => _dispatcher.StartDrag(this, directionX, directionY);

    /// <summary>Releases every button and modifier held through this lease; the lease stays active.</summary>
    public void ReleaseHeld() => _dispatcher.ReleaseHeld(this);

    /// <summary>The slowest OS input call since the previous call (diagnostics); zero if this lease is not active.</summary>
    public TimeSpan TakeSlowestCall() => _dispatcher.TakeSlowestCall(this);

    public void Dispose() => _dispatcher.End(this);
}
