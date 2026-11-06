using Companion.Core.Context;

namespace Companion.Host;

/// <summary>
/// The app in front, set by hand (M1.5): <c>--dry-run</c> cycles it with the A key, and tests set it.
/// Nothing reads the real desktop, so a dry run behaves the same on every PC.
/// </summary>
internal sealed class FakeForegroundApps : IForegroundApps
{
    /// <summary>What A cycles through in a dry run: none, then each known app (Live as version 12).</summary>
    public static IReadOnlyList<AppIdentity?> Cycle { get; } =
        [null, new AppIdentity(KnownApps.VsCode), new AppIdentity(KnownApps.Chrome), new AppIdentity(KnownApps.Ableton, 12)];

    private readonly Lock _gate = new();
    private AppIdentity? _current;
    private int _next = 1;

    public event Action? Changed;

    public AppIdentity? Current()
    {
        lock (_gate)
        {
            return _current;
        }
    }

    public void Set(AppIdentity? app)
    {
        lock (_gate)
        {
            _current = app;
        }

        Changed?.Invoke();
    }

    /// <summary>Moves to the next app in <see cref="Cycle"/> and returns it.</summary>
    public AppIdentity? Advance()
    {
        AppIdentity? app;
        lock (_gate)
        {
            app = Cycle[_next];
            _next = (_next + 1) % Cycle.Count;
        }

        Set(app);
        return app;
    }

    /// <summary>For the dry run's console line: the app's name, never anything from the real desktop.</summary>
    public static string Describe(AppIdentity? app) => app switch
    {
        null => "no known app",
        { Id: KnownApps.VsCode } => "VS Code",
        { Id: KnownApps.Chrome } => "Chrome",
        { Id: KnownApps.Ableton, Version: { } version } => $"Ableton Live {version}",
        _ => "Ableton Live",
    };
}
