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
/// periodic timer fires. The latest stalls are reported in pongs and, with <c>--diagnostics</c>, on the
/// console.
/// <para>
/// It watches only while somebody can use the answer, that is, while a phone is connected
/// (<see cref="Watching"/>): a timer firing twenty times a second was most of what an idle host cost
/// (M1.8, measured), and a stall nobody was connected for explains no freeze on a phone.
/// </para>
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
    private bool _watching;
    private bool _disposed;

    /// <param name="timer">False: no timer at all; a test calls <see cref="Tick"/> itself.</param>
    /// <param name="watching">Whether it watches from the start; see <see cref="Watching"/>.</param>
    public HostStallMonitor(TimeProvider time, bool timer = true, bool watching = true)
    {
        _time = time;
        _last = time.GetTimestamp();
        _watching = watching;
        if (timer)
        {
            var period = watching ? Period : Timeout.InfiniteTimeSpan;
            _timer = time.CreateTimer(_ => Tick(_time.GetTimestamp()), null, period, period);
        }
    }

    /// <summary>
    /// Whether the timer runs. Starting it starts the measurement afresh, so the time it was off never
    /// counts as a stall. Safe from any thread; setting the same value again does nothing.
    /// </summary>
    public bool Watching
    {
        get
        {
            lock (_gate)
            {
                return _watching;
            }
        }

        set
        {
            lock (_gate)
            {
                if (_watching == value || _disposed)
                {
                    return;
                }

                _watching = value;
                _last = _time.GetTimestamp();
                var period = value ? Period : Timeout.InfiniteTimeSpan;
                _timer?.Change(period, period);
            }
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

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _watching = false;
        }

        _timer?.Dispose();
    }

    internal void Tick(long now)
    {
        TimeSpan lateness;
        lock (_gate)
        {
            if (!_watching)
            {
                return; // A tick already on its way when the timer was stopped.
            }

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
