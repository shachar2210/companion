using System.Diagnostics;
using System.Globalization;
using Companion.Core.Screen;
using Companion.Windows.Live;

namespace Companion.Host.Tests;

/// <summary>
/// M2.2: what Live video costs on this PC. Opt-in (COMPANION_SCREEN_BENCHMARK=1), numbers only, written to the test output
/// and, with COMPANION_SCREEN_BENCHMARK_OUT=&lt;folder&gt;, to live-video.txt there.
/// <list type="number">
/// <item>The encoder alone on synthetic frames (no screen): each encoder this PC has, at 720p and 1080p.</item>
/// <item>With COMPANION_SCREEN_CAPTURE_TESTS=1 as well (only when the owner asks; in memory only): the real desktop through
/// Desktop Duplication, 20 s at each quality, as fast as Live would ask (30 a second): frames delivered, the time from
/// the change to the encoded frame, sizes, bit rate, this process's CPU, memory and GPU (Windows' "GPU Engine" counters,
/// summed over engines, sampled once a second). A still desktop gives few frames: Desktop Duplication reports changes
/// only, so the numbers depend on what moves on the screen meanwhile.</item>
/// </list>
/// </summary>
public sealed class LiveBenchmark
{
    [Fact]
    public void Measure_live_video()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("COMPANION_SCREEN_BENCHMARK") == "1", "Set COMPANION_SCREEN_BENCHMARK=1 to measure Live video.");

        using (var scope = LiveEncoderTests.TryMediaFoundation())
        {
            Assert.SkipWhen(scope is null, "Media Foundation isn't available on this PC.");
            Report("encoder alone, synthetic frames (60 each; the first 5 not counted)");
            foreach (var (w, h) in new[] { (1280, 720), (1920, 1080) })
            {
                foreach (var hardware in new[] { true, false })
                {
                    using var encoder = H264Encoder.Create(w, h, LiveProtocol.Bitrate(w > 1280 ? LiveQuality.Hd1080 : LiveQuality.Hd720), hardware);
                    if (hardware && !encoder.IsHardware)
                    {
                        Report($"  {w}×{h}: no usable hardware encoder ({H264Encoder.LastHardwareProblem})");
                        continue;
                    }

                    var nv12 = new byte[encoder.FrameBytes];
                    var times = new List<double>();
                    var cpu = Process.GetCurrentProcess().TotalProcessorTime;
                    var wall = Stopwatch.StartNew();
                    for (var i = 0; i < 60; i++)
                    {
                        nv12.AsSpan(0, w * h).Fill((byte)(16 + (i * 3 % 200)));
                        nv12[(i * 997) % (w * h)] = 235;
                        var watch = Stopwatch.StartNew();
                        encoder.Encode(nv12, i == 0);
                        if (i >= 5)
                        {
                            times.Add(watch.Elapsed.TotalMilliseconds);
                        }
                    }

                    var cpuMs = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds / 60;
                    Report(string.Create(CultureInfo.InvariantCulture, $"  {w}×{h} {encoder.Name}: median {Median(times):F1} ms, worst {times.Max():F1} ms, CPU {cpuMs:F1} ms a frame"));
                }
            }
        }

        if (Environment.GetEnvironmentVariable("COMPANION_SCREEN_CAPTURE_TESTS") != "1")
        {
            return;
        }

        foreach (var quality in new[] { LiveQuality.Hd720, LiveQuality.Hd1080 })
        {
            var thread = new Thread(() => Stream(quality));
            thread.Start();
            thread.Join();
        }
    }

    private static void Stream(LiveQuality quality)
    {
        // Desktop Duplication wants a per-monitor DPI aware process, as Companion.exe is.
        SetProcessDpiAwarenessContext(-4);
        ILiveStream stream;
        try
        {
            stream = new Win32LiveVideo().Open(0, quality);
        }
        catch (LiveVideoException ex)
        {
            Report($"real desktop, {quality}: not started ({ex.Reason}: {ex.Message})");
            return;
        }

        using (stream)
        {
            var frames = 0;
            var content = 0;
            var keys = 0;
            long bytes = 0;
            var capture = new List<double>();
            var encode = new List<double>();
            var statuses = new Dictionary<LiveFrameStatus, int>();
            var process = Process.GetCurrentProcess();
            var privateBefore = process.PrivateMemorySize64;
            var gpu = SampleGpu(Environment.ProcessId, 19);
            var cpu = process.TotalProcessorTime;
            var wall = Stopwatch.StartNew();
            var next = TimeSpan.Zero;
            while (wall.Elapsed < TimeSpan.FromSeconds(20))
            {
                // 30 a second at most, as the live loop paces it.
                var wait = next - wall.Elapsed;
                if (wait > TimeSpan.Zero)
                {
                    Thread.Sleep(wait);
                }

                next = wall.Elapsed + TimeSpan.FromSeconds(1.0 / LiveProtocol.MaxFps);
                var result = stream.Next(TimeSpan.FromMilliseconds(100), key: frames == 0);
                statuses[result.Status] = statuses.GetValueOrDefault(result.Status) + 1;
                if (result.Frame is { } frame)
                {
                    frames++;
                    content += frame.ContentChanged ? 1 : 0;
                    keys += frame.Key ? 1 : 0;
                    bytes += frame.Data.Length;
                    capture.Add(frame.CaptureMs);
                    encode.Add(frame.EncodeMs);
                }
            }

            var seconds = wall.Elapsed.TotalSeconds;
            process.Refresh();
            var cpuPercent = (process.TotalProcessorTime - cpu).TotalSeconds / seconds * 100;
            var (gpuMean, gpuPeak) = gpu.Result;
            Report(string.Create(CultureInfo.InvariantCulture,
                $"real desktop, {quality} ({stream.Width}×{stream.Height}, {stream.Encoder}): {frames / seconds:F1} frames/s ({content} with a desktop change, {keys} key), " +
                $"capture+convert median {Median(capture):F1} ms, encode median {Median(encode):F1} ms worst {(encode.Count > 0 ? encode.Max() : 0):F1} ms, " +
                $"{bytes * 8 / seconds / 1e6:F2} Mbit/s, CPU {cpuPercent:F0} % of one core, GPU {gpuMean:F1} % mean {gpuPeak:F1} % peak, " +
                $"private memory {privateBefore / 1048576} → {process.PrivateMemorySize64 / 1048576} MB, working set {process.WorkingSet64 / 1048576} MB; results {string.Join(", ", statuses.Select(s => $"{s.Key} {s.Value}"))}"));
        }
    }

    /// <summary>This process's GPU engines, once a second for <paramref name="samples"/> seconds: mean and peak of their sum (%).</summary>
    private static Task<(double Mean, double Peak)> SampleGpu(int pid, int samples) => Task.Run(() =>
    {
        var script = $"$ErrorActionPreference = 'SilentlyContinue'; Get-Counter -Counter '\\GPU Engine(pid_{pid}_*)\\Utilization Percentage' -SampleInterval 1 -MaxSamples {samples} | ForEach-Object {{ ($_.CounterSamples | Measure-Object -Property CookedValue -Sum).Sum }}";
        using var ps = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-Command", script]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var values = ps.StandardOutput.ReadToEnd().Split((char[])['\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.CurrentCulture, out var d) ? d : double.NaN).Where(double.IsFinite).ToList();
        ps.WaitForExit();
        return values.Count == 0 ? (0, 0) : (values.Average(), values.Max());
    });

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(nint context);

    private static double Median(List<double> values) => values.Count == 0 ? 0 : values.Order().ElementAt(values.Count / 2);

    private static void Report(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        if (Environment.GetEnvironmentVariable("COMPANION_SCREEN_BENCHMARK_OUT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "live-video.txt"), line + Environment.NewLine);
        }
    }
}
