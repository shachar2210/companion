using Companion.Core.Input;
using Companion.Core.Protocol;

namespace Companion.Host;

/// <summary>
/// Tracks WebSocket connections and enforces a single active controller: activating a session
/// supersedes the previous one (its buttons are released immediately and it is closed with
/// <see cref="CloseCodes.SessionReplaced"/>).
/// </summary>
public sealed class SessionManager(InputDispatcher dispatcher, int maxConnections)
{
    private readonly Lock _gate = new();
    private readonly HashSet<ControlConnection> _connections = [];

    // Connections announced with Activated and not yet with Ended: the two events always pair up.
    private readonly HashSet<ControlConnection> _announced = [];
    private ControlConnection? _active;
    private int _reserved;

    /// <summary>
    /// Raised when a connection becomes the active controller. Its <see cref="ControlConnection.Device"/> is
    /// known by then.
    /// </summary>
    public event Action<ControlConnection>? Activated;

    /// <summary>Raised when a connection that was announced with <see cref="Activated"/> ends: once for each.</summary>
    public event Action<ControlConnection>? Ended;

    public ControlConnection? Active
    {
        get
        {
            lock (_gate)
            {
                return _active;
            }
        }
    }

    public int ConnectionCount
    {
        get
        {
            lock (_gate)
            {
                return _connections.Count;
            }
        }
    }

    /// <summary>
    /// Sessions announced with <see cref="Activated"/> that haven't ended yet: at most one in control, plus
    /// any it replaced that are still closing. Already current when either event is raised.
    /// </summary>
    public int SessionCount
    {
        get
        {
            lock (_gate)
            {
                return _announced.Count;
            }
        }
    }

    /// <summary>Reserves a connection slot before accepting a WebSocket; pair with <see cref="Unreserve"/>.</summary>
    public bool TryReserve()
    {
        lock (_gate)
        {
            if (_reserved >= maxConnections)
            {
                return false;
            }

            _reserved++;
            return true;
        }
    }

    public void Unreserve()
    {
        lock (_gate)
        {
            _reserved--;
        }
    }

    public void CloseAll(int closeCode, string reason) => CloseWhere(_ => true, closeCode, reason);

    /// <summary>Closes every connection of one device (normally at most one), e.g. after revoking it.</summary>
    public int CloseDevice(string deviceId, int closeCode, string reason) =>
        CloseWhere(c => c.Device?.DeviceId == deviceId, closeCode, reason);

    /// <summary>Closes every connection that arrived over the LAN, keeping those from this PC.</summary>
    public int CloseLan(int closeCode, string reason) => CloseWhere(c => c.ViaLan, closeCode, reason);

    private int CloseWhere(Func<ControlConnection, bool> predicate, int closeCode, string reason)
    {
        ControlConnection[] matching;
        lock (_gate)
        {
            matching = [.. _connections.Where(predicate)];
        }

        foreach (var connection in matching)
        {
            connection.RequestClose(closeCode, reason);
        }

        return matching.Length;
    }

    internal void Track(ControlConnection connection)
    {
        lock (_gate)
        {
            _connections.Add(connection);
        }
    }

    internal void Untrack(ControlConnection connection)
    {
        bool announced;
        lock (_gate)
        {
            _connections.Remove(connection);
            if (ReferenceEquals(_active, connection))
            {
                _active = null;
            }

            announced = _announced.Remove(connection);
        }

        if (announced)
        {
            Ended?.Invoke(connection);
        }
    }

    /// <summary>
    /// Makes a connection the active controller and returns its input lease, or null when the connection
    /// has ended meanwhile (a pairing approved just as the phone left): a dead connection never takes
    /// control from a live one, and is never left behind as the active one.
    /// </summary>
    internal InputLease? Activate(ControlConnection connection)
    {
        ControlConnection? previous;
        InputLease lease;
        lock (_gate)
        {
            if (!_connections.Contains(connection))
            {
                return null;
            }

            previous = _active;
            _active = connection;
            _announced.Add(connection);
            lease = dispatcher.Acquire();
        }

        if (previous is not null && !ReferenceEquals(previous, connection))
        {
            previous.RequestClose(CloseCodes.SessionReplaced, "another device took control");
        }

        Activated?.Invoke(connection);
        return lease;
    }
}
