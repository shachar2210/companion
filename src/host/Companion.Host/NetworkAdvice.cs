using Companion.Windows.Networking;

namespace Companion.Host;

internal sealed record AdviceLine(bool IsWarning, string Text);

/// <summary>
/// Explains, at startup, whether the phone can reach the host given the Windows network profile and the
/// firewall rules for this program, without asking the user to change anything that already works.
/// </summary>
internal static class NetworkAdvice
{
    public static IReadOnlyList<AdviceLine> Describe(NetworkProfile? profile, FirewallRules? firewall)
    {
        if (profile is null)
        {
            return firewall is { AllowedOn: not FirewallProfiles.None }
                ? [new(false, $"Firewall    Companion.Host is allowed on {Names(firewall.AllowedOn)} networks.")]
                : [];
        }

        var current = profile.Category switch
        {
            NetworkCategory.Private => FirewallProfiles.Private,
            NetworkCategory.DomainAuthenticated => FirewallProfiles.Domain,
            _ => FirewallProfiles.Public,
        };
        var network = $"\"{profile.Name}\" ({profile.Category})";

        if (firewall is null)
        {
            return [new(current == FirewallProfiles.Public, $"Network     {network}. If Windows Firewall asks, allow Companion.Host on Private networks only.")];
        }

        if (firewall.BlockedOn.HasFlag(current))
        {
            return
            [
                new(true, $"Network     {network}: Windows Firewall BLOCKS Companion.Host here, so the phone cannot connect."),
                new(true, "            Change it in Windows Security › Firewall & network protection › Allow an app through firewall."),
            ];
        }

        if (firewall.AllowedOn.HasFlag(current))
        {
            return current == FirewallProfiles.Public
                ?
                [
                    new(true, $"Network     {network}: Windows Firewall allows Companion.Host on Public networks (a rule from"),
                    new(true, "            its \"Allow access\" prompt), which is why the phone can connect. That rule also applies on"),
                    new(true, "            other Public networks (cafés, hotels): only run this unencrypted dev build where you trust the network."),
                ]
                : [new(false, $"Network     {network}: Windows Firewall allows Companion.Host here.")];
        }

        var extra = firewall.AllowedOn != FirewallProfiles.None
            ? $" (existing rules cover {Names(firewall.AllowedOn)} networks only)"
            : string.Empty;
        return
        [
            new(true, $"Network     {network}: no firewall rule for Companion.Host on this network yet{extra}."),
            new(true, current == FirewallProfiles.Public
                ? "            Windows will ask on first connection. Allowing Public makes the host reachable on any public network."
                : "            Windows will ask on first connection: allow Private networks."),
        ];
    }

    private static string Names(FirewallProfiles profiles) =>
        string.Join(" and ", Enum.GetValues<FirewallProfiles>().Where(p => p != FirewallProfiles.None && profiles.HasFlag(p)));
}
