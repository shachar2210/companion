using System.Net.NetworkInformation;
using Companion.Core.Networking;

namespace Companion.Host;

/// <summary>
/// Keeps verifying, while the host runs, that the LAN listener is still on an approved network: on
/// every Windows address or availability change, and every few seconds as a backstop (moving between
/// networks does not always change the address). Anything that cannot be verified closes LAN access
/// at once: <see cref="IsOpen"/> turns false, so new LAN connections are dropped before TLS, and
/// <see cref="Changed"/> lets the host close the sessions already open. Access reopens only when the
/// same address is back on its adapter and Windows identifies the network as an approved one.
/// <para>
/// Verification runs first and closes only on a real change, so unrelated events (a VPN or the WSL
/// adapter coming up) do not interrupt the touchpad.
/// </para>
/// </summary>
internal sealed class LanAccessMonitor : ILanGate, IDisposable
{
    private readonly LanEndpoint _endpoint;
    private readonly Func<IReadOnlyList<NetworkCandidate>> _enumerate;
    private readonly Func<string, NetworkIdentity?> _identify;
    private readonly Func<Guid, bool> _isApproved;
    private readonly TimeProvider _time;
    private readonly TimeSpan _pollInterval;
    private readonly Lock _gate = new();
    private ITimer? _timer;
    private volatile bool _open;
    private LanAccessState _state;
    private bool _subscribed;

    public LanAccessMonitor(
        LanEndpoint endpoint,
        Func<IReadOnlyList<NetworkCandidate>> enumerate,
        Func<string, NetworkIdentity?> identify,
        Func<Guid, bool> isApproved,
        TimeProvider time,
        TimeSpan pollInterval)
    {
        if (endpoint.IsLoopback || endpoint.InterfaceId is null)
        {
            throw new ArgumentException("Only a LAN endpoint on a known adapter can be monitored.", nameof(endpoint));
        }

        _endpoint = endpoint;
        _enumerate = enumerate;
        _identify = identify;
        _isApproved = isApproved;
        _time = time;
        _pollInterval = pollInterval;
        _state = Evaluate();
        _open = _state == LanAccessState.Open;
    }

    /// <summary>Raised on every change of <see cref="State"/>, in order (under the monitor's lock; keep handlers short).</summary>
    public event Action<LanAccessState>? Changed;

    public bool IsOpen => _open;

    public LanAccessState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public void Start()
    {
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        _subscribed = true;
        _timer = _time.CreateTimer(_ => Check(), null, _pollInterval, _pollInterval);
    }

    /// <summary>Verifies now. Returns the resulting state.</summary>
    public LanAccessState Check()
    {
        lock (_gate)
        {
            var state = Evaluate();
            if (state != _state)
            {
                _state = state;
                _open = state == LanAccessState.Open;
                Changed?.Invoke(state);
            }

            return state;
        }
    }

    public void Dispose()
    {
        if (_subscribed)
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        }

        _timer?.Dispose();
    }

    private void OnNetworkChanged(object? sender, EventArgs e) => Check();

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => Check();

    private LanAccessState Evaluate()
    {
        try
        {
            return LanAccessPolicy.Evaluate(_endpoint, _enumerate(), _identify(_endpoint.InterfaceId!), _isApproved);
        }
#pragma warning disable CA1031 // Fail closed: any error while verifying means the network is not verified.
        catch (Exception)
#pragma warning restore CA1031
        {
            return LanAccessState.NetworkUnidentified;
        }
    }
}
