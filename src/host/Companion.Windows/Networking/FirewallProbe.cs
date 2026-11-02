using System.Collections;
using System.Runtime.Versioning;

namespace Companion.Windows.Networking;

[Flags]
public enum FirewallProfiles
{
    None = 0,
    Domain = 1,
    Private = 2,
    Public = 4,
}

/// <summary>Enabled inbound Windows Firewall rules that name a program, by network profile.</summary>
public sealed record FirewallRules(FirewallProfiles AllowedOn, FirewallProfiles BlockedOn);

/// <summary>
/// Reads Windows Defender Firewall rules for a program through the HNetCfg.FwPolicy2 COM API (no admin
/// needed). Rules created by the firewall's "Allow access" prompt cover only the profiles that were ticked,
/// and the prompt pre-ticks the profile of the current network.
/// </summary>
[SupportedOSPlatform("windows")]
public static class FirewallProbe
{
    private const int DirectionInbound = 1;
    private const int ActionAllow = 1;

    /// <summary>Returns null if the firewall cannot be queried; this probe is advisory only.</summary>
    public static FirewallRules? TryGetRules(string programPath)
    {
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!;
            dynamic policy = Activator.CreateInstance(type)!;
            var allowed = FirewallProfiles.None;
            var blocked = FirewallProfiles.None;
            foreach (var item in (IEnumerable)policy.Rules)
            {
                dynamic rule = item;
                string? application = rule.ApplicationName;
                if (application is null
                    || !string.Equals(Environment.ExpandEnvironmentVariables(application), programPath, StringComparison.OrdinalIgnoreCase)
                    || (int)rule.Direction != DirectionInbound
                    || !(bool)rule.Enabled)
                {
                    continue;
                }

                var profiles = (FirewallProfiles)((int)rule.Profiles & 7);
                if ((int)rule.Action == ActionAllow)
                {
                    allowed |= profiles;
                }
                else
                {
                    blocked |= profiles;
                }
            }

            return new FirewallRules(allowed, blocked);
        }
#pragma warning disable CA1031 // Advisory only: any failure means "unknown".
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}
