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
    private ControlConnection? _active;
    private int _reserved;

    /// <summary>Raised when a connection becomes the active controller.</summary>
    public event Action<ControlConnection>? Activated;

    /// <summary>Raised when a connection that was ever active ends.</summary>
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

    public void CloseAll(int closeCode, string reason)
    {
        ControlConnection[] all;
        lock (_gate)
        {
            all = [.. _connections];
        }

        foreach (var connection in all)
        {
            connection.RequestClose(closeCode, reason);
        }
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
        lock (_gate)
        {
            _connections.Remove(connection);
            if (ReferenceEquals(_active, connection))
            {
                _active = null;
            }
        }

        if (connection.Device is not null)
        {
            Ended?.Invoke(connection);
        }
    }

    internal InputLease Activate(ControlConnection connection)
    {
        ControlConnection? previous;
        InputLease lease;
        lock (_gate)
        {
            previous = _active;
            _active = connection;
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
