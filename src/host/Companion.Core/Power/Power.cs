namespace Companion.Core.Power;

/// <summary>
/// Power from the phone (M2.5): the wire names and codes. Keep in sync with the fixtures' <c>power</c> section (the contract
/// tests check it). A paired phone can already press the keys that lock or shut down the PC; these do it without the keys,
/// and restart and shut down wait <see cref="Grace"/> first, so the owner can stop them on the PC or the phone.
/// </summary>
public static class PowerProtocol
{
    public const int GraceSeconds = 30;

    public static TimeSpan Grace { get; } = TimeSpan.FromSeconds(GraceSeconds);

    public static class Actions
    {
        public const string Lock = "lock";

        public const string ScreenOff = "screen_off";

        public const string Sleep = "sleep";

        public const string Hibernate = "hibernate";

        public const string Restart = "restart";

        public const string Shutdown = "shutdown";

        public static IReadOnlyList<string> All { get; } = [Lock, ScreenOff, Sleep, Hibernate, Restart, Shutdown];
    }

    public static class Errors
    {
        /// <summary>The owner's switch on the PC is off.</summary>
        public const string Disabled = "disabled";

        /// <summary>This PC can't do it (sleep on a PC with modern standby only, hibernation turned off).</summary>
        public const string Unsupported = "unsupported";

        public const string Failed = "failed";

        /// <summary>Cancel with no restart or shutdown on its way.</summary>
        public const string NotPending = "not_pending";

        public static IReadOnlyList<string> All { get; } = [Disabled, Unsupported, Failed, NotPending];
    }

    public static string WireName(PowerAction action) => action switch
    {
        PowerAction.Lock => Actions.Lock,
        PowerAction.ScreenOff => Actions.ScreenOff,
        PowerAction.Sleep => Actions.Sleep,
        PowerAction.Hibernate => Actions.Hibernate,
        PowerAction.Restart => Actions.Restart,
        PowerAction.Shutdown => Actions.Shutdown,
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>Whether Windows counts down before it does <paramref name="action"/>.</summary>
    public static bool Waits(PowerAction action) => action is PowerAction.Restart or PowerAction.Shutdown;
}

public enum PowerAction
{
    Lock,
    ScreenOff,
    Sleep,
    Hibernate,
    Restart,
    Shutdown,
}

public enum PowerOutcome
{
    Done,
    Unsupported,
    Failed,
    NotPending,
}

/// <summary>
/// What the PC can do to its power. Windows' implementation locks, turns off the display, sleeps or hibernates, and starts a
/// restart or shutdown that Windows counts down; tests and the dry run use stand-ins that never touch the PC's power.
/// </summary>
public interface IPowerControl
{
    /// <summary>What this PC offers now: sleep only where Windows can sleep on request, hibernate where it is on and sleep isn't.</summary>
    IReadOnlyList<PowerAction> Available();

    /// <summary>Does <paramref name="action"/>; restart and shutdown start Windows' countdown of <paramref name="grace"/>.</summary>
    PowerOutcome Run(PowerAction action, TimeSpan grace);

    /// <summary>Stops a restart or shutdown that is counting down.</summary>
    PowerOutcome Cancel();
}
