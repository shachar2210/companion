namespace Companion.Host;

/// <summary>Host monotonic time in milliseconds since the server started (only differences are meaningful).</summary>
public sealed class HostClock(TimeProvider time)
{
    private readonly long _origin = time.GetTimestamp();

    public long Now() => time.GetTimestamp();

    public double ToMilliseconds(long timestamp) => time.GetElapsedTime(_origin, timestamp).TotalMilliseconds;
}

/// <summary>
/// Detects host-side stalls (GC pauses, CPU or thread-pool starvation) by measuring how late a
/// periodic timer fires. Cheap enough to run always; the latest stalls are reported in pongs and,
/// with <c>--diagnostics</c>, on the console.
/// </summary>
public sealed class HostStallMonitor : IDisposable
{
    public static readonly TimeSpan Period = TimeSpan.FromMilliseconds(50);

    /// <summary>Lateness worth reporting on the console.</summary>
    public static readonly TimeSpan ReportThreshold = TimeSpan.FromMilliseconds(100);

    // Windows timers have ~15.6 ms resolution, so smaller lateness is normal jitter.
    private static readonly TimeSpan RecordThreshold = TimeSpan.FromMilliseconds(25);

    private readonly TimeProvider _time;
    private readonly ITimer? _timer;
    private readonly Lock _gate = new();
    private readonly (long At, TimeSpan Lateness)[] _recent = new (long, TimeSpan)[64];
    private int _next;
    private long _last;

    public HostStallMonitor(TimeProvider time, bool start = true)
    {
        _time = time;
        _last = time.GetTimestamp();
        if (start)
        {
            _timer = time.CreateTimer(_ => Tick(_time.GetTimestamp()), null, Period, Period);
        }
    }

    /// <summary>Raised on a timer thread when a stall of at least <see cref="ReportThreshold"/> ends.</summary>
    public event Action<TimeSpan>? Stalled;

    /// <summary>The longest stall that ended at or after <paramref name="since"/> (a TimeProvider timestamp).</summary>
    public TimeSpan LongestStallSince(long since)
    {
        lock (_gate)
        {
            var longest = TimeSpan.Zero;
            foreach (var (at, lateness) in _recent)
            {
                if (at >= since && at != 0 && lateness > longest)
                {
                    longest = lateness;
                }
            }

            return longest;
        }
    }

    public void Dispose() => _timer?.Dispose();

    internal void Tick(long now)
    {
        TimeSpan lateness;
        lock (_gate)
        {
            lateness = _time.GetElapsedTime(_last, now) - Period;
            _last = now;
            if (lateness < RecordThreshold)
            {
                return;
            }

            _recent[_next] = (now, lateness);
            _next = (_next + 1) % _recent.Length;
        }

        if (lateness >= ReportThreshold)
        {
            Stalled?.Invoke(lateness);
        }
    }
}
