using Companion.Core;
using Companion.Core.Power;
using Companion.Core.Protocol;

namespace Companion.Host;

/// <summary>What the owner sees in Activity after a phone's power request: who, what, and whether it happened.</summary>
public sealed record PowerReport(string DeviceName, PowerAction Action, bool Cancel, string? Error);

/// <summary>A restart or shutdown that Windows is counting down: which, and when it happens.</summary>
public sealed record PowerPending(PowerAction Action, DateTimeOffset At);

/// <summary>
/// Power from the phone (M2.5), for sessions with the <c>power</c> feature while the owner's switch (<see cref="Access"/>) is
/// on. Restart and shutdown go through Windows' own countdown (<see cref="PowerProtocol.Grace"/>), which a phone or the owner
/// on the PC can stop; only a countdown Companion started is ever cancelled.
/// </summary>
public sealed class PowerService : IDisposable
{
    private readonly IPowerControl _control;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private PowerPending? _pending;
    private ITimer? _clear;

    public PowerService(IPowerControl control, OwnerSwitch access, TimeProvider time)
    {
        _control = control;
        _time = time;
        Access = access;
        Access.Changed += OnAccessChanged;
    }

    public OwnerSwitch Access { get; }

    /// <summary>Raised when what a phone may do changes: the switch, a countdown starting or ending.</summary>
    public event Action? Changed;

    /// <summary>Raised after every request a phone made (for Activity), and after the owner cancels on the PC.</summary>
    public event Action<PowerReport>? Requested;

    public PowerPending? Pending
    {
        get
        {
            lock (_gate)
            {
                return _pending;
            }
        }
    }

    /// <summary>The state a phone is told: allowed or not, what this PC offers, and a countdown on its way.</summary>
    internal PowerStateMessage State()
    {
        var enabled = Access.Enabled;
        IReadOnlyList<string> actions = enabled ? [.. SafeAvailable().Select(PowerProtocol.WireName)] : [];
        PowerPendingInfo? pending = null;
        if (Pending is { } p)
        {
            var remaining = (int)Math.Max(0, (p.At - _time.GetUtcNow()).TotalMilliseconds);
            pending = new PowerPendingInfo(PowerProtocol.WireName(p.Action), remaining);
        }

        return new PowerStateMessage(enabled, actions, pending);
    }

    /// <summary>Why a phone can't do <paramref name="action"/> right now (a code), or null when it can.</summary>
    internal string? Check(PowerAction action) =>
        !Access.Enabled ? PowerProtocol.Errors.Disabled
        : !SafeAvailable().Contains(action) ? PowerProtocol.Errors.Unsupported
        : null;

    /// <summary>
    /// Does <paramref name="action"/> for <paramref name="deviceName"/>. Sleep and hibernate return once the PC is awake again
    /// (call it off the receive loop); a restart or shutdown starts Windows' countdown and returns at once.
    /// </summary>
    internal string? Run(PowerAction action, string deviceName)
    {
        var error = Check(action);
        if (error is null)
        {
            if (PowerProtocol.Waits(action) && Pending is not null)
            {
                _control.Cancel(); // A new restart or shutdown replaces the one counting down.
                SetPending(null);
            }

            var outcome = Outcome(() => _control.Run(action, PowerProtocol.Grace));
            error = Code(outcome);
            if (error is null && PowerProtocol.Waits(action))
            {
                SetPending(new PowerPending(action, _time.GetUtcNow() + PowerProtocol.Grace));
            }
        }

        Requested?.Invoke(new PowerReport(deviceName, action, Cancel: false, error));
        return error;
    }

    /// <summary>Stops the restart or shutdown Companion started (a phone's request, or the owner's Cancel on the PC).</summary>
    public string? Cancel(string deviceName)
    {
        var pending = Pending;
        string? error;
        if (pending is null)
        {
            error = PowerProtocol.Errors.NotPending;
        }
        else
        {
            var outcome = Outcome(_control.Cancel);
            // Nothing to stop any more means it is stopped: Windows or the owner got there first.
            error = outcome is PowerOutcome.Done or PowerOutcome.NotPending ? null : Code(outcome);
            if (error is null)
            {
                SetPending(null);
            }
        }

        Requested?.Invoke(new PowerReport(deviceName, pending?.Action ?? PowerAction.Shutdown, Cancel: true, error));
        return error;
    }

    private IReadOnlyList<PowerAction> SafeAvailable()
    {
        try
        {
            return _control.Available();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];
        }
    }

    private static PowerOutcome Outcome(Func<PowerOutcome> call)
    {
        try
        {
            return call();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return PowerOutcome.Failed;
        }
    }

    private static string? Code(PowerOutcome outcome) => outcome switch
    {
        PowerOutcome.Done => null,
        PowerOutcome.Unsupported => PowerProtocol.Errors.Unsupported,
        PowerOutcome.NotPending => PowerProtocol.Errors.NotPending,
        _ => PowerProtocol.Errors.Failed,
    };

    private void SetPending(PowerPending? pending)
    {
        lock (_gate)
        {
            _pending = pending;
            _clear?.Dispose();
            _clear = null;
            if (pending is not null)
            {
                // When the countdown is over, Windows is shutting down; a PC still here a little later stopped it.
                _clear = _time.CreateTimer(_ => ClearIf(pending), null, PowerProtocol.Grace + TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
            }
        }

        Changed?.Invoke();
    }

    private void ClearIf(PowerPending pending)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_pending, pending))
            {
                return;
            }
        }

        SetPending(null);
    }

    private void OnAccessChanged() => Changed?.Invoke();

    public void Dispose()
    {
        Access.Changed -= OnAccessChanged;
        lock (_gate)
        {
            _clear?.Dispose();
            _clear = null;
        }
    }
}

/// <summary>What a session's power requests need from its connection.</summary>
internal interface IPowerChannel
{
    Task SendPowerStateAsync(PowerStateMessage state);

    Task SendPowerResultAsync(PowerResultMessage result);
}

/// <summary>One session's power: the state when it starts and on every change, and its requests, worked off the receive loop.</summary>
internal sealed class PowerSession(PowerService service, IPowerChannel channel, Func<string?> deviceName)
{
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private bool _started;
    private bool _ended;

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _ended)
            {
                return;
            }

            _started = true;
        }

        service.Changed += OnChanged;
        _ = SendStateAsync();
    }

    private void OnChanged() => _ = SendStateAsync();

    private async Task SendStateAsync()
    {
        await _sending.WaitAsync();
        try
        {
            if (!IsEnded)
            {
                await channel.SendPowerStateAsync(service.State());
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The connection is going away.
        }
        finally
        {
            _sending.Release();
        }
    }

    private bool IsEnded
    {
        get
        {
            lock (_gate)
            {
                return _ended;
            }
        }
    }

    public void OnRun(PowerRunMessage run)
    {
        var action = run.Action;
        _ = Task.Run(async () =>
        {
            var error = service.Run(action, deviceName() ?? "A phone"); // Sleep returns once the PC is awake again.
            await AnswerAsync(PowerProtocol.WireName(action), error);
        });
    }

    public void OnCancel()
    {
        _ = Task.Run(async () =>
        {
            var error = service.Cancel(deviceName() ?? "A phone");
            await AnswerAsync("cancel", error);
        });
    }

    private async Task AnswerAsync(string action, string? error)
    {
        if (IsEnded)
        {
            return;
        }

        try
        {
            await channel.SendPowerResultAsync(new PowerResultMessage(action, error is null, error));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The connection is going away (a PC that slept or locked may come back to a new session).
        }
    }

    public void Abort()
    {
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
        }

        service.Changed -= OnChanged;
    }
}

/// <summary>The dry run's power: says what it would do, never touches this PC's power.</summary>
internal sealed class DryRunPower(Action<string> say) : IPowerControl
{
    private bool _counting;

    public IReadOnlyList<PowerAction> Available() =>
        [PowerAction.Lock, PowerAction.ScreenOff, PowerAction.Sleep, PowerAction.Restart, PowerAction.Shutdown];

    public PowerOutcome Run(PowerAction action, TimeSpan grace)
    {
        _counting |= PowerProtocol.Waits(action);
        say(PowerProtocol.Waits(action)
            ? $"[dry-run] power: would {(action == PowerAction.Restart ? "restart" : "shut down")} this PC in {(int)grace.TotalSeconds} s"
            : $"[dry-run] power: would {action switch { PowerAction.Lock => "lock this PC", PowerAction.ScreenOff => "turn off the screen", PowerAction.Sleep => "put this PC to sleep", _ => "hibernate this PC" }}");
        return PowerOutcome.Done;
    }

    public PowerOutcome Cancel()
    {
        if (!_counting)
        {
            return PowerOutcome.NotPending;
        }

        _counting = false;
        say("[dry-run] power: the countdown is cancelled");
        return PowerOutcome.Done;
    }
}

/// <summary>The Activity line for a phone's power request.</summary>
internal static class PowerWords
{
    public static string Describe(PowerReport report)
    {
        var device = report.DeviceName is { Length: > 0 } name ? $"“{name}”" : "your phone";
        if (report.Cancel)
        {
            return report.Error switch
            {
                null => $"Power: {device} stopped the {Noun(report.Action)}.",
                PowerProtocol.Errors.NotPending => $"Power: {device} asked to stop a restart or shutdown, but none was on its way.",
                _ => $"Power: {device} couldn't stop the {Noun(report.Action)}.",
            };
        }

        return report.Error switch
        {
            null => report.Action switch
            {
                PowerAction.Lock => $"Power: {device} locked this PC.",
                PowerAction.ScreenOff => $"Power: {device} turned off the screen.",
                PowerAction.Sleep => $"Power: {device} put this PC to sleep.",
                PowerAction.Hibernate => $"Power: {device} hibernated this PC.",
                PowerAction.Restart => $"Power: {device} asked to restart this PC: Windows restarts it in {PowerProtocol.GraceSeconds} seconds. Cancel on the Overview to stop it.",
                _ => $"Power: {device} asked to shut down this PC: Windows shuts it down in {PowerProtocol.GraceSeconds} seconds. Cancel on the Overview to stop it.",
            },
            PowerProtocol.Errors.Disabled => $"Power: {device} asked to {Phrase(report.Action)}, but power from the phone is turned off in Settings.",
            PowerProtocol.Errors.Unsupported => $"Power: {device} asked to {Phrase(report.Action)}, which Windows can't do on request here.",
            _ => $"Power: {device} asked to {Phrase(report.Action)}, but Windows refused.",
        };
    }

    private static string Phrase(PowerAction action) => action switch
    {
        PowerAction.Lock => "lock this PC",
        PowerAction.ScreenOff => "turn off the screen",
        PowerAction.Sleep => "put this PC to sleep",
        PowerAction.Hibernate => "hibernate this PC",
        PowerAction.Restart => "restart this PC",
        _ => "shut down this PC",
    };

    private static string Noun(PowerAction action) => action == PowerAction.Restart ? "restart" : "shutdown";
}
