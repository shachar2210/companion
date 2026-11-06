namespace Companion.Host.Https;

/// <summary>
/// When Companion asks Let's Encrypt for a certificate, and when it holds back (M1.7). Pure, so every rule is
/// tested. The aim is never to come near Let's Encrypt's limits: one order per renewal, backoff after a
/// failure, the CA's Retry-After always honored, and at most a few new certificates per name per week.
/// </summary>
internal static class RenewalPolicy
{
    /// <summary>A manual "Try again" is still refused if this many certificates were issued for the name in 7 days (the CA allows 5).</summary>
    public const int WeeklyLimit = 4;

    /// <summary>How often a running Companion checks whether its certificate is due (and refreshes ARI).</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);

    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromHours(1), TimeSpan.FromHours(3), TimeSpan.FromHours(6), TimeSpan.FromHours(12), TimeSpan.FromHours(24)];

    /// <summary>
    /// When the certificate is due for renewal: inside the CA's suggested window (ARI) when there is one,
    /// otherwise at two thirds of its lifetime (day 60 of 90 today; day 30 of 45 later). Never later than 7 days
    /// before expiry, whatever the window says.
    /// </summary>
    public static DateTimeOffset DueAt(DateTimeOffset notBefore, DateTimeOffset notAfter, RenewalState state)
    {
        var due = state.WindowStart is { } start && state.WindowEnd is { } end && end > start
            ? start + ((end - start) / 4)
            : notBefore + ((notAfter - notBefore) * 2 / 3);
        var latest = notAfter - TimeSpan.FromDays(7);
        return due < latest ? due : latest;
    }

    /// <summary>The wait after the n-th failure in a row: 1, 3, 6, 12, then 24 hours; never less than the CA asked.</summary>
    public static TimeSpan WaitAfterFailure(int failures, TimeSpan? retryAfter)
    {
        var wait = Backoff[Math.Clamp(failures, 1, Backoff.Length) - 1];
        return retryAfter is { } asked && asked > wait ? asked : wait;
    }

    /// <summary>Why no attempt may be made now, or null when one may. <paramref name="userAsked"/> skips the backoff wait only.</summary>
    public static string? Hold(RenewalState state, DateTimeOffset now, bool userAsked)
    {
        if (state.RateLimitedUntil is { } limited && now < limited)
        {
            return $"Let's Encrypt asked Companion to wait until {limited.ToLocalTime().ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture)} (rate limit). It tries again after that by itself.";
        }

        var recent = state.Issued.Count(t => now - t < TimeSpan.FromDays(7));
        if (recent >= WeeklyLimit)
        {
            return $"{recent} certificates were issued for this name this week, close to Let's Encrypt's weekly limit. Companion waits a few days before asking again.";
        }

        if (!userAsked && state.NextAttempt is { } next && now < next)
        {
            return $"The last attempt failed; Companion tries again by itself after {next.ToLocalTime().ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture)}.";
        }

        return null;
    }

    /// <summary>The state after a failure: backoff (and the rate limit, if the CA said so).</summary>
    public static RenewalState Failed(RenewalState state, DateTimeOffset now, string problem, TimeSpan? retryAfter, bool rateLimited)
    {
        var failures = state.Failures + 1;
        var next = now + WaitAfterFailure(failures, retryAfter);
        return state with
        {
            LastAttempt = now,
            Failures = failures,
            NextAttempt = next,
            RateLimitedUntil = rateLimited ? now + (retryAfter ?? TimeSpan.FromHours(3)) : state.RateLimitedUntil,
            LastProblem = problem,
        };
    }

    /// <summary>The state after a certificate was issued: failures forgotten, the window asked for afresh.</summary>
    public static RenewalState Succeeded(RenewalState state, DateTimeOffset now, string hostName) => state with
    {
        HostName = hostName,
        LastAttempt = now,
        Failures = 0,
        NextAttempt = null,
        LastProblem = null,
        Issued = [.. state.Issued.Append(now).OrderByDescending(t => t).Take(10)],
        WindowStart = null,
        WindowEnd = null,
        NextWindowCheck = null,
    };
}
