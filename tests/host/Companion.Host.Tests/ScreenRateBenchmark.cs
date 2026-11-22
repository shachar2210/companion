using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Companion.Core.Protocol;
using Companion.Core.Screen;
using Companion.Windows.Screen;

namespace Companion.Host.Tests;

/// <summary>
/// M2.1: what a faster Auto Refresh costs on this PC. Opt-in (COMPANION_SCREEN_BENCHMARK=1 and
/// COMPANION_SCREEN_CAPTURE_TESTS=1, only when the owner asks), because it copies the real screen; the pictures stay in
/// this process's memory and only numbers are reported (never saved, shown or logged).
/// <list type="number">
/// <item>One picture per encoding profile: the GDI copy, the JPEG, the size, and the CPU time of the capturing thread.</item>
/// <item>Sustained rates over a real WSS session on loopback (the real host stack, a recording input controller, so the
/// real pointer never moves): a phone-like client moves the pointer 60 times a second and pings 10 times a second while
/// it asks for pictures at 1, 2, 4 and 5 a second, one at a time. Reported: pictures per second achieved, the
/// request-to-last-part time, the bandwidth, the whole PC's CPU, and how long input waits (ping round trips through the
/// same receive loop as the pointer, and the host's own stall and input timings from the pongs).</item>
/// </list>
/// Loopback has no Wi-Fi: the transfer over Wi-Fi is estimated from the sizes (docs/screen-preview.md §12).
/// </summary>
public sealed class ScreenRateBenchmark : IDisposable
{
    private const string Name = "companion.test";

    /// <summary>The last ping's timestamp: its pong ends the receiving.</summary>
    private const double Last = 1e12;

    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly TlsCertificate _tls;

    /// <summary>Input sequence numbers keep rising across the scenarios, as on one phone.</summary>
    private static long _seq;

    public ScreenRateBenchmark() => _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);

    public void Dispose()
    {
        _tls.Dispose();
        _files.Dispose();
    }

    private static readonly (string Name, ScreenCaptureLimits Limits)[] Profiles =
    [
        ("full: native, JPEG 90", ScreenCaptureLimits.Full),
        ("preview: 1920, JPEG 80", ScreenCaptureLimits.Preview),
        ("1600, JPEG 75", ScreenCaptureLimits.Preview with { MaxWidth = 1600, MaxHeight = 1600, Quality = 75 }),
        ("1280, JPEG 75", ScreenCaptureLimits.Preview with { MaxWidth = 1280, MaxHeight = 1280, Quality = 75 }),
        ("1280, JPEG 70", ScreenCaptureLimits.Preview with { MaxWidth = 1280, MaxHeight = 1280, Quality = 70 }),
    ];

    [Fact]
    public async Task Measure_Auto_Refresh_rates()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("COMPANION_SCREEN_BENCHMARK") == "1" && Environment.GetEnvironmentVariable("COMPANION_SCREEN_CAPTURE_TESTS") == "1",
            "Set COMPANION_SCREEN_BENCHMARK=1 and COMPANION_SCREEN_CAPTURE_TESTS=1 to measure Auto Refresh rates on this PC's real screen.");

        var capture = new MeasuringCapture(new Win32ScreenCapture());
        var displays = capture.ListDisplays();
        Report($"{Environment.ProcessorCount} logical processors; {displays.Count} display(s): {string.Join(", ", displays.Select(d => $"{d.Width}×{d.Height}"))}");

        // 1. One picture per profile.
        Report("\nprofile                 | size   | picture   | whole capture p50 / p95 | copy only p50 | CPU (this thread) p50");
        foreach (var (name, limits) in Profiles)
        {
            for (var i = 0; i < 3; i++)
            {
                capture.Capture(0, limits); // Warm up.
            }

            capture.Reset();
            var copies = new List<double>();
            for (var i = 0; i < 20; i++)
            {
                if (capture.Capture(0, limits).Status == ScreenCaptureStatus.Locked)
                {
                    Report("the PC is locked: nothing measured");
                    return;
                }

                var watch = Stopwatch.StartNew();
                using (Win32ScreenCapture.CopyPrimaryForMeasurement(limits.MaxWidth, limits.MaxHeight))
                {
                    copies.Add(watch.Elapsed.TotalMilliseconds);
                }
            }

            var s = capture.Snapshot();
            Report(string.Create(CultureInfo.InvariantCulture,
                $"{name,-23} | {s.MeanKb,4:F0} KB | {s.Width}×{s.Height} | {s.WallP50,6:F1} / {s.WallP95,5:F1} ms        | {Percentile(copies, 50),6:F1} ms     | {s.CpuP50,5:F1} ms"));
        }

        // 2. Sustained rates over a real session.
        await using var host = await HostHarness.StartAsync(o => o with
        {
            Tls = _tls,
            ScreenCapture = capture,
            ScreenAccess = new ScreenAccess(enabled: true),
            IdleTimeout = TimeSpan.FromSeconds(30),
            Budgets = RateBudgets.Default with { Screen = new(1000, 1000) }, // Measure past today's 4 a second too.
        });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await phone.SendAsync(new { v = 1, type = "screen.open" });
        Assert.Equal("screen.state", (await phone.ReceiveAsync()).GetProperty("type").GetString());

        Report("\nscenario (8 s each)          | pictures/s | request→last part p50 / p95 | KB    | Mbit/s | PC CPU | test process CPU | ping p50 / p95 / max   | host stall max | input max");
        var preview = ScreenCaptureLimits.Preview;
        var light = Profiles[3].Limits;
        foreach (var (name, limits, rate) in new (string, ScreenCaptureLimits?, double)[]
        {
            ("no pictures (baseline)", null, 0),
            ("1/s, preview 1920/80", preview, 1),
            ("2/s, preview 1920/80", preview, 2),
            ("4/s, preview 1920/80", preview, 4),
            ("5/s, preview 1920/80", preview, 5),
            ("4/s, 1280/75", light, 4),
            ("5/s, 1280/75", light, 5),
            ("as fast as possible, 1920/80", preview, double.PositiveInfinity),
        })
        {
            capture.Override = limits;
            var r = await SustainAsync(phone, capture, limits is null ? 0 : rate, TimeSpan.FromSeconds(8));
            Report(string.Create(CultureInfo.InvariantCulture,
                $"{name,-28} | {r.Rate,6:F2}     | {r.RequestP50,7:F1} / {r.RequestP95,6:F1} ms           | {r.MeanKb,5:F0} | {r.Mbits,6:F1} | {r.SystemCpu,5:F1} % | {r.ProcessCpu,5:F1} % of 1 core | {r.PingP50,5:F2} / {r.PingP95,5:F2} / {r.PingMax,5:F1} ms | {r.StallMax,6:F1} ms     | {r.InputMax,5:F2} ms"));
        }

        await phone.SendAsync(new { v = 1, type = "screen.close" });
    }

    private sealed record Sustained(double Rate, double RequestP50, double RequestP95, double MeanKb, double Mbits, double SystemCpu, double ProcessCpu, double PingP50, double PingP95, double PingMax, double StallMax, double InputMax);

    /// <summary>
    /// The phone's side for <paramref name="duration"/>: pointer motion at 60 Hz, pings at 10 Hz, and (rate &gt; 0) one
    /// picture at a time, the next asked for 1/rate after the previous request started, never before its answer.
    /// </summary>
    private static async Task<Sustained> SustainAsync(PhoneClient phone, MeasuringCapture capture, double rate, TimeSpan duration)
    {
        var clock = Stopwatch.StartNew();
        var sendLock = new SemaphoreSlim(1, 1);
        async Task SendAsync(object message)
        {
            await sendLock.WaitAsync();
            try
            {
                await phone.SendAsync(message);
            }
            finally
            {
                sendLock.Release();
            }
        }

        var pings = new List<double>();
        double stallMax = 0, inputMax = 0;
        TaskCompletionSource<int>? picture = null;
        var lastPong = new TaskCompletionSource();
        long bytes = 0;

        var receiving = Task.Run(async () =>
        {
            int parts = 0, received = 0, size = 0;
            while (true)
            {
                var (message, binary) = await phone.ReceiveAnyAsync();
                if (binary is not null)
                {
                    if (++received == parts)
                    {
                        picture?.TrySetResult(size);
                    }

                    continue;
                }

                var m = message!.Value;
                switch (m.GetProperty("type").GetString())
                {
                    case "pong":
                        var t = m.GetProperty("t").GetDouble();
                        if (t >= Last)
                        {
                            lastPong.TrySetResult();
                            return;
                        }

                        pings.Add(clock.Elapsed.TotalMilliseconds - t);
                        stallMax = Math.Max(stallMax, Number(m, "maxStallMs"));
                        inputMax = Math.Max(inputMax, Number(m, "maxInputMs"));
                        break;
                    case "screen.frame":
                        (parts, received, size) = (m.GetProperty("parts").GetInt32(), 0, m.GetProperty("bytes").GetInt32());
                        break;
                    case "screen.refused":
                        picture?.TrySetResult(-1);
                        break;
                }
            }
        });

        var end = duration;
        var system = SystemTimes.Now();
        var process = Process.GetCurrentProcess().TotalProcessorTime;
        var requests = new List<double>();

        var moving = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(16));
            while (clock.Elapsed < end && await timer.WaitForNextTickAsync())
            {
                await SendAsync(new { v = 1, type = "input.pointer.move", seq = Interlocked.Increment(ref _seq), dx = 1, dy = 0 });
            }
        });
        var pinging = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            while (clock.Elapsed < end && await timer.WaitForNextTickAsync())
            {
                await SendAsync(new { v = 1, type = "ping", t = clock.Elapsed.TotalMilliseconds });
            }
        });

        var id = 0;
        if (rate > 0)
        {
            var period = double.IsPositiveInfinity(rate) ? 0 : 1000 / rate;
            while (clock.Elapsed < end)
            {
                var started = clock.Elapsed.TotalMilliseconds;
                picture = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                await SendAsync(new { v = 1, type = "screen.capture", id = ++id, display = 0 });
                await Task.WhenAny(picture.Task, receiving).WaitAsync(TimeSpan.FromSeconds(15));
                if (receiving.IsCompleted)
                {
                    await receiving; // Its failure, if the session ended.
                }

                var size = await picture.Task;
                requests.Add(clock.Elapsed.TotalMilliseconds - started);
                bytes += Math.Max(0, size);
                var wait = started + period - clock.Elapsed.TotalMilliseconds;
                if (wait > 1)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(wait));
                }
            }
        }
        else
        {
            await Task.Delay(end);
        }

        await Task.WhenAll(moving, pinging);
        var seconds = clock.Elapsed.TotalSeconds;
        var systemCpu = SystemTimes.Now().BusySince(system);
        var processCpu = (Process.GetCurrentProcess().TotalProcessorTime - process).TotalSeconds / seconds * 100;
        await SendAsync(new { v = 1, type = "ping", t = Last });
        await lastPong.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await receiving;

        return new Sustained(
            requests.Count / seconds,
            Percentile(requests, 50),
            Percentile(requests, 95),
            requests.Count == 0 ? 0 : bytes / 1024.0 / requests.Count,
            bytes * 8 / seconds / 1e6,
            systemCpu,
            processCpu,
            Percentile(pings, 50),
            Percentile(pings, 95),
            pings.Count == 0 ? 0 : pings.Max(),
            stallMax,
            inputMax);
    }

    private static double Number(JsonElement message, string name) =>
        message.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

    private static double Percentile(List<double> values, int percentile)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToList();
        return sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(percentile / 100.0 * sorted.Count) - 1)];
    }

    /// <summary>To the test's output, and with COMPANION_SCREEN_BENCHMARK_OUT=&lt;folder&gt; to auto-refresh-rates.txt there (numbers only).</summary>
    private static void Report(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        if (Environment.GetEnvironmentVariable("COMPANION_SCREEN_BENCHMARK_OUT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "auto-refresh-rates.txt"), line + Environment.NewLine);
        }
    }

    /// <summary>The real capture, timed: wall clock and the capturing thread's CPU time. Optionally fixed limits.</summary>
    private sealed class MeasuringCapture(IScreenCapture inner) : IScreenCapture
    {
        private readonly Lock _gate = new();
        private readonly List<(double Wall, double Cpu, int Bytes, int Width, int Height)> _samples = [];

        /// <summary>Limits every capture uses whatever the request asked, for the sustained runs.</summary>
        public ScreenCaptureLimits? Override { get; set; }

        public IReadOnlyList<DisplayInfo> ListDisplays() => inner.ListDisplays();

        public IReadOnlyList<DisplayArea>? CurrentAreas() => inner.CurrentAreas();

        public IReadOnlyList<DesktopWindow> CurrentWindows() => inner.CurrentWindows();

        public ScreenCaptureResult Capture(int display, ScreenCaptureLimits limits)
        {
            var cpu = ThreadCpuMs();
            var watch = Stopwatch.StartNew();
            var result = inner.Capture(display, Override ?? limits);
            watch.Stop();
            lock (_gate)
            {
                _samples.Add((watch.Elapsed.TotalMilliseconds, ThreadCpuMs() - cpu, result.Image?.Length ?? 0, result.Width, result.Height));
            }

            return result;
        }

        public void Reset()
        {
            lock (_gate)
            {
                _samples.Clear();
            }
        }

        public (double WallP50, double WallP95, double CpuP50, double MeanKb, int Width, int Height) Snapshot()
        {
            lock (_gate)
            {
                return (
                    Percentile([.. _samples.Select(s => s.Wall)], 50),
                    Percentile([.. _samples.Select(s => s.Wall)], 95),
                    Percentile([.. _samples.Select(s => s.Cpu)], 50),
                    _samples.Average(s => s.Bytes) / 1024.0,
                    _samples[^1].Width,
                    _samples[^1].Height);
            }
        }

        private static double ThreadCpuMs() =>
            GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user) ? (kernel + user) / 10_000.0 : 0;
    }

    /// <summary>The whole PC's CPU: busy time over all processors.</summary>
    private readonly record struct SystemTimes(long Idle, long Kernel, long User)
    {
        public static SystemTimes Now() => GetSystemTimes(out var idle, out var kernel, out var user) ? new(idle, kernel, user) : default;

        public double BusySince(SystemTimes before)
        {
            var total = (Kernel - before.Kernel) + (User - before.User); // Kernel time includes idle time.
            return total <= 0 ? 0 : (total - (Idle - before.Idle)) * 100.0 / total;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(nint thread, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
