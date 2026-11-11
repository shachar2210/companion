using Companion.Core.Networking;
using Companion.Host;

namespace Companion.Desktop;

/// <summary>
/// Runs the host for the desktop app (M1.6): one <see cref="HostRuntime"/> at a time, started from the
/// settings, restarted when the user asks or when the network comes back after a change, stopped at quit.
/// It adds no host behavior of its own; it only decides when to start or stop the shared runtime.
/// <list type="bullet">
/// <item>No retry loops: a failed start stays failed until the user retries, or until Windows reports a
/// network change (at most one restart per settled change, and only when the change can help: see
/// <see cref="NeedsRestart"/>).</item>
/// <item>A network that isn't approved is asked about only when the user started Companion or asked for
/// it; restarts on their own never pop up a question.</item>
/// <item>A start never throws: an unexpected error is a failed start with its reason, and is passed to
/// <see cref="Faulted"/> for the error log.</item>
/// </list>
/// </summary>
internal sealed class HostController : IAsyncDisposable
{
    private readonly Func<HostRuntimeOptions> _options;
    private readonly Func<NetworkApprovalRequest, CancellationToken, Task<bool>> _askOwner;
    private readonly HostPlatform? _platform;
    private readonly TimeSpan _networkSettle;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly Lock _gate = new();
    private HostRuntime? _runtime;
    private HostStatus _lastStatus = Idle;
    private ITimer? _networkTimer;
    private bool _disposed;

    private static readonly HostStatus Idle = new(HostPhase.NotStarted, null, null, null, null, null, false, null, false, null, null, 0, false, false);

    /// <param name="options">The runtime's options, read at each start (the settings may have changed).</param>
    /// <param name="askOwner">Asks the owner about an unapproved network (a dialog); only used when allowed.</param>
    public HostController(
        Func<HostRuntimeOptions> options,
        Func<NetworkApprovalRequest, CancellationToken, Task<bool>> askOwner,
        HostPlatform? platform = null,
        TimeSpan? networkSettle = null)
    {
        _options = options;
        _askOwner = askOwner;
        _platform = platform;
        _networkSettle = networkSettle ?? TimeSpan.FromSeconds(4);
    }

    /// <summary>The status changed (any thread).</summary>
    public event Action? Changed;

    /// <summary>A new runtime is about to start: subscribe to its events here (pairing requests, notices).</summary>
    public event Action<HostRuntime>? RuntimeCreated;

    /// <summary>A start (asked for, or on its own after a network change) failed on an error nobody planned for (any thread).</summary>
    public event Action<Exception>? Faulted;

    public HostRuntime? Runtime
    {
        get
        {
            lock (_gate)
            {
                return _runtime;
            }
        }
    }

    public HostStatus Status
    {
        get
        {
            var runtime = Runtime;
            return runtime?.GetStatus() ?? _lastStatus;
        }
    }

    /// <summary>
    /// Starts the host (stopping a running one first). <paramref name="mayAsk"/>: the user is here (they
    /// launched Companion or asked to allow the network), so an unapproved network may be asked about.
    /// </summary>
    public async Task<HostStartResult> StartAsync(bool mayAsk)
    {
        await _lifecycle.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await StopCoreAsync();
            Func<NetworkApprovalRequest, CancellationToken, Task<bool>> ask = mayAsk ? _askOwner : static (_, _) => Task.FromResult(false);
            var runtime = new HostRuntime(_options(), ask, _platform);
            runtime.StatusChanged += OnRuntimeChanged;
            lock (_gate)
            {
                _runtime = runtime;
            }

            RuntimeCreated?.Invoke(runtime);
            var result = await runtime.StartAsync();
            if (!result.IsStarted)
            {
                // Keep its status (why it failed) but let go of everything it opened.
                _lastStatus = runtime.GetStatus();
                lock (_gate)
                {
                    _runtime = null;
                }

                runtime.StatusChanged -= OnRuntimeChanged;
                await runtime.DisposeAsync();
                _lastStatus = _lastStatus with { Phase = HostPhase.Failed };
            }

            Changed?.Invoke();
            if (result.Error is { } error)
            {
                Faulted?.Invoke(error);
            }

            return result;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>Stops the host: phones are disconnected and every held button and key is released.</summary>
    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            await StopCoreAsync();
            Changed?.Invoke();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>After sleep: the network may have changed while the PC slept. Checks now; nothing keeps the PC awake.</summary>
    public void OnResume()
    {
        Runtime?.CheckNetwork();
        OnNetworkChanged();
    }

    /// <summary>
    /// Windows reports a network change. Once it has settled, a host that lost its address, never found a
    /// network, or is waiting on this PC only while the PC is now on an allowed network restarts once (without
    /// asking anything); an approved network that simply came back reopens by itself (the runtime's LAN monitor).
    /// </summary>
    public void OnNetworkChanged()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _networkTimer ??= TimeProvider.System.CreateTimer(_ => _ = RestartIfNetworkMovedAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _networkTimer.Change(_networkSettle, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Whether a settled network change calls for a restart (pure, for tests). <paramref name="allowedNow"/>
    /// tells whether the PC is on a network the owner has allowed, right now; it is only asked when that decides.
    /// </summary>
    internal static bool NeedsRestart(HostStatus status, Func<bool> allowedNow) => status switch
    {
        { Phase: HostPhase.Failed, Failure: HostStartFailure.Network } => true, // Started before Wi-Fi connected.
        { Phase: HostPhase.Running, Lan: LanAccessState.AddressGone } => true, // A new address: listen on it.

        // Started (or restarted) somewhere it had to stay on this PC only: another network, or one Windows hadn't
        // identified yet. Only a start gets it onto the LAN, and only an allowed network makes that worth it:
        // anywhere else it would end up where it is, so it waits (M1.8).
        { WaitsForNetwork: true } => allowedNow(),
        _ => false,
    };

    private async Task RestartIfNetworkMovedAsync()
    {
        try
        {
            if (NeedsRestart(Status, OnAllowedNetwork))
            {
                await StartAsync(mayAsk: false);
            }
        }
        catch (ObjectDisposedException)
        {
            // Quitting meanwhile.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Nobody awaits this (a timer started it): say it rather than lose it. The host stays as it was.
            Faulted?.Invoke(ex);
        }
    }

    /// <summary>The PC is on a network the owner has allowed, as far as Windows can tell right now. Reads only.</summary>
    private bool OnAllowedNetwork() => HostRuntime.DescribeNetwork(_options(), _platform) is { Identified: true, Approved: true };

    private void OnRuntimeChanged() => Changed?.Invoke();

    private async Task StopCoreAsync()
    {
        HostRuntime? runtime;
        lock (_gate)
        {
            runtime = _runtime;
            _runtime = null;
        }

        if (runtime is null)
        {
            return;
        }

        // What it was, read while it still runs (as a failed start does): what is shown for a stopped host never
        // depends on what a stopped host can still answer.
        runtime.StatusChanged -= OnRuntimeChanged;
        var last = runtime.GetStatus();
        try
        {
            await runtime.DisposeAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A host that couldn't stop cleanly must not keep the next one from starting, nor Quit from quitting
            // (M1.8: one such error did both). It is said, and the stop counts as done.
            Faulted?.Invoke(ex);
        }

        _lastStatus = last with { Phase = HostPhase.Stopped, ConnectedDevice = null };
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _networkTimer?.Dispose();
        }

        await _lifecycle.WaitAsync();
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _lifecycle.Release();
        }
    }
}
