namespace Companion.Core.Input;

/// <summary>
/// Serializes all synthesized input and enforces a single active controller. Input is accepted
/// only through the current <see cref="InputLease"/>; acquiring a new lease or disposing the
/// current one releases every button pressed through it, so no session can leave a button stuck
/// down, and a superseded session can never press or release anything again.
/// </summary>
public sealed class InputDispatcher(IInputController controller, TimeProvider? time = null)
{
    /// <summary>OS input calls slower than this are reported through <see cref="SlowCall"/>.</summary>
    public static readonly TimeSpan SlowCallThreshold = TimeSpan.FromMilliseconds(20);

    private static readonly MouseButton[] AllButtons = Enum.GetValues<MouseButton>();

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly bool[] _held = new bool[AllButtons.Length];
    private InputLease? _owner;
    private long _lastLeaseId;
    private TimeSpan _slowestCall;

    // Sub-unit remainders, so slow finger motion is not truncated away.
    private double _pointerX, _pointerY, _wheelX, _wheelY;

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
            ReleaseHeldButtons();
            _pointerX = _pointerY = _wheelX = _wheelY = 0;
            _slowestCall = TimeSpan.Zero;
            _owner = new InputLease(this, ++_lastLeaseId);
            return _owner;
        }
    }

    /// <summary>Releases every held button regardless of owner, e.g. at shutdown. Safe to call repeatedly.</summary>
    public void ReleaseAll()
    {
        lock (_gate)
        {
            ReleaseHeldButtons();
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

    /// <summary>Ctrl+V in the focused app, for Paste in PC app. Nothing stays held afterwards.</summary>
    internal TextInputOutcome Paste(InputLease lease)
    {
        TimeSpan? slow = null;
        var outcome = TextInputOutcome.Failed;
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                var start = _time.GetTimestamp();
                outcome = controller.Paste();
                slow = Measure(start);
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
                var start = _time.GetTimestamp();
                outcome = controller.TypeText(chunk);
                slow = Measure(start);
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

    internal void ReleaseButtons(InputLease lease)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                ReleaseHeldButtons();
            }
        }
    }

    internal void End(InputLease lease)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_owner, lease))
            {
                ReleaseHeldButtons();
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

    private void ReleaseHeldButtons()
    {
        foreach (var button in AllButtons)
        {
            if (_held[(int)button] && controller.SetButton(button, ButtonState.Up))
            {
                _held[(int)button] = false;
            }
        }
    }
}

/// <summary>
/// Exclusive right to inject input, held by one session at a time. Calls on a lease that has been
/// superseded or disposed are ignored. Disposing releases all buttons pressed through the lease.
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

    public void Scroll(double dx, double dy) => _dispatcher.Scroll(this, dx, dy);

    /// <summary>Zoom the focused application in (positive) or out (negative) by whole steps.</summary>
    public void Zoom(int steps) => _dispatcher.Zoom(this, steps);

    public void SetButton(MouseButton button, ButtonState state) => _dispatcher.SetButton(this, button, state);

    /// <summary>Ctrl+V in the focused app; <see cref="TextInputOutcome.Failed"/> if this lease no longer owns input.</summary>
    public TextInputOutcome Paste() => _dispatcher.Paste(this);

    /// <summary>Types one chunk (see <see cref="IInputController.TypeText"/>); <see cref="TextInputOutcome.Failed"/> if this lease no longer owns input.</summary>
    public TextInputOutcome TypeText(string chunk) => _dispatcher.TypeText(this, chunk);

    /// <summary>Left press that starts a gesture drag moving roughly along (dx, dy); released with SetButton(Left, Up).</summary>
    public void StartDrag(double directionX, double directionY) => _dispatcher.StartDrag(this, directionX, directionY);

    public void ReleaseButtons() => _dispatcher.ReleaseButtons(this);

    /// <summary>The slowest OS input call since the previous call (diagnostics); zero if this lease is not active.</summary>
    public TimeSpan TakeSlowestCall() => _dispatcher.TakeSlowestCall(this);

    public void Dispose() => _dispatcher.End(this);
}
