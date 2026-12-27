using System.Globalization;
using Companion.Host;
using Companion.Host.Https;

namespace Companion.Desktop;

/// <summary>Settings › Connection at a glance (M1.9): one line that says whether it works, the method, and details on request.</summary>
/// <param name="Attention">What needs the owner, when something does (then the details open by themselves).</param>
/// <param name="OfferRenew">A failed renewal of Companion's own certificate: Renew now belongs next to it.</param>
internal sealed record ConnectionSummary(Tone Tone, string Headline, string MethodLine, string? Attention, bool OfferRenew, IReadOnlyList<OverviewRow> Details);

/// <summary>What the owner can do with one method, on the Manage connection page.</summary>
internal enum MethodAction
{
    /// <summary>Switch to Trusted HTTPS (set up, not in use): asks first.</summary>
    UseTrusted,

    /// <summary>Set up Trusted HTTPS (dynv6 and Let's Encrypt), then use it: asks first.</summary>
    SetUpTrusted,

    RenewNow,

    /// <summary>Make this PC's local certificate (doesn't switch).</summary>
    MakeLocal,

    /// <summary>Switch to Local HTTPS (made, not in use): asks first.</summary>
    UseLocal,

    /// <summary>Show the certificate to an iPhone (QR code, fingerprint, steps).</summary>
    InstallOnPhone,

    /// <summary>A new local certificate for the same name: asks first (each iPhone installs it again).</summary>
    ReplaceLocal,
}

/// <summary>One method as the Manage connection page shows it: what it is, honestly, its state, and what can be done.</summary>
internal sealed record MethodCard(string Title, string Tag, string What, IReadOnlyList<string> Tradeoffs, string State, bool InUse, IReadOnlyList<MethodAction> Actions);

/// <summary>
/// The words for the two connection methods (M1.9). Pure, so every state is tested. Plain language: what it does for
/// the owner, what it asks of them, and what isn't proven yet; no "DPAPI", "ACME" or "mDNS" on these screens.
/// </summary>
internal static class ConnectionPresenter
{
    public static string MethodName(ConnectionMethod method) => method == ConnectionMethod.Local ? "Local HTTPS (experimental)" : "Trusted HTTPS";

    public static ConnectionSummary Summarize(HostStatus status, ConnectionSetup setup, DateTimeOffset now, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.InvariantCulture;
        var https = status.Https;
        var name = https?.HostName ?? (setup.Active == ConnectionMethod.Local ? setup.Local?.HostName : setup.TrustedName);
        // The name never breaks at its hyphens ("pc-" alone at a line's end): a non-breaking hyphen keeps it whole.
        var methodLine = name is null ? MethodName(setup.Active) : $"{MethodName(setup.Active)} · {name.Replace('-', '\u2011')}";
        string? attention = null;
        var renew = false;
        Tone tone;
        string headline;
        switch (status)
        {
            case { Phase: HostPhase.Failed, Failure: HostStartFailure.Certificate }:
                (tone, headline, attention) = (Tone.Bad, "The secure connection isn't working", status.Problem);
                break;
            case { Phase: HostPhase.NotStarted or HostPhase.Starting }:
                (tone, headline) = (Tone.Neutral, "Starting…");
                break;
            case { Phase: HostPhase.Running } when https is null:
                (tone, headline) = (Tone.Warning, "No secure connection (development mode)");
                break;
            case { Phase: HostPhase.Running }:
                var row = OverviewPresenter.DescribeHttps(https!, now, culture, out var item);
                tone = row.Tone;
                headline = tone == Tone.Good ? "The secure connection is working" : "The secure connection needs attention";
                attention = item?.Text;
                renew = item?.Action == OverviewAction.RenewCertificate;
                break;
            default:
                (tone, headline) = (Tone.Neutral, "Companion isn't running");
                break;
        }

        var details = new List<OverviewRow> { new("Method", MethodName(setup.Active), Tone.Neutral) };
        if (status.BaseUri is { } uri)
        {
            details.Add(new("Address", uri.GetLeftPart(UriPartial.Authority), Tone.Neutral));
        }

        if (https is not null)
        {
            details.Add(new("Certificate", https.Method switch
            {
                HttpsMethod.Managed => "Let's Encrypt, renewed by Companion",
                HttpsMethod.Local => $"This PC's own, made {Date(https.Local!.Created, culture)}",
                _ => "Your own certificate files",
            }, Tone.Neutral));
            if (https.Expires is { } expires)
            {
                details.Add(new("Valid until", Date(expires, culture), Tone.Neutral));
            }

            if (https.RenewsAround is { } renews)
            {
                details.Add(new("Renews around", Date(renews, culture), Tone.Neutral));
            }

            if (https.Local is { } local)
            {
                details.Add(new("Fingerprint", TwoLines(local.Fingerprint), Tone.Neutral));
            }
        }

        return new ConnectionSummary(tone, headline, methodLine, attention, renew, details);
    }

    /// <summary>Trusted HTTPS on the Manage connection page.</summary>
    public static MethodCard Trusted(ConnectionSetup setup)
    {
        var inUse = setup.Active == ConnectionMethod.Trusted;
        var state = (setup.TrustedReady, setup.TrustedKind) switch
        {
            (false, TrustedKind.Managed) => $"Set up for {setup.TrustedName}, but its certificate is missing: set it up again.",
            (false, _) => "Not set up on this PC.",
            (true, TrustedKind.Managed) => $"Set up: {setup.TrustedName}, renewed automatically.",
            _ => "Set up with your own certificate files.",
        };
        List<MethodAction> actions = [];
        if (!inUse && setup.TrustedReady)
        {
            actions.Add(MethodAction.UseTrusted);
        }
        else if (!setup.TrustedReady)
        {
            actions.Add(MethodAction.SetUpTrusted);
        }
        else if (setup.TrustedKind == TrustedKind.Managed)
        {
            actions.Add(MethodAction.RenewNow);
        }

        return new MethodCard(
            "Trusted HTTPS",
            "Recommended",
            "A certificate every iPhone already trusts, from Let's Encrypt, for a free name from dynv6.",
            [
                "Nothing to install or change on the iPhone.",
                "Needs a free dynv6 account (an email address, about 5 minutes once). Companion renews the certificate by itself.",
                "Uses the internet for the certificate and the name; your iPhone still connects straight to this PC.",
            ],
            state,
            inUse,
            actions);
    }

    /// <summary>Local HTTPS on the Manage connection page: marked experimental: it has worked on one real iPhone (M1.9), and a network change, a replaced certificate and expiry are still untried there.</summary>
    public static MethodCard Local(ConnectionSetup setup, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.InvariantCulture;
        var inUse = setup.Active == ConnectionMethod.Local;
        var state = setup.Local is { } local
            ? $"Made for {local.HostName}, valid until {Date(local.Expires, culture)}."
            : setup.LocalProblem is { } problem ? $"Its certificate can't be used: {problem}" : "Not set up on this PC.";
        List<MethodAction> actions = [];
        if (!setup.LocalReady)
        {
            actions.Add(MethodAction.MakeLocal);
        }
        else
        {
            actions.Add(inUse ? MethodAction.InstallOnPhone : MethodAction.UseLocal);
            actions.Add(MethodAction.ReplaceLocal);
        }

        return new MethodCard(
            "Local HTTPS",
            "Experimental",
            "Companion makes a certificate for this PC alone. No account and no internet needed.",
            [
                "On each iPhone you install it and turn on full trust for it in Settings (a few minutes, once). You can remove it there at any time.",
                "Works only on your home Wi-Fi, by this PC's local name. No renewals: after about two years you make a new one and install it again.",
                "Tested on one iPhone so far: yours may behave differently.",
            ],
            state,
            inUse,
            actions);
    }

    /// <summary>The confirmation before switching (the owner decides; nothing changes without it).</summary>
    public static (string Title, string Message, string Confirm) SwitchQuestion(ConnectionMethod to, ConnectionSetup setup, int port) => to == ConnectionMethod.Local
        ? ("Switch to Local HTTPS?",
            $"Your iPhone will reach Companion at a new address, {setup.LocalAddress(port)}. Before it can, install this PC's certificate on the iPhone and turn on full trust for it; then pair again there and add it to the Home Screen again. Your Trusted HTTPS setup stays saved: switching back takes one click, and phones paired with it work again then.",
            "Switch")
        : ("Switch to Trusted HTTPS?",
            setup.TrustedName is { } name
                ? $"Your iPhone reaches Companion at https://{name}:{port} again. Phones and Home Screen apps paired there connect as before; those paired only with Local HTTPS pair again. This PC's local certificate stays saved."
                : "Your iPhone reaches Companion at the name in your certificate files again. Phones paired there connect as before; those paired only with Local HTTPS pair again. This PC's local certificate stays saved.",
            "Switch");

    /// <summary>The confirmation before replacing the local certificate.</summary>
    public static (string Title, string Message, string Confirm) ReplaceQuestion(ConnectionSetup setup) =>
        ("Make a new local certificate?",
            $"Every iPhone must install the new one and turn on full trust for it before it can connect again. Its address stays {setup.Local?.HostName}, so pairing and the Home Screen app stay. Remove the old one on each iPhone afterwards. Do this when the current one expires soon, or if you think it was copied.",
            "Make a new one");

    private static string Date(DateTimeOffset when, CultureInfo culture) => when.ToLocalTime().ToString("d MMM yyyy", culture);

    /// <summary>A SHA-256 fingerprint in two rows of 16 pairs, easier to compare with the iPhone's.</summary>
    public static string TwoLines(string fingerprint)
    {
        var pairs = fingerprint.Split(' ');
        return pairs.Length == 32 ? $"{string.Join(' ', pairs[..16])}\n{string.Join(' ', pairs[16..])}" : fingerprint;
    }
}
