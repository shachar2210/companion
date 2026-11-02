namespace Companion.Core.Input;

/// <summary>
/// Serializes all synthesized input and enforces a single active controller. Input is accepted
/// only through the current <see cref="InputLease"/>; acquiring a new lease or disposing the
/// current one releases every button pressed through it, so no session can leave a button stuck
/// down, and a superseded session can never press or release anything again.
/// </summary>
public sealed class InputDispatcher(IInputController controller)
{
    private static readonly MouseButton[] AllButtons = Enum.GetValues<MouseButton>();

    private readonly Lock _gate = new();
    private readonly bool[] _held = new bool[AllButtons.Length];
    private InputLease? _owner;
    private long _lastLeaseId;

    // Sub-unit remainders, so slow finger motion is not truncated away.
    private double _pointerX, _pointerY, _wheelX, _wheelY;

    /// <summary>Makes a new lease the only one allowed to inject input, releasing anything the previous lease held.</summary>
    public InputLease Acquire()
    {
        lock (_gate)
        {
            ReleaseHeldButtons();
            _pointerX = _pointerY = _wheelX = _wheelY = 0;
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
        lock (_gate)
        {
            if (!ReferenceEquals(_owner, lease))
            {
                return;
            }

            _pointerX += dx;
            _pointerY += dy;
            var x = (int)_pointerX;
            var y = (int)_pointerY;
            if (x == 0 && y == 0)
            {
                return;
            }

            _pointerX -= x;
            _pointerY -= y;
            controller.MoveBy(x, y);
        }
    }

    internal void Scroll(InputLease lease, double dx, double dy)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_owner, lease))
            {
                return;
            }

            _wheelX += dx;
            _wheelY += dy;
            var x = (int)_wheelX;
            var y = (int)_wheelY;
            if (x == 0 && y == 0)
            {
                return;
            }

            _wheelX -= x;
            _wheelY -= y;
            controller.Scroll(x, y);
        }
    }

    internal void SetButton(InputLease lease, MouseButton button, ButtonState state)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_owner, lease))
            {
                return;
            }

            var index = (int)button;
            var wantDown = state == ButtonState.Down;
            if (_held[index] == wantDown)
            {
                return; // Duplicate transition: never send a second down or an unmatched up.
            }

            // Only record the new state if the OS accepted it. A failed release stays "held" so
            // the next release attempt (session end, new lease, shutdown) retries it.
            if (controller.SetButton(button, state))
            {
                _held[index] = wantDown;
            }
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

    public void SetButton(MouseButton button, ButtonState state) => _dispatcher.SetButton(this, button, state);

    public void ReleaseButtons() => _dispatcher.ReleaseButtons(this);

    public void Dispose() => _dispatcher.End(this);
}
